using Newtonsoft.Json.Linq;
using System.Activities;
using System.ComponentModel;

namespace Super.Data.Activities;

/// <summary>Reads YAML as a JToken. Custom type tags are rejected and never create an object.</summary>
[DisplayName("Read YAML")]
[Description("Reads YAML as a JToken. Custom type tags are rejected and never create an object.")]
public sealed class ReadYaml : DataActivity
{
    internal const string FilePathDescription = "YAML file to read. Set either FilePath or Text.";
    internal const string TextDescription = "YAML text to read. Set either FilePath or Text.";
    internal const string AllDocumentsDescription = "Return an array with all documents of a file that separates them with ---. Off accepts one document only.";
    internal const string ResultDescription = "JObject, JArray or JValue, as Deserialize JSON returns it. Read values with Result(\"key\").";

    /// <summary>Creates the activity with its registered name.</summary>
    public ReadYaml() => DisplayName = "Read YAML";

    /// <summary>YAML file to read. Set either FilePath or Text.</summary>
    [Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>YAML text to read. Set either FilePath or Text.</summary>
    [Description(TextDescription)]
    public InArgument<string> Text { get; set; } = new();

    /// <summary>Return an array with all documents of a file that separates them with ---. Off accepts one document only.</summary>
    [Description(AllDocumentsDescription)]
    public InArgument<bool> AllDocuments { get; set; } = false;

    /// <summary>JObject, JArray or JValue, as Deserialize JSON returns it. Read values with Result(\"key\").</summary>
    [Description(ResultDescription)]
    public OutArgument<JToken> Result { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var read = Input.Yaml(FilePath, Text, context);
        bool all = AllDocuments.Get(context);
        return cancellation =>
        {
            var result = YamlText.ToToken(YamlText.ToJson(read(), all, indented: false, cancellation), cancellation);
            return done => Result.Set(done, result);
        };
    }
}
