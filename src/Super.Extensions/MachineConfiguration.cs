using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Extensions;

/// <summary>Read one administrator-controlled settings file, without consulting the project or working directory.</summary>
internal static class MachineConfiguration
{
    private const int MaxBytes = 64 * 1024;
    private const string InvalidFile = "Machine configuration is invalid, unreadable or not protected against changes.";

    internal static bool ValidKey(string key) =>
        key != null && Regex.IsMatch(key, @"\A[A-Za-z][A-Za-z0-9_.-]{0,159}\z", RegexOptions.CultureInvariant);

    // Test hosts install an empty source before running workflows. Keep its delegate
    // here so loading a test adapter cannot root its collectible assembly context.
    internal static Func<Stream?> EmptySource { get; } = static () => null;
    internal static Func<Stream?> Source { get; set; } = OpenInstalled;

    internal static IReadOnlyDictionary<string, string> Read() => Read(Source);

    private static Stream? OpenInstalled()
    {
        if (OperatingSystem.IsLinux()) return Open("/etc/super-activities/settings.json");
        if (!OperatingSystem.IsWindows()) return null;
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(root) || Path.GetPathRoot(root)?.Length != 3)
            throw new InvalidOperationException();
        return Open(Path.Combine(root, "SuperActivities", "settings.json"));
    }

    internal static IReadOnlyDictionary<string, string> Read(Func<Stream?> open)
    {
        try
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var stream = open();
            if (stream == null) return result;
            if (stream.Length > MaxBytes) throw new InvalidDataException();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 2 });
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var name = property.Name;
                if (!ValidKey(name)) throw new InvalidDataException();
                var value = property.Value;
                result.Add(name, value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString()!,
                    JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                    JsonValueKind.Number when value.TryGetInt64(out _) => value.GetRawText(),
                    _ => throw new InvalidDataException()
                });
            }
            return result;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Both the parser and the OS can include sensitive input in their diagnostics.
            throw new InvalidOperationException(InvalidFile);
        }
    }

    internal static FileStream? Open(string path)
    {
        var parent = new DirectoryInfo(Path.GetDirectoryName(path)!);
        try
        {
            if ((File.GetAttributes(parent.FullName) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }

        // Check from the root down. A file's own permissions cannot prevent replacement
        // by a user who can rename an ancestor or delete children of its parent.
        var ancestors = new Stack<DirectoryInfo>();
        for (var directory = parent; directory != null; directory = directory.Parent) ancestors.Push(directory);
        foreach (var directory in ancestors)
        {
            if (OperatingSystem.IsWindows())
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !Protected(directory.GetAccessControl(), ancestor: directory != parent))
                    throw new InvalidDataException();
            }
            else CheckLinux(directory.FullName, directory: true);
        }

        // Reject non-regular files (including FIFOs) before opening. Recheck the
        // descriptor used for the read, so its trust does not depend on a path lookup.
        if (OperatingSystem.IsLinux()) CheckLinux(path);
        var stream = File.OpenRead(path);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!Protected(stream.GetAccessControl(), ancestor: false)) throw new InvalidDataException();
            }
            else CheckLinux("", descriptor: stream.SafeFileHandle.DangerousGetHandle().ToInt32());
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static bool Protected(FileSystemSecurity security, bool ancestor)
    {
        static bool Trusted(SecurityIdentifier? sid) =>
            sid?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true ||
            sid?.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) == true ||
            sid?.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // TrustedInstaller

        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (!Trusted(descriptor.Owner) || descriptor.DiscretionaryAcl is not { } acl) return false;

        // By default CommonApplicationData lets users create entries and write the attributes
        // of the folder itself. Neither right replaces an existing entry. The product directory
        // and file must also restrict creation, writes, appends and attributes.
        const int genericWriteOrAll = 0x40000000 | 0x10000000;
        var denied = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        if (!ancestor) denied |= FileSystemRights.Write;
        foreach (GenericAce ace in acl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not CommonAce entry) return false;
            if (entry.AceQualifier == AceQualifier.AccessDenied) continue;
            if ((entry.AccessMask & ((int)denied | genericWriteOrAll)) != 0 && !Trusted(entry.SecurityIdentifier))
                return false;
        }
        return true;
    }

    // statx has a fixed layout on Linux architectures, unlike struct stat.
    // https://github.com/torvalds/linux/blob/master/include/uapi/linux/stat.h
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Owner;
        [FieldOffset(28)] internal ushort Mode;
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(int descriptor, string path, int flags, uint mask, out Stat stat);

    internal static void CheckLinux(string path, bool directory = false, int descriptor = -100 /* AT_FDCWD */)
    {
        const uint requested = 0x0F; // STATX_TYPE, STATX_MODE, STATX_NLINK, STATX_UID
        int flags = path.Length == 0 ? 0x1000 /* AT_EMPTY_PATH */ : 0x100 /* AT_SYMLINK_NOFOLLOW */;
        if (Statx(descriptor, path, flags, requested, out var stat) != 0 ||
            (stat.Mask & requested) != requested || stat.Owner != 0 ||
            (stat.Mode & 0xF000) != (directory ? 0x4000 : 0x8000) ||
            (!directory && stat.Links != 1) || (stat.Mode & 0x12) != 0) // group/ACL mask or other write
            throw new InvalidDataException();
    }
}
