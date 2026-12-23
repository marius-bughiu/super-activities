using System.Activities;
using System.ComponentModel;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>Applies a JSON Patch as defined by RFC 6902. Either all operations succeed or the activity fails without a result.</summary>
[DisplayName("Patch JSON")]
[Description("Applies the operations of a JSON Patch to a document and returns the changed copy.")]
public sealed class PatchJson : CodeActivity
{
    internal const string DocumentDescription = "JSON text, a JToken such as a JObject, or a string-keyed dictionary. It is not changed.";
    internal const string PatchDescription = "Array of add, remove, replace, move, copy and test operations, as JSON text or a JArray.";
    internal const string ResultDescription = "Patched copy of the document.";

    /// <summary>Creates the activity with its registered name.</summary>
    public PatchJson() => DisplayName = "Patch JSON";

    /// <summary>JSON text, a token or a dictionary.</summary>
    [RequiredArgument, Description(DocumentDescription)]
    public InArgument<object> Document { get; set; } = new();

    /// <summary>The patch operations.</summary>
    [RequiredArgument, Description(PatchDescription)]
    public InArgument<object> Patch { get; set; } = new();

    /// <summary>The patched copy.</summary>
    [Description(ResultDescription)]
    public OutArgument<JToken> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var document = JsonInput.Read(Document.Get(context), nameof(Document));
        var patch = JsonInput.Read(Patch.Get(context), nameof(Patch));
        Result.Set(context, JsonPatch.Apply(document, patch));
    }
}
