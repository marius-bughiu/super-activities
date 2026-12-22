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
#endif

new WorkflowInvoker(new Probe()).Invoke();
var assemblies = AppDomain.CurrentDomain.GetAssemblies()
    .Select(a => a.GetName())
    .Where(a => a.Name is "System.Activities" or "System.Diagnostics.DiagnosticSource" or
        "Microsoft.Identity.Client" or "Azure.Core" or "Azure.Identity" or "System.Text.Json" or
        "Azure.Monitor.OpenTelemetry.Exporter" or "Microsoft.ApplicationInsights" or
        "OpenTelemetry" or "OpenTelemetry.Exporter.OpenTelemetryProtocol")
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
#endif
    }
}
