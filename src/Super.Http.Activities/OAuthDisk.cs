using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

// Keep the entire index inside one current-user DPAPI envelope. Neither a file
// name nor any unprotected metadata may contain a credential-derived cache key.
internal class OAuthDisk(string? testRoot = null)
{
    private const int Capacity = 16;
    private const int MaxBytes = 4 * 1024 * 1024;
    private const int MaxWaitMs = 5_000;
    private static readonly byte[] Purpose = "M.Super.Http.Activities/oauth-v1"u8.ToArray();

    internal virtual OAuthResult? Read(string key) => Access([key]);
    internal virtual void Write(string[] keys, OAuthResult token, DateTimeOffset now) => Access(keys, token, now);
    internal virtual void Clear() => Access(null);

    private OAuthResult? Access(string[]? keys, OAuthResult? token = null, DateTimeOffset now = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The encrypted OAuth disk cache requires Windows.");

        try
        {
            string path = Path.Combine(PrivateDirectory(), "oauth-v1.bin");
            for (long start = Environment.TickCount64; ;)
            {
                try { return AccessOnce(path, keys, token, now); }
                catch (Exception ex) when (IsInUse(ex) && Environment.TickCount64 - start < MaxWaitMs) { Thread.Sleep(10); }
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Filesystem, JSON and DPAPI errors can disclose local details.
            throw new InvalidOperationException("The encrypted OAuth cache is unavailable. Check the user profile and cache permissions.");
        }
    }

    // Every step can be repeated from the start.
    [SupportedOSPlatform("windows")]
    private static OAuthResult? AccessOnce(string path, string[]? keys, OAuthResult? token, DateTimeOffset now)
    {
        // Serialize read-modify-write and deletion across executors. Never
        // hold the file lock during an HTTP request or device authorization.
        _ = Exists(path + ".lock");
        using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string temporary = path + ".tmp";
        if (Exists(temporary)) File.Delete(temporary);
        bool exists = Exists(path);
        if (keys == null)
        {
            if (exists) File.Delete(path);
            return null;
        }

        var entries = exists ? Load(path) : new Dictionary<string, OAuthResult>();
        if (token == null) return entries.GetValueOrDefault(keys[0]);
        foreach (var old in entries.Where(item => item.Value.ExpiresAt <= now).ToArray())
            entries.Remove(old.Key);
        OAuthCache.Put(entries, Capacity, token, keys);
        Store(path, temporary, entries);
        return null;
    }

    // Another executor holds the lock while it works, and a virus scanner can hold a file that has just changed.
    // Windows reports a sharing violation, or a refused access if the file is to be replaced.
    private static bool IsInUse(Exception ex) => ex is IOException or UnauthorizedAccessException && (ex.HResult & 0xffff) is 5 or 32;

    [SupportedOSPlatform("windows")]
    private string PrivateDirectory()
    {
        var root = testRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root) || Path.GetPathRoot(root)?.Length != 3 ||
            new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed)
            throw new IOException();
        for (DirectoryInfo? part = new(root); part != null; part = part.Parent)
            if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException();

        var folder = new DirectoryInfo(Path.Combine(root, "M.Super.Http.Activities"));
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new IOException();
        if (!folder.Exists)
        {
            var permissions = new DirectorySecurity();
            permissions.SetOwner(user);
            permissions.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            permissions.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
            folder.Create(permissions);
            folder.Refresh();
        }

        // An existing directory could have inherited wider access. Never fix
        // permissions in place on an unexpected path or follow a junction.
        if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException();
        var security = folder.GetAccessControl();
        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.Owner == null || !user.Equals(descriptor.Owner) || !security.AreAccessRulesProtected ||
            descriptor.DiscretionaryAcl is not { Count: > 0 } acl) throw new IOException();
        foreach (GenericAce rule in acl)
            if (rule is not CommonAce entry || !user.Equals(entry.SecurityIdentifier)) throw new IOException();
        return folder.FullName;
    }

    private static bool Exists(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException();
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<string, OAuthResult> Load(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
        using var reader = new BinaryReader(input);
        var bytes = ProtectedData.Unprotect(reader.ReadBytes((int)input.Length), Purpose, DataProtectionScope.CurrentUser);
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
            if (json.RootElement.GetArrayLength() > Capacity) throw new InvalidDataException();
            var entries = new Dictionary<string, OAuthResult>();
            foreach (var item in json.RootElement.EnumerateArray())
            {
                string key = item.GetProperty("Key"u8).GetString()!;
                var result = new OAuthResult(item.GetProperty("AccessToken"u8).GetString()!,
                    item.GetProperty("ExpiresAt"u8).GetDateTimeOffset(), item.GetProperty("Scopes"u8).GetString()!,
                    item.GetProperty("RefreshToken"u8).GetString());
                if (!OAuthCache.ValidKey(key) || !OAuthCache.ValidSize(result)) throw new InvalidDataException();
                entries.Add(key, result);
            }
            return entries;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    [SupportedOSPlatform("windows")]
    private static void Store(string path, string temporary, Dictionary<string, OAuthResult> entries)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entries.Select(pair => new
        {
            pair.Key, pair.Value.AccessToken, pair.Value.ExpiresAt, pair.Value.Scopes, pair.Value.RefreshToken
        }));
        byte[] ciphertext;
        try { ciphertext = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        if (ciphertext.Length > MaxBytes) throw new InvalidDataException();

        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(ciphertext);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }
}
