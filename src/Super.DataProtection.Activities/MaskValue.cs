using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.DataProtection.Activities;

/// <summary>Hides most of a card number, email address, phone number or value with your own format.</summary>
[DisplayName("Mask Value")]
[Description("Hides most of a card number, email address, phone number or value with your own format.")]
public sealed class MaskValue : CodeActivity, ISuppressArgumentCapture
{
    internal const string ValueDescription = "One value to mask, without other text. A value that does not fit the format becomes [redacted].";
    internal const string FormatDescription = "Card keeps the first six and last four digits. Email keeps the first character and the domain. " +
        "Phone keeps the last four digits. Custom keeps the groups of Pattern.";
    internal const string PatternDescription = "Only for Custom. A regular expression of at most 512 characters that matches the whole value. " +
        "Characters in parentheses stay readable, and * replaces the others.";
    internal const string MaskedValueDescription = "The masked value. It cannot be turned back into the original.";

    /// <summary>Creates a Mask Value activity.</summary>
    public MaskValue() => DisplayName = "Mask Value";

    /// <summary>One value to mask, without other text. A value that does not fit the format becomes <c>[redacted]</c>.</summary>
    [RequiredArgument, Description(ValueDescription)]
    public InArgument<string> Value { get; set; } = new();

    /// <summary>Which characters stay readable.</summary>
    [Description(FormatDescription)]
    public MaskFormat Format { get; set; }

    /// <summary>Only for Custom. Matches the whole value. Its groups stay readable, and * replaces the other characters.</summary>
    [Description(PatternDescription)]
    public InArgument<string>? Pattern { get; set; } = new();

    /// <summary>The masked value. It cannot be turned back into the original.</summary>
    [Description(MaskedValueDescription)]
    public OutArgument<string>? MaskedValue { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Format == MaskFormat.Custom && Pattern?.Expression == null)
            metadata.AddValidationError("Custom needs a Pattern.");
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var value = Value.Get(context) ?? throw new ArgumentNullException(nameof(Value));
        MaskedValue?.Set(context, ValueMask.Apply(value, Format, Pattern?.Get(context)));
    }
}
