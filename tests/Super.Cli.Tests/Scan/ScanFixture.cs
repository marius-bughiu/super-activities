using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Super.Cli.Scan;
using Super.Cli.Tests.Dependencies;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Scan;

/// <summary>An estate in a temporary folder, and the command without a process.</summary>
internal sealed class ScanFixture : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super scan ");
    private readonly List<(string Path, UnixFileMode Mode)> _restricted = [];
    private int _reports;

    internal string Root => _root.FullName;
    /// <summary>The scanned folder. Reports go next to it.</summary>
    internal string Estate => Directory.CreateDirectory(Path.Combine(Root, "estate")).FullName;

    internal string Write(string path, string content) => Write(path, Encoding.UTF8.GetBytes(content));

    internal string Write(string path, byte[] content)
    {
        string full = Path.Combine(Estate, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return full;
    }

    /// <summary>A project.json. Null leaves a property out.</summary>
    internal static string Manifest(string? target = "Windows", string? dotNet = "net8.0", string? studio = "26.10.1.0", string type = "Process",
        string language = "VisualBasic", string dependencies = "\"UiPath.System.Activities\": \"[26.10.1]\"", string main = "Main.xaml", string more = "") => $$"""
        {
          "name": "Orders", "projectVersion": "1.2.0", "main": "{{main}}", "schemaVersion": "4.0", "expressionLanguage": "{{language}}",
          {{(target == null ? "" : $"\"targetFramework\": \"{target}\",")}} {{(dotNet == null ? "" : $"\"dotNetVersion\": \"{dotNet}\",")}}
          {{(studio == null ? "" : $"\"studioVersion\": \"{studio}\",")}} {{more}}
          "dependencies": { {{dependencies}} },
          "designOptions": { "outputType": "{{type}}" },
          "entryPoints": [ { "filePath": "{{main}}" } ]
        }
        """;

    internal static string Workflow(string content, bool initialized = false, string attributes = "", string members = "") => $"""
        <Activity x:Class="Main" {attributes} xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
            xmlns:ui="http://schemas.uipath.com/workflow/activities" xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions"
            xmlns:local="clr-namespace:" xmlns:sap2010="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"
            xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          {members}
          <Sequence>
            {(initialized ? "<super:SuperInitialize />" : "")}
            {content}
          </Sequence>
        </Activity>
        """;

    internal void Project(string path, string? manifest = null, string content = "<WriteLine Text=\"Hello\" />", bool initialized = false)
    {
        Write($"{path}/project.json", manifest ?? Manifest());
        Write($"{path}/Main.xaml", Workflow(content, initialized));
    }

    /// <summary>A workbook with one sheet called Settings. A null text leaves the cell out.</summary>
    internal static byte[] Workbook(params string[][] rows)
    {
        const string sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        string cells = string.Concat(rows.Select((row, r) => $"""<row r="{r + 1}">{string.Concat(row.Select((text, c) =>
            $"""<c r="{(char)('A' + c)}{r + 1}" t="inlineStr"><is><t>{System.Security.SecurityElement.Escape(text)}</t></is></c>"""))}</row>"""));
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in new (string, string)[]
            {
                ("xl/workbook.xml", $"""<workbook xmlns="{sheet}" xmlns:r="{office}"><sheets><sheet name="Settings" r:id="r1"/></sheets></workbook>"""),
                ("xl/_rels/workbook.xml.rels", $"""
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Type="{office}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>
                    """),
                ("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{sheet}"><sheetData>{cells}</sheetData></worksheet>""")
            })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        return memory.ToArray();
    }

    /// <summary>A package in the shape that Studio publishes. group and files decide which kind.</summary>
    internal string Package(string id, string group, string dependencies, params (string Name, string Content)[] files) =>
        AuditFixture.PackageIn(Directory.CreateDirectory(Path.Combine(Root, "feed")).FullName, id, "1.2.0",
            dependencies: $"<group targetFramework=\"{group}\">{dependencies}</group>",
            files: [.. files.Select(file => (file.Name, Encoding.UTF8.GetBytes(file.Content)))]);

    internal async Task<(int Code, string Output, string Error)> RunAsync(params string[] args) => await RunAsync(CancellationToken.None, args);

    /// <summary>Answers the requests for a feed on a server. Null uses the network.</summary>
    internal HttpMessageHandler? Server { get; init; }

    /// <summary>Takes a permission away until the test ends. False on Windows and for root, where this has no effect.</summary>
    internal bool Restrict(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return false;
        _restricted.Add((path, File.GetUnixFileMode(path)));
        File.SetUnixFileMode(path, mode);
        return true;
    }

    internal async Task<(int Code, string Output, string Error)> RunAsync(CancellationToken token, params string[] args)
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        int code = await ScanCommand.RunAsync(["scan", .. args], output, error, token, () => Server == null ? new HttpClient() : new HttpClient(Server, disposeHandler: false));
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>All outputs of one scan. The JSON report of every test must match the published schema.</summary>
    internal async Task<Scan> ScanAsync(int exit, params string[] args)
    {
        string name = Path.Combine(Root, $"report-{_reports++}");
        var (code, output, error) = await RunAsync([.. args, "--json", name + ".json", "--csv", name + ".csv", "--sarif", name + ".sarif"]);
        Assert.True(code == exit, $"Exit code {code}: {error}{output}");
        Assert.Empty(error);
        string json = File.ReadAllText(name + ".json");
        Assert.Empty(JsonSchemaValidator.Validate(json, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "scan.schema.json"))));
        return new(JsonDocument.Parse(json).RootElement, json, File.ReadAllText(name + ".csv"), File.ReadAllText(name + ".sarif"), output, name);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            foreach (var (path, mode) in Enumerable.Reverse(_restricted)) File.SetUnixFileMode(path, mode);
        // Git writes its objects as read-only files, which Windows refuses to delete.
        foreach (var file in _root.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })) file.Attributes = FileAttributes.Normal;
        _root.Delete(recursive: true);
    }
}

internal sealed record Scan(JsonElement Report, string Json, string Csv, string Sarif, string Output, string File)
{
    internal JsonElement Process(string id) => Report.GetProperty("processes").EnumerateArray().Single(process => process.GetProperty("id").GetString() == id);
    internal string[] Ids => Report.GetProperty("processes").EnumerateArray().Select(process => process.GetProperty("id").GetString()!).ToArray();
    internal string[] Problems => Texts(Report);

    /// <summary>A fact as its value, as its state, or as its state and what the input says.</summary>
    internal string Fact(string id, string path)
    {
        var fact = path.Split('/').Aggregate(Process(id), (node, name) => node.GetProperty(name));
        string state = fact.GetProperty("state").GetString()!;
        return state == "known" ? fact.GetProperty("value").ToString() : fact.TryGetProperty("raw", out var raw) ? $"{state}: {raw}" : state;
    }

    internal JsonElement[] Items(string id, string path) =>
        path.Split('/').Aggregate(Process(id), (node, name) => node.GetProperty(name)).GetProperty("value").EnumerateArray().ToArray();

    internal string[] Secrets(string id, string place) => Items(id, "secrets/" + place)
        .Select(item => $"{item.GetProperty("rule")} {item.GetProperty("file")} {item.GetProperty("location")}: {item.GetProperty("kind")}").ToArray();

    internal string[] Hosts(string id, string place) => Items(id, "hosts/" + place).Select(item => $"{item.GetProperty("host")} {item.GetProperty("count")}").ToArray();

    internal static string[] Texts(JsonElement owner) =>
        owner.GetProperty("problems").EnumerateArray().Select(item => $"{item.GetProperty("subject")}: {item.GetProperty("reason")}").ToArray();
}
