using System.Activities;
using System.ComponentModel;
using Super.Config.Activities.Flags;
using Super.Extensions;

namespace Super.Config.Activities;

/// <summary>
/// Runs the steps in Then if a Boolean feature flag is on and the steps in Else if it is off. If the flag or its source
/// is missing or broken, the default value decides.
/// </summary>
[DisplayName(Name)]
[Description("Runs one of two groups of steps, depending on a Boolean feature flag.")]
public sealed class IfFeatureEnabled : NativeActivity, ISuppressArgumentCapture, IOpenBody
{
    internal const string DefaultValueDescription = "Decides if the flag cannot be used. Defaults to false, which runs Else.";
    internal const string ThenDescription = "Steps that run if the flag is on.";
    internal const string ElseDescription = "Steps that run if the flag is off.";
    internal const string EnabledDescription = "True if the steps in Then were chosen.";
    private const string Name = "If Feature Enabled";

    /// <summary>Creates an If Feature Enabled activity.</summary>
    public IfFeatureEnabled() => DisplayName = Name;

    /// <summary>Name of the flag in the definitions. It is case-sensitive.</summary>
    [RequiredArgument, Description(GetFeatureFlag.KeyDescription)]
    public InArgument<string> Key { get; set; } = new();

    /// <summary>Decides if the flag cannot be used. Defaults to false.</summary>
    [Description(DefaultValueDescription)]
    public InArgument<bool>? DefaultValue { get; set; } = new();

    /// <summary>Optional JSON text with the flag definitions or the path of a file. Defaults to the setting.</summary>
    [Description(GetFeatureFlag.FlagsDescription)]
    public InArgument<string>? Flags { get; set; } = new();

    /// <summary>Read the file of the flags again. Otherwise the workflow keeps the first version.</summary>
    [Description(GetFeatureFlag.RefreshDescription)]
    public InArgument<bool>? Refresh { get; set; } = new();

    /// <summary>Optional text that a rollout divides. Defaults to the ID of the job.</summary>
    [Description(GetFeatureFlag.TargetingKeyDescription)]
    public InArgument<string>? TargetingKey { get; set; } = new();

    /// <summary>Optional values for the rules of the flag.</summary>
    [Description(GetFeatureFlag.AttributesDescription)]
    public InArgument<Dictionary<string, object>>? Attributes { get; set; } = new();

    /// <summary>Steps that run if the flag is on.</summary>
    [Description(ThenDescription)]
    public ActivityAction? Then { get; set; }

    /// <summary>Steps that run if the flag is off.</summary>
    [Description(ElseDescription)]
    public ActivityAction? Else { get; set; }

    /// <summary>True if the steps in Then were chosen.</summary>
    [Description(EnabledDescription)]
    public OutArgument<bool>? Enabled { get; set; } = new();

    /// <summary>Name of the chosen variant, or null if the default value was used.</summary>
    [Description(GetFeatureFlag.VariantDescription)]
    public OutArgument<string>? Variant { get; set; } = new();

    /// <summary>Why this value was chosen: STATIC, DEFAULT, TARGETING_MATCH, DISABLED or ERROR.</summary>
    [Description(GetFeatureFlag.ReasonDescription)]
    public OutArgument<string>? Reason { get; set; } = new();

    /// <summary>Kind of source that supplied the value, or Default.</summary>
    [Description(GetFeatureFlag.SourceDescription)]
    public OutArgument<string>? Source { get; set; } = new();

    // Its own inputs are private. Both groups have steps of the project, which follow the rules of the project.
    bool IOpenBody.IsBody(Activity child) => ReferenceEquals(child, Then?.Handler) || ReferenceEquals(child, Else?.Handler);

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        var result = FlagEvaluation.Run(context, new(Key.Get(context), FlagValueType.Boolean, Flags?.Get(context),
            Refresh?.Get(context) == true, TargetingKey?.Get(context), Attributes?.Get(context)));
        bool enabled = result.Value is bool value ? value : DefaultValue?.Get(context) == true;
        Enabled?.Set(context, enabled);
        Variant?.Set(context, result.Variant!);
        Reason?.Set(context, result.Reason);
        Source?.Set(context, result.Source);
        if ((enabled ? Then : Else) is { Handler: not null } steps) context.ScheduleAction(steps);
    }
}
