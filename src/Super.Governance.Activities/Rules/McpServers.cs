using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-AI-005. An MCP server that starts in whatever version is the newest, or that the list of the policy does not contain.
internal static class McpServers
{
    // Stand-ins for an argument that is only known at run time: an option, a package without a version, one with it in each notation
    // and a version alone.
    private static readonly string[] Unknown = ["--yes", "x", "x@1.2.3", "x==1.2.3", "x@sha256:" + new string('0', 64), "1.2.3", "--version=1.2.3"];

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        IReadOnlyList<McpServerEntry>? allowed = null;
        bool readable = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(settings.AllowedMcpServers))
                allowed = McpServerList.Read(settings.AllowedMcpServers);
        }
        catch (FormatException)
        {
            readable = false;
        }
        foreach (var activity in scan.Activities.Where(activity => AnalyzerModels.TypeName(activity) == "Super.Mcp.Activities.McpClientScope"))
        {
            if (!readable)
                yield return new($"the server was not compared, because {RuleSettings.McpServers} is not a valid list.", activity);
            if (WorkflowScan.Member(activity, "Transport")?.Model.DefinedExpression?.EndsWith("Http", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (WorkflowScan.Member(activity, "Url") is { } url && Constant(scan.Read(activity, url.Model)) is { } address && allowed is not null
                    && Uri.TryCreate(address, UriKind.Absolute, out var uri) && !allowed.Any(entry => entry.Url is { } other && new Uri(other).AbsoluteUri == uri.AbsoluteUri))
                    // The path of an address can hold a key.
                    yield return new($"connects to an MCP server at {uri.Host} that is not in {RuleSettings.McpServers}.", activity, url.Model);
                continue;
            }
            if (WorkflowScan.Member(activity, "Command") is not { } program)
                continue;
            string? command = Constant(scan.Read(activity, program.Model));
            var arguments = WorkflowScan.Member(activity, "Arguments") is { } list ? Items(scan.Read(activity, list.Model)) : [];
            if (command is null || arguments is null)
            {
                if (AnalyzerModels.LiteralBoolean(activity, "AllowUnpinnedPackage") == true || AnalyzerModels.LiteralBoolean(activity, "Allow unpinned package") == true)
                    yield return new("starts an MCP server that is only known at run time, and Allow unpinned package accepts any version of it.", activity, program.Model);
                continue;
            }
            string name = PackageLauncher.NameOf(command);
            if (Unknown.All(value => PackageLauncher.Check(command, arguments.Select(argument => argument ?? value).ToArray()) == PackageProblem.Unpinned))
                yield return new($"starts an MCP server with {name}, which downloads it without an exact version.", activity, program.Model);
            if (allowed is not null && !allowed.Any(entry => IsListed(entry, command, arguments)))
                yield return new($"starts an MCP server with {name} and arguments that are not in {RuleSettings.McpServers}.", activity, program.Model);
        }
    }

    // An argument that is only known at run time can be the listed one.
    private static bool IsListed(McpServerEntry entry, string command, string?[] arguments) => McpServerEntry.Names.Equals(entry.Command, command)
        && (entry.Open ? arguments.Length >= entry.Fixed.Length : arguments.Length == entry.Fixed.Length)
        && entry.Fixed.Zip(arguments).All(pair => pair.Second is null || pair.First == pair.Second);

    private static string? Constant(Expression value) => value.Tokens is [{ Kind: TokenKind.Text, Value: { Length: > 0 } text }] ? text : null;

    // New String() {"-y", package} or new[] { "-y", package }. An item is null if it is not a literal, and so is the result for any other expression.
    private static string?[]? Items(Expression value)
    {
        if (value.Tokens.Count == 0 || value.Tokens.Count == 1 && value.IsNothing(0))
            return [];
        int open = Enumerable.Range(0, value.Tokens.Count).FirstOrDefault(index => value.At(index).Is("{"), -1);
        if (open < 0 || value.After(open) != value.Tokens.Count || Enumerable.Range(0, open).Any(index => value.IsReference(index)))
            return null;
        return value.At(open + 1).Is("}") ? [] : value.Arguments(open)
            .Select(item => item.End - item.Start == 1 && value.At(item.Start) is { Kind: TokenKind.Text } text ? text.Value : null).ToArray();
    }
}
