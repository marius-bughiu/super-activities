using System.Globalization;
using System.Text.Json;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Identity;
using Super.Cli.Dependencies;

namespace Super.Cli.Trace;

/// <summary>The requests, dependencies and exceptions of a job, through the query API of Application Insights or Log Analytics.</summary>
internal sealed class AzureLogs(AzureLogs.Store store, Guid resource, int days, HttpClient client, TokenCredential credential) : ITraceBackend
{
    /// <summary>One query can return 500,000 records and about 100 MB. This is far below both.</summary>
    internal const int MaxRecords = 20_000;

    /// <summary>
    /// The names of one service. Audience is what a token is for. Log Analytics answers at a new address, but its tokens are for the
    /// older one, as in Azure.Monitor.Query.Logs.
    /// </summary>
    internal sealed record Store(string Service, string Audience, string Path, string Jobs, string Activities, string Faults,
        string Time, string Id, string Parent, string Name, string Success, string Duration, string Bag, string Version, string Type, string Message);

    internal static readonly Store ApplicationInsights = new("https://api.applicationinsights.io", "https://api.applicationinsights.io", "v1/apps", "requests", "dependencies", "exceptions",
        "timestamp", "id", "operation_ParentId", "name", "success", "duration", "customDimensions", "application_Version", "type", "outerMessage");
    internal static readonly Store LogAnalytics = new("https://api.loganalytics.azure.com", "https://api.loganalytics.io", "v1/workspaces", "AppRequests", "AppDependencies", "AppExceptions",
        "TimeGenerated", "Id", "ParentId", "Name", "Success", "DurationMs", "Properties", "AppVersion", "ExceptionType", "OuterMessage");

    // The exporter needs a message, so the package sends this one instead of none.
    private const string NoMessage = "The message was not captured.";

    /// <summary>
    /// The job key is a Guid, so its text cannot change the query. Faults and failed activities come first, then the
    /// longest, so that the limit never hides them. Values of successful activities stay in Azure.
    /// kind and time are reserved words.
    /// </summary>
    internal static string Query(Store s, Guid job)
    {
        string few = string.Join(", ", new[] { Names.JobKey, Names.ActivityType, Names.ActivityClrType, Names.ActivityState }
            .Select(name => $"\"{name}\", bag[\"{name}\"]"));
        return $"""
            let job = "{job:D}";
            union
              ({s.Jobs} | where {s.Bag} has job
                | project part = "job", at = {s.Time}, id = {s.Id}, parent = {s.Parent}, name = {s.Name}, version = {s.Version},
                  type = "", message = "", failed = tostring({s.Success}) =~ "false", ms = todouble({s.Duration}), bag = {s.Bag}),
              ({s.Activities} | where {s.Bag} has job
                | project part = "activity", at = {s.Time}, id = {s.Id}, parent = {s.Parent}, name = {s.Name}, version = "",
                  type = "", message = "", failed = tostring({s.Success}) =~ "false", ms = todouble({s.Duration}), bag = {s.Bag}),
              ({s.Faults} | where {s.Bag} has job
                | project part = "fault", at = {s.Time}, id = "", parent = {s.Parent}, name = "", version = "",
                  type = {s.Type}, message = {s.Message}, failed = true, ms = 0.0, bag = {s.Bag})
            | where tostring(bag["{Names.JobKey}"]) =~ job
            | extend rank = case(part == "job", 0, part == "fault", 1, failed, 2, 3)
            | sort by rank asc, ms desc
            | take {MaxRecords + 1}
            | extend bag = iff(rank == 3, bag_pack({few}), bag)
            | project part, at, id, parent, name, version, type, message, failed, ms, bag
            """;
    }

    /// <summary>
    /// Credentials of the environment, a workload identity, a managed identity and the Azure CLI, never a browser.
    /// This class tests quickly whether a managed identity exists. A chain of our own would wait for its address.
    /// Call RequireAllowed first, because AZURE_TOKEN_CREDENTIALS wins over these options.
    /// </summary>
    internal static TokenCredential SignIn(HttpClient client) => new DefaultAzureCredential(new DefaultAzureCredentialOptions
    {
        Transport = new HttpClientTransport(client),
        ExcludeVisualStudioCredential = true,
        ExcludeVisualStudioCodeCredential = true,
        ExcludeAzurePowerShellCredential = true,
        ExcludeAzureDeveloperCliCredential = true,
        ExcludeInteractiveBrowserCredential = true,
        ExcludeBrokerCredential = true
    });

    /// <summary>The library reads this variable itself. A type that is excluded here would come back, a browser included.</summary>
    internal static void RequireAllowed(string? selection)
    {
        if (!string.IsNullOrEmpty(selection) && selection.Trim().ToLowerInvariant() is not
            ("dev" or "prod" or "environmentcredential" or "workloadidentitycredential" or "managedidentitycredential" or "azureclicredential"))
            throw new InvalidDataException("AZURE_TOKEN_CREDENTIALS selects a sign-in that this command does not use. Remove it for this command, or set it to " +
                "EnvironmentCredential, WorkloadIdentityCredential, ManagedIdentityCredential, AzureCliCredential, dev or prod.");
    }

