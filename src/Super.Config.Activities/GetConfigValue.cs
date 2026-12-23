using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Config.Activities;

/// <summary>Reads a typed setting from the current workflow with an optional default and required flag.</summary>
[DisplayName("Get Config Value")]
[Description("Reads a typed setting from the current workflow with an optional default and required flag.")]
public sealed partial class GetConfigValue : CodeActivity, ISuppressArgumentCapture
{
    internal const string ConfigurationDescription = "Optional handle from Load Configuration. Defaults to the current workflow’s loaded settings.";
    internal const string KeyDescription = "Exact logical setting name, including any section prefix.";
    internal const string ValueTypeDescription = "String, Integer, Decimal, Boolean or Secret. Defaults to the declared type or String.";
    internal const string RequiredDescription = "Fail when the setting is absent, even when a default was supplied.";
    internal const string DefaultValueDescription = "Optional invariant text for a missing non-secret setting.";
    internal const string FoundDescription = "True if the resolver supplied a value before applying a default.";
    internal const string StringValueDescription = "Resolved text for a String setting.";
    internal const string IntegerValueDescription = "Resolved 32-bit integer for an Integer setting.";
    internal const string DecimalValueDescription = "Resolved decimal number for a Decimal setting.";
    internal const string BooleanValueDescription = "Resolved true or false for a Boolean setting.";
    internal const string SecretValueDescription = "Protected result for a Secret setting. Keep this value out of logs.";

    /// <summary>Creates a Get Config Value activity.</summary>
    public GetConfigValue() => DisplayName = "Get Config Value";

    /// <summary>Optional handle from Load Configuration. Defaults to the current workflow’s loaded settings.</summary>
    [Description(ConfigurationDescription)]
    public InArgument<LoadedConfiguration>? Configuration { get; set; } = new();

    /// <summary>Exact logical setting name, including any section prefix.</summary>
    [RequiredArgument, Description(KeyDescription)]
    public InArgument<string> Key { get; set; } = new();

    /// <summary>String, Integer, Decimal, Boolean or Secret. Defaults to the declared type or String.</summary>
    [Description(ValueTypeDescription)]
    public InArgument<string>? ValueType { get; set; } = new();

    /// <summary>Fail when the setting is absent, even when a default was supplied.</summary>
    [Description(RequiredDescription)]
    public InArgument<bool>? Required { get; set; } = new();

    /// <summary>Optional invariant text for a missing non-secret setting.</summary>
    [Description(DefaultValueDescription)]
    public InArgument<string>? DefaultValue { get; set; } = new();

    /// <summary>True if the resolver supplied a value before applying a default.</summary>
    [Description(FoundDescription)]
    public OutArgument<bool>? Found { get; set; } = new();

    /// <summary>Resolved text for a String setting.</summary>
    [Description(StringValueDescription)]
    public OutArgument<string>? StringValue { get; set; } = new();

    /// <summary>Resolved 32-bit integer for an Integer setting.</summary>
    [Description(IntegerValueDescription)]
    public OutArgument<int>? IntegerValue { get; set; } = new();

    /// <summary>Resolved decimal number for a Decimal setting.</summary>
    [Description(DecimalValueDescription)]
    public OutArgument<decimal>? DecimalValue { get; set; } = new();

    /// <summary>Resolved true or false for a Boolean setting.</summary>
    [Description(BooleanValueDescription)]
    public OutArgument<bool>? BooleanValue { get; set; } = new();

    /// <summary>Protected result for a Secret setting. Keep this value out of logs.</summary>
    [Description(SecretValueDescription)]
    public OutArgument<SecureString>? SecretValue { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }
}
