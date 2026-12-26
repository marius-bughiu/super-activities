using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Super.Shared;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class OAuthDiskTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 4, 17, 35, 0, TimeSpan.Zero);
    private static readonly string Key = new('D', 64);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("super-oauth-private-");
    private string Folder => Path.Combine(_root.FullName, "M.Super.Http.Activities");
    private string FileName => Path.Combine(Folder, "oauth-v1.bin");

    public void Dispose() => _root.Delete(recursive: true);

    private OAuthCache Cache() => new(() => Now, new OAuthDisk(_root.FullName));
    private static OAuthResult Token(int minutes = 60) =>
        new("synthetic-access-token", Now.AddMinutes(minutes), "synthetic-scope", "synthetic-refresh-token");
    private static Task<OAuthResult> Unexpected(CancellationToken _) => throw new InvalidOperationException("Unexpected refresh");

    [Fact]
    public async Task MemoryOnlyNeverTouchesDiskAndUnsupportedDiskStorageFailsBeforeAcquisition()
    {
        var cache = Cache();
        await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(Token()), default);
        cache.Clear(false);
        Assert.Empty(_root.GetFileSystemInfos());
        if (OperatingSystem.IsWindows()) return;
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() =>
            cache.GetAsync(Key, true, TimeSpan.Zero, Unexpected, default));
        Assert.Throws<PlatformNotSupportedException>(() => cache.Clear(true));
        Assert.Empty(_root.GetFileSystemInfos());
    }

    [Fact]
    public async Task PersistsOnePrivateCiphertextAndIsolatesMemoryOnlyRequests()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cache = Cache();
        var original = Token();
        await cache.GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(original), default);
        var security = new DirectoryInfo(Folder).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
        using var identity = WindowsIdentity.GetCurrent();
        Assert.Equal(identity.User, security.GetOwner(typeof(SecurityIdentifier)));
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
        Assert.Equal(identity.User, Assert.Single(rules).IdentityReference);
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
        Assert.Equal(0, new FileInfo(FileName + ".lock").Length);
        var encrypted = File.ReadAllBytes(FileName);
        Assert.NotEmpty(encrypted);
        foreach (var value in new[] { Key, original.AccessToken, original.Scopes, original.RefreshToken! })
        {
            Assert.DoesNotContain(value, string.Join(" ", Directory.GetFiles(Folder)));
            Assert.DoesNotContain(value, Encoding.UTF8.GetString(encrypted));
            Assert.DoesNotContain(value, Encoding.Unicode.GetString(encrypted));
        }

        var memory = Token(5);
        Assert.Same(memory, await cache.GetAsync(Key, false, TimeSpan.Zero, _ => Task.FromResult(memory), default));
        cache.Clear(false);
        Assert.Equal(encrypted, File.ReadAllBytes(FileName));
        var other = Cache();
        var restored = await other.GetAsync(Key, true, TimeSpan.Zero, Unexpected, default);
        Assert.Equal(original.AccessToken, restored.AccessToken);
        Assert.Equal(original.RefreshToken, restored.RefreshToken);
        Assert.Equal(original.Scopes, restored.Scopes);
        Assert.Equal(original.ExpiresAt, restored.ExpiresAt);

        string unrelated = Path.Combine(Folder, "other.bin");
        File.WriteAllText(unrelated, "unrelated");
        cache.Clear(true);
        Assert.False(File.Exists(FileName));
        Assert.Equal("unrelated", File.ReadAllText(unrelated));
        Assert.Same(restored, await other.GetAsync(Key, true, TimeSpan.Zero, Unexpected, default));
    }

    [Fact]
    public async Task DiskRefreshHonorsSkewAndKeepsOnlySixteenEntries()
    {
        if (!OperatingSystem.IsWindows()) return;
        static string Id(int n) => n.ToString("X64", CultureInfo.InvariantCulture);
        var cache = Cache();
        for (int i = 1; i <= 17; i++)
            await cache.GetAsync(Id(i), true, TimeSpan.Zero, _ => Task.FromResult(Token(i)), default);
        var cold = Cache();
        Assert.Equal(Now.AddMinutes(2), (await cold.GetAsync(Id(2), true, TimeSpan.Zero, Unexpected, default)).ExpiresAt);
        var replacement = Token();
        Assert.Same(replacement, await cold.GetAsync(Id(1), true, TimeSpan.Zero, _ => Task.FromResult(replacement), default));
        Assert.Same(replacement, await Cache().GetAsync(Id(3), true, TimeSpan.FromMinutes(3),
            _ => Task.FromResult(replacement), default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(120)]
    public async Task RotationStoresTheTokenUnderBothKeysWithinTheEntryLimit(int offset)
    {
        if (!OperatingSystem.IsWindows()) return;
        static string Id(int n) => n.ToString("X64", CultureInfo.InvariantCulture);
        for (int i = 1; i <= 16; i++)
            await Cache().GetAsync(Id(i), true, TimeSpan.Zero, _ => Task.FromResult(Token(offset + i)), default);
        await Cache().GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(Token()), default, _ => Id(20));
        // Two entries replace the two older ones that expire first, even if the new token expires sooner.
        foreach (var kept in new[] { Key, Id(20), Id(3), Id(16) })
            await Cache().GetAsync(kept, true, TimeSpan.Zero, Unexpected, default);
        foreach (var removed in new[] { Id(1), Id(2) })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Cache().GetAsync(removed, true, TimeSpan.Zero, Unexpected, default));
            Assert.Equal("Unexpected refresh", error.Message);
        }
    }

    [Fact]
    public async Task DiskWriteFailureAfterRotationDoesNotPublishOrDiscloseTheNewTokens()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cache = Cache();
        var rotated = Token();
        string blocked = FileName + ".tmp";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetAsync(Key, true, TimeSpan.Zero, _ =>
            {
                // The initial cache read succeeded. Block only the write after acquisition.
                Directory.CreateDirectory(blocked);
                return Task.FromResult(rotated);
            }, default));

        Assert.True(Directory.Exists(blocked));
        Assert.False(File.Exists(FileName));
        Assert.Null(error.InnerException);
        foreach (var value in new[] { _root.Name, Key, rotated.AccessToken, rotated.RefreshToken! })
            Assert.DoesNotContain(value, error.ToString());

        Directory.Delete(blocked);
        var fresh = Token(30);
        Assert.Same(fresh, await cache.GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(fresh), default));
    }

    [Fact]
    public async Task ClearsDoNotLetInFlightRequestsRestoreDiskEntries()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cache = Cache();
        var pending = new TaskCompletionSource<OAuthResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = cache.GetAsync(Key, true, TimeSpan.Zero, _ =>
        {
            started.SetResult();
            return pending.Task;
        }, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cache.Clear(true);
        var old = Token(3);
        pending.SetResult(old);
        Assert.Same(old, await request.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(File.Exists(FileName));
        var next = Token();
        Assert.Same(next, await cache.GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(next), default));
    }

    [Fact]
    public async Task ConcurrentExecutorsMergeWritesUnderOneLock()
    {
        if (!OperatingSystem.IsWindows()) return;
        string[] keys = ["A", "B", "C", "D"];
        var requests = keys.Select(k => Task.Run(() =>
            Cache().GetAsync(new string(k[0], 64), true, TimeSpan.Zero, _ => Task.FromResult(Token()), default)));
        await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(15));
        foreach (var key in keys)
            await Cache().GetAsync(new string(key[0], 64), true, TimeSpan.Zero, Unexpected, default);
    }

    // Another process can hold the lock for a moment, and a virus scanner the file itself.
    [Theory]
    [InlineData(".lock")]
    [InlineData("")]
    public async Task AFileThatIsInUseOnlyDelaysTheWrite(string suffix)
    {
        if (!OperatingSystem.IsWindows()) return;
        string other = new('A', 64);
        await Cache().GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(Token()), default);
        var held = new FileStream(FileName + suffix, FileMode.Open, FileAccess.Read, FileShare.Read);
        var released = Task.Delay(1_500).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        try { await Cache().GetAsync(other, true, TimeSpan.Zero, _ => Task.FromResult(Token()), default); }
        finally { await released; }
        foreach (var key in new[] { Key, other }) await Cache().GetAsync(key, true, TimeSpan.Zero, Unexpected, default);
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    [Fact]
    public async Task AFileThatIsInUseOnlyDelaysClearing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cache = Cache();
        await cache.GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(Token()), default);
        var held = new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
        var released = Task.Delay(1_500).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        try { cache.Clear(true); }
        finally { await released; }
        Assert.False(File.Exists(FileName));
    }

    [Fact]
    public async Task ATokenThatExpiresWhileTheFileIsInUseIsNotReturned()
    {
        if (!OperatingSystem.IsWindows()) return;
        var clock = Now;
        var cache = new OAuthCache(() => clock, new OAuthDisk(_root.FullName));
        await cache.GetAsync(new string('A', 64), true, TimeSpan.Zero, _ => Task.FromResult(Token()), default);
        var released = Task.CompletedTask;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync(Key, true, TimeSpan.Zero, _ =>
        {
            var held = new FileStream(FileName + ".lock", FileMode.Open, FileAccess.Read, FileShare.Read);
            released = Task.Delay(1_500).ContinueWith(_ =>
            {
                clock = Now.AddMinutes(2);
                held.Dispose();
            }, TaskScheduler.Default);
            return Task.FromResult(Token(1));
        }, default));
        await released;
        Assert.Contains("expired", error.Message);
        var next = Token();
        Assert.Same(next, await cache.GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(next), default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorruptOrOversizedCiphertextFailsClosedAndCanBeCleared(bool oversized)
    {
        if (!OperatingSystem.IsWindows()) return;
        await Cache().GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(Token()), default);
        if (oversized)
        {
            using var stream = File.OpenWrite(FileName);
            stream.SetLength(4 * 1024 * 1024 + 1);
        }
        else File.WriteAllText(FileName, "private-invalid-data");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Cache().GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(Token()), default));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private-invalid-data", error.ToString());
        Assert.DoesNotContain(_root.Name, error.ToString());
        Cache().Clear(true);
        Assert.False(File.Exists(FileName));
    }

    [Fact]
    public async Task RejectsAnInheritedDirectoryWithoutChangingItsPermissionsOrLeakingThePath()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateDirectory(Folder);
        var before = folder.GetAccessControl().GetSecurityDescriptorBinaryForm();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Cache().GetAsync(Key, true, TimeSpan.Zero, _ => Task.FromResult(Token()), default));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(_root.Name, error.ToString());
        Assert.Equal(before, folder.GetAccessControl().GetSecurityDescriptorBinaryForm());
        Assert.Empty(folder.GetFileSystemInfos());
    }
}
