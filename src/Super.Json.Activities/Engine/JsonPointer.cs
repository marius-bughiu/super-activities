using System.Globalization;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// RFC 6901. A pointer is a list of unescaped names and array positions. An empty list is the whole document.
internal static class JsonPointer
{
    internal static string[] Parse(string? pointer)
    {
        if (pointer is null) throw new FormatException("A JSON Pointer has no value. Use an empty string for the whole document.");
        if (pointer.Length == 0) return [];
        if (pointer[0] != '/') throw new FormatException("A JSON Pointer must be empty or start with a slash, for example /order/id.");
        for (var i = pointer.IndexOf('~'); i >= 0; i = pointer.IndexOf('~', i + 1))
            if (i + 1 == pointer.Length || pointer[i + 1] is not ('0' or '1'))
                throw new FormatException("Write ~ as ~0 and / as ~1 inside a name of a JSON Pointer.");
        // Unescape ~1 first. The other order would turn ~01 into a slash.
        return Array.ConvertAll(pointer[1..].Split('/'), name => name.Replace("~1", "/").Replace("~0", "~"));
    }

    /// <summary>Parses an activity input.</summary>
    internal static string[] Read(string? pointer, string name)
    {
        try { return Parse(pointer); }
        catch (FormatException error) { throw new ArgumentException($"{name} is invalid. {error.Message}", name); }
    }

    internal static string Format(IEnumerable<string> path) =>
        string.Concat(path.Select(name => "/" + name.Replace("~", "~0").Replace("/", "~1")));

    /// <summary>Finds a value, or null if a name or array position does not exist.</summary>
    internal static JToken? Find(JToken root, IEnumerable<string> path)
    {
        JToken? current = root;
        foreach (var name in path)
        {
            current = current switch
            {
                JObject map => map.Property(name)?.Value,
                JArray list when TryIndex(name, out var index) && index < list.Count => list[index],
                _ => null
            };
            if (current is null) return null;
        }
        return current;
    }

    // Only digits without a leading zero are a position. The bound keeps the conversion inside Int32.
    internal static bool TryIndex(string name, out int index)
    {
        index = 0;
        return name.Length > 0 && name.All(digit => digit is >= '0' and <= '9') && (name.Length == 1 || name[0] != '0') &&
            int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }
}
