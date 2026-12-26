using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Super.Cli.Access;

/// <summary>What was read and what could not be read. Everything in the files comes from here.</summary>
internal sealed record AccessReport(UsageLog Log, long Unreadable, int PartialFiles, Grants? Grants, AccessReview? Review)
{
    internal bool Complete => Unreadable == 0 && PartialFiles == 0 && Grants?.Complete != false;
    internal int Findings => Review?.Entitlements.Count(item => item.IsFinding) ?? 0;

    /// <summary>
    /// 0 without a finding, 1 with findings and 3 if data is missing. Missing events can turn a finding into a false
    /// one, so 3 wins here.
    /// </summary>
    internal int ExitCode => !Complete ? 3 : Findings > 0 ? 1 : 0;

    internal int CoveredDays => Log.Window.Day(Log.Events.Last) - Log.Window.Day(Log.Events.First) + 1;

    /// <summary>A name for people. The log keeps the full ones.</summary>
    [return: NotNullIfNotNull(nameof(name))]
    internal string? Show(string? name) => name == null ? null : Log.Text.Clean(name);

    internal static string Day(DateTime time) => time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Texts of this tool with numbers. They never repeat a name from an export.</summary>
    internal IEnumerable<string> Warnings()
    {
        if (CoveredDays < Log.Window.Days)
            yield return FormattableString.Invariant($"The events cover {CoveredDays} of {Log.Window.Days} days, from {Day(Log.Events.First)} to {Day(Log.Events.Last)}. Access for a rare task can look unused.");
        if (Unreadable > 0)
            yield return FormattableString.Invariant($"{Unreadable} lines or rows hold no readable event. An access that they used can look unused.");
        if (PartialFiles > 0)
            yield return FormattableString.Invariant($"{PartialFiles} files can lack results. Azure or Splunk reported a problem, the file holds only a preview of a search, or it has exactly the {EventReader.AzureRows} rows that Azure returns at most.");
        long unnamed = Log.Targets.Where(pair => pair.Key.Kind is "asset.read" or "credential.read" or "secret.read").Sum(pair => pair.Value.Count);
        if (unnamed > 0)
            yield return FormattableString.Invariant($"{unnamed} reads of an asset do not name it. Assets that they can mean count as possibly used. Turn on SUPER_SIEM_CAPTURE_INPUTS.");
        int idle = Log.Processes.Values.Count(process => !process.HasActions);
        if (idle > 0)
            yield return FormattableString.Invariant($"{idle} processes have only run records or business events, so what they used is not known. Check that the export has all events.");
        if (Log.Withheld > 0)
            yield return FormattableString.Invariant($"{Log.Withheld} names look like a secret and are left out.");
        if (Grants == null || Review == null) yield break;
        int folders = Grants.Folders.Count(folder => folder.Unread.Count != 0);
        if (folders > 0)
            yield return FormattableString.Invariant($"The grants of {folders} folders could not be read completely. The report says nothing about the missing ones.");
        int silent = Review.Entitlements.Where(item => item.Status == Entitlement.NoEvents).Select(item => item.Account).Distinct().Count();
        if (silent > 0)
            yield return FormattableString.Invariant($"{silent} robot accounts have no event of an action. Check their mapping, whether their processes use Super and whether the export has all events before you remove an access.");
        if (Review.UnknownAccounts.Count > 0)
            yield return FormattableString.Invariant($"{Review.UnknownAccounts.Count} accounts in the events are not in the grants. Add them to the mapping if they have another name there.");
        if (Review.UnknownFolders.Count > 0)
            yield return FormattableString.Invariant($"{Review.UnknownFolders.Count} folder names in the events are not in the grants. Access that they can mean counts as possibly used.");
    }
}

