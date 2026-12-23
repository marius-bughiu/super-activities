using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Guardrails.Activities;

/// <summary>Marks untrusted content as data and encloses it in random delimiters for a prompt.</summary>
[DisplayName("Wrap Untrusted Text")]
[Description("Marks untrusted content as data and encloses it in random delimiters for a prompt.")]
public sealed class WrapUntrustedText : CodeActivity, ISuppressArgumentCapture
{
    internal const string TextDescription = "External data up to 65,536 UTF-16 code units. Keep the task and tool permissions outside this value.";
    internal const string WrappedTextDescription = "Instruction followed by the marked input inside fresh delimiters. Keep this value private.";

    /// <summary>Creates a Wrap Untrusted Text activity.</summary>
    public WrapUntrustedText() => DisplayName = "Wrap Untrusted Text";

    /// <summary>External data up to 65,536 UTF-16 code units. Keep the task and tool permissions outside this value.</summary>
    [RequiredArgument, Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Instruction followed by the marked input inside fresh delimiters. Keep this value private.</summary>
    [Description(WrappedTextDescription)]
    public OutArgument<string>? WrappedText { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        string text = Text.Get(context) ?? throw new ArgumentNullException(nameof(Text));
        string result = TextPreparation.Wrap(text);
        GuardrailRecord.Emit(context, "wrap", text, "wrapped", [], output: result);
        WrappedText?.Set(context, result);
    }
}
