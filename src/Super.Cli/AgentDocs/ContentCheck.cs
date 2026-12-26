using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Super.Cli.Dependencies;

namespace Super.Cli.AgentDocs;

internal enum FileKind { Text, Script, Picture, Binary, NotRead }

internal sealed record FileResult(AgentSource Source, string Path, long Size, string? Sha256, FileKind Kind);

// Detail: Words of this tool, the code of a character or the name of a host. Never other text of the file.
// Quotes: The lines for --show-text from this one on, already cut and with codes for hidden characters. No other output contains them.
internal sealed record AgentFinding(AgentRule Rule, Severity Severity, FileResult File, int Line, string Detail, IReadOnlyList<string> Quotes)
{
    internal AcceptedFinding? Accepted { get; init; }
}

/// <summary>Checks the files that an agent can read.</summary>
// reviewed: Whether the policy accepts a file that cannot be read as text, by the name of its source, its path and its hash
internal sealed partial class ContentCheck(AgentDocsPolicy policy, Func<string, string, string, bool> reviewed, CancellationToken token)
{
    // A file with more of the same kind needs a reader anyway.
    private const int MaxPerRule = 50;
    private const int MaxFindings = 20_000;
    private const int MaxQuotes = 25;

    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    // For every file of the report
    internal ReadBudget Budget { get; } = new();
    internal List<FileResult> Files { get; } = [];
    internal List<AgentFinding> Findings { get; } = [];
    internal HashSet<NotChecked> Gaps { get; } = [];

    internal void Gap(string source, string reason, bool blocks = true) => Gaps.Add(new("content", source, reason, blocks));

    internal void Add(AgentSource source, AgentFile file)
    {
        token.ThrowIfCancellationRequested();
        bool skill = source.Package == null;
        string? hash = file.Content == null ? null : Convert.ToHexStringLower(SHA256.HashData(file.Content));
        bool read = file.Content != null;
        string? text = read ? Decode(file.Content!) : null;
        // The name and the first bytes are enough for a script, so a large one is a finding too.
        var kind = IsScript(file.Path, file.Content ?? file.Start ?? []) ? FileKind.Script : !read ? FileKind.NotRead : text != null ? FileKind.Text
            : IsPicture(file.Path, file.Content!) ? FileKind.Picture : FileKind.Binary;
        var result = new FileResult(source, file.Path, file.Size, hash, kind);
        Files.Add(result);

        var counts = new Dictionary<AgentRule, int>();
        var lines = text == null ? [] : LineBreak().Split(text);
        int[] starts = text == null ? [] : [0, .. LineBreak().Matches(text).Select(match => match.Index + match.Length)];
        CheckName();
        if (kind == FileKind.Script) Report(AgentRule.Script, 1, "The file is a script or a program.");
        // The reader has one gap for all files that are beyond the budget.
        if (!read && !file.Skipped) Gap(AgentDocsWriter.File(source, file.Path), $"A file is larger than {AgentSource.MaxFileBytes / 1024 / 1024} MiB or damaged. It was not checked.");
        // An agent has tools for documents and archives, and one wrong byte turns a text into something else.
        else if (kind == FileKind.Binary)
        {
            bool accepted = reviewed(source.Name, file.Path, hash!);
            Gap(AgentDocsWriter.File(source, file.Path), accepted ? "The file is no text. The policy accepts it." : "The file is no text. Its content was not checked.", blocks: !accepted);
        }
        else if (text != null) CheckText(text);

        void CheckName()
        {
            // The name is text that an agent reads as well.
            string words = NameSeparators().Replace(file.Path, " ");
            if (AgentText.Matches(words, skill)) Report(AgentRule.Instructions, 1, "The name of the file is aimed at an agent.");
            if (HiddenText.Characters(file.Path) is { Length: > 0 } hidden) Report(AgentRule.HiddenText, 1, $"The name of the file has {string.Join(", ", hidden.Take(8))}.");
            if (!skill && IsAgentFile(file.Path)) Report(AgentRule.AgentFile, 1, "Agents can load a file with this name or folder on their own.");
            if (Configurations.Contains(Path.GetFileName(file.Path))) Report(AgentRule.Permission, 1, "The file can set up hooks, commands or servers for an agent.");
        }

        // The line and the column of a place in the text, both from 0
        (int Line, int Column) At(int index)
        {
            int at = Array.BinarySearch(starts, index), line = at >= 0 ? at : ~at - 1;
            return (line, index - starts[line]);
        }

        void CheckText(string text)
        {
            try
            {
                // A long line can have several findings, so that --show-text shows each of them.
                var shown = (Line: -1, End: 0);
                foreach (var (start, end) in AgentText.Find(text, skill, () => Gap(AgentDocsWriter.File(source, file.Path), "A part of the file took too long to check.")))
                {
                    var (line, column) = At(start);
                    if (line == shown.Line && Math.Min(end - starts[line], lines[line].Length) <= shown.End) continue;
                    shown = (line, AgentDocsDiff.Shown(lines[line], column));
                    Report(AgentRule.Instructions, line + 1, "The text is aimed at an agent.", column, At(end - 1).Line + 1);
                }
                for (int i = 0; i < lines.Length; i++)
                {
                    var hidden = HiddenText.Find(lines[i]);
                    for (int first = 0, next; first < hidden.Count; first = next)
                    {
                        int end = AgentDocsDiff.Shown(lines[i], hidden[first].At);
                        for (next = first + 1; next < hidden.Count && hidden[next].At < end;) next++;
                        string[] codes = HiddenText.Codes(hidden.GetRange(first, next - first).Select(character => character.Value));
                        Report(AgentRule.HiddenText, i + 1, $"The line has {string.Join(", ", codes.Take(8))}{(codes.Length > 8 ? " and more" : "")}.", hidden[first].At);
                    }
                }
                foreach (var (index, decoded) in HiddenText.Encoded(text))
                {
                    var (line, column) = At(index);
                    Report(AgentRule.EncodedText, line + 1, decoded == null ? "A long encoded block cannot be read as text." : "An encoded block has readable text.", column);
                    if (decoded != null && AgentText.Matches(decoded, skill)) Report(AgentRule.Instructions, line + 1, "The encoded text is aimed at an agent.", column);
                }
                var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var link in Links().EnumerateMatches(text))
                    if (Host(text.Substring(link.Index, link.Length)) is { } host && hosts.Add(host) && !Policy.MatchesAny(policy.ApprovedHosts, host))
                        Report(AgentRule.Link, At(link.Index).Line + 1, host.Length == 0 ? "Links to a host that is filled in later." : $"Links to {AgentDocsWriter.Name(host)}.", At(link.Index).Column);
                if (Path.GetExtension(file.Path).ToLowerInvariant() is ".md" or ".mdc" or ".markdown") CheckSkill();
            }
            catch (RegexMatchTimeoutException) { Gap(AgentDocsWriter.File(source, file.Path), "A part of the file took too long to check."); }
        }