internal static class ReportWriter
{
    private const string InventoryType = "io.github.marius_bughiu.super.access.inventory";
    private const string ReportType = "io.github.marius_bughiu.super.access.report";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    /// <summary>The files of a report by name. The same input gives the same bytes.</summary>
    internal static IEnumerable<(string Name, byte[] Content)> Files(AccessReport report)
    {
        yield return ("report.json", Json(Details(report)));
        yield return ("observed-inventory.json", Json(Inventory(report)));
        yield return ("integration-map.csv", Csv(["process", "account", "kind", "folder", "target", "count", "firstSeen", "lastSeen"],
            Map(report.Log).Select(row => new[]
            {
                report.Show(row.Key.Process), report.Show(row.Key.Account), row.Key.Kind, report.Show(row.Key.Folder), report.Show(row.Key.Target),
                Number(row.Value.Count), Time(row.Value.First), Time(row.Value.Last)
            })));
        if (report.Review == null) yield break;
        yield return ("unused-access.csv", Entitlements(report, report.Review.Entitlements.Where(item => item.IsFinding)));
        yield return ("entitlements.csv", Entitlements(report, report.Review.Entitlements));
    }

    // docs/access/observed-inventory-1.0.0.schema.json describes this file. #64 compares it with declared systems.
    private static object Inventory(AccessReport report)
    {
        var targets = report.Log.Targets.ToLookup(pair => pair.Key.Process ?? "", StringComparer.Ordinal);
        return new
        {
            type = InventoryType,
            schemaVersion = "1.0.0",
            window = Period(report),
            processes = report.Log.Processes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(process => new
            {
                name = process.Key.Length == 0 ? null : report.Show(process.Key),
                events = process.Value.Events.Count,
                daysWithEvents = process.Value.Days.Count,
                firstSeen = Time(process.Value.Events.First),
                lastSeen = Time(process.Value.Events.Last),
                // A withheld name is no name for a comparison. The events of such a target are in withoutTarget.
                targets = Rows(targets[process.Key], key => key with { Account = null, Folder = key.Folder != null && IsSecret(key.Folder) ? null : key.Folder })
                    .Where(pair => !IsSecret(pair.Key.Target!))
                    .Select(pair => new
                    {
                        kind = pair.Key.Kind,
                        name = report.Show(pair.Key.Target),
                        folder = pair.Key.Kind == "folder" ? null : report.Show(pair.Key.Folder),
                        count = pair.Value.Count,
                        firstSeen = Time(pair.Value.First),
                        lastSeen = Time(pair.Value.Last)
                    }),
                withoutTarget = process.Value.WithoutTarget.Select(pair => new { @event = pair.Key, count = pair.Value })
            })
        };

        bool IsSecret(string name) => report.Log.Text.IsSecret(name);
    }

