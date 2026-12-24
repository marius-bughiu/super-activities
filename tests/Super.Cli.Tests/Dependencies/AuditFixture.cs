using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Cli.Dependencies;

namespace Super.Cli.Tests.Dependencies;

/// <summary>A project, a local feed and the recorded answers of the public services in a temporary folder.</summary>
internal sealed class AuditFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super audit ");

    internal RecordedServices Services { get; } = new();
    internal string Root => _root.FullName;
    internal string Feed => Directory.CreateDirectory(Path.Combine(Root, "Private feed")).FullName;
    internal string Project => Path.Combine(Root, "project.json");

    public void Dispose()
    {
        Services.Dispose();
        _root.Delete(recursive: true);
    }

    internal static string Data(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", name));

    internal string Write(string name, string text)
    {
        string file = Path.Combine(Root, name);
        File.WriteAllText(file, text);
        return file;
    }

    internal static string Manifest(params (string Id, string Range)[] dependencies) => JsonSerializer.Serialize(new
    {
        name = "OrderProcess", projectVersion = "1.0.0", targetFramework = "Portable",
        dependencies = dependencies.ToDictionary(item => item.Id, item => item.Range)
    }, new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });

    internal void AddProject(params (string Id, string Range)[] dependencies) => File.WriteAllText(Project, Manifest(dependencies));

    internal string Package(string id, string version, string license = "<license type='expression'>MIT</license>", string dependencies = "",
        params (string Name, byte[] Content)[] files) => PackageIn(Feed, id, version, license, dependencies, files);

    internal static string PackageIn(string folder, string id, string version, string license = "<license type='expression'>MIT</license>",
        string dependencies = "", params (string Name, byte[] Content)[] files)
    {
        string file = Path.Combine(folder, $"{id}.{version}.nupkg");
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        Add("[Content_Types].xml", "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'/>"u8.ToArray());
        Add($"{id}.nuspec", Encoding.UTF8.GetBytes($"""
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata>
              <id>{id}</id><version>{version}</version><authors>Test</authors>{license}<description>Test</description>
              <dependencies>{dependencies}</dependencies>
            </metadata></package>
            """));
        foreach (var (name, content) in files) Add(name, content);
        return file;

        void Add(string name, byte[] content)
        {
            using var stream = archive.CreateEntry(name).Open();
            stream.Write(content);
        }
    }

    /// <summary>A NuGet configuration with the private feed as its only source, unless others are given.</summary>
    internal string Config(string sources = "", string more = "") => Write("audit.config", $"""
        <configuration>
          <packageSources><clear /><add key="private" value="{Feed}" />{sources}</packageSources>
          {more}
        </configuration>
        """);

    internal async Task<(int Code, string Output, string Error)> RunAsync(params string[] args) => await RunAsync(CancellationToken.None, args);

    internal async Task<(int Code, string Output, string Error)> RunAsync(CancellationToken token, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AuditCommand.RunAsync(["deps", .. args], output, error, token,
            () => new HttpClient(Services, disposeHandler: false), new FixedTime());
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>Audits the project with the fixture configuration and returns the JSON report.</summary>
    internal async Task<(int Code, JsonElement Report, string Output)> AuditAsync(string? policy = null, string? config = null, params string[] more)
    {
        string json = Path.Combine(Root, $"{Guid.NewGuid():N}.json");
        string[] args = ["audit", Project, "--configfile", config ?? Config(), "--json", json, .. more];
        if (policy != null) args = [.. args, "--policy", Write("policy.json", policy)];
        var (code, output, error) = await RunAsync(args);
        if (error.Length > 0) throw new InvalidOperationException(error);
        using var document = JsonDocument.Parse(File.ReadAllText(json));
        return (code, document.RootElement.Clone(), output);
    }

    /// <summary>Scans a feed and returns the JSON report.</summary>
    internal async Task<(int Code, JsonElement Report)> ScanAsync(string feed, string config, string policy = "{}")
    {
        string json = Path.Combine(Root, $"{Guid.NewGuid():N}.json");
        var (code, _, error) = await RunAsync("audit", "--feed", feed, "--configfile", config, "--json", json, "--policy", Write("policy.json", policy));
        if (error.Length > 0) throw new InvalidOperationException(error);
        using var document = JsonDocument.Parse(File.ReadAllText(json));
        return (code, document.RootElement.Clone());
    }

    /// <summary>The checks that make the audit incomplete.</summary>
    internal static string[] Blocking(JsonElement report) => report.GetProperty("notChecked").EnumerateArray()
        .Where(gap => gap.GetProperty("blocks").GetBoolean()).Select(gap => $"{gap.GetProperty("check")} {gap.GetProperty("subject")}").ToArray();

    /// <summary>A process package in the private feed.</summary>
    internal string Process(string id, params (string Id, string Range)[] dependencies) => Package(id, "1.0.0",
        dependencies: "<group targetFramework='net8.0'>" + string.Concat(dependencies.Select(item => $"<dependency id='{item.Id}' version='{item.Range}'/>")) + "</group>",
        files: [("content/project.json", Encoding.UTF8.GetBytes(Manifest(dependencies)))]);

    internal static string[] Rules(JsonElement report) =>
        report.GetProperty("findings").EnumerateArray().Select(finding => $"{finding.GetProperty("rule")} {finding.GetProperty("package")}").ToArray();

    /// <summary>An assembly that declares a P/Invoke, starts a process and loads an assembly. It throws if anything runs it.</summary>
    internal static byte[] Assembly(string name, bool capable = true)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var type = builder.DefineDynamicModule(name).DefineType("Sample", TypeAttributes.Public);
        if (capable)
        {
            type.DefinePInvokeMethod("GetTickCount", "kernel32.dll", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.PinvokeImpl,
                CallingConventions.Standard, typeof(uint), [], System.Runtime.InteropServices.CallingConvention.Winapi,
                System.Runtime.InteropServices.CharSet.Unicode);
            var code = type.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static).GetILGenerator();
            code.Emit(OpCodes.Ldstr, "sample");
            code.Emit(OpCodes.Call, typeof(System.Diagnostics.Process).GetMethod("Start", [typeof(string)])!);
            code.Emit(OpCodes.Pop);
            code.Emit(OpCodes.Ldstr, "sample");
            code.Emit(OpCodes.Call, typeof(System.Reflection.Assembly).GetMethod("LoadFrom", [typeof(string)])!);
            code.Emit(OpCodes.Pop);
            code.Emit(OpCodes.Ret);
        }
        type.CreateType();
        using var stream = new MemoryStream();
        builder.Save(stream);
        return stream.ToArray();
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

