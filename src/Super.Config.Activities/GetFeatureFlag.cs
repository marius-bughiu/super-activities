using System.Activities;
using System.ComponentModel;
using Super.Config.Activities.Flags;
using Super.Extensions;

namespace Super.Config.Activities;

/// <summary>
/// Reads the value of a feature flag. If the flag or its source is missing or broken, it returns the default value,
/// logs a warning and does not fail.
/// </summary>
[DisplayName(Name)]
[Description("Reads the value of a feature flag, or a default value if the flag or its source cannot be used.")]
public sealed class GetFeatureFlag : CodeActivity, ISuppressArgumentCapture
{
    internal const string KeyDescription = "Name of the flag in the definitions. It is case-sensitive.";
    internal const string FlagsDescription = "Optional JSON text with the flag definitions, for example from Get Asset, or the path of a JSON file. " +
        "Blank uses the setting Super.Config.FeatureFlags.";
    internal const string RefreshDescription = "Read the file of the flags again. Otherwise the workflow keeps the first version.";
    internal const string TargetingKeyDescription = "Optional text that a rollout divides, for example the Robot name or a customer number. " +
        "The same text always gets the same variant. Defaults to the ID of the job.";
    internal const string AttributesDescription = "Optional values for the rules of the flag. Use text, numbers and Boolean values.";
    internal const string VariantDescription = "Name of the chosen variant, or nothing if the default value was used.";
    internal const string ReasonDescription = "Why this value was chosen: STATIC, DEFAULT, TARGETING_MATCH, DISABLED or ERROR.";
    internal const string SourceDescription = "Where the value came from: Input, the kind of source of the setting such as Environment or Asset, " +
        "or Default for the default value of this activity.";
    internal const string ValueTypeDescription = "Type of the value. Bind the output for this type.";
    internal const string DefaultValueDescription = "Value to return if the flag cannot be used, as text such as true or 1.5. " +
        "Required for each type except Boolean, where blank means false.";
    internal const string BooleanValueDescription = "Value of a Boolean flag.";
    internal const string StringValueDescription = "Value of a String flag.";
    internal const string NumberValueDescription = "Value of a Number flag.";
    internal const string JsonValueDescription = "JSON text of a Json flag.";
    private const string Name = "Get Feature Flag";

    /// <summary>Creates a Get Feature Flag activity.</summary>
    public GetFeatureFlag() => DisplayName = Name;

    /// <summary>Name of the flag in the definitions. It is case-sensitive.</summary>
    [RequiredArgument, Description(KeyDescription)]
    public InArgument<string> Key { get; set; } = new();

    /// <summary>Type of the value. Defaults to Boolean.</summary>
    [Description(ValueTypeDescription)]
    public FlagValueType ValueType { get; set; }

    /// <summary>Value to return if the flag cannot be used, as invariant text. Required for each type except Boolean.</summary>
    [Description(DefaultValueDescription)]
    public InArgument<string>? DefaultValue { get; set; } = new();

    /// <summary>Optional JSON text with the flag definitions or the path of a file. Defaults to the setting.</summary>
    [Description(FlagsDescription)]
    public InArgument<string>? Flags { get; set; } = new();

    /// <summary>Read the file of the flags again. Otherwise the workflow keeps the first version.</summary>
    [Description(RefreshDescription)]
    public InArgument<bool>? Refresh { get; set; } = new();

    /// <summary>Optional text that a rollout divides. Defaults to the ID of the job.</summary>
    [Description(TargetingKeyDescription)]
    public InArgument<string>? TargetingKey { get; set; } = new();

    /// <summary>Optional values for the rules of the flag.</summary>
    [Description(AttributesDescription)]
    public InArgument<Dictionary<string, object>>? Attributes { get; set; } = new();

    /// <summary>Value of a Boolean flag.</summary>
    [Description(BooleanValueDescription)]
    public OutArgument<bool>? BooleanValue { get; set; } = new();

    /// <summary>Value of a String flag.</summary>
    [Description(StringValueDescription)]
    public OutArgument<string>? StringValue { get; set; } = new();

    /// <summary>Value of a Number flag.</summary>
    [Description(NumberValueDescription)]
    public OutArgument<decimal>? NumberValue { get; set; } = new();

    /// <summary>JSON text of a Json flag.</summary>
    [Description(JsonValueDescription)]
    public OutArgument<string>? JsonValue { get; set; } = new();

    /// <summary>Name of the chosen variant, or null if the default value was used.</summary>
    [Description(VariantDescription)]
    public OutArgument<string>? Variant { get; set; } = new();

    /// <summary>Why this value was chosen: STATIC, DEFAULT, TARGETING_MATCH, DISABLED or ERROR.</summary>
    [Description(ReasonDescription)]
    public OutArgument<string>? Reason { get; set; } = new();

    /// <summary>Kind of source that supplied the value, or Default.</summary>
    [Description(SourceDescription)]
    public OutArgument<string>? Source { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        object fallback = FlagEvaluation.ReadDefault(DefaultValue?.Get(context), ValueType);
        var result = FlagEvaluation.Run(context, new(Key.Get(context), ValueType, Flags?.Get(context), Refresh?.Get(context) == true,
            TargetingKey?.Get(context), Attributes?.Get(context)));
        object value = result.Value ?? fallback;
        BooleanValue?.Set(context, value is true);
        StringValue?.Set(context, ValueType == FlagValueType.String ? (string)value : null!);
        NumberValue?.Set(context, value is decimal number ? number : default);
        JsonValue?.Set(context, ValueType == FlagValueType.Json ? (string)value : null!);
        Variant?.Set(context, result.Variant!);
        Reason?.Set(context, result.Reason);
        Source?.Set(context, result.Source);
    }
}
