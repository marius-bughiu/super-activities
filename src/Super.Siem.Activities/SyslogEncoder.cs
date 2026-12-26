using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;

namespace Super.Siem.Activities;

internal enum SyslogFormat { Json, Cef, Leef }

/// <summary>Turns a finished record into one RFC 5424 message. docs/syslog.md publishes the mapping.</summary>
/// <param name="Format">What stands after the header.</param>
/// <param name="Facility">The category of the sender in syslog, 0 to 23.</param>
/// <param name="MaxBytes">The limit of a whole message.</param>
internal sealed record SyslogEncoder(SyslogFormat Format, int Facility, int MaxBytes)
{
    /// <summary>A key that the dictionary of a format defines for one column of the record.</summary>
    /// <param name="Column">Name in the list that the Azure template uses too.</param>
    /// <param name="Name">The key in the message.</param>
    /// <param name="Max">Longest value that the dictionary allows.</param>
    /// <param name="Label">Meaning of a custom key.</param>
    private sealed record Key(string Column, string Name, int Max, string? Label = null);

    private const string Application = "super-activities", Product = "Super|Super Activities", CustomPrefix = "SuperActivities", Source = "src";
    private const int Error = 3, Warning = 4, Information = 6;
    private static readonly string Version = typeof(SyslogEncoder).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    // If two columns share a key, the first one gets it.
    private static readonly Key[] CefKeys =
    [
        new("EventId", "externalId", 40), new("EventOutcome", "outcome", 63), new("HostName", "dvchost", 100), new("ExecutorPid", "dvcpid", 10),
        new("UserName", "suser", 1023), new("ServiceName", "sourceServiceName", 1023), new("OrchestratorClientIp", Source, 15),
        new("OrchestratorAction", "act", 63), new("OrchestratorMessage", "msg", 1023),
        new("ExceptionType", "reason", 1023), new("AiErrorType", "reason", 1023), new("PolicyReason", "reason", 1023),
        new("ActivityDurationMs", "cfp1", 40, "Duration in milliseconds"), new("JobKey", "cs1", 4000, "Job key"),
        new("ActivityDisplayName", "cs2", 4000, "Step"), new("ActivityClrType", "cs3", 4000, "Activity class"),
        new("EventLabel", "cs4", 4000, "Business event"), new("FolderName", "cs5", 4000, "Folder"), new("RobotName", "cs6", 4000, "Robot")
    ];
    private static readonly Key[] LeefKeys =
    [
        new("EventOutcome", "cat", 255), new("UserName", "usrName", 255), new("HostName", "resource", 255), new("OrchestratorClientIp", Source, 45)
    ];

    /// <summary>The keys that a format defines, each with its column, for the test of the guide.</summary>
    internal static IEnumerable<(string Name, string Column)> Mapping(SyslogFormat format) => (format == SyslogFormat.Cef ? CefKeys : LeefKeys).Select(key => (key.Name, key.Column));

    /// <summary>
    /// One message without a line break, or null if the record does not fit even without its long texts. A shorter copy of a
    /// record says how many fields are missing.
    /// </summary>
    internal byte[]? Encode(SinkEvent item)
    {
        string original = item.Properties["Record"], record = original;
        while (true)
        {
            byte[] message = Encoding.UTF8.GetBytes(Message(record, item.EventTime!.Value));
            if (message.Length <= MaxBytes) return message;
            // Escaping makes at most two bytes of a character in the record, so half the excess never removes too much.
            int size = record.Length - (message.Length - MaxBytes + 1) / 2;
            record = SecurityLogEntry.Fit(original, size);
            if (record.Length > size) return null;
        }
    }

    private string Message(string record, DateTime time)
    {
        var row = JsonNode.Parse(SentinelRow.Encode(record))!.AsObject();
        string kind = (string)row["EventName"]!;
        int severity = Severity(kind, (string?)row["EventOutcome"]);
        // LEEF documents three decimals. The record keeps the full precision.
        string stamp = time.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string header = $"<{Facility * 8 + severity}>1 {stamp} {Name((string?)row["HostName"], 255)} {Application} {row["ExecutorPid"]?.ToJsonString() ?? "-"} {Name(kind, 32)} - ";
        return header + (Format switch { SyslogFormat.Json => record, SyslogFormat.Cef => Cef(row, kind, severity, time), _ => Leef(row, kind, severity, time) });
    }

