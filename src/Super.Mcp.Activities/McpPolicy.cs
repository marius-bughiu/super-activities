using Super.Shared;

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
    private readonly IReadOnlyList<McpServerEntry> _entries;
    private readonly string _hint;

    private McpPolicy(IReadOnlyList<McpServerEntry> entries, bool limited) =>
        (_entries, _hint) = (entries, limited ? " The operator's signed policy can also have removed it." : "");

    internal static string Validate(string? text)
    {
        // The value of an asset is not known in Studio.
        if (text?.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase) == true) return string.Empty;
        try { Read(text); return string.Empty; }
        catch (McpException error) { return error.Message; }
    }

    /// <summary>Reads the setting. A mistake in it allows nothing.</summary>
    /// <param name="text">The setting.</param>
    /// <param name="limited">Whether a signed policy narrowed it, so that a refusal can say so.</param>
    internal static McpPolicy Read(string? text, bool limited = false)
    {
        try { return new(McpServerList.Read(text), limited); }
        catch (FormatException)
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
                $"Project Settings > MCP > Allowed servers and tools ({McpSettingKeys.AllowedServers}).{_hint}");
        string subject = tool == null ? $"server '{target.Label}'" : $"tool '{Printable(tool)}' of the server '{target.Label}'";
        throw new McpNotAllowedException($"This project does not allow the MCP {subject}. Nothing was sent. " + (_entries.Count == 0
            ? $"The list is empty. Fill in Project Settings > MCP > Allowed servers and tools ({McpSettingKeys.AllowedServers})."
            : $"Compare it with Project Settings > MCP > Allowed servers and tools ({McpSettingKeys.AllowedServers}).") + _hint);
    }

    internal bool Allows(McpTarget target, string tool) => _entries.Any(entry => Matches(entry, target) &&
        entry.Tools.Any(name => McpServerList.Allows(name, tool)));

    // A variable such as PATH or NODE_OPTIONS can make an allowed program run something else.
    private static bool Matches(McpServerEntry entry, McpTarget target) => IsSameServer(entry, target) && Unlisted(entry, target).Length == 0;

    private static string[] Unlisted(McpServerEntry entry, McpTarget target) =>
        (target.Variables ?? []).Except(entry.Variables, McpServerEntry.Names).ToArray();

    private static bool IsSameServer(McpServerEntry entry, McpTarget target)
    {
        if (target.Url != null) return entry.Url != null && new Uri(entry.Url).AbsoluteUri == target.Url.AbsoluteUri;
        if (!McpServerEntry.Names.Equals(entry.Command, target.Command)) return false;
        // The arguments decide what a program such as npx or python does, so they count as much as its name.
        var fixedPart = entry.Fixed;
        var given = target.Arguments ?? [];
        return (entry.Open ? given.Count >= fixedPart.Length : given.Count == fixedPart.Length) &&
            fixedPart.SequenceEqual(given.Take(fixedPart.Length), StringComparer.Ordinal);
    }

    // The name comes from the workflow, which can take it from a model.
    internal static string Printable(string text) =>
        new(text.Take(128).Select(c => char.IsLetterOrDigit(c) || "_-./: ".Contains(c) ? c : '?').ToArray());
}
