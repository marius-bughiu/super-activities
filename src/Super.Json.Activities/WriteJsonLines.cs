using System.Activities;
using System.Collections;
using System.ComponentModel;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>Writes records as UTF-8 JSON Lines. If a record fails, the previous content of the file stays.</summary>
[DisplayName("Write JSON Lines")]
[Description("Writes records to a JSON Lines file, one JSON value per line, or appends them.")]
public sealed class WriteJsonLines : CodeActivity
{
    internal const string FilePathDescription = "File to write. The folder must exist.";
    internal const string RecordsDescription = "Collection of records, such as a JArray, JToken(), List(Of JObject) or List(Of Dictionary(Of String, Object)). A string item is JSON text.";
    internal const string AppendDescription = "Add to the end of an existing file. Off replaces the file. A missing file is created in both cases.";
    internal const string RecordCountDescription = "Number of records written by this activity.";

    /// <summary>Creates the activity with its registered name.</summary>
    public WriteJsonLines() => DisplayName = "Write JSON Lines";

    /// <summary>File to write.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Records to write, one per line.</summary>
    [RequiredArgument, Description(RecordsDescription)]
    public InArgument<IEnumerable> Records { get; set; } = new();

    /// <summary>Add to an existing file. Defaults to false.</summary>
    [Description(AppendDescription)]
    public InArgument<bool> Append { get; set; } = false;

    /// <summary>Number of records written.</summary>
    [Description(RecordCountDescription)]
    public OutArgument<long> RecordCount { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var path = FilePath.Get(context);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("FilePath is empty.", nameof(FilePath));
        var records = Records.Get(context) ?? throw new ArgumentNullException(nameof(Records));
        // These are collections of characters or members. Writing them item by item would only surprise.
        if (records is string or IDictionary or JObject or JValue)
            throw new ArgumentException("Records must be a collection of records. Wrap a single record in an array.", nameof(Records));
        RecordCount.Set(context, Append.Get(context) ? JsonLinesWriter.Append(path, records) : JsonLinesWriter.Replace(path, records));
    }
}