    // The levels of the Windows event log, and a warning for a step that failed.
    private static int Severity(string kind, string? outcome) => (kind, outcome) switch
    {
        ("run.faulted" or CentralPolicy.RejectedKind or CentralPolicy.UnavailableKind or CentralPolicy.GapKind, _) => Error,
        ("run.completed", "Aborted" or "Terminated") => Error,
        (_, "Faulted") or (SecurityRecord.AiBudgetKind, _) => Warning,
        _ => Information
    };

    // Both formats have ten levels, and from 7 on they are high.
    private static int Level(int severity) => severity switch { Error => 7, Warning => 5, _ => 3 };

    // The header is text between bars, and every part of it is fixed.
    private static string Cef(JsonObject row, string kind, int severity, DateTime time)
    {
        var text = new StringBuilder($"CEF:0|{Product}|{Version}|{kind}|{char.ToUpperInvariant(kind[0])}{kind[1..].Replace('.', ' ').Replace('_', ' ')}|{Level(severity)}|rt={Milliseconds(time)}");
        foreach (var (key, value, label) in Pairs(row, CefKeys, CustomPrefix, AddressFamily.InterNetwork))
        {
            text.Append(' ').Append(key).Append('=').Append(EscapeCef(value));
            if (label != null) text.Append(' ').Append(key).Append("Label=").Append(label);
        }
        return text.ToString();
    }

    private static string Leef(JsonObject row, string kind, int severity, DateTime time)
    {
        var text = new StringBuilder($"LEEF:2.0|{Product}|{Version}|{kind}|x09|devTime={Milliseconds(time)}\tsev={Level(severity)}");
        foreach (var (key, value, _) in Pairs(row, LeefKeys, "", null))
            text.Append('\t').Append(key).Append('=').Append(OneLine(value));
        return text.ToString();
    }

    /// <summary>Each field of the record once: first the keys of the dictionary, then the others under their column.</summary>
    private static IEnumerable<(string Key, string Value, string? Label)> Pairs(JsonObject row, Key[] keys, string prefix, AddressFamily? family)
    {
        var values = row.Where(field => field.Key != "EventName").ToDictionary(field => field.Key,
            field => (field.Value is JsonValue single && single.TryGetValue(out string? text) ? text : field.Value!.ToJsonString()).Trim(), StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!values.TryGetValue(key.Column, out var value) || value.Length == 0 || value.Length > key.Max || used.Contains(key.Name)) continue;
            if (key.Name == Source && !(IPAddress.TryParse(value, out var address) && address.ToString() == value && (family == null || address.AddressFamily == family))) continue;
            used.Add(key.Name);
            values.Remove(key.Column);
            yield return (key.Name, value, key.Label);
        }
        foreach (var (column, value) in values)
            if (value.Length > 0) yield return (prefix + column, value, null);
    }

    private static long Milliseconds(DateTime time) => (time - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerMillisecond;

    /// <summary>A value of a CEF extension. A bar needs no escape there.</summary>
    internal static string EscapeCef(string value) =>
        OneLine(value.Replace("\\", @"\\").Replace("=", @"\=").Replace("\r\n", @"\n").Replace("\n", @"\n").Replace("\r", @"\r"));

    /// <summary>LEEF has no escapes, so a tab or a line break in a value becomes a space.</summary>
    internal static string OneLine(string value) => Regex.Replace(value, @"[\p{Cc}\p{Zl}\p{Zp}]+", " ");

    // RFC 5424 allows visible ASCII only.
    private static string Name(string? text, int max) => string.IsNullOrEmpty(text) ? "-" : Regex.Replace(text.Length > max ? text[..max] : text, "[^!-~]", "_");
}