/// <summary>Answers like api.osv.dev and api.nuget.org, from the files in Data/advisories. Loopback is real, and every other address is 404.</summary>
internal sealed class RecordedServices : HttpMessageHandler
{
    private readonly HttpMessageInvoker _loopback = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    internal const string Osv = "https://api.osv.dev/v1/";
    private readonly Dictionary<string, Func<HttpRequestMessage, string, HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    internal List<(Uri Address, string? Authorization, string Body)> Requests { get; } = [];

    internal RecordedServices()
    {
        var pages = JsonNode.Parse(AuditFixture.Data("advisories/nuget-vulnerabilities.json"))!.AsArray();
        Reply(Audit.NuGetOrg, AuditFixture.Data("advisories/nuget-index.json"));
        Reply("https://api.nuget.org/v3/vulnerabilities/index.json", pages.ToJsonString());
        Reply((string)pages[0]!["@id"]!, AuditFixture.Data("advisories/nuget-base.json"));
        Reply((string)pages[1]!["@id"]!, AuditFixture.Data("advisories/nuget-update.json"));
        Reply(Osv + "vulns/GHSA-8g4q-xg66-9fp4", AuditFixture.Data("advisories/osv-GHSA-8g4q-xg66-9fp4.json"));
        var recorded = JsonNode.Parse(AuditFixture.Data("advisories/osv-querybatch.json"))!["results"]!.AsArray();
        Route(Osv + "querybatch", (_, body) => Json(new JsonObject
        {
            ["results"] = new JsonArray(JsonNode.Parse(body)!["queries"]!.AsArray().Select(query => (string?)query!["package"]!["name"] == "System.Text.Json"
                ? recorded[(string?)query["version"] == "8.0.4" ? 0 : query["version"] == null ? 1 : 2]!.DeepClone() : new JsonObject()).ToArray())
        }.ToJsonString()));
    }

    internal void Route(string address, Func<HttpRequestMessage, string, HttpResponseMessage> reply) => _routes[address] = reply;

    internal void Reply(string address, string json) => Route(address, (_, _) => Json(json));

    internal void Reply(string address, HttpStatusCode code) => Route(address, (_, _) => new(code));

    internal static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override void Dispose(bool disposing) => _loopback.Dispose();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Requests) Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), body));
        if (request.RequestUri!.IsLoopback) return await _loopback.SendAsync(request, cancellationToken);
        return _routes.TryGetValue(request.RequestUri!.AbsoluteUri, out var reply) ? reply(request, body) : new(HttpStatusCode.NotFound);
    }
}