    private static object Details(AccessReport report) => new
    {
        type = ReportType,
        schemaVersion = "1.0.0",
        complete = report.Complete,
        window = Period(report),
        warnings = report.Warnings(),
        input = new
        {
            events = report.Log.Events.Count,
            outsideWindow = report.Log.OutsideWindow,
            ignored = report.Log.Ignored,
            unreadable = report.Unreadable,
            withheldNames = report.Log.Withheld,
            partialFiles = report.PartialFiles
        },
        processes = report.Log.Processes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new
        {
            name = pair.Key.Length == 0 ? null : report.Show(pair.Key),
            events = pair.Value.Events.Count,
            daysWithEvents = pair.Value.Days.Count,
            daysWithoutEvents = report.Log.Window.Days - pair.Value.Days.Count
        }),
        integrations = Map(report.Log).Select(pair => new
        {
            process = report.Show(pair.Key.Process),
            account = report.Show(pair.Key.Account),
            kind = pair.Key.Kind,
            folder = report.Show(pair.Key.Folder),
            target = report.Show(pair.Key.Target),
            count = pair.Value.Count,
            firstSeen = Time(pair.Value.First),
            lastSeen = Time(pair.Value.Last)
        }),
        grants = report.Review == null ? null : new
        {
            collected = report.Grants!.Collected,
            unread = report.Grants.Folders.Where(folder => folder.Unread.Count != 0).OrderBy(folder => folder.Path, StringComparer.Ordinal)
                .Select(folder => new { folder = report.Show(folder.Path), lists = folder.Unread.Select(list => Printable.Clean(list)) }),
            skippedAccounts = report.Review.SkippedAccounts,
            unknownAccounts = report.Review.UnknownAccounts.Select(name => report.Show(name)),
            unknownFolders = report.Review.UnknownFolders.Select(name => report.Show(name)),
            entitlements = report.Review.Entitlements.Select(item => new
            {
                account = item.Account,
                accountType = item.AccountType,
                folder = item.Folder,
                type = item.Type,
                name = item.Name,
                status = item.Status,
                count = item.Used?.Count ?? 0,
                lastUsed = item.Used == null ? null : Time(item.Used.Last)
            })
        }
    };

    private static object Period(AccessReport report) => new
    {
        start = Time(report.Log.Window.Start),
        end = Time(report.Log.Window.End),
        days = report.Log.Window.Days,
        coveredDays = report.CoveredDays,
        firstEvent = Time(report.Log.Events.First),
        lastEvent = Time(report.Log.Events.Last),
        complete = report.Unreadable == 0 && report.PartialFiles == 0
    };

    private static IEnumerable<KeyValuePair<UsageKey, Usage>> Map(UsageLog log) => Rows(log.Targets, key => key);

    /// <summary>One row for each target with a name. Two names that look the same stay two rows.</summary>
    private static IEnumerable<KeyValuePair<UsageKey, Usage>> Rows(IEnumerable<KeyValuePair<UsageKey, Usage>> evidence, Func<UsageKey, UsageKey> part)
    {
        var merged = new Dictionary<UsageKey, Usage>();
        foreach (var (key, usage) in evidence)
            // The folders of the job and of the step are two targets, unless they are the same.
            foreach (string? name in key.Kind == "folder" && key.Folder != key.Target ? [key.Folder, key.Target] : new[] { key.Target })
            {
                if (name == null) continue;
                var row = part(key with { Folder = key.Kind == "folder" ? name : key.Folder, Target = name, FromStep = false, AnyKind = false });
                if (!merged.TryGetValue(row, out var sum)) merged.Add(row, sum = new());
                sum.Add(usage);
            }
        return Sorted(merged);
    }

    private static IEnumerable<KeyValuePair<UsageKey, Usage>> Sorted(IEnumerable<KeyValuePair<UsageKey, Usage>> rows) => rows
        .OrderBy(pair => pair.Key.Process, StringComparer.Ordinal).ThenBy(pair => pair.Key.Account, StringComparer.Ordinal)
        .ThenBy(pair => pair.Key.Kind, StringComparer.Ordinal).ThenBy(pair => pair.Key.Folder, StringComparer.Ordinal)
        .ThenBy(pair => pair.Key.Target, StringComparer.Ordinal);

    // Sorted by account with one entitlement in each row, as import tools for delimited files expect it.
    private static byte[] Entitlements(AccessReport report, IEnumerable<Entitlement> items) => Csv(
        ["account", "accountType", "entitlementId", "entitlementType", "entitlement", "folder", "status", "useCount", "lastUsed", "windowStart", "windowEnd"],
        items.Select(item => new[]
        {
            item.Account, item.AccountType, item.Id, item.Type, item.Name, item.Folder, item.Status, Number(item.Used?.Count ?? 0),
            item.Used == null ? null : Time(item.Used.Last), Time(report.Log.Window.Start), Time(report.Log.Window.End)
        }));

    private static string Time(DateTime time) => time.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static byte[] Json(object value) => [.. JsonSerializer.SerializeToUtf8Bytes(value, Options), (byte)'\n'];

    private static byte[] Csv(string[] header, IEnumerable<string?[]> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows.Prepend(header))
            text.AppendJoin(',', row.Select(Cell)).Append("\r\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>A quoted value. A leading apostrophe keeps a spreadsheet from running a name as a formula.</summary>
    internal static string Cell(string? value)
    {
        value ??= "";
        // https://owasp.org/www-community/attacks/CSV_Injection
        if (value.Length != 0 && "=+-@\t\r\n＝＋－＠".Contains(value[0])) value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
