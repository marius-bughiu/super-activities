using System.Text.Json;

namespace Super.Shared;

internal static class SettingList
{
    /// <summary>
    /// A list as typed in Studio: a JSON array of strings, or entries split at commas, semicolons, tabs and line
    /// breaks, with quotes around an entry dropped. Type names aren't split inside square brackets, which hold a
    /// generic type's arguments: <c>Ns.Envelope`1[[System.String, System.Private.CoreLib, ...]]</c> stays one
    /// entry. Names have no brackets, so stray ones are dropped too.
    /// </summary>
    internal static IReadOnlyList<string> Split(string text, bool typeNames)
    {
        var items = new List<string>();
        string trimmed = text.Trim();
        if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
        {
            try
            {
                if (JsonSerializer.Deserialize<string?[]>(trimmed) is { } array)
                {
                    foreach (var entry in array)
                    {
                        Add(entry ?? string.Empty);
                    }
                    return items;
                }
            }
            catch (JsonException)
            {
                // Not a JSON array: split as text, below.
            }
        }

        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '[' && typeNames)
            {
                depth++;
            }
            else if (c == ']' && typeNames)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && c is ',' or ';' or '\t' or '\n' or '\r')
            {
                Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }
        Add(text.Substring(start));
        return items;

        void Add(string item)
        {
            item = item.Trim().Trim('"', '\'').Trim();
            if (!typeNames)
            {
                item = item.Trim('[', ']', '"', '\'').Trim();
            }
            if (item.Length > 0)
            {
                items.Add(item);
            }
        }
    }
}
