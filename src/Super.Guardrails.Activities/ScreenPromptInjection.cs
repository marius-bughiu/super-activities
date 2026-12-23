using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Guardrails.Activities;

/// <summary>Screens text for common prompt injection signals and returns a risk score and matching rule IDs.</summary>
[DisplayName("Screen Prompt Injection")]
[Description("Screens text for common prompt injection signals and returns a risk score and matching rule IDs.")]
public sealed class ScreenPromptInjection : CodeActivity, ISuppressArgumentCapture
{
    internal const string TextDescription = "Untrusted text to screen before a model or agent call. Inputs over 65,536 UTF-16 code units are flagged.";
    internal const string ClassifierDescription = "Optional trusted classifier. It receives the original input and may have its own data handling policy.";
    internal const string FlaggedDescription = "True when the risk score is at least 0.5 or screening could not complete.";
    internal const string ScoreDescription = "Highest rule or classifier score from 0 to 1. The score indicates risk without estimating a probability.";
    internal const string MatchedRulesDescription = "Matched rule IDs without text excerpts. An empty array indicates no match.";

    /// <summary>Creates a Screen Prompt Injection activity.</summary>
    public ScreenPromptInjection() => DisplayName = "Screen Prompt Injection";

    /// <summary>Untrusted text to screen before a model or agent call. Inputs over 65,536 UTF-16 code units are flagged.</summary>
    [RequiredArgument, Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Optional trusted classifier. It receives the original input and may have its own data handling policy.</summary>
    [Description(ClassifierDescription)]
    public InArgument<IPromptClassifier>? Classifier { get; set; } = new();

    /// <summary>True when the risk score is at least 0.5 or screening could not complete.</summary>
    [Description(FlaggedDescription)]
    public OutArgument<bool>? Flagged { get; set; } = new();

    /// <summary>Highest rule or classifier score from 0 to 1. The score indicates risk without estimating a probability.</summary>
    [Description(ScoreDescription)]
    public OutArgument<double>? Score { get; set; } = new();

    /// <summary>Matched rule IDs without text excerpts. An empty array indicates no match.</summary>
    [Description(MatchedRulesDescription)]
    public OutArgument<string[]>? MatchedRules { get; set; } = new();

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
        var (score, rules) = PromptScreening.Inspect(text);
        if (score < 1)
        {
            bool supplied = Classifier?.Expression != null;
            double external;
            try
            {
                var classifier = supplied ? Classifier!.Get(context) : context.GetExtension<IPromptClassifier>();
                // A missing explicitly selected classifier must not send text
                // to another provider or silently reduce the level of screening.
                external = classifier?.Score(text) ?? (supplied ? double.NaN : 0);
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { external = double.NaN; }
            if (!double.IsFinite(external) || external is < 0 or > 1)
            {
                score = 1;
                rules = [.. rules, "prompt.classifier-error"];
            }
            else
            {
                if (external >= PromptScreening.Threshold) rules = [.. rules, "prompt.classifier"];
                score = Math.Max(score, external);
            }
        }
        bool flagged = score >= PromptScreening.Threshold;
        GuardrailRecord.Emit(context, "screen", text, flagged ? "flagged" : "clear", rules, score);
        Flagged?.Set(context, flagged);
        Score?.Set(context, score);
        MatchedRules?.Set(context, rules);
    }
}
