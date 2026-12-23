using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// RFC 6902. All operations work on one private copy, so a failed patch has no result.
internal static class JsonPatch
{
    // Repeated copies of a growing document would double its size with every operation.
    internal const int MaxMovedValues = 1_000_000;

    internal static JToken Apply(JToken document, JToken patch)
    {
        if (patch is not JArray operations)
            throw new ArgumentException("Patch must be a JSON array of operations, as defined by RFC 6902.", nameof(patch));
        var editor = new JsonEditor(document.DeepClone());
        var budget = MaxMovedValues;
        for (var i = 0; i < operations.Count; i++)
        {
            var name = "";
            try
            {
                if (operations[i] is not JObject operation) throw new FormatException("the operation is not a JSON object.");
                name = Text(operation, "op");
                Apply(editor, name, operation, ref budget);
            }
            catch (Exception error) when (error is FormatException or InvalidOperationException)
            {
                var kind = name is "add" or "remove" or "replace" or "move" or "copy" or "test" ? $" ({name})" : "";
                throw new InvalidOperationException($"Patch operation {i + 1}{kind} failed: {error.Message}");
            }
        }
        return editor.Root;
    }

    private static void Apply(JsonEditor editor, string name, JObject operation, ref int budget)
    {
        var path = JsonPointer.Parse(Text(operation, "path"));
        switch (name)
        {
            case "add":
                editor.Add(path, Fit(path, Value(operation)).DeepClone());
                break;
            case "replace":
                editor.Replace(path, Fit(path, Value(operation)).DeepClone());
                break;
            case "remove":
                editor.Remove(path);
                break;
            case "test":
                var expected = Value(operation);
                var actual = editor.Find(path) ?? throw new InvalidOperationException("the target does not exist.");
                if (!JsonComparer.AreEqual(expected, actual)) throw new InvalidOperationException("the target has another value.");
                break;
            case "copy" or "move":
                var from = JsonPointer.Parse(Text(operation, "from"));
                var source = editor.Find(from) ?? throw new InvalidOperationException("the source does not exist.");
                Fit(path, source, ref budget);
                if (name == "copy") editor.Add(path, source.DeepClone());
                else if (path.Length > from.Length && path.AsSpan(0, from.Length).SequenceEqual(from))
                    throw new InvalidOperationException("a value cannot be moved into itself.");
                else if (path.Length == 0) editor.Replace(path, source.DeepClone());
                else if (!path.AsSpan().SequenceEqual(from)) editor.Add(path, editor.Remove(from));
                break;
            default:
                throw new FormatException("op must be add, remove, replace, move, copy or test.");
        }
    }

    // The document must stay within the depth limit after every operation, because cloning and writing recurse.
    private static JToken Fit(string[] path, JToken value)
    {
        var budget = int.MaxValue;
        return Fit(path, value, ref budget);
    }

    private static JToken Fit(string[] path, JToken value, ref int budget)
    {
        var (values, depth) = JsonInput.Measure(value);
        if (path.Length + depth > JsonInput.MaxDepth)
            throw new InvalidOperationException($"the result has more than {JsonInput.MaxDepth} levels.");
        if ((budget -= values) < 0)
            throw new InvalidOperationException($"the patch copies or moves more than {MaxMovedValues} values.");
        return value;
    }

    private static JToken Value(JObject operation) =>
        operation.Property("value")?.Value ?? throw new FormatException("value is missing.");

    private static string Text(JObject operation, string name) =>
        operation.Property(name)?.Value is JValue { Type: JTokenType.String, Value: string text } ? text
            : throw new FormatException($"{name} must be a JSON string.");
}
