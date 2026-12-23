using System.Activities;
using System.ComponentModel;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>Sets, inserts or replaces one value and returns a changed copy of the document.</summary>
[DisplayName("Set JSON Value")]
[Description("Sets one value of a JSON document at a JSON Pointer and returns the changed copy.")]
public sealed class SetJsonValue : CodeActivity
{
    internal const string DocumentDescription = "JSON text, a JToken such as a JObject, or a string-keyed dictionary. It is not changed.";
    internal const string PointerDescription = "JSON Pointer to the value, for example /customer/city. End with /- to append to an array. Write ~ as ~0 and / as ~1 in names.";
    internal const string ValueDescription = "New value. Text becomes a JSON string. Numbers, dates, dictionaries, lists and tokens keep their JSON form. Nothing becomes null.";
    internal const string ValueIsJsonDescription = "Read a text value as JSON, for example {} or [1, 2]. Off by default.";
    internal const string CreateParentsDescription = "Create missing objects on the way to the value. Off by default, so that a misspelled name fails.";
    internal const string ResultDescription = "Changed copy of the document.";

    /// <summary>Creates the activity with its registered name.</summary>
    public SetJsonValue() => DisplayName = "Set JSON Value";

    /// <summary>JSON text, a token or a dictionary.</summary>
    [RequiredArgument, Description(DocumentDescription)]
    public InArgument<object> Document { get; set; } = new();

    /// <summary>JSON Pointer of the value to set.</summary>
    [RequiredArgument, Description(PointerDescription)]
    public InArgument<string> Pointer { get; set; } = new();

    /// <summary>Value to store.</summary>
    [Description(ValueDescription)]
    public InArgument<object> Value { get; set; } = new();

    /// <summary>Parse a text value. Defaults to false.</summary>
    [Description(ValueIsJsonDescription)]
    public InArgument<bool> ValueIsJson { get; set; } = false;

    /// <summary>Create missing parent objects. Defaults to false.</summary>
    [Description(CreateParentsDescription)]
    public InArgument<bool> CreateParents { get; set; } = false;

    /// <summary>The changed copy.</summary>
    [Description(ResultDescription)]
    public OutArgument<JToken> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var editor = new JsonEditor(JsonInput.Read(Document.Get(context), nameof(Document)).DeepClone());
        var value = Value.Get(context);
        if (ValueIsJson.Get(context) && value is not string)
            throw new ArgumentException("Value must be text when Value is JSON is on.", nameof(Value));
        editor.Set(JsonPointer.Read(Pointer.Get(context), nameof(Pointer)),
            ValueIsJson.Get(context) ? JsonInput.Read(value, nameof(Value)) : JsonInput.FromValue(value, nameof(Value)),
            CreateParents.Get(context));
        Result.Set(context, JsonInput.CheckResult(editor.Root));
    }
}
