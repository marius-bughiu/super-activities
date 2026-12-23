using System.Activities;
using System.ComponentModel;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>Removes one member or array item and returns a changed copy of the document.</summary>
[DisplayName("Remove JSON Value")]
[Description("Removes one value of a JSON document at a JSON Pointer and returns the changed copy.")]
public sealed class RemoveJsonValue : CodeActivity
{
    internal const string DocumentDescription = "JSON text, a JToken such as a JObject, or a string-keyed dictionary. It is not changed.";
    internal const string PointerDescription = "JSON Pointer to the value, for example /customer/city or /lines/0. Later array items move up.";
    internal const string ResultDescription = "Copy of the document without the value.";
    internal const string RemovedDescription = "True if the value existed. False returns an unchanged copy.";

    /// <summary>Creates the activity with its registered name.</summary>
    public RemoveJsonValue() => DisplayName = "Remove JSON Value";

    /// <summary>JSON text, a token or a dictionary.</summary>
    [RequiredArgument, Description(DocumentDescription)]
    public InArgument<object> Document { get; set; } = new();

    /// <summary>JSON Pointer of the value to remove.</summary>
    [RequiredArgument, Description(PointerDescription)]
    public InArgument<string> Pointer { get; set; } = new();

    /// <summary>The changed copy.</summary>
    [Description(ResultDescription)]
    public OutArgument<JToken> Result { get; set; } = new();

    /// <summary>Whether the value existed.</summary>
    [Description(RemovedDescription)]
    public OutArgument<bool> Removed { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var editor = new JsonEditor(JsonInput.Read(Document.Get(context), nameof(Document)).DeepClone());
        var path = JsonPointer.Read(Pointer.Get(context), nameof(Pointer));
        var exists = editor.Find(path) is not null;
        if (exists) editor.Remove(path);
        Result.Set(context, editor.Root);
        Removed.Set(context, exists);
    }
}
