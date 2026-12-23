using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Guardrails.Activities;

/// <summary>Extracts plain text from HTML or Markdown and removes active content, links and images.</summary>
[DisplayName("Sanitize Markup")]
[Description("Extracts plain text from HTML or Markdown and removes active content, links and images.")]
public sealed class SanitizeMarkup : CodeActivity, ISuppressArgumentCapture
{
    internal const string TextDescription = "HTML or Markdown up to 65,536 UTF-16 code units for a plain text preview.";
    internal const string PlainTextDescription = "Visible text without active markup. Use a plain text control and never evaluate the result.";

    /// <summary>Creates a Sanitize Markup activity.</summary>
    public SanitizeMarkup() => DisplayName = "Sanitize Markup";

    /// <summary>HTML or Markdown up to 65,536 UTF-16 code units for a plain text preview.</summary>
    [RequiredArgument, Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Visible text without active markup. Use a plain text control and never evaluate the result.</summary>
    [Description(PlainTextDescription)]
    public OutArgument<string>? PlainText { get; set; } = new();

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
        string result = TextPreparation.PlainText(text);
        GuardrailRecord.Emit(context, "sanitize", text, "sanitized", [], output: result);
        PlainText?.Set(context, result);
    }
}
