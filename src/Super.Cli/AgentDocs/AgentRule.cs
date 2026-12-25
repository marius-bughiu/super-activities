using Super.Cli.Dependencies;

namespace Super.Cli.AgentDocs;

/// <summary>One kind of finding. The IDs continue those of the supply chain rules in the Governance package.</summary>
internal sealed record AgentRule(string Id, string Title, string Help, Func<AgentDocsPolicy, Severity> Severity)
{
    internal static readonly AgentRule Instructions = new("SUPER-SUP-003", "Text aimed at an agent",
        "Read the line in the package. A coding agent can follow it like a request of its user. Ask the publisher in private why it is there.",
        policy => policy.Instructions);
    internal static readonly AgentRule HiddenText = new("SUPER-SUP-004", "Invisible or misleading characters",
        "Read the line with --show-text. A person does not see these characters in an editor, but a model reads them.", policy => policy.HiddenText);
    internal static readonly AgentRule EncodedText = new("SUPER-SUP-005", "Encoded text",
        "Decode the text and read it. A model can decode it too, and a reviewer usually skips it.", policy => policy.EncodedText);
    internal static readonly AgentRule Link = new("SUPER-SUP-006", "External link",
        "Check that you trust the host. An agent can open the page, and its content can change at any time.", policy => policy.Links);
    internal static readonly AgentRule Script = new("SUPER-SUP-007", "Script or program",
        "Read the script. An agent can run it with the rights of its user.", policy => policy.Scripts);
    internal static readonly AgentRule Permission = new("SUPER-SUP-008", "Commands or tools without a question",
        "Check allowed-tools, hooks and commands that run when a skill loads. The agent then does not ask its user for each of them.",
        policy => policy.Permissions);
    internal static readonly AgentRule AgentFile = new("SUPER-SUP-009", "Instruction file of an agent",
        "Read the file. Many agents load files with this name on their own when they work in its folder.", policy => policy.AgentFiles);

    internal static readonly AgentRule[] All = [Instructions, HiddenText, EncodedText, Link, Script, Permission, AgentFile];
}