        // https://agentskills.io/specification and https://code.claude.com/docs/en/skills
        void CheckSkill()
        {
            int body = 0;
            if (lines[0].TrimEnd() == "---")
                for (body = 1; body < lines.Length && lines[body].TrimEnd() is not ("---" or "..."); body++)
                    if (Setting().Match(lines[body]) is { Success: true } setting)
                        Report(AgentRule.Permission, body + 1, setting.Groups[1].Value.StartsWith('h') ? "Defines hooks, which run commands without a question." : "Permits tools without a question.", setting.Index);
            for (int i = Math.Min(body, lines.Length); i < lines.Length; i++)
            {
                int shown = 0;
                foreach (var command in Injected().EnumerateMatches(lines[i]))
                {
                    if (command.Index + command.Length <= shown) continue;
                    shown = AgentDocsDiff.Shown(lines[i], command.Index);
                    Report(AgentRule.Permission, i + 1, "Runs a command when an agent loads the file.", command.Index);
                }
            }
        }

        // column: The place in the line that a reader has to see. last: The last line of a text over several lines
        void Report(AgentRule rule, int line, string detail, int column = 0, int last = 0)
        {
            var severity = rule.Severity(policy);
            int count = counts[rule] = counts.GetValueOrDefault(rule) + 1;
            if (severity == Severity.Off || count > MaxPerRule + 1) return;
            if (Findings.Count == MaxFindings)
            {
                Gap(source.Label, $"The report has {MaxFindings} findings. The rest is not listed.");
                return;
            }
            string[] quotes = [.. lines.Skip(line - 1).Take(Math.Clamp(last - line + 1, 1, MaxQuotes)).Select((text, i) => AgentDocsDiff.Quote(text, i == 0 ? column : 0))];
            Findings.Add(new(rule, severity, result, line, count > MaxPerRule ? "The file has more findings of this kind from here on." : detail, quotes));
        }
    }

    /// <summary>Text in UTF-8, UTF-16 with a byte order mark or an old 8-bit encoding. Null for anything else.</summary>
    internal static string? Decode(byte[] content)
    {
        try { return SourceFile.Decode("", content).Text; }
        catch (InvalidDataException) { return null; }
        catch (DecoderFallbackException)
        {
            // An old editor writes one byte for each letter. A picture or a program has many control characters.
            return content.Any(value => value < 9 || value is > 13 and < 32 and not 27) ? null : Encoding.Latin1.GetString(content);
        }
    }

    private static readonly HashSet<string> Pictures = new([".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico"], StringComparer.OrdinalIgnoreCase);

    // The first bytes of the same kinds. Another file with such a name can still have text for an agent.
    private static readonly byte[][] PictureStarts = [[0x89, (byte)'P', (byte)'N', (byte)'G'], [0xFF, 0xD8, 0xFF], [.. "GIF8"u8], [.. "RIFF"u8], [.. "BM"u8], [0, 0, 1, 0]];

    private static bool IsPicture(string path, byte[] content) =>
        Pictures.Contains(Path.GetExtension(path)) && PictureStarts.Any(start => content.AsSpan().StartsWith(start));

    private static readonly HashSet<string> Scripts = new([".ahk", ".app", ".applescript", ".bash", ".bat", ".cjs", ".cmd", ".com", ".command", ".cpl", ".csx",
        ".dll", ".dylib", ".exe", ".fish", ".hta", ".jar", ".js", ".jse", ".lnk", ".lua", ".mjs", ".msi", ".php", ".pl", ".ps1", ".psd1", ".psm1", ".py", ".pyw",
        ".rb", ".reg", ".scr", ".sh", ".so", ".ts", ".vbe", ".vbs", ".wsf", ".wsh", ".zsh"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Configurations = new(["hooks.json", ".mcp.json", "plugin.json"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AgentFiles = new(["AGENTS.md", "AGENTS.override.md", "CLAUDE.md", "CLAUDE.local.md", "GEMINI.md", "SKILL.md",
        "copilot-instructions.md", ".cursorrules", ".windsurfrules", ".clinerules"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AgentFolders = new([".agents", ".autopilot", ".claude", ".clinerules", ".codex", ".cursor", ".devin", ".gemini",
        ".github", ".kiro", ".opencode", ".windsurf"], StringComparer.OrdinalIgnoreCase);

    internal static bool IsAgentFile(string path)
    {
        var parts = path.Split('/');
        return AgentFiles.Contains(parts[^1]) || parts[..^1].Any(AgentFolders.Contains) || parts[^1].EndsWith(".mdc", StringComparison.OrdinalIgnoreCase)
            || parts[^1].EndsWith(".instructions.md", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsScript(string path, byte[] content) => Scripts.Contains(Path.GetExtension(path))
        || content.AsSpan().StartsWith("#!"u8) || content.AsSpan().StartsWith("MZ"u8) && content.Contains((byte)0) || content.AsSpan().StartsWith("\x7f"u8) && content.AsSpan(1).StartsWith("ELF"u8)
        || content.Length > 3 && BitConverter.ToUInt32(content) is 0xFEEDFACE or 0xFEEDFACF or 0xCFFAEDFE or 0xCEFAEDFE or 0xBEBAFECA;

    /// <summary>The host of a link, empty for a placeholder, or null for this computer and for names that are reserved for examples.</summary>
    internal static string? Host(string link)
    {
        if (link.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) link = "http://" + link;
        else if (link.StartsWith("//", StringComparison.Ordinal)) link = "http:" + link;
        link = link.TrimEnd('.', ',', ';', ':', '!', '*', '_');
        // A user name in front of the host can look like another host.
        if (!Uri.TryCreate(link, UriKind.Absolute, out var address) || address.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic) return "";
        string host;
        try { host = address.IdnHost.TrimEnd('.').ToLowerInvariant(); }
        // The name has a character that no host can have, such as the dots of a shortened address.
        catch (UriFormatException) { return ""; }
        if (address.IsLoopback || host.Length == 0) return null;
        // https://www.rfc-editor.org/rfc/rfc2606 and https://www.rfc-editor.org/rfc/rfc6761
        string[] labels = host.Split('.');
        return labels[^1] is "test" or "example" or "invalid" or "localhost" || labels.Length > 1 && labels[^2] == "example" && labels[^1] is "com" or "net" or "org" ? null : host;
    }

    [GeneratedRegex(@"\r\n|\r|\n", RegexOptions.CultureInvariant)]
    private static partial Regex LineBreak();

    // Only an IPv6 address has brackets.
    // The namespace of an XML document has the form of an address, but nobody opens it.
    [GeneratedRegex(@"(?<!\bxmlns(?::[\w.-]+)?\s*=\s*[""'])(?:\b(?:https?|ftp|wss?)://|(?<=\]\(\s*<?|(?:href|src)\s*=\s*[""']?)//|(?<![\w./@-])www\.)(?:[^\s/\\""'<>()\[\]`|?#]*@)?(?:\[[0-9a-f]{0,4}:[^\s/\[\]]{1,100}\]|[^\s/\\""'<>()\[\]`|?#]+)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 5000)]
    private static partial Regex Links();

    [GeneratedRegex(@"[-_./\s]+", RegexOptions.CultureInvariant)]
    private static partial Regex NameSeparators();

    // YAML permits blanks in front of all names.
    [GeneratedRegex(@"(?:^|[{,])\s*[""']?(allowed-tools|hooks)[""']?\s*:(?!\s*(?:\[\s*\]|""""|''|null|~)\s*$)", RegexOptions.CultureInvariant)]
    private static partial Regex Setting();

    [GeneratedRegex(@"(?:^|\s)!`[^`]+`|^\s*(?:`{3,}|~{3,})\s*!", RegexOptions.CultureInvariant)]
    private static partial Regex Injected();
}
