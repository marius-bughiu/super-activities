using System.Activities;
using System.Runtime.InteropServices;
#if CLIENT || LOGS
using Azure.Identity;
#endif
#if CLIENT
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
#elif LOGS
using Azure.Monitor.OpenTelemetry.Exporter;
#elif OTLP
using OpenTelemetry.Exporter;
#elif MCP
using System.IO.Pipelines;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
#elif SUPER
using System.Activities.Statements;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Super.Extensions;
using Super.OpenTelemetry.Activities;
#endif

new WorkflowInvoker(new Probe()).Invoke();
var assemblies = AppDomain.CurrentDomain.GetAssemblies()
    .Select(a => a.GetName())
    .Where(a => a.Name is "System.Activities" or "System.Diagnostics.DiagnosticSource" or
        "Microsoft.Identity.Client" or "Azure.Core" or "Azure.Identity" or "System.Text.Json" or
        "Azure.Monitor.OpenTelemetry.Exporter" or "Microsoft.ApplicationInsights" or
        "OpenTelemetry" or "OpenTelemetry.Exporter.OpenTelemetryProtocol" or "ModelContextProtocol.Core")
    .OrderBy(a => a.Name)
    .Select(a => $"{a.Name}={a.Version}");
Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {string.Join(", ", assemblies)}");

public sealed class Probe : CodeActivity
{
    protected override void Execute(CodeActivityContext context)
    {
        using var trace = new System.Diagnostics.Activity("probe").Start();
#if CLIENT || LOGS
        var connection = $"InstrumentationKey={Guid.Empty};IngestionEndpoint=https://127.0.0.1:1/";
        var identity = new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);
        _ = new ClientSecretCredential(Guid.Empty.ToString(), Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
#endif
#if CLIENT
        using var configuration = TelemetryConfiguration.CreateDefault();
        configuration.ConnectionString = connection;
        configuration.SamplingRatio = 1F;
        configuration.EnableLiveMetrics = false;
        configuration.DisableOfflineStorage = true;
        configuration.SetAzureTokenCredential(identity);
        _ = new TelemetryClient(configuration);
#elif LOGS
        using var exporter = new AzureMonitorLogExporter(new AzureMonitorExporterOptions
        {
            ConnectionString = connection,
            Credential = identity,
            SamplingRatio = 1F,
            EnableLiveMetrics = false,
            DisableOfflineStorage = true,
            EnableTraceBasedLogsSampler = false,
        });
#elif OTLP
        using var exporter = new OtlpLogExporter(new OtlpExporterOptions
        {
            Endpoint = new Uri("http://127.0.0.1:1/v1/logs"),
            Protocol = OtlpExportProtocol.HttpProtobuf,
        });
#elif MCP
        // Client and server talk in memory.
        Pipe requests = new(), answers = new();
        var server = McpServer.Create(new StreamServerTransport(requests.Reader.AsStream(), answers.Writer.AsStream()), new McpServerOptions());
        _ = server.RunAsync();
        if (!McpClient.CreateAsync(new StreamClientTransport(requests.Writer.AsStream(), answers.Reader.AsStream())).Wait(TimeSpan.FromSeconds(20)))
            throw new InvalidOperationException("The MCP client did not start.");
#elif SUPER
        var collector = new TcpListener(IPAddress.Loopback, 0);
        collector.Start();
        Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT", $"http://{collector.LocalEndpoint}");
        var request = Task.Run(() => Receive(collector));
        var job = new Sequence { Activities = { new Sequence { DisplayName = "Step" } } };
        using (var sink = new OpenTelemetryExtension())
            new WorkflowInvoker(job).UseSuperExtensions(job, new[] { sink }).Invoke();
        // Delivery shows that the encoder and HttpClient also work on this runtime.
        if (!request.Wait(TimeSpan.FromSeconds(10)) || request.Result != "POST /v1/traces HTTP/1.1")
            throw new InvalidOperationException("The loopback collector received no trace.");
#endif
    }

#if SUPER
    private static string Receive(TcpListener collector)
    {
        using var connection = collector.AcceptTcpClient();
        using var reader = new StreamReader(connection.GetStream(), Encoding.Latin1);
        var request = reader.ReadLine();
        int length = 0;
        for (string header; (header = reader.ReadLine()).Length > 0;)
            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header[15..]);
        reader.ReadBlock(new char[length]);
        reader.BaseStream.Write(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        return request;
    }
#endif
}
