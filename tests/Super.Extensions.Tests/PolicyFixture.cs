using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Cli.Policies;
using Super.Shared;

namespace Super.Extensions.Tests;

/// <summary>A signing key, a policy file and its cache in a temporary folder, with the settings of an operator that uses them.</summary>
internal sealed class PolicyFixture : IDisposable
{
    private readonly DirectoryInfo _root = TemporaryFolder();
    internal ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    internal string File => Path.Combine(_root.FullName, "policy.jws");
    internal DirectoryInfo Cache => new(Path.Combine(_root.FullName, "cache"));
    internal Dictionary<string, string> Machine { get; }

    internal PolicyFixture()
    {
        Machine = new()
        {
            ["Super.Policy.Source"] = "file:" + File,
            ["Super.Policy.Keys"] = SignedDocument.PinOf(Key),
            ["Super.Policy.CacheDirectory"] = Cache.FullName,
            // Every run asks the source, so a test sees each document that it publishes.
            ["Super.Policy.MaxAgeMinutes"] = "0"
        };
    }

    // TMPDIR on macOS often includes /var, which is a symbolic link. The cache accepts none.
    private static DirectoryInfo TemporaryFolder()
    {
        var folder = Directory.CreateTempSubdirectory("super-policy-test-");
        string path = folder.Root.FullName;
        foreach (var name in OperatingSystem.IsMacOS() ? folder.FullName[path.Length..].Split(Path.DirectorySeparatorChar) : [])
        {
            var part = new DirectoryInfo(Path.Combine(path, name));
            path = part.ResolveLinkTarget(true)?.FullName ?? part.FullName;
        }
        return OperatingSystem.IsMacOS() ? new(path) : folder;
    }

    internal static string Payload(object settings, int version = 1, string id = "central", string? notAfter = null)
    {
        var members = new Dictionary<string, object> { ["schemaVersion"] = 1, ["id"] = id, ["version"] = version, ["settings"] = settings };
        if (notAfter != null) members["notAfter"] = notAfter;
        return JsonSerializer.Serialize(members);
    }

    internal string Sign(string payload, AsymmetricAlgorithm? key = null) => PolicySigner.Sign(Encoding.UTF8.GetBytes(payload), key ?? Key);

    internal void Publish(object settings, int version = 1, string id = "central", string? notAfter = null) =>
        Write(Sign(Payload(settings, version, id, notAfter)));

    internal void Write(string document) => System.IO.File.WriteAllText(File, document);

    /// <summary>Make the last successful read of every cached policy older.</summary>
    internal void Age(TimeSpan by)
    {
        foreach (var directory in Cache.GetDirectories())
            foreach (var (file, stamp) in PrivateFiles.Policy.List(directory).ToArray())
                file.MoveTo(Path.Combine(directory.FullName, file.Name.Replace(stamp.ToString(Timestamp), (stamp - by).ToString(Timestamp))));
    }

    private const string Timestamp = PrivateFiles.Timestamp;

    /// <summary>Install the settings as the machine file for a test of a whole workflow.</summary>
    internal void UseMachine() => MachineConfiguration.Source = () => new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Machine));

    public void Dispose()
    {
        MachineConfiguration.Source = MachineConfiguration.EmptySource;
        Key.Dispose();
        _root.Delete(recursive: true);
    }
}
