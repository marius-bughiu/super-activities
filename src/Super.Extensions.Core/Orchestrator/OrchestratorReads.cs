using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Super.Extensions;

namespace Super.Orchestrator;

/// <summary>A job summary, without workflow arguments, exception text or user information.</summary>
public sealed class OrchestratorJob
{
    internal OrchestratorJob(long id, Guid key, string state)
    {
        Id = id;
        Key = key;
        State = state;
    }

    /// <summary>Numeric Orchestrator job identifier.</summary>
    public long Id { get; }
    /// <summary>Orchestrator job key.</summary>
    public Guid Key { get; }
    /// <summary>Job state. Unknown for unrecognized server values.</summary>
    public string State { get; }
}

/// <summary>A complete listing in increasing job ID order.</summary>
public sealed class JobList
{
    internal JobList(long count, IReadOnlyList<OrchestratorJob> jobs)
    {
        Count = count;
        Jobs = jobs;
    }

    /// <summary>The server's OData count across all pages.</summary>
    public long Count { get; }
    /// <summary>Every job in this listing.</summary>
    public IReadOnlyList<OrchestratorJob> Jobs { get; }
}

/// <summary>A non-credential asset. Its contents can still be sensitive.</summary>
public sealed class RobotAsset
{
    internal RobotAsset(string value) => Value = value;

    /// <summary>Read for immediate use only. Never include in diagnostics.</summary>
    [JsonIgnore]
    public string Value { get; }
}

public sealed partial class OrchestratorClient
{
    /// <summary>
    /// Read all pages for one folder. Use a page size from 1 to 100. If the count changes
    /// or pages overlap, retry the listing rather than relying on a partial result.
    /// </summary>
    public async Task<JobList> ListJobsAsync(OrchestratorFolder folder, int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        var jobs = new List<OrchestratorJob>();
        var count = await ReadPagesAsync("Jobs", "Id,Key,State", folder, pageSize, 100, Add, cancellationToken).ConfigureAwait(false);
        return new(count, jobs.AsReadOnly());

        void Add(JsonElement item)
        {
            var id = item.GetProperty("Id").GetInt64();
            var key = item.GetProperty("Key").GetGuid();
            if (id <= 0 || key == Guid.Empty || jobs.Count > 0 && id <= jobs[^1].Id)
                throw OrchestratorException.InvalidResponse();
            var state = item.GetProperty("State").GetString();
            // The CLI prints this summary. Do not copy arbitrary server text to stdout.
            jobs.Add(new(id, key, state switch
            {
                "Pending" or "Running" or "Stopping" or "Terminating" or "Faulted" or "Successful" or
                "Stopped" or "Suspended" or "Resumed" or "Suspending" or "Resuming" => state,
                _ => "Unknown"
            }));
        }
    }

    private async Task<long> ReadPagesAsync(string entity, string fields, OrchestratorFolder folder, int pageSize, int cap,
        Action<JsonElement> add, CancellationToken cancellation)
    {
        if (pageSize < 1 || pageSize > cap) throw new ArgumentOutOfRangeException(nameof(pageSize));
        long? total = null;
        long seen = 0;
        do
        {
            // Advance by the actual response length. Never follow a server-supplied URL with a bearer.
            var path = FormattableString.Invariant($"{entity}?$top={pageSize}&$skip={seen}&$count=true&$orderby=Id%20asc&$select={fields}");
            using var page = await ReadAsync(path, folder, cancellation).ConfigureAwait(false);
            try
            {
                var count = page.RootElement.GetProperty("@odata.count").GetInt64();
                total ??= count;
                var items = page.RootElement.GetProperty("value");
                int returned = items.GetArrayLength();
                if (count != total || count > int.MaxValue || returned > pageSize ||
                    seen + returned > count || returned == 0 && count != seen)
                    throw OrchestratorException.InvalidResponse();
                foreach (var item in items.EnumerateArray()) add(item);
                seen += returned;
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                throw OrchestratorException.InvalidResponse();
            }
        }
        while (seen < total);
        return total.Value;
    }

    /// <summary>
    /// Read a text, Boolean or integer asset for a specific Robot in one folder.
    /// Pass a plain asset name. Credential assets and other types are rejected.
    /// </summary>
    public async Task<RobotAsset> GetRobotAssetAsync(OrchestratorFolder folder, long robotId, string name,
        CancellationToken cancellationToken = default)
    {
        if (robotId <= 0) throw new ArgumentOutOfRangeException(nameof(robotId));
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new ArgumentException("Supply an asset name.");
        var literal = Uri.EscapeDataString(name.Replace("'", "''"));
        var path = FormattableString.Invariant(
            $"Assets/UiPath.Server.Configuration.OData.GetRobotAssetByRobotId(robotId={robotId},assetName='{literal}')");
        using var result = await ReadAsync(path, folder, cancellationToken).ConfigureAwait(false);
        try
        {
            var asset = result.RootElement;
            if (asset.GetProperty("Name").GetString() != name) throw OrchestratorException.InvalidResponse();
            return new(asset.GetProperty("ValueType").GetString() switch
            {
                "Text" => asset.GetProperty("StringValue").GetString() ?? throw OrchestratorException.InvalidResponse(),
                "Integer" => asset.GetProperty("IntValue").GetInt64().ToString(CultureInfo.InvariantCulture),
                "Bool" => asset.GetProperty("BoolValue").GetBoolean() ? "true" : "false",
                _ => throw OrchestratorException.InvalidResponse()
            });
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new OrchestratorException("Expected a matching Text, Bool or Integer asset.");
        }
    }
}
