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
    // A line can be as long as the file, so no part of it is tried twice. https://... is no pair.
    private static readonly Regex Assignment = new(
        @"\A(?>-\s+|export\s+)?[""']?(?<name>[\w.-]{2,64})[""']?(?>\s*)(?:=|:(?!//))(?>\s*)(?<value>\S.*)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // A YAML key whose value starts on the next line, plain or as a block after "|" or ">".
    private static readonly Regex YamlKey = new(
        @"\A(?<indent>(?>\s*)(?>(?:-\s+)*))[""']?(?<name>[\w.-]{2,64})[""']?(?>\s*):(?>\s*)(?>(?:[!&]\S*\s+)*)(?<block>[|>][-+0-9]{0,2})?(?>\s*)(?:#.*)?\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // In braces a name can be one letter, and a quoted name can have any character.
    private const string Name = @"(?:""(?<name>[^""]{1,64})""|'(?<name>[^']{1,64})'|(?<name>[\w.-]{1,64}))(?>\s*)";

    // The start of { ... } or [ ... ], alone, in a list or behind a name. YAML allows a tag or an anchor in between.
    private static readonly Regex Braces = new(
        @"\A(?>(?:-\s+)*)(?>(?:export\s+)?)(?:" + Name + @"[:=](?>\s*))?(?>(?:[!&]\S*\s+)*)[\[{]",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // One pair in braces. A list holds values such as C:\Data or https://..., so a pair in it needs ": ".
    private static readonly Regex Pair = new(@"\A" + Name + @"[:=](?>\s*)(?<value>\S.*)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ListPair = new(@"\A" + Name + @"(?:(?<=[""']\s*):|:(?=\s))(?>\s*)(?<value>\S.*)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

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
        ReadLines(text, extension is ".yaml" or ".yml" ? names : null, extension is not (".ini" or ".properties"), entries);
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

    // yaml finds the credential names of a YAML file and is null for any other format. Comments can
    // follow a value in YAML, TOML and .env files, and braces can hold several values. In the older
    // formats all of this belongs to the value.
    private static void ReadLines(string text, SecretScanner? yaml, bool comments, List<FileEntry> entries)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
            if (yaml is null || !ReadYamlText(lines, ref i, yaml, entries))
                ReadLine(lines, i, comments, entries);
    }

    private static void ReadLine(string[] lines, int index, bool comments, List<FileEntry> entries)
    {
        string line = lines[index].Trim();
        if (line.Length == 0)
            return;
        // A private key spans lines.
        if (line.Contains("-----BEGIN ", StringComparison.Ordinal))
            entries.Add(new($"line {index + 1}", null, string.Join('\n', lines, index, Math.Min(100, lines.Length - index))));
        else if (comments && ReadBraces(line, $"line {index + 1}", entries))
            return;
        else if (Assignment.Match(line) is { Success: true } match)
        {
            string name = match.Groups["name"].Value, value = match.Groups["value"].Value;
            if (comments && Comment(value) is >= 0 and var comment)
            {
                entries.Add(new(name, null, value[comment..]));
                value = value[..comment].TrimEnd();
            }
            entries.Add(new(name, name, value.TrimEnd(',').Trim('"', '\'')));
        }
        else
            entries.Add(new($"line {index + 1}", null, line));
    }

    // Reads { user: robot, password: Tulip } in YAML, { user = "robot" } in TOML and JSON on one line. Each pair gets
    // an entry of its own, and the name in front of a list names its values. A quoted value that goes on in
    // the next line leaves the whole line to the caller. name is the key around the text, if it has one.
    private static bool ReadBraces(string line, string location, List<FileEntry> entries, string? name = null)
    {
        if (!Braces.IsMatch(line))
            return false;
        int count = entries.Count, start = 0;
        var outer = new Stack<(bool List, string? Name)>();
        (bool List, string? Name) inside = (false, name);
        char previous = '\0';
        for (int i = 0; i <= line.Length; i++)
        {
            char c = i < line.Length ? line[i] : '\0';
            bool comment = c == '#' && i > 0 && char.IsWhiteSpace(line[i - 1]);
            // Inside a word, as in it's, the sign is no quotation mark.
            if (c is '"' or '\'' && previous is '\0' or ':' or '=')
            {
                int end = QuoteEnd(line, i);
                if (end < 0)
                {
                    entries.RemoveRange(count, entries.Count - count);
                    return false;
                }
                (i, previous) = (end - 1, c);
            }
            else if (c is '{' or '[' or '}' or ']' or ',' or '\0' || comment)
            {
                string part = line[start..i].Trim();
                if (c is '{' or '[')
                {
                    outer.Push(inside);
                    inside = (c == '[', c == '{' ? null : Braces.Match(part + " [").Groups["name"] is { Success: true } list ? list.Value : inside.Name);
                }
                else if ((inside.List ? ListPair : Pair).Match(part) is { Success: true } pair)
                    entries.Add(new(pair.Groups["name"].Value, pair.Groups["name"].Value, pair.Groups["value"].Value.Trim('"', '\'')));
                else if (part.Length > 0)
                    entries.Add(new(inside.Name ?? location, inside.Name, part.Trim('"', '\'')));
                if (c is '}' or ']' && outer.TryPop(out var around))
                    inside = around;
                (start, previous) = (i + 1, '\0');
                if (comment)
                {
                    entries.Add(new(location, null, line[i..]));
                    break;
                }
            }
            else if (!char.IsWhiteSpace(c))
                previous = c;
        }
        return true;
    }

    // Reads the indented text below a credential name as its value and moves to the last line of it.
    // A block under any other key can be a script, and its lines say more one by one. Lines with
    // names of their own stay separate too, because they are nested keys or an embedded file.
    private static bool ReadYamlText(string[] lines, ref int index, SecretScanner names, List<FileEntry> entries)
    {
        if (YamlKey.Match(lines[index]) is not { Success: true } key || !names.IsCredentialName(key.Groups["name"].Value))
            return false;
        bool block = key.Groups["block"].Success;
        var text = new List<string>();
        var comments = new List<int> { index };
        int last = index;
        for (int i = index + 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            // "#" is part of a block and starts a comment anywhere else.
            if (!block && Comment(line) is >= 0 and var comment)
            {
                comments.Add(i);
                line = line[..comment].TrimEnd();
            }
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
        if (block || !ReadBraces(string.Join(' ', text), name, entries, name))
            entries.Add(new(name, name, string.Join('\n', text).Trim('"', '\'')));
        // An old credential can still stand in a comment. Later lines are read after this value.
        foreach (int i in comments)
            if (i <= last && lines[i].IndexOf('#') is >= 0 and var start)
                entries.Add(new($"line {i + 1}", null, lines[i][start..].TrimEnd()));
        index = last;
        return true;
    }

    // Start of the comment behind a value, or -1. A quoted value can contain the sign.
    private static int Comment(string value)
    {
        int from = value.Length > 0 && value[0] is '"' or '\'' ? Math.Max(0, QuoteEnd(value, 0)) : 0;
        for (int i = value.IndexOf('#', from); i >= 0; i = value.IndexOf('#', i + 1))
            if (i == 0 || char.IsWhiteSpace(value[i - 1]))
                return i;
        return -1;
    }

    // Position behind the closing quotation mark, or -1. A backslash escapes the next character in "...", and ''
    // is an apostrophe in '...'.
    private static int QuoteEnd(string text, int start)
    {
        char quote = text[start];
        for (int i = start + 1; i < text.Length; i++)
            if (quote == '"' && text[i] == '\\' || quote == '\'' && text[i] == quote && i + 1 < text.Length && text[i + 1] == quote)
                i++;
            else if (text[i] == quote)
                return i + 1;
        return -1;
    }
}
