using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Xunit;
using Activity = System.Activities.Activity;

namespace Super.Mcp.Activities.Tests;

/// <summary>Starts the server that is built with the official SDK, over either transport.</summary>
internal sealed class Server : IDisposable
{
    internal const string Modern = "2026-07-28", Legacy = "2025-11-25", Older = "2025-06-18";
    internal static readonly string Program = Path.GetFullPath(typeof(Server).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "TestServer").Value!);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("super-mcp-");
    private readonly Process? _process;

    private Server(string? version, bool http, string[] options)
    {
        // "@name" stands for a file in the folder of this server.
        Arguments = [Program, http ? "http" : "stdio", "--log", Log, .. version == null ? Array.Empty<string>() : ["--version", version],
            .. options.Select(option => option.StartsWith('@') ? File(option[1..]) : option)];
        if (!http) return;
        _process = Process.Start(new ProcessStartInfo("dotnet", Arguments) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        Url = _process.StandardOutput.ReadLine()!;
    }

    internal static Server Stdio(string? version = null, params string[] options) => new(version, http: false, options);
    /// <summary>A local server whose scope sets environment variables.</summary>
    internal static Server With(string[] variables, params string[] options) => new(null, http: false, options) { Variables = variables };
    internal static Server Http(string? version = null, params string[] options) => new(version, http: true, options);

    internal string[] Arguments { get; }
    /// <summary>Environment variables that <see cref="Allow"/> names.</summary>
    internal string[] Variables { get; init; } = [];
    internal string? Url { get; }
    internal string File(string name) => Path.Combine(_folder.FullName, name);
    private string Log => File("log.jsonl");

    /// <summary>The setting that allows this server with the named tools.</summary>
    internal string Allow(params string[] tools) => JsonSerializer.Serialize(new
    {
        servers = new object[] { Url != null ? new { url = Url, tools } : new { command = "dotnet", arguments = Arguments, variables = Variables, tools } }
    });

    internal McpClientScope Scope(params Activity[] body)
    {
        var steps = new Sequence { DisplayName = "Body" };
        foreach (var step in body) steps.Activities.Add(step);
        var scope = new McpClientScope { Body = new ActivityAction { Handler = steps } };
        if (Url != null) (scope.Transport, scope.Url) = (McpServerTransport.StreamableHttp, Url);
        else (scope.Command, scope.Arguments) = ("dotnet", Make.In(Arguments));
        return scope;
    }

    /// <summary>What the server received, one JSON object for each message or HTTP request.</summary>
    internal JsonElement[] Received
    {
        get
        {
            if (!System.IO.File.Exists(Log)) return [];
            // The server can be writing the next line.
            using var log = new StreamReader(new FileStream(Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            string[] lines = log.ReadToEnd().Split('\n');
            return [.. lines.SkipLast(1).Select(line => JsonSerializer.Deserialize<JsonElement>(line))];
        }
    }

    internal string[] Methods => [.. Received.Where(item => item.TryGetProperty("method", out _)).Select(item => item.GetProperty("method").GetString()!)];

    internal JsonElement Sent(string method) =>
        Received.Last(item => item.TryGetProperty("method", out var name) && name.GetString() == method).GetProperty("parameters");

    /// <summary>Whether a program of the server still runs. Its number can belong to another program by then.</summary>
    internal static bool Runs(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited && process.ProcessName.Contains("dotnet", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
    }

    public void Dispose()
    {
        if (_process != null)
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(10_000)) _process.Kill();
            _process.Dispose();
        }
        try { _folder.Delete(recursive: true); }
        // Windows can hold a file of a server that just ended.
        catch (IOException) { }
    }
}
