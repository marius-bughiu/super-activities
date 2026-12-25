using System.Globalization;
using System.Text.Json;
using Super.Extensions;

namespace Super.Orchestrator;

/// <summary>Every record of a closed time window, and where the window really ends.</summary>
internal sealed record OrchestratorWindow(IReadOnlyList<JsonElement> Records, DateTimeOffset To);

/// <summary>One list of events in Orchestrator that can be read by time.</summary>
/// <param name="Root">The tenant, or the organization for its audit.</param>
/// <param name="Address">The list without a query. Two lists never share it.</param>
/// <param name="Now">The clock of the server in whole seconds. No local clock takes part.</param>
/// <param name="Read">
/// Reads From (inclusive) to To (exclusive), both in whole seconds. A window with too many records ends earlier, but
/// never before Minimum.
/// </param>
internal sealed record OrchestratorEventList(Uri Root, string Address, Func<CancellationToken, Task<DateTimeOffset>> Now,
    Func<DateTimeOffset, DateTimeOffset, DateTimeOffset, CancellationToken, Task<OrchestratorWindow>> Read);

// Lists of audit and job events. Orchestrator pages by position, so a record that arrives or leaves between two
// requests moves all others. Every reader here proves that its pages fit together and otherwise starts the window again.
public sealed partial class OrchestratorClient
{
    /// <summary>The field that holds the parameters of an audited call is missing on purpose. It can contain asset values and job arguments.</summary>
    internal const string AuditFields = "Id,ExecutionTime,Component,Action,OperationText,DisplayName,EntityId,UserName";
    /// <summary>Without the job arguments, the environment variables and the error text.</summary>
    internal const string JobFields = "Id,Key,State,CreationTime,StartTime,EndTime,ReleaseName,SourceType,HostMachineName,OrganizationUnitFullyQualifiedName";
    // Orchestrator answers a larger $top with HTTP 400.
    private const int EventPage = 100, UnifiedPage = 200;
    private const int MaxWindow = 5_000, MaxAttempts = 5;

    /// <summary>Audit of the tenant. This needs Audit: View on the tenant.</summary>
    internal OrchestratorEventList TenantAudit() => Entity("AuditLogs", AuditFields, null, "ExecutionTime");

    /// <summary>Jobs of one folder that were created, started or ended in the window. This needs Jobs: View in the folder.</summary>
    internal OrchestratorEventList JobEvents(OrchestratorFolder folder) => Entity("Jobs", JobFields, folder, "CreationTime", "StartTime", "EndTime");

    private OrchestratorEventList Entity(string entity, string fields, OrchestratorFolder? folder, params string[] times)
    {
        var list = new Uri(_transport.Resource, "odata/" + entity);
        return new(_transport.Resource, list.AbsoluteUri, cancellation => ServerTimeAsync(new(list, "?$top=1&$select=Id"), folder, cancellation),
            (from, to, minimum, cancellation) => ReadEntityAsync(list, fields, folder, times, from, to, minimum, cancellation));
    }

    private async Task<DateTimeOffset> ServerTimeAsync(Uri probe, OrchestratorFolder? folder, CancellationToken cancellation)
    {
        using (await SendAsync(HttpMethod.Get, probe, folder, null, cancellation).ConfigureAwait(false)) { }
        return _transport.ServerTime ?? throw new OrchestratorException("Orchestrator did not send its time.");
    }

