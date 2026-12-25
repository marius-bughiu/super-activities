using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Super.Mcp.TestServer;

// Usage: wait | arguments [any...] | stdio|http [--version revision] [--log file] [--child file] [--refuse text] [--key value] [--delay milliseconds]
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;

if (args is ["wait"])
{
    // Stands for a program that a server starts and forgets.
    Thread.Sleep(Timeout.Infinite);
    return 0;
}
if (args is ["arguments", .. var given])
{
    // Shows what a program receives through a script such as npx.cmd: its arguments, its input and both outputs.
    Console.Error.WriteLine("on the error stream");
    Console.WriteLine(JsonSerializer.Serialize(new { arguments = given, input = Console.In.ReadToEnd() }));
    return 5;
}
// npx and uvx download a package before the server starts.
if (Option("--delay") is { } delay) Thread.Sleep(int.Parse(delay));
if (Option("--refuse") is { } complaint)
{
    Console.Error.WriteLine(complaint);
    return 3;
}
if (Option("--child") is { } pids)
{
    using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
    {
        ArgumentList = { typeof(Tools).Assembly.Location, "wait" }, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
    })!;
    File.WriteAllText(pids, $"{Environment.ProcessId} {child.Id}");
}

var log = Option("--log");
void Write(object entry)
{
    if (log == null) return;
    lock (args) File.AppendAllText(log, JsonSerializer.Serialize(entry) + "\n");
}

void Configure(IServiceCollection services, bool http)
{
    var server = services.AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "test-server", Version = "1.0" };
        options.ProtocolVersion = Option("--version");
    });
    server.WithMessageFilters(filters => filters.AddIncomingFilter(next => async (context, cancellation) =>
    {
        if (context.JsonRpcMessage is JsonRpcRequest request) Write(new { method = request.Method, parameters = request.Params });
        else if (context.JsonRpcMessage is JsonRpcNotification notice) Write(new { method = notice.Method, parameters = notice.Params });
        await next(context, cancellation);
    }));
    if (http) server.WithHttpTransport(options => options.SessionMode = Option("--version") is { } version && version != "2026-07-28"
        ? HttpServerSessionMode.Stateful : HttpServerSessionMode.StatefulForInitializeClients);
    else server.WithStdioServerTransport();
    server.WithTools<Tools>().WithPrompts<Prompts>().WithResources<Resources>();
}

if (args[0] == "stdio")
{
    var host = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
    Configure(host.Services, http: false);
    Console.Error.WriteLine("test server ready");
    await host.Build().RunAsync();
    return 0;
}

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
Configure(builder.Services, http: true);
var app = builder.Build();
app.Use(async (context, next) =>
{
    Write(new { http = context.Request.Method, headers = context.Request.Headers.ToDictionary(item => item.Key, item => item.Value.ToString()) });
    if (Option("--key") is { } key && context.Request.Headers["X-Api-Key"] != key) context.Response.StatusCode = 401;
    else await next();
});
app.MapMcp("/mcp");
await app.StartAsync();
Console.WriteLine(app.Urls.First() + "/mcp");
// The test closes the input when it is done.
await Console.In.ReadToEndAsync();
await app.StopAsync();
return 0;
