using System.Text;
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
        @"\A(?>-\s+|export\s+)?[""']?(?<name>[\w.-]{2,64})[""']?(?>\s*)(?<sign>[=:])(?>\s*)(?<value>\S.*)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // A YAML key whose value starts on the next line, plain or as a block after "|" or ">".
    private static readonly Regex YamlKey = new(
        @"\A(?<indent>(?>\s*)(?>(?:-\s+)*))[""']?(?<name>[\w.-]{2,64})[""']?(?>\s*):(?>\s*)(?>(?:[!&]\S*(?:\s+|\z))*)(?<block>[|>][-+0-9]{0,2})?(?>\s*)(?:#.*)?\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // &orders "text" is the value of *orders in YAML.
    private static readonly Regex Anchor = new(
        @"&(?<=(?:\A|[\s,\[{])&)(?<name>[^\s,\[\]{}]{1,64})[ \t]+(?>(?:!\S*[ \t]+)?)" +
        @"(?<value>""(?>(?:[^""\\\r\n]|\\.)*)""|'(?>(?:[^'\r\n]|'')*)'|[^\s,\[\]{}#][^,\[\]{}#\r\n]*)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // A tag or an anchor in front of a quoted YAML value or without any value.
    private static readonly Regex Properties = new(@"\A(?>(?:[!&]\S*(?:\s+|\z))+)(?=[""']|\z)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static List<FileEntry> Read(string fileName, string text, SecretScanner names)
    {
        var entries = new List<FileEntry>();
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        try
        {
            switch (extension)
            {
                case ".json":
                    using (var document = JsonDocument.Parse(text, ManifestEntries.Options))
                        ReadJson(document.RootElement, "", null, names, entries);
                    ReadJsonComments(text, entries);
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
        ReadLines(text, names, extension is ".yaml" or ".yml", extension is not (".ini" or ".properties"), entries);
        return entries;
    }

    private static void ReadJson(JsonElement element, string path, string? name, SecretScanner names, List<FileEntry> entries)
    {
        if (element.ValueKind == JsonValueKind.String)
            entries.Add(new(path, name, element.GetString()!));
        // Load Configuration reads a number as text. Only its name can say that it is a password.
        else if (element.ValueKind == JsonValueKind.Number && names.IsCredentialName(name))
            entries.Add(new(path, name, element.GetRawText()));
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (var item in element.EnumerateArray())
                ReadJson(item, $"{path}[{index++}]", name, names, entries);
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
                    property.Name.Equals("value", StringComparison.OrdinalIgnoreCase) ? label ?? name ?? property.Name : property.Name, names, entries);
        }
    }

    // An old credential that somebody commented out still ships with the package.
    private static void ReadJsonComments(string text, List<FileEntry> entries)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Allow
        });
        int line = 1, counted = 0;
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.Comment)
            {
                for (; counted < reader.TokenStartIndex; counted++)
                    line += utf8[counted] == '\n' ? 1 : 0;
                AddText(reader.GetComment(), line, entries);
            }
    }

    // Text without a name of its own, line by line. A private key spans lines.
    private static void AddText(string text, int line, List<FileEntry> entries)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Trim() is { Length: > 0 } value)
                entries.Add(new($"line {line + i}", null, value.Contains("-----BEGIN ", StringComparison.Ordinal)
                    ? string.Join('\n', lines, i, Math.Min(100, lines.Length - i)) : value));
    }

    // Prose in a comment is often no XML.
    private static void ReadXmlComment(string text, int line, List<FileEntry> entries)
    {
        int count = entries.Count;
        try
        {
            ReadXml(text, entries, line);
        }
        catch (XmlException)
        {
            entries.RemoveRange(count, entries.Count - count);
            AddText(text, line, entries);
        }
    }

    // commentLine is where the text starts in the file, if it is the content of a comment.
    private static void ReadXml(string text, List<FileEntry> entries, int? commentLine = null)
    {
        using var reader = XmlReader.Create(new StringReader(text), new()
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            ConformanceLevel = commentLine is null ? ConformanceLevel.Document : ConformanceLevel.Fragment
        });
        int Line() => (commentLine ?? 1) + ((IXmlLineInfo)reader).LineNumber - 1;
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
            {
                if (names.TryPeek(out string? name))
                    Add(name, reader.Value);
                else
                    AddText(reader.Value, Line(), entries);
            }
            else if (reader.NodeType == XmlNodeType.Comment)
                ReadXmlComment(reader.Value, Line(), entries);

        void Add(string name, string value) => entries.Add(new(name, name, value));
    }

    // Comments can follow a value in YAML, TOML and .env files, and brackets can hold several values. In the older formats
    // all of this belongs to the value. anchors has the values of a YAML file and is null for any other format.
    private static void ReadLines(string text, SecretScanner names, bool yaml, bool comments, List<FileEntry> entries)
    {
        Dictionary<string, string>? anchors = yaml ? new(StringComparer.Ordinal) : null;
        if (anchors is not null)
            foreach (Match anchor in Anchor.Matches(text))
                anchors[anchor.Groups["name"].Value] = anchor.Groups["value"].Value.Trim().Trim('"', '\'');
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
            if (anchors is null || !ReadYamlText(lines, ref i, names, anchors, entries))
                ReadLine(lines, ref i, names, anchors, comments, entries);
    }

    private static void ReadLine(string[] lines, ref int index, SecretScanner names, Dictionary<string, string>? anchors, bool comments,
        List<FileEntry> entries)
    {
        string line = lines[index].Trim();
        if (line.Length == 0)
            return;
        // A private key spans lines.
        if (line.Contains("-----BEGIN ", StringComparison.Ordinal))
            entries.Add(new($"line {index + 1}", null, string.Join('\n', lines, index, Math.Min(100, lines.Length - index))));
        else if (comments && CollectionReader.Read(lines, ref index, names, anchors, entries))
            return;
        else if (Pair(line, names) is { } match)
        {
            string name = match.Groups["name"].Value, value = match.Groups["value"].Value;
            if (comments && Comment(value) is >= 0 and var comment)
            {
                entries.Add(new(name, null, value[comment..]));
                value = value[..comment].TrimEnd();
            }
            entries.Add(new(name, name, Scalar(value.TrimEnd(','), anchors)));
        }
        else
            entries.Add(new($"line {index + 1}", null, line));
    }

    // The name and the value of a line, or null. The part before "://" in an address is no name.
    private static Match? Pair(string line, SecretScanner names) => Assignment.Match(line) is { Success: true } match
        && !CollectionReader.IsAddress(line, match.Groups["sign"].Index, match.Groups["name"].Value, names) ? match : null;

    private static string Scalar(string value, Dictionary<string, string>? anchors) =>
        (anchors is null ? value : CollectionReader.Resolve(Properties.Replace(value, ""), anchors)).Trim('"', '\'');

    // Reads the indented text below a credential name as its value and moves to the last line of it.
    // A block under any other key can be a script, and its lines say more one by one. Lines with
    // names of their own stay separate too, because they are nested keys or an embedded file.
    private static bool ReadYamlText(string[] lines, ref int index, SecretScanner names, Dictionary<string, string> anchors, List<FileEntry> entries)
    {
        if (YamlKey.Match(lines[index]) is not { Success: true } key || !names.IsCredentialName(key.Groups["name"].Value))
            return false;
        string name = key.Groups["name"].Value;
        bool block = key.Groups["block"].Success;
        var text = new List<string>();
        var comments = new List<int> { index };
        int last = index;
        for (int i = index + 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            bool below = CollectionReader.Indent(lines[i]) > key.Groups["indent"].Length;
            if (!block && text.Count == 0 && below && CollectionReader.Read(lines, ref i, names, anchors, entries, name))
            {
                AddComments(index = i);
                return true;
            }
            // "#" is part of a block and starts a comment anywhere else.
            if (!block && Comment(line) is >= 0 and var comment)
            {
                comments.Add(i);
                line = line[..comment].TrimEnd();
            }
            if (line.Length == 0)
                continue;
            if (!below)
                break;
            // One line without spaces, such as Tulip=River, is a value that only looks like a pair.
            if (YamlKey.IsMatch(lines[i]) || !block && line.StartsWith("- ", StringComparison.Ordinal)
                || Pair(line, names) is not null && (text.Count > 0 || line.Any(char.IsWhiteSpace))
                || text.Count == 1 && Pair(text[0], names) is not null)
                return false;
            text.Add(line);
            last = i;
        }
        if (text.Count == 0)
            return false;
        string value = string.Join('\n', text);
        entries.Add(new(name, name, block ? value.Trim('"', '\'') : Scalar(value, anchors)));
        AddComments(index = last);
        return true;

        // An old credential can still stand in a comment. Later lines are read after this value.
        void AddComments(int through)
        {
            foreach (int i in comments)
                if (i <= through && lines[i].IndexOf('#') is >= 0 and var start)
                    entries.Add(new($"line {i + 1}", null, lines[i][start..].TrimEnd()));
        }
    }

    // Start of the comment behind a value, or -1. A quoted value can contain the sign.
    private static int Comment(string value)
    {
        int from = value.Length > 0 && value[0] is '"' or '\'' ? Math.Max(0, CollectionReader.QuoteEnd(value, value[0], 1)) : 0;
        for (int i = value.IndexOf('#', from); i >= 0; i = value.IndexOf('#', i + 1))
            if (i == 0 || char.IsWhiteSpace(value[i - 1]))
                return i;
        return -1;
    }
}
