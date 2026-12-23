using System.Activities;
using System.ComponentModel;
using System.Text.Json;
using Super.Shared;

namespace Super.Json.Activities;

/// <summary>
/// Validates one JSON document or queue item before a downstream activity uses it.
/// Bind Errors to inspect the failures or opt into one UiPath business exception.
/// </summary>
[DisplayName("Validate JSON Schema")]
[Description("Checks JSON text, a JSON token or a dictionary against a schema and reports every validation error with a JSON Pointer.")]
public sealed class ValidateJsonSchema : CodeActivity
{
    internal const string DataDescription = "JSON text, a Newtonsoft.Json token or a string-keyed dictionary such as a queue item's SpecificContent.";
    internal const string SchemaDescription = "Trusted JSON Schema text. Include the draft in $schema or use the default draft-07. Use local references. No files or URLs are fetched.";
    internal const string ThrowOnInvalidDescription = "Raise one UiPath business rule exception listing the violations. Requires UiPath.System.Activities. Off by default.";
    internal const string IsValidDescription = "True if the input satisfies the schema.";
    internal const string ErrorsDescription = "Each violation's JSON Pointer, keyword and message. Empty for valid data. An empty pointer means the document root.";

    /// <summary>Creates a validation step in report mode.</summary>
    public ValidateJsonSchema() => DisplayName = "Validate JSON Schema";

    /// <summary>JSON text, a JSON token or the item dictionary.</summary>
    [RequiredArgument, Description(DataDescription)]
    public InArgument<object> Data { get; set; } = new();

    /// <summary>Schema document in JSON text.</summary>
    [RequiredArgument, Description(SchemaDescription)]
    public InArgument<string> Schema { get; set; } = new();

    /// <summary>Throw a single UiPath.Core.BusinessRuleException on invalid data.</summary>
    [Description(ThrowOnInvalidDescription)]
    public InArgument<bool> ThrowOnInvalid { get; set; } = new();

    /// <summary>True when there are no violations.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool> IsValid { get; set; } = new();

    /// <summary>Every violation in the data, or an empty array.</summary>
    [Description(ErrorsDescription)]
    public OutArgument<JsonValidationError[]> Errors { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var errors = JsonSchemaValidator.Validate(Data.Get(context), Schema.Get(context));
        if (errors.Length != 0 && ThrowOnInvalid.Get(context))
        {
            // Escape property names, including line breaks, inside the single report.
            string report = string.Join(Environment.NewLine, errors.Select(error =>
                $"{JsonSerializer.Serialize(error.Pointer)} [{error.Keyword}] {error.Message}"));
            throw BusinessFailure.TryCreate($"JSON validation failed ({errors.Length}).{Environment.NewLine}{report}") ??
                new InvalidOperationException("Throw on invalid requires UiPath.Core.BusinessRuleException. " +
                    "Install a compatible UiPath.System.Activities package or turn off Throw on invalid and inspect Errors.");
        }
        IsValid.Set(context, errors.Length == 0);
        Errors.Set(context, errors);
    }
}