    private async Task<OrchestratorWindow> ReadEntityAsync(Uri list, string fields, OrchestratorFolder? folder, string[] times,
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset minimum, CancellationToken cancellation)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var filter = string.Join(" or ", times.Select(time => $"({time} ge {Time(from)} and {time} lt {Time(to)})"));
            var records = new List<JsonElement>();
            long last = 0;
            while (true)
            {
                // Each page has to start with the record that ended the previous one.
                var skip = Math.Max(0, records.Count - 1);
                using var page = await SendAsync(HttpMethod.Get, new(list, FormattableString.Invariant(
                    $"?$top={EventPage}&$skip={skip}&$count=true&$orderby=Id%20asc&$select={fields}&$filter=") + Uri.EscapeDataString(filter)),
                    folder, null, cancellation).ConfigureAwait(false);
                var (count, items) = Parse(page, "@odata.count", "value");
                if (records.Count == 0 && count > MaxWindow && to > minimum)
                {
                    to = Half(from, to, minimum);
                    attempt--;
                    break;
                }
                if (records.Count > 0 && (items.Count == 0 || Id(items[0]) != last)) break;
                foreach (var item in items.Skip(records.Count > 0 ? 1 : 0))
                {
                    var id = Id(item);
                    if (records.Count > 0 && id <= last) throw OrchestratorException.InvalidResponse();
                    last = id;
                    records.Add(item);
                }
                if (records.Count == count) return new(records, to);
                // A record left the window, or the server returned nothing new.
                if (records.Count > count || records.Count - 1 <= skip) break;
            }
        }
        throw Moving();

        static long Id(JsonElement item) => item.TryGetProperty("Id", out var id) && id.TryGetInt64(out var value)
            ? value : throw OrchestratorException.InvalidResponse();
    }

    /// <summary>
    /// Audit of the organization of a standalone installation, Automation Suite or Automation Cloud. This needs an external
    /// application with the scope PM.Audit.Read. The records have no ID, and the service cannot filter by time.
    /// </summary>
    /// <param name="organization">Only for a standalone installation: the name or the ID of the organization.</param>
    internal OrchestratorEventList OrganizationAudit(string? organization)
    {
        var deployment = Organization();
        var path = "audit_/api/auditlogs";
        if (deployment.IsStandalone)
        {
            organization = organization?.Trim();
            if (string.IsNullOrEmpty(organization) || organization is "." or ".." || organization.Length > 256 || organization.Any(char.IsControl))
                throw new ArgumentException("The audit of a standalone installation needs the name or the ID of the organization.");
            path = Guid.TryParse(organization, out var id) ? $"{path}/{id}" : $"{Uri.EscapeDataString(organization)}/{path}";
        }
        else if (!string.IsNullOrWhiteSpace(organization))
            throw new ArgumentException("The address of Orchestrator already names the organization.");
        var list = new Uri(deployment.Organization, path);
        // Every request starts at the newest record, so a long period is read once and handed out in parts.
        (DateTimeOffset From, DateTimeOffset To, List<JsonElement> Records)? rest = null;
        return new(deployment.Organization, list.AbsoluteUri, cancellation => ServerTimeAsync(new(list, "?language=en&top=1"), null, cancellation),
            async (from, to, minimum, cancellation) =>
            {
                if (rest is not var (start, end, records) || from != start || to > end)
                    (end, records) = (to, await ReadNewestFirstAsync(list, from, to, cancellation).ConfigureAwait(false));
                if (records.Count > MaxWindow && Seconds(CreatedOn(records[MaxWindow])) is var limit && limit < to)
                    to = limit > minimum ? limit : minimum;
                var size = records.FindIndex(item => CreatedOn(item) >= to);
                if (size < 0) size = records.Count;
                var part = records.GetRange(0, size);
                records.RemoveRange(0, size);
                rest = (to, end, records);
                return new(part, to);
            });
    }

    /// <summary>All records of the period, the oldest first.</summary>
    private async Task<List<JsonElement>> ReadNewestFirstAsync(Uri list, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        // Two records with the same text cannot be told apart. They count as one. The language of the message is
        // fixed, so that a later run reads the same text.
        var records = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            records.Clear();
            DateTimeOffset? last = null;
            for (var skip = 0; ;)
            {
                var (count, items) = await PageAsync(skip, EventPage).ConfigureAwait(false);
                // New records only push others back, so they come twice. A page that starts too late has lost some.
                if (last != null && (items.Count == 0 || CreatedOn(items[0]) <= last)) break;
                last = items.Count == 0 ? null : CreatedOn(items[^1]);
                // A record that arrives between two pages can be newer than those of the first one.
                if (last == null || last < from || skip + items.Count >= count) return [.. records.Values.Reverse().OrderBy(CreatedOn)];
                // Records with the same time can change places, so one page has to show all of them. It starts with a newer one.
                var newer = items.Count(item => CreatedOn(item) != last);
                if (newer > 1)
                {
                    skip += newer - 1;
                    continue;
                }
                if (await ReadEqualTimesAsync(skip, last.Value, count).ConfigureAwait(false) is not { } end) break;
                (skip, last) = (end - 1, last.Value.AddTicks(-1));
            }
        }
        throw Moving();

        async Task<(long Count, IReadOnlyList<JsonElement> Items)> PageAsync(int skip, int top)
        {
            using var page = await SendAsync(HttpMethod.Get, new(list, FormattableString.Invariant(
                $"?language=en&top={top}&skip={skip}&sortBy=createdOn&sortOrder=desc")), null, null, cancellation).ConfigureAwait(false);
            var (count, items) = Parse(page, "totalCount", "results");
            DateTimeOffset? last = null;
            foreach (var item in items)
            {
                var time = CreatedOn(item);
                if (time > last) throw new OrchestratorException("The organization audit is not sorted by time.");
                last = time;
                if (time >= from && time < to) records.TryAdd(item.GetRawText(), item);
            }
            return (count, items);
        }

        // Reads records with the same time that do not fit in one page. They are complete when there are as many different
        // ones as places in the list. Returns the place after them, or null if the list changed.
        async Task<int?> ReadEqualTimesAsync(int before, DateTimeOffset time, long total)
        {
            var copies = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var pass = 0; pass < 10; pass++)
            {
                int start = -1, end = -1;
                for (var skip = before; end < 0;)
                {
                    // The order can depend on the page, so each pass cuts the list at other places.
                    var (count, items) = await PageAsync(skip, EventPage - 7 * pass).ConfigureAwait(false);
                    if (count != total || items.Count == 0) return null;
                    if (start < 0)
                    {
                        start = skip + items.Count(item => CreatedOn(item) > time);
                        if (start == skip && skip > 0) return null;
                    }
                    foreach (var same in items.Where(item => CreatedOn(item) == time).GroupBy(item => item.GetRawText()))
                        copies[same.Key] = Math.Max(copies.GetValueOrDefault(same.Key), same.Count());
                    var older = items.Count(item => CreatedOn(item) < time);
                    skip += items.Count;
                    if (older > 0 || skip >= total) end = skip - older;
                }
                // Nobody needs the records after the period.
                if (time >= to || copies.Values.Sum() >= end - start) return end;
            }
            throw new OrchestratorException($"More than one page of the organization audit has the time {Time(time)}. These entries have no fixed order, " +
                "and not every one was found. Read from a later time to continue without them.");
        }
    }

    /// <summary>
    /// Unified audit of an organization in Automation Cloud, for organizations with the new audit pages. This needs an external
    /// application with the scope PM.Audit.Read.
    /// </summary>
    internal OrchestratorEventList UnifiedOrganizationAudit()
    {
        var deployment = Organization();
        if (deployment.IsStandalone) throw new ArgumentException("A standalone installation has no unified audit.");
        var list = new Uri(deployment.Organization, "orgaudit_/api/query/events");
        return new(deployment.Organization, list.AbsoluteUri, cancellation => ServerTimeAsync(new(list, "?maxCount=1"), null, cancellation),
            (from, to, minimum, cancellation) => ReadUnifiedAsync(list, from, to, minimum, cancellation));
    }

    private async Task<OrchestratorWindow> ReadUnifiedAsync(Uri list, DateTimeOffset from, DateTimeOffset to, DateTimeOffset minimum, CancellationToken cancellation)
    {
        var records = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        for (var older = ""; ;)
        {
            using var page = await SendAsync(HttpMethod.Get, new(list, $"?from={Time(from)}&to={Time(to)}&maxCount={UnifiedPage}{older}"),
                null, null, cancellation).ConfigureAwait(false);
            var (_, items) = Parse(page, null, "auditEvents");
            var before = records.Count;
            foreach (var item in items)
            {
                var id = item.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw OrchestratorException.InvalidResponse();
                records.TryAdd(id, item);
            }
            // The answer has no total, and the newest records come first. Only a shorter period gives the oldest ones.
            if (records.Count > MaxWindow && to > minimum)
            {
                (to, older) = (Half(from, to, minimum), "");
                records.Clear();
                continue;
            }
            var cursor = items.Count == 0 ? null : Cursor(page.RootElement);
            // The service includes the end of the period.
            if (cursor == null) return new([.. records.Values.Reverse().Where(item => CreatedOn(item) < to)], to);
            if (cursor == older || before == records.Count && older.Length > 0) throw OrchestratorException.InvalidResponse();
            older = cursor;
        }
    }

    // The cursor is an address with the time and the ID of the oldest record. Take over these two values only, because
    // the token must never go to an address that comes from a response.
    private static string? Cursor(JsonElement page)
    {
        if (!page.TryGetProperty("previous", out var link) || link.ValueKind != JsonValueKind.String || link.GetString() is not { Length: > 0 } text) return null;
        var values = text[(text.IndexOf('?') + 1)..].Split('&').Select(pair => pair.Split('=', 2))
            .Where(pair => pair is ["before" or "beforeId", _]).Select(pair => $"&{pair[0]}={Uri.EscapeDataString(Uri.UnescapeDataString(pair[1]))}");
        var cursor = string.Concat(values);
        return cursor.Length > 0 ? cursor : throw OrchestratorException.InvalidResponse();
    }

    private static DateTimeOffset Half(DateTimeOffset from, DateTimeOffset to, DateTimeOffset minimum) =>
        Seconds(from + (to - from) / 2) is var half && half > minimum ? half : minimum;

    /// <summary>Cuts the fraction of a second.</summary>
    internal static DateTimeOffset Seconds(DateTimeOffset time) => new(time.UtcTicks - time.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private OrchestratorDeployment Organization() => Deployment ??
        throw new InvalidOperationException("The audit of an organization needs an external application. A Robot token cannot read it.");

    private static (long Count, IReadOnlyList<JsonElement> Items) Parse(JsonDocument page, string? count, string items)
    {
        try
        {
            return (count == null ? 0 : page.RootElement.GetProperty(count).GetInt64(),
                [.. page.RootElement.GetProperty(items).EnumerateArray().Select(item => item.Clone())]);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw OrchestratorException.InvalidResponse();
        }
    }

    private static DateTimeOffset CreatedOn(JsonElement item) =>
        item.TryGetProperty("createdOn", out var value) && value.ValueKind == JsonValueKind.String && ParseTime(value.GetString()) is { } time ? time : throw OrchestratorException.InvalidResponse();

    /// <summary>Reads a time of Orchestrator. All documented answers end in Z or +00:00, so one without a zone is UTC as well.</summary>
    internal static DateTimeOffset? ParseTime(string? text) => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : null;

    private static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static OrchestratorException Moving() => new($"The records changed while they were read, also in the last of {MaxAttempts} attempts.");
}
