using System.Activities;
using System.ComponentModel;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>Applies a JSON Merge Patch as defined by RFC 7396, which replaced RFC 7386.</summary>
[DisplayName("Merge JSON")]
[Description("Applies the changes of a JSON Merge Patch to a document and returns the changed copy.")]
public sealed class MergeJson : CodeActivity
{
    internal const string DocumentDescription = "JSON text, a JToken such as a JObject, or a string-keyed dictionary. It is not changed.";
    internal const string PatchDescription = "Changes in the shape of the document. Objects merge, null removes a member and every other value, including an array, replaces the old one.";
    internal const string ResultDescription = "Merged copy of the document.";

    /// <summary>Creates the activity with its registered name.</summary>
    public MergeJson() => DisplayName = "Merge JSON";

    /// <summary>JSON text, a token or a dictionary.</summary>
    [RequiredArgument, Description(DocumentDescription)]
    public InArgument<object> Document { get; set; } = new();

    /// <summary>The merge patch.</summary>
    [RequiredArgument, Description(PatchDescription)]
    public InArgument<object> Patch { get; set; } = new();

    /// <summary>The merged copy.</summary>
    [Description(ResultDescription)]
    public OutArgument<JToken> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var document = JsonInput.Read(Document.Get(context), nameof(Document));
        var patch = JsonInput.Read(Patch.Get(context), nameof(Patch));
        Result.Set(context, JsonEditor.Merge(document.DeepClone(), patch));
    }
}
