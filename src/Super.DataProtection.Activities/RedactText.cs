using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.DataProtection.Activities;

#pragma warning disable SUPEREXP001 // The detectors are an experimental Abstractions contract.
/// <summary>Replaces card numbers, email addresses, credentials and other sensitive values in a text.</summary>
[DisplayName("Redact Text")]
[Description("Replaces card numbers, email addresses, credentials and other sensitive values in a text.")]
public sealed class RedactText : CodeActivity, ISuppressArgumentCapture
{
    internal const string TextDescription = "Text to search, up to 1,000,000 characters.";
    internal const string DetectorsDescription = "Names of the built-in detectors to use, such as {\"card\", \"email\"}. Leave blank to use all. " +
        "An empty array uses only Patterns.";
    internal const string PatternsDescription = "Up to eight regular expressions of at most 512 characters for your own values. " +
        "Each has to match the whole value to hide.";
    internal const string RedactedTextDescription = "The text with [redacted] in place of each finding. A card number keeps its first six and last four digits.";
    internal const string FindingsDescription = "Type, offset and length of each finding in the original text. The value itself is never included.";

    // Telemetry gives up on a text after 50 ms, so as not to delay the workflow. Here the result is
    // the user's data. It must not depend on how busy the computer is. The limits only stop a pattern
    // that would never end, at one value and at a document with many of them.
    internal static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5), TotalLimit = TimeSpan.FromSeconds(30);
    private static readonly RedactionDetectors All = new(null, null, TimeLimit);

    /// <summary>Creates a Redact Text activity.</summary>
    public RedactText() => DisplayName = "Redact Text";

    /// <summary>Text to search, up to 1,000,000 characters.</summary>
    [RequiredArgument, Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Names of the built-in detectors to use. Leave blank to use all. An empty array uses only <see cref="Patterns"/>.</summary>
    [Description(DetectorsDescription)]
    public InArgument<string[]>? Detectors { get; set; } = new();

    /// <summary>Up to eight regular expressions of at most 512 characters. Each has to match the whole value to hide.</summary>
    [Description(PatternsDescription)]
    public InArgument<string[]>? Patterns { get; set; } = new();

    /// <summary>The text with <c>[redacted]</c> in place of each finding. A card number keeps its first six and last four digits.</summary>
    [Description(RedactedTextDescription)]
    public OutArgument<string>? RedactedText { get; set; } = new();

    /// <summary>Type, offset and length of each finding in the original text, without the value.</summary>
    [Description(FindingsDescription)]
    public OutArgument<SensitiveFinding[]>? Findings { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var text = Text.Get(context) ?? throw new ArgumentNullException(nameof(Text));
        var patterns = Patterns?.Get(context);
        var (redacted, matches) = TextRedaction.Run(text, Select(Detectors?.Get(context), patterns),
            patterns is { Length: > 0 } ? new(patterns, [], TimeLimit) : null, TotalLimit);
        RedactedText?.Set(context, redacted);
        Findings?.Set(context, matches.Select(match => new SensitiveFinding(match.Detector, match.Index, match.Length)).ToArray());
    }

    private static RedactionDetectors Select(string[]? names, string[]? patterns)
    {
        if (names == null && patterns is not { Length: > 0 }) return All;
        // Without this check the text would come back unchanged and look safe.
        if (names is { Length: 0 } && patterns is not { Length: > 0 })
            throw new ArgumentException("Select at least one detector or add a pattern.", nameof(Detectors));
        return new(patterns, names, TimeLimit);
    }
}
#pragma warning restore SUPEREXP001
