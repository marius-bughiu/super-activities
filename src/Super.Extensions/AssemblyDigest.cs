using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;

namespace Super.Extensions;

// Discovery and provenance must describe the same file. Cache immutable digests,
// never Assembly objects or load contexts. A modified file gets a new cache key.
internal static class AssemblyDigest
{
    private readonly record struct Stamp(string Path, long Size, DateTime WriteTime);
    private static readonly ConcurrentDictionary<Stamp, Lazy<string?>> Entries = new();

    internal static string? Read(Assembly assembly)
    {
        try { return assembly.IsDynamic || assembly.Location.Length == 0 ? null : ReadFile(assembly.Location); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return null; }
    }

    internal static string? ReadFile(string path)
    {
        try
        {
            var stamp = Inspect(path);
            if (Entries.Count >= 512) Entries.Clear();
            var digest = Entries.GetOrAdd(stamp, static key => new Lazy<string?>(() =>
            {
                using var input = File.OpenRead(key.Path);
                using var algorithm = SHA256.Create();
                var hash = algorithm.ComputeHash(input);
                return Inspect(key.Path) == key ? Convert.ToHexString(hash) : null;
            }));
            try
            {
                if (digest.Value is { } result) return result;
            }
            finally
            {
                if (!digest.IsValueCreated || digest.Value == null)
                    Entries.TryRemove(new KeyValuePair<Stamp, Lazy<string?>>(stamp, digest));
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        return null;
    }

    private static Stamp Inspect(string path)
    {
        var file = new FileInfo(path);
        return new Stamp(file.FullName, file.Length, file.LastWriteTimeUtc);
    }
}
