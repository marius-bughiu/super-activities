using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Extensions;

// The gen_ai and mcp names come from the OpenTelemetry semantic conventions for generative AI 0.1.0, where
// they are still in development. docs/telemetry/security/1.2.0.md maps every field.
internal sealed partial class SecurityRecord
{
    internal const string AiCallKind = "ai.call";
    internal const string AiBudgetKind = "ai.budget";
    internal const string AiUsageKind = "ai.usage";

    /// <summary>Whether the dispatcher offers this record to every destination itself.</summary>
    internal static bool IsOfferedToAll(string kind) =>
        kind is AiCallKind or AiBudgetKind or AiUsageKind || kind.StartsWith("policy.", StringComparison.Ordinal);

    internal const string ActivityPath = TelemetrySchema.Prefix + "activity.path";
    internal const string ActivityIdRef = TelemetrySchema.Prefix + "activity.id_ref";
    internal const string Ai = TelemetrySchema.Prefix + "ai.";
    // Names of the previews in the property list of a redaction policy.
    internal const string InputPreview = "AiInput", OutputPreview = "AiOutput";
    private const string PathSeparator = " > ", Cut = "...";

    /// <summary>The outcome of the envelope, whose values are fixed for all 1.x versions.</summary>
    internal static string EnvelopeOutcome(AiCallOutcome outcome) => outcome switch
    {
        AiCallOutcome.Completed => "Closed",
        AiCallOutcome.Canceled or AiCallOutcome.Blocked => "Canceled",
        _ => "Faulted"
    };

    /// <summary>Where the step is in the workflow: the display names from the root, and the ID that Studio gave to it.</summary>
    internal void Location(IReadOnlyList<string> names, string? idRef)
    {
        string path = string.Join(PathSeparator, names.Select(name => Filter(name) ?? ValueRedaction.RedactedValue));
        // The innermost steps say most about the call.
        if (path.Length > MaxTextLength) path = Cut + path[Whole(path, path.Length - MaxTextLength + Cut.Length)..];
        if (path.Length > 0) _fields[ActivityPath] = path;
        Text(ActivityIdRef, idRef);
    }

    /// <param name="call">What the caller reports.</param>
    /// <param name="previews">Whether the process allows redacted previews of the texts of this step.</param>
    internal void Describe(AiCall call, bool previews)
    {
        _fields[Ai + "outcome"] = call.Outcome switch
        {
            AiCallOutcome.Completed => "completed",
            AiCallOutcome.Canceled => "canceled",
            AiCallOutcome.Blocked => "blocked",
            _ => "failed"
        };
        Text("gen_ai.operation.name", call.Operation);
        Text("gen_ai.provider.name", call.Provider);
        Text("gen_ai.request.model", call.Model);
        Text("gen_ai.response.model", call.ResponseModel);
        Text("gen_ai.response.id", call.ResponseId);
        Text("gen_ai.conversation.id", call.ConversationId);
        Text("gen_ai.agent.name", call.Agent);
        Text("gen_ai.tool.name", call.Tool);
        Text("mcp.method.name", call.McpMethod);
        Text(Ai + "server", call.Server);
        if (call.InputTokens is >= 0) _fields["gen_ai.usage.input_tokens"] = call.InputTokens;
        if (call.OutputTokens is >= 0) _fields["gen_ai.usage.output_tokens"] = call.OutputTokens;
        if (call.Cost is >= 0)
        {
            _fields[Ai + "cost_amount"] = call.Cost;
            Text(Ai + "cost_currency", call.CostCurrency);
        }
        if (call.Duration is { } elapsed && elapsed >= TimeSpan.Zero) _fields[Ai + "duration_ms"] = elapsed.TotalMilliseconds;
        // An exception message can repeat the prompt, and not every language puts spaces in it. Accept only the
        // characters of a class name or an error code, also after redaction.
        if (Filter(call.ErrorType) is { } error && Regex.IsMatch(error, @"\A[A-Za-z0-9_.+`:#-]{1,256}\z")) _fields[Ai + "error_type"] = error;
        Text(Ai + "verdict", call.Verdict);
        Text(Ai + "decision", call.Decision);
        Text(Ai + "approver", call.Approver);
        // The default value is a time that nobody set.
        if (call.DecisionTime is { } decided && decided != default)
            _fields[Ai + "decision_time"] = decided.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        Content(call, previews);
    }

    // Refused means that Super stopped a call. Otherwise a call that Super could not stop went beyond the budget.
    internal void Budget(string name, decimal limit, decimal used, bool refused)
    {
        _fields[Ai + "budget_name"] = name;
        _fields[Ai + "budget_limit"] = limit;
        _fields[Ai + "budget_used"] = used;
        _fields[Ai + "budget_action"] = refused ? "refused" : "observed";
    }

    // The same names and numbers as on the job span.
    internal void Usage(AiUsage usage)
    {
        foreach (var (name, value) in usage.ToAttributes()) _fields[name] = JsonSerializer.SerializeToNode(value);
    }

    // Anyone can hash a guess such as "yes" or a customer number and compare it with an unkeyed hash. Without a
    // key the record says that the hash is missing instead.
    private void Content(AiCall call, bool previews)
    {
        var texts = new[] { (Name: "input", Property: InputPreview, Text: call.Input), (Name: "output", Property: OutputPreview, Text: call.Output) }
            .Where(item => !string.IsNullOrEmpty(item.Text)).ToArray();
        if (texts.Length == 0) return;
        bool keyed = true;
        foreach (var (name, _, text) in texts)
        {
            string? hash = Policy.Fingerprint(text!);
            keyed &= hash != null;
            if (hash != null) _fields[Ai + name + "_hash"] = hash;
        }
        _fields[Ai + "hash_state"] = keyed ? "keyed" : "no_key";
        // The ID tells apart the keys of two periods.
        if (keyed) _fields[Ai + "redaction_id"] = Policy.Id;
        if (!previews) return;
        using var scope = PolicyScope();
        // The policy's list of allowed properties applies here as it does to every other text of a workflow.
        foreach (var (property, value) in Policy.WriteProperties(texts.Where(item => !Discloses(item.Text!))
            .Select(item => KeyValuePair.Create(item.Property, (object?)item.Text)), Policy.Format))
        {
            // Cut after the whole text was filtered, so that no part of a secret can slip through.
            if (value.Length > 0) _fields[Ai + (property == InputPreview ? "input" : "output") + "_preview"] =
                value.Length <= MaxValueLength ? value : value[..Whole(value, MaxValueLength - Cut.Length)] + Cut;
        }
    }

    // Never separate the two halves of a surrogate pair.
    private static int Whole(string text, int index) => char.IsLowSurrogate(text[index]) ? index - 1 : index;
}