    public async Task<JobTrace> ReadAsync(Guid job, CancellationToken token)
    {
        var service = new Uri(store.Service);
        AccessToken access;
        try { access = await credential.GetTokenAsync(new([store.Audience + "/.default"]), token); }
        catch (AuthenticationFailedException)
        {
            // The original text can name accounts, tenants and folders.
            throw new InvalidDataException("Microsoft Entra ID sign-in failed. Sign in with az login, or set the AZURE_ variables of a service principal or workload identity.");
        }
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { query = Query(store, job), timespan = $"P{days.ToString(CultureInfo.InvariantCulture)}D" });
        using var answer = new MemoryStream();
        try
        {
            if (!await new WebReader(client).DownloadAsync(new(service, $"{store.Path}/{resource:D}/query"), new TraceCredential(service, new("Bearer", access.Token)),
                answer, WebReader.MaxJson, token, body)) throw new UnavailableException($"{service.IdnHost} does not know this resource. Check --source.");
        }
        catch (UnavailableException error) when (error.Status is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            throw new UnavailableException(error.Message + " Give the signed-in identity a role that can read this resource. A new role can take up to an hour.", error.Status);
        }
        // An empty workspace answers without content.
        return answer.Length == 0 ? JobTrace.Empty : Read(answer.GetBuffer().AsMemory(0, (int)answer.Length), service.IdnHost);
    }

    internal static JobTrace Read(ReadOnlyMemory<byte> json, string host)
    {
        using var document = Parse(json, host);
        var root = document.RootElement;
        var notes = new List<string>();
        bool complete = true;
        if (root.Get("error").ValueKind == JsonValueKind.Object)
        {
            complete = false;
            notes.Add("The service reported an error and returned a part of the records.");
        }
        var table = root.Items("tables").FirstOrDefault(item => item.Text("name") == "PrimaryResult");
        var columns = table.Items("columns").Select((column, index) => (Name: column.Text("name"), index))
            .Where(column => column.Name != null).ToDictionary(column => column.Name!, column => column.index, StringComparer.Ordinal);
        if (!columns.ContainsKey("bag")) throw new UnavailableException($"{host} answered in an unknown format.");

        var spans = new List<TraceSpan>();
        var faults = new List<TraceFault>();
        int count = 0;
        foreach (var row in table.Items("rows"))
        {
            if (++count > MaxRecords)
            {
                complete = false;
                notes.Add($"The job has more than {MaxRecords} records. Faults, failed activities and the longest activities were read.");
                break;
            }
            string? Text(string name) => row[columns[name]].Value();
            var bag = Bag(row[columns["bag"]]);
            string? parent = Text("parent") is { Length: > 0 } id ? id : null;
            var time = Json.Time(Text("at"));
            if (Text("part") == "fault")
            {
                faults.Add(new(time, parent, Text("type"), Text("message") is var message && message != NoMessage ? message : null,
                    Names.Flag(bag, Names.FaultHandled), bag.GetValueOrDefault(Names.FaultKind))
                {
                    Activity = bag.GetValueOrDefault(Names.ActivityName),
                    ActivityType = bag.GetValueOrDefault(Names.ActivityClrType),
                    WorkflowFile = bag.GetValueOrDefault(Names.WorkflowFile),
                    Values = Names.Arguments(bag)
                });
                continue;
            }
            bool isJob = Text("part") == "job";
            if (isJob)
            {
                bag[Names.ServiceName] = Text("name") ?? "";
                if (Text("version") is { Length: > 0 } version) bag[Names.ServiceVersion] = version;
            }
            spans.Add(new(Text("id") ?? "", parent, Text("name") ?? "", time, Json.Number(Text("ms")),
                bool.TryParse(Text("failed"), out bool failed) && failed, bag) { IsJob = isJob });
        }
        return new(spans, faults, complete, notes);
    }

    // The query API returns a dynamic value as JSON text.
    private static Dictionary<string, string> Bag(JsonElement value)
    {
        var bag = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var parsed = JsonDocument.Parse(value.ValueKind == JsonValueKind.Object ? value.GetRawText() : value.Value() ?? "{}");
            if (parsed.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var item in parsed.RootElement.EnumerateObject())
                    if (item.Value.Value() is { } text) bag[item.Name] = text;
        }
        catch (JsonException) { }
        return bag;
    }

    internal static JsonDocument Parse(ReadOnlyMemory<byte> json, string host)
    {
        try { return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (JsonException) { throw new UnavailableException($"{host} did not answer with valid JSON."); }
    }
}
