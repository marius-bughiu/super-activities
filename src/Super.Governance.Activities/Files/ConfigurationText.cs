using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Super.Shared;

namespace Super.Governance.Activities;

// Location is the key path, cell or line that finds the value again. Name is what the file calls it.
internal readonly record struct FileEntry(string Location, string? Name, string Value);

// Lists the values of a text file with their names. A damaged JSON or XML file can still hold a
// password, so it is read line by line like the simple formats.
internal static class ConfigurationText
{
    // A line can be as long as the file, so no part of it is tried twice.
    private static readonly Regex Assignment = new(
        @"\A(?>-\s+|export\s+)?[""']?(?<name>[\w.-]{2,64})[""']?(?>\s*)[:=](?>\s*)(?<value>\S.*)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // A YAML key whose value starts on the next line, plain or as a block after "|" or ">".
    private static readonly Regex YamlKey = new(
        @"\A(?<indent>(?>\s*)(?>(?:-\s+)*))[""']?(?<name>[\w.-]{2,64})[""']?(?>\s*):(?>\s*)(?>(?:[!&]\S*\s+)*)(?<block>[|>][-+0-9]{0,2})?(?>\s*)(?:#.*)?\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static List<FileEntry> Read(string fileName, string text)
    {
        var entries = new List<FileEntry>();
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        try
        {
            switch (extension)
            {
                case ".json":
                    using (var document = JsonDocument.Parse(text, ManifestEntries.Options))
                        ReadJson(document.RootElement, "", null, entries);
                    return entries;
                case ".xml" or ".config" or ".settings":
                    ReadXml(text, entries);
                    return entries;
            }
        }
        catch (Exception error) when (error is JsonException or XmlException or InvalidOperationException)
        {
            entries.Clear();
        }
        ReadLines(text, extension is ".yaml" or ".yml", entries);
        return entries;
    }

    private static void ReadJson(JsonElement element, string path, string? name, List<FileEntry> entries)
    {
        if (element.ValueKind == JsonValueKind.String)
            entries.Add(new(path, name, element.GetString()!));
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (var item in element.EnumerateArray())
                ReadJson(item, $"{path}[{index++}]", name, entries);
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            // { "name": "ApiToken", "value": "..." } names the value in the property next to it,
            // and { "apiToken": { "value": "..." } } in the property around it.
            var properties = element.EnumerateObject().ToArray();
            string? label = properties.FirstOrDefault(property => property.Value.ValueKind == JsonValueKind.String
                && property.Name.ToLowerInvariant() is "name" or "key").Value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
            foreach (var property in properties)
                ReadJson(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}",
                    property.Name.Equals("value", StringComparison.OrdinalIgnoreCase) ? label ?? name ?? property.Name : property.Name, entries);
        }
    }

    private static void ReadXml(string text, List<FileEntry> entries)
    {
        using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var names = new Stack<string>();
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element)
            {
                // <add key="ApiToken" value="..." /> and <setting name="ApiToken"><value>...
                string? label = reader.GetAttribute("key") ?? reader.GetAttribute("name");
                string element = reader.LocalName;
                bool empty = reader.IsEmptyElement;
                while (reader.MoveToNextAttribute())
                    Add(reader.LocalName == "value" ? label ?? element : reader.LocalName, reader.Value);
                if (!empty)
                    names.Push(label ?? (element == "value" && names.TryPeek(out string? parent) ? parent : element));
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
                names.Pop();
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                Add(names.Peek(), reader.Value);

        void Add(string name, string value) => entries.Add(new(name, name, value));
    }

    private static void ReadLines(string text, bool yaml, List<FileEntry> entries)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || yaml && ReadYamlText(lines, ref i, entries))
                continue;
            // A private key spans lines.
            if (line.Contains("-----BEGIN ", StringComparison.Ordinal))
                entries.Add(new($"line {i + 1}", null, string.Join('\n', lines, i, Math.Min(100, lines.Length - i))));
            else if (Assignment.Match(line) is { Success: true } match)
                entries.Add(new(match.Groups["name"].Value, match.Groups["name"].Value, match.Groups["value"].Value.TrimEnd(',').Trim('"', '\'')));
            else
                entries.Add(new($"line {i + 1}", null, line));
        }
    }

    // Reads the indented text below a key as its value and moves to the last line of it. Lines with
    // names of their own stay separate, because they are nested keys or an embedded file.
    private static bool ReadYamlText(string[] lines, ref int index, List<FileEntry> entries)
    {
        if (YamlKey.Match(lines[index]) is not { Success: true } key)
            return false;
        bool block = key.Groups["block"].Success;
        var text = new List<string>();
        int last = index;
        for (int i = index + 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0)
                continue;
            if (lines[i].Length - lines[i].TrimStart().Length <= key.Groups["indent"].Length)
                break;
            // One line without spaces, such as Tulip=River, is a value that only looks like a pair.
            if (YamlKey.IsMatch(lines[i]) || !block && line.StartsWith("- ", StringComparison.Ordinal)
                || Assignment.IsMatch(line) && (text.Count > 0 || line.Any(char.IsWhiteSpace))
                || text.Count == 1 && Assignment.IsMatch(text[0]))
                return false;
            text.Add(line);
            last = i;
        }
        if (text.Count == 0)
            return false;
        string name = key.Groups["name"].Value;
        entries.Add(new(name, name, string.Join('\n', text).Trim('"', '\'')));
        index = last;
        return true;
    }
}
