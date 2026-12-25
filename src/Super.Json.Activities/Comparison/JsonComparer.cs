using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>
/// Compares JSON documents by meaning, without a workflow host. Member order, white space and the
/// notation of a number do not matter. Compare JSON and test packages share this engine.
/// </summary>
public static class JsonComparer
{
    /// <summary>Lists every difference in document order. Equal documents return an empty array.</summary>
    /// <param name="expected">JSON text, a JToken, a JsonElement or a string-keyed dictionary.</param>
    /// <param name="actual">JSON text, a JToken, a JsonElement or a string-keyed dictionary.</param>
    /// <param name="options">Ignored paths and array order. Omit it to compare everything.</param>
    /// <exception cref="ArgumentException">An input is not valid JSON or an ignored path is invalid.</exception>
    public static JsonDifference[] Compare(object expected, object actual, JsonCompareOptions? options = null)
    {
        var left = JsonInput.Read(expected, nameof(expected));
        var right = JsonInput.Read(actual, nameof(actual));
        var ignored = new HashSet<JToken>(ReferenceEqualityComparer.Instance);
        foreach (var path in options?.IgnoredPaths ?? [])
        {
            ignored.UnionWith(Resolve(left, path));
            ignored.UnionWith(Resolve(right, path));
        }
        var comparison = new Comparison(ignored, options?.IgnoreArrayOrder ?? false, firstOnly: false);
        comparison.Run(left, right);
        return comparison.Differences.ToArray();
    }

    /// <summary>
    /// Reads a document as <see cref="Compare"/> does and returns a new token with the value types of JSON text.
    /// A number in the text with more digits than a Double can hold becomes a Decimal.
    /// </summary>
    /// <param name="document">JSON text, a JToken, a JsonElement or a string-keyed dictionary.</param>
    /// <exception cref="ArgumentException">The input is not valid JSON. The message never quotes it.</exception>
    public static JToken ToToken(object document) =>
        JsonInput.Plain(JsonInput.Read(document, nameof(document), keepDigits: true)).DeepClone();

    // Stops at the first difference and copies nothing.
    internal static bool AreEqual(JToken expected, JToken actual)
    {
        var comparison = new Comparison([], ignoreOrder: false, firstOnly: true);
        comparison.Run(expected, actual);
        return comparison.Differences.Count == 0;
    }

    private static IEnumerable<JToken> Resolve(JToken root, string? path)
    {
        if (path is ['$', ..]) return JsonQuery.JsonPath(root, path);
        try
        {
            if (path is not ['/', ..]) throw new FormatException("An ignored path must be a JSON Pointer such as /id or a JSONPath such as $..id.");
            return JsonPointer.Find(root, JsonPointer.Parse(path)) is { } match ? [match] : [];
        }
        catch (FormatException error) { throw new ArgumentException(error.Message, nameof(JsonCompareOptions.IgnoredPaths)); }
    }

    private sealed class Comparison(HashSet<JToken> ignored, bool ignoreOrder, bool firstOnly)
    {
        // Pointers are built only for differences.
        private readonly List<string> _path = [];

        internal List<JsonDifference> Differences { get; } = [];

        private bool Done => firstOnly && Differences.Count != 0;

        // An ignored value counts as missing in its own document. A filter can match only one of two values, and
        // the other one is still a difference then.
        internal void Run(JToken? expected, JToken? actual)
        {
            if (expected != null && ignored.Contains(expected)) expected = null;
            if (actual != null && ignored.Contains(actual)) actual = null;
            if (expected is null || actual is null)
            {
                if (expected != actual) Report(expected is null ? JsonDifferenceKind.Added : JsonDifferenceKind.Removed, expected, actual);
            }
            else if (expected is JObject left && actual is JObject right) Members(left, right);
            else if (expected is JArray first && actual is JArray second)
            {
                if (ignoreOrder) Collection(first, second);
                else Items(first, second);
            }
            else if (expected is JContainer || actual is JContainer || !JsonScalar.AreEqual((JValue)expected, (JValue)actual))
                Report(JsonDifferenceKind.Changed, expected, actual);
        }

        private void Members(JObject expected, JObject actual)
        {
            foreach (var member in expected.Properties())
            {
                if (Done) return;
                At(member.Name, member.Value, actual.Property(member.Name)?.Value);
            }
            foreach (var member in actual.Properties())
            {
                if (Done) return;
                if (expected.Property(member.Name) is null) At(member.Name, null, member.Value);
            }
        }

        // An ignored item takes no position, so the items behind it are still compared with their counterparts.
        private void Items(JArray expected, JArray actual)
        {
            var (i, j) = (Next(expected, -1), Next(actual, -1));
            while ((i < expected.Count || j < actual.Count) && !Done)
            {
                At(Name(j < actual.Count ? j : i), i < expected.Count ? expected[i] : null, j < actual.Count ? actual[j] : null);
                (i, j) = (Next(expected, i), Next(actual, j));
            }
        }

        private int Next(JArray items, int index)
        {
            do index++; while (index < items.Count && ignored.Contains(items[index]));
            return index;
        }

        // Pairs items with the same canonical text. That stays linear in the document size, unlike
        // comparing every pair. An item without a partner is reported as a whole.
        private void Collection(JArray expected, JArray actual)
        {
            var unmatched = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (var i = 0; i < actual.Count; i++)
            {
                if (ignored.Contains(actual[i])) continue;
                var key = JsonScalar.Canonical(actual[i], ignored);
                if (!unmatched.TryGetValue(key, out var positions)) unmatched[key] = positions = new();
                positions.Enqueue(i);
            }
            for (var i = 0; i < expected.Count; i++)
            {
                if (ignored.Contains(expected[i])) continue;
                if (!unmatched.TryGetValue(JsonScalar.Canonical(expected[i], ignored), out var positions) || !positions.TryDequeue(out _))
                    At(Name(i), expected[i], null);
            }
            foreach (var i in unmatched.Values.SelectMany(positions => positions).OrderBy(i => i)) At(Name(i), null, actual[i]);
        }

        private void At(string name, JToken? expected, JToken? actual)
        {
            _path.Add(name);
            Run(expected, actual);
            _path.RemoveAt(_path.Count - 1);
        }

        private void Report(JsonDifferenceKind kind, JToken? expected, JToken? actual) =>
            Differences.Add(firstOnly ? new("", kind, null, null)
                : new(JsonPointer.Format(_path), kind, expected?.DeepClone(), actual?.DeepClone()));

        private static string Name(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
