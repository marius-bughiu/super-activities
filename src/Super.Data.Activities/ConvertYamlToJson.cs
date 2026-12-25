using System.Activities;
using System.ComponentModel;

namespace Super.Data.Activities;

/// <summary>Converts YAML to JSON text and keeps every digit of its numbers. Custom type tags are rejected.</summary>
[DisplayName("Convert YAML to JSON")]
[Description("Converts YAML to JSON text and keeps every digit of its numbers. Custom type tags are rejected.")]
public sealed class ConvertYamlToJson : DataActivity
{
    internal const string FilePathDescription = "YAML file to read. Set either FilePath or Text.";
    internal const string TextDescription = "YAML text to read. Set either FilePath or Text.";
    internal const string AllDocumentsDescription = "Return an array with all documents of a file that separates them with ---. Off accepts one document only.";
    internal const string IndentedDescription = "Write the JSON text with line breaks.";
    internal const string JsonDescription = "The JSON text.";

    /// <summary>Creates the activity with its registered name.</summary>
    public ConvertYamlToJson() => DisplayName = "Convert YAML to JSON";

    /// <summary>YAML file to read. Set either FilePath or Text.</summary>
    [Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>YAML text to read. Set either FilePath or Text.</summary>
    [Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Return an array with all documents of a file that separates them with ---. Off accepts one document only.</summary>
    [Description(AllDocumentsDescription)]
    public InArgument<bool> AllDocuments { get; set; } = false;

    /// <summary>Write the JSON text with line breaks.</summary>
    [Description(IndentedDescription)]
    public InArgument<bool> Indented { get; set; } = false;

    /// <summary>The JSON text.</summary>
    [Description(JsonDescription)]
    public OutArgument<string> Json { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var read = Input.Yaml(FilePath, Text, context);
        var (all, indented) = (AllDocuments.Get(context), Indented.Get(context));
        return cancellation =>
        {
            var json = YamlText.ToJson(read(), all, indented, cancellation);
            return done => Json.Set(done, json);
        };
    }
}
