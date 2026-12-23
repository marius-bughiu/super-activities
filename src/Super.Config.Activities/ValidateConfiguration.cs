using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Config.Activities;

/// <summary>Checks required settings, types, ranges and queue references and optionally applies a local JSON Schema.</summary>
[DisplayName("Validate Configuration")]
[Description("Checks required settings, types, ranges and queue references and optionally applies a local JSON Schema.")]
public sealed partial class ValidateConfiguration : CodeActivity, ISuppressArgumentCapture
{
    internal const string ConfigurationDescription = "Optional handle from Load Configuration. Defaults to the current workflow’s loaded settings.";
    internal const string RulesDescription = "Optional additional JSON declarations to check against the loaded settings.";
    internal const string SchemaDescription = "Optional trusted JSON Schema for the flat object of typed, non-secret settings.";
    internal const string RequiredQueuesDescription = "Optional queue names to check against the folder snapshot taken by Load Configuration.";
    internal const string ThrowOnInvalidDescription = "Throw a single exception containing safe validation errors when validation fails.";
    internal const string IsValidDescription = "True when all requested settings and resources passed validation.";
    internal const string ErrorsDescription = "One report of all detected problems without setting values, asset names or queue names.";

    /// <summary>Creates a Validate Configuration activity.</summary>
    public ValidateConfiguration() => DisplayName = "Validate Configuration";

    /// <summary>Optional handle from Load Configuration. Defaults to the current workflow’s loaded settings.</summary>
    [Description(ConfigurationDescription)]
    public InArgument<LoadedConfiguration>? Configuration { get; set; } = new();

    /// <summary>Optional additional JSON declarations to check against the loaded settings.</summary>
    [Description(RulesDescription)]
    public InArgument<string>? Rules { get; set; } = new();

    /// <summary>Optional trusted JSON Schema for the flat object of typed, non-secret settings.</summary>
    [Description(SchemaDescription)]
    public InArgument<string>? Schema { get; set; } = new();

    /// <summary>Optional queue names to check against the folder snapshot taken by Load Configuration.</summary>
    [Description(RequiredQueuesDescription)]
    public InArgument<string[]>? RequiredQueues { get; set; } = new();

    /// <summary>Throw a single exception containing safe validation errors when validation fails.</summary>
    [Description(ThrowOnInvalidDescription)]
    public InArgument<bool>? ThrowOnInvalid { get; set; } = new();

    /// <summary>True when all requested settings and resources passed validation.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool>? IsValid { get; set; } = new();

    /// <summary>One report of all detected problems without setting values, asset names or queue names.</summary>
    [Description(ErrorsDescription)]
    public OutArgument<string[]>? Errors { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }
}
