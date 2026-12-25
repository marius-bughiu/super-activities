using System.Text.Json;

namespace Super.Mcp.Activities;

/// <summary>
/// What a scope is about to use, as its author wrote it. The label is a short name for messages and audit records and
/// never contains the URL or the arguments. Of the variables only the names count.
/// </summary>
internal sealed record McpTarget(string Label, Uri? Url = null, string? Command = null, IReadOnlyList<string>? Arguments = null,
    IReadOnlyList<string>? Variables = null);

/// <summary>
/// The servers and tools that a project may use. Every check goes through <see cref="Demand"/>, before a program starts
/// or a request leaves.
/// </summary>
/// <remarks>
/// Without a list nothing is allowed. A missing setting would otherwise pass for a decision, and a tool can do whatever
/// its server can. The first run then names the setting to fill in.
/// </remarks>
internal sealed class McpPolicy
{
    private const string Any = "*";

    private sealed record Entry(string? Url, string? Command, string[] Arguments, string[] Variables, string[] Tools);

    private readonly List<Entry> _entries = [];

    private McpPolicy() { }

    internal static string Validate(string? text)
    {
        // The value of an asset is not known in Studio.
        if (text?.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase) == true) return string.Empty;
        try { Read(text); return string.Empty; }
        catch (McpException error) { return error.Message; }
    }

    /// <summary>Reads the setting. A mistake in it allows nothing.</summary>
    internal static McpPolicy Read(string? text)
    {
        var policy = new McpPolicy();
        if (string.IsNullOrWhiteSpace(text)) return policy;
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            foreach (var server in Only(document.RootElement, "servers").GetProperty("servers").EnumerateArray())
            {
                Only(server, "url", "command", "arguments", "variables", "tools");
                string? url = Text(server, "url"), command = Text(server, "command");
                string[] arguments = Texts(server, "arguments"), variables = Texts(server, "variables");
                if (url != null && !Uri.TryCreate(url, UriKind.Absolute, out _)) throw new FormatException();
                if (url == null == (command == null) || url != null && arguments.Length + variables.Length > 0) throw new FormatException();
                policy._entries.Add(new(url, command, arguments, variables, Texts(server, "tools")));
            }
            return policy;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new McpException($"The setting \"Allowed servers and tools\" ({McpSettingKeys.AllowedServers}) is not valid. " +
                "Each entry needs \"url\" or \"command\" with \"arguments\" and \"variables\", and \"tools\" with a list of names.");
        }
    }

    /// <summary>
    /// The only decision about a server or one of its tools. Throws <see cref="McpNotAllowedException"/> if the project
    /// does not allow it.
    /// </summary>
    internal void Demand(McpTarget target, string? tool = null)
    {
        if (tool == null ? _entries.Any(entry => Matches(entry, target)) : Allows(target, tool)) return;
        var variables = _entries.Where(entry => IsSameServer(entry, target)).Select(entry => Unlisted(entry, target)).MinBy(names => names.Length);
        if (variables is { Length: > 0 })
            throw new McpNotAllowedException($"This project does not allow the MCP server '{target.Label}' with the environment variables " +
                $"{string.Join(", ", variables.Take(10).Select(Printable))}. Nothing was sent. Add their names to \"variables\" in " +
                $"Project Settings > MCP > Allowed servers and tools ({McpSettingKeys.AllowedServers}).");
        string subject = tool == null ? $"server '{target.Label}'" : $"tool '{Printable(tool)}' of the server '{target.Label}'";
        throw new McpNotAllowedException($"This project does not allow the MCP {subject}. Nothing was sent. " + (_entries.Count == 0
            ? $"The list is empty. Fill in Project Settings > MCP > Allowed servers and tools ({McpSettingKeys.AllowedServers})."
            : $"Compare it with Project Settings > MCP > Allowed servers and tools ({McpSettingKeys.AllowedServers})."));
    }

    internal bool Allows(McpTarget target, string tool) => _entries.Any(entry => Matches(entry, target) &&
        entry.Tools.Any(name => name.EndsWith('*') ? tool.StartsWith(name[..^1], StringComparison.Ordinal) : name == tool));

    // A variable such as PATH or NODE_OPTIONS can make an allowed program run something else.
    private static bool Matches(Entry entry, McpTarget target) => IsSameServer(entry, target) && Unlisted(entry, target).Length == 0;

    private static string[] Unlisted(Entry entry, McpTarget target) =>
        (target.Variables ?? []).Except(entry.Variables, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();

    private static bool IsSameServer(Entry entry, McpTarget target)
    {
        if (target.Url != null) return entry.Url != null && new Uri(entry.Url).AbsoluteUri == target.Url.AbsoluteUri;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(entry.Command, target.Command, comparison)) return false;
        // The arguments decide what a program such as npx or python does, so they count as much as its name.
        bool open = entry.Arguments.LastOrDefault() == Any;
        var fixedPart = open ? entry.Arguments[..^1] : entry.Arguments;
        var given = target.Arguments ?? [];
        return (open ? given.Count >= fixedPart.Length : given.Count == fixedPart.Length) &&
            fixedPart.SequenceEqual(given.Take(fixedPart.Length), StringComparer.Ordinal);
    }

    // The name comes from the workflow, which can take it from a model.
    internal static string Printable(string text) =>
        new(text.Take(128).Select(c => char.IsLetterOrDigit(c) || "_-./: ".Contains(c) ? c : '?').ToArray());

    private static JsonElement Only(JsonElement body, params string[] names) =>
        body.EnumerateObject().All(item => names.Contains(item.Name)) ? body : throw new FormatException();

    private static string? Text(JsonElement body, string name) =>
        !body.TryGetProperty(name, out var value) ? null : value.GetString() is { Length: > 0 } text ? text : throw new FormatException();

    private static string[] Texts(JsonElement body, string name) => !body.TryGetProperty(name, out var value) ? []
        : value.EnumerateArray().Select(item => item.GetString() ?? throw new FormatException()).ToArray();
}
