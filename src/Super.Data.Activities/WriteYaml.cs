using System.Activities;
using System.ComponentModel;

namespace Super.Data.Activities;

/// <summary>Writes a JToken, dictionary, list or JSON text as YAML.</summary>
[DisplayName("Write YAML")]
[Description("Writes a JToken, dictionary, list or JSON text as YAML.")]
public sealed class WriteYaml : DataActivity
{
    internal const string ValueDescription = "JObject, JArray, dictionary, list or JSON text to write.";
    internal const string FilePathDescription = "File to write in UTF-8. The folder must exist. Leave it empty to get the text only.";
    internal const string TextDescription = "The YAML text.";

    /// <summary>Creates the activity with its registered name.</summary>
    public WriteYaml() => DisplayName = "Write YAML";

    /// <summary>JObject, JArray, dictionary, list or JSON text to write.</summary>
    [RequiredArgument, Description(ValueDescription)]
    public InArgument<object> Value { get; set; } = new();

    /// <summary>File to write in UTF-8. The folder must exist. Leave it empty to get the text only.</summary>
    [Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>The YAML text.</summary>
    [Description(TextDescription)]
    public OutArgument<string> Text { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var value = Value.Get(context) ?? throw new ArgumentNullException(nameof(Value));
        var path = FilePath.Get(context);
        return cancellation =>
        {
            var text = YamlText.FromValue(value, cancellation);
            if (!string.IsNullOrWhiteSpace(path)) TableWriter.WriteText(path, text, cancellation);
            return done => Text.Set(done, text);
        };
    }
}
