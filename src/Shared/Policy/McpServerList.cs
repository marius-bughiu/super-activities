using System.Text.Json;

namespace Super.Shared;

/// <summary>One server of the list. It has an address or a program.</summary>
internal sealed record McpServerEntry(string? Url, string? Command, string[] Arguments, string[] Variables, string[] Tools)
{
    /// <summary>The names of programs and variables have the same case rules as the operating system.</summary>
    internal static readonly StringComparer Names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>A last argument "*" permits any further arguments.</summary>
    internal bool Open => Arguments.LastOrDefault() == "*";
    internal string[] Fixed => Open ? Arguments[..^1] : Arguments;
}

/// <summary>
/// The format of Super.Mcp.AllowedServers. The MCP package decides with it, and a policy narrows it. Both use this one
/// reader, so that a policy can never repair an entry that the package refuses.
/// </summary>
internal static class McpServerList
{
    // Real lists need a few hundred. A mistake in one of them must not keep the run busy.
    private const long MaxComparisons = 4_000_000;

    /// <exception cref="FormatException">The text is not a valid list.</exception>
    internal static IReadOnlyList<McpServerEntry> Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            return Read(document.RootElement);
        }
        // A parser message can repeat the text.
        catch (JsonException) { throw new FormatException(); }
    }

    private static IReadOnlyList<McpServerEntry> Read(JsonElement list)
    {
        try
        {
            var entries = new List<McpServerEntry>();
            foreach (var server in Only(list, "servers").GetProperty("servers").EnumerateArray())
            {
                Only(server, "url", "command", "arguments", "variables", "tools");
                string? url = Text(server, "url"), command = Text(server, "command");
                string[] arguments = Texts(server, "arguments"), variables = Texts(server, "variables");
                if (url != null && !Uri.TryCreate(url, UriKind.Absolute, out _)) throw new FormatException();
                if (url == null == (command == null) || url != null && arguments.Length + variables.Length > 0) throw new FormatException();
                entries.Add(new(url, command, arguments, variables, Texts(server, "tools")));
            }
            return entries;
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { throw new FormatException(); }
    }

    internal static bool IsValid(JsonElement list)
    {
        try { Read(list); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>
    /// What both lists allow. A server, a variable or a tool that one of them leaves out is not allowed, so a project
    /// without a list still allows nothing. Two lists that are too long for a comparison allow nothing either.
    /// </summary>
    internal static PolicyResult Narrow(JsonElement rule, string? current)
    {
        if (string.IsNullOrWhiteSpace(current)) return new(current, false);
        IReadOnlyList<McpServerEntry> own;
        // The package rejects such a list and allows nothing.
        try { own = Read(current); }
        catch (FormatException) { return new(current, false); }
        var rules = Merge(Read(rule)).ToLookup(Address);
        var result = new List<McpServerEntry>();
        bool narrower = false;
        long comparisons = 0;
        foreach (var entry in Merge(own))
        {
            var others = rules[Address(entry)].ToArray();
            comparisons += others.Sum(other => 1 + (long)entry.Tools.Length * other.Tools.Length);
            if (comparisons > MaxComparisons) return new(Write([]), true);
            var kept = others.Select(other => Both(entry, other)).OfType<McpServerEntry>().ToArray();
            var whole = kept.Where(item => item.Arguments.SequenceEqual(entry.Arguments) &&
                !entry.Variables.Except(item.Variables, McpServerEntry.Names).Any()).ToArray();
            narrower |= whole.Length == 0 || entry.Tools.Except(whole.SelectMany(static item => item.Tools)).Any();
            result.AddRange(kept);
        }
        return narrower ? new(Write(result), true) : new(current, false);
    }

    private static string Address(McpServerEntry entry) => entry.Url == null ? "" : new Uri(entry.Url).AbsoluteUri;

    // Several entries for the same connection allow the tools of all of them.
    private static McpServerEntry[] Merge(IReadOnlyList<McpServerEntry> list) => [.. list
        .GroupBy(static entry => entry.Url != null ? Address(entry) : JsonSerializer.Serialize(new { entry.Command, entry.Arguments, entry.Variables }))
        .Select(static same => same.First() with { Tools = [.. same.SelectMany(static entry => entry.Tools).Distinct()] })];

    // The two entries have the same address or none. They permit a connection or a tool together exactly if the result does.
    private static McpServerEntry? Both(McpServerEntry own, McpServerEntry other)
    {
        string[] tools = [.. own.Tools.SelectMany(tool => other.Tools.Select(name => Both(tool, name))).OfType<string>().Distinct()];
        if (own.Url != null) return own with { Tools = tools };
        if (!McpServerEntry.Names.Equals(own.Command, other.Command)) return null;
        var (longer, shorter) = own.Fixed.Length >= other.Fixed.Length ? (own, other) : (other, own);
        bool same = longer.Fixed.Length == shorter.Fixed.Length;
        if (!same && !shorter.Open || !longer.Fixed.Take(shorter.Fixed.Length).SequenceEqual(shorter.Fixed)) return null;
        return own with
        {
            Arguments = same && !shorter.Open ? shorter.Arguments : longer.Arguments,
            Variables = [.. own.Variables.Intersect(other.Variables, McpServerEntry.Names)], Tools = tools
        };
    }

    private static string? Both(string own, string other)
    {
        if (!own.EndsWith('*')) return Allows(other, own) ? own : null;
        if (!other.EndsWith('*')) return Allows(own, other) ? other : null;
        // Two beginnings have something in common only if one of them continues the other.
        var (longer, shorter) = own.Length >= other.Length ? (own, other) : (other, own);
        return Allows(shorter, longer[..^1]) ? longer : null;
    }

    /// <summary>Whether the name in a list covers this tool. A last "*" stands for any end.</summary>
    internal static bool Allows(string name, string tool) =>
        name.EndsWith('*') ? tool.StartsWith(name[..^1], StringComparison.Ordinal) : name == tool;

    private static string Write(List<McpServerEntry> entries) => JsonSerializer.Serialize(new
    {
        servers = entries.Select(static entry => entry.Url != null
            ? (object)new { url = entry.Url, tools = entry.Tools }
            : new { command = entry.Command, arguments = entry.Arguments, variables = entry.Variables, tools = entry.Tools })
    });

    private static JsonElement Only(JsonElement body, params string[] names) =>
        body.EnumerateObject().All(item => names.Contains(item.Name)) ? body : throw new FormatException();

    private static string? Text(JsonElement body, string name) =>
        !body.TryGetProperty(name, out var value) ? null : value.GetString() is { Length: > 0 } text ? text : throw new FormatException();

    private static string[] Texts(JsonElement body, string name) => !body.TryGetProperty(name, out var value) ? []
        : value.EnumerateArray().Select(item => item.GetString() ?? throw new FormatException()).ToArray();
}
