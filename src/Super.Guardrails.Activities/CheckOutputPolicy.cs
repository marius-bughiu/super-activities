using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Guardrails.Activities;

/// <summary>Checks text against the configured length, link and sensitive data policy.</summary>
[DisplayName("Check Output Policy")]
[Description("Checks text against the configured length, link and sensitive data policy.")]
public sealed class CheckOutputPolicy : CodeActivity, ISuppressArgumentCapture
{
    internal const string TextDescription = "Plain text response to check before using it. Validate structured responses separately with Validate JSON Schema.";
    internal const string AllowedDescription = "True only when no policy rule was violated. Branch on this result before acting on the reply.";
    internal const string ViolationsDescription = "Fixed rule IDs for length, URL, sensitive data or configuration failures. Empty for an allowed response.";

    /// <summary>Creates a Check Output Policy activity.</summary>
    public CheckOutputPolicy() => DisplayName = "Check Output Policy";

    /// <summary>Plain text response to check before using it. Validate structured responses separately with Validate JSON Schema.</summary>
    [RequiredArgument, Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>True only when no policy rule was violated. Branch on this result before acting on the reply.</summary>
    [Description(AllowedDescription)]
    public OutArgument<bool>? Allowed { get; set; } = new();

    /// <summary>Fixed rule IDs for length, URL, sensitive data or configuration failures. Empty for an allowed response.</summary>
    [Description(ViolationsDescription)]
    public OutArgument<string[]>? Violations { get; set; } = new();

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
        string[] violations;
        try
        {
            var reader = SuperExtensions.SettingsForRun(context);
            violations = reader is RunConfiguration { Failed: true } or RunConfiguration { Disabled: true }
                ? ["output.invalid-policy"] : OutputPolicy.Read(reader).Check(text);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { violations = ["output.invalid-policy"]; }
        bool allowed = violations.Length == 0;
        GuardrailRecord.Emit(context, "output", text, allowed ? "allowed" : "blocked", violations);
        Allowed?.Set(context, allowed);
        Violations?.Set(context, violations);
    }
}
