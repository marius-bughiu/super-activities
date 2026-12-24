using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Super.Cli.Tests.Dependencies;

/// <summary>A NuGet V3 feed on the loopback address that serves the archives of one folder.</summary>
internal sealed class FeedServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _folder;
    private readonly string? _authorization;
    private readonly string _root;

    internal string Index => _root + "v3/index.json";
    internal int Denied { get; private set; }

    /// <summary>The most results that one search returns. Null ignores skip and take, like a feed of static files.</summary>
    internal int? Cap { get; init; }
    /// <summary>SHA-256 of the certificate that the feed says it signs with.</summary>
    internal string? Certificate { get; init; }
    /// <summary>An archive that the feed lists but does not deliver.</summary>
    internal string? Broken { get; init; }

    internal FeedServer(string folder, string? user = null, string? password = null)
    {
        _folder = folder;
        _authorization = user == null ? null : "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
        using (var port = new TcpListener(IPAddress.Loopback, 0))
        {
            port.Start();
            // Windows lets every user listen on this name.
            _root = $"http://localhost:{((IPEndPoint)port.LocalEndpoint).Port}/";
        }
        _listener.Prefixes.Add(_root);
        _listener.Start();
        _ = ServeAsync();
    }

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception error) when (error is HttpListenerException or ObjectDisposedException) { return; }
            try { Reply(context); }
            catch (Exception error) when (error is HttpListenerException or IOException) { }
        }
    }

    private void Reply(HttpListenerContext context)
    {
        var response = context.Response;
        byte[]? body = null;
        if (_authorization != null && context.Request.Headers["Authorization"] != _authorization)
        {
            Denied++;
            response.StatusCode = 401;
            response.AddHeader("WWW-Authenticate", "Basic realm=\"feed\"");
        }
        else
        {
            body = Find(context.Request.Url!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries), int.Parse(context.Request.QueryString["skip"] ?? "0"));
            if (body == null) response.StatusCode = 404;
        }
        response.Close(body ?? [], willBlock: true);
    }

    private byte[]? Find(string[] path, int skip)
    {
        var packages = Directory.EnumerateFiles(_folder, "*.nupkg").Select(file => (File: file, Name: Name(file))).ToArray();
        switch (path)
        {
            case ["v3", "index.json"]:
                return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
                {
                    ["version"] = "3.0.0",
                    ["resources"] = new[] { ("PackageBaseAddress/3.0.0", "flat/"), ("SearchQueryService/3.5.0", "search"), ("RepositorySignatures/5.0.0", "signatures") }
                        .Select(item => new Dictionary<string, string> { ["@type"] = item.Item1, ["@id"] = _root + item.Item2 })
                });
            case ["search"]:
                var page = Cap is { } cap ? packages.OrderBy(item => item.File, StringComparer.Ordinal).Skip(skip).Take(cap) : packages;
                return JsonSerializer.SerializeToUtf8Bytes(new { totalHits = packages.Length, data = page.Select(item => new { id = item.Name.Id, version = item.Name.Version }) });
            case ["signatures"]:
                return JsonSerializer.SerializeToUtf8Bytes(new
                {
                    allRepositorySigned = Certificate != null,
                    signingCertificates = Certificate == null ? [] : new[] { new { fingerprints = new Dictionary<string, string> { ["2.16.840.1.101.3.4.2.1"] = Certificate } } }
                });
            case ["flat", var broken, _, _] when broken.Equals(Broken, StringComparison.OrdinalIgnoreCase):
                return "no archive"u8.ToArray();
            case ["flat", var id, "index.json"]:
                var versions = packages.Where(item => item.Name.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Select(item => item.Name.Version).ToArray();
                return versions.Length == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(new { versions });
            case ["flat", var id, var version, var file] when file.EndsWith(".nupkg", StringComparison.Ordinal):
                return packages.Where(item => item.Name.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && item.Name.Version == version)
                    .Select(item => File.ReadAllBytes(item.File)).FirstOrDefault();
            default:
                return null;
        }
    }

    private static (string Id, string Version) Name(string file)
    {
        using var archive = ZipFile.OpenRead(file);
        string id = Path.GetFileNameWithoutExtension(archive.Entries.Single(entry => entry.Name.EndsWith(".nuspec", StringComparison.Ordinal)).Name);
        return (id, Path.GetFileNameWithoutExtension(file)[(id.Length + 1)..]);
    }
}
