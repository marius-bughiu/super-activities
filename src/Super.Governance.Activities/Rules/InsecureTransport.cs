using System.Text.RegularExpressions;
using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-SEC-003. Unencrypted URLs, and every way we know to accept an unverified certificate.
internal static class InsecureTransport
{
    // Switches that turn verification off, with the value that does it. A missing value keeps
    // the default of the activity and is not reported.
    private static readonly (string Type, string[] Names, bool Unsafe)[] Switches =
    [
        ("UiPath.Web.Activities.HttpClient", ["Enable SSL certificate verification", "EnableSSLVerification"], false),
        ("UiPath.Web.Activities.Http.NetHttpRequest", ["Disable SSL verification", "DisableSslVerification"], true),
        ("UiPath.FTP.Activities.WithFtpSession", ["Accept all certificates"], true),
    ];

    // Identifiers and documentation, not addresses that a process calls.
    private static readonly string[] Ignored =
    [
        "localhost", "*.localhost", "127.*", "[::1]", "www.w3.org", "schemas.*", "xmlns.*", "tempuri.org", "purl.org", "ns.adobe.com",
        "example.com", "*.example.com", "example.org", "*.example.org", "example.net", "*.example.net", "*.example", "*.test", "*.invalid",
    ];

    // Text before the last @ can hold a password. Only a complete host after it is safe to show.
    private static readonly Regex Url = Create(
        @"\A\s*http://(?=[^\s/?#])(?:(?:[^\s/?#]*@)?(?<host>\[[0-9a-f:.]+\]|[\w.-]+)(?::[0-9]*)?(?![^\s/?#]))?");
    private static readonly Regex TrustsServer = Create(@"\btrust\s*server\s*certificate\s*=\s*[""']?\s*(?:true|yes)\b");
    private static readonly Regex Callback = Create(
        @"\b(?:ServerCertificateValidationCallback|ServerCertificateCustomValidationCallback|RemoteCertificateValidationCallback" +
        @"|DangerousAcceptAnyServerCertificateValidator)\b");

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        foreach (var (variable, activity) in scan.Variables)
            foreach (string problem in Problems(scan.ReadDefault(variable), settings.Hosts))
                yield return new($"the default value of {variable.DisplayName} {problem}", activity, variable);

        foreach (var activity in scan.Activities)
        {
            foreach (var (type, names, value) in Switches)
                if (AnalyzerModels.TypeName(activity) == type && WorkflowScan.Member(activity, names) is { } option
                    && bool.TryParse(WorkflowScan.Unquote(option.Model.DefinedExpression?.Trim() ?? ""), out bool current) && current == value)
                    yield return new("certificate verification is turned off.", activity, option.Model);
            foreach (var member in WorkflowScan.Members(activity))
                foreach (string problem in Problems(scan.ReadMember(activity, member.Model), settings.Hosts))
                    yield return new($"{member.Path} {problem}", activity, member.Model);
        }
    }

    private static IEnumerable<string> Problems(Expression value, IReadOnlyList<string> allowed)
    {
        foreach (var literal in value.Literals)
        {
            if (Url.Match(literal.Text) is { Success: true } url)
            {
                // Without a host the address is damaged or partly unknown before run time.
                string host = url.Groups["host"].Value;
                if (host.Length == 0)
                    yield return "uses http:// without encryption.";
                else if (!Ignored.Concat(allowed).Any(pattern => RuleSettings.Matches(pattern, host)))
                    yield return $"uses http:// without encryption for {host}.";
            }
            if (TrustsServer.IsMatch(literal.Text))
                yield return "accepts any server certificate through TrustServerCertificate.";
            // PowerShell and Python scripts are text to the workflow.
            if (Callback.IsMatch(literal.Text))
                yield return "replaces certificate validation.";
        }
        for (int i = 0; i < value.Tokens.Count; i++)
            if (value.Tokens[i] is { Kind: TokenKind.Word } word && Callback.IsMatch(word.Value) && !Resets(value, i))
                yield return "replaces certificate validation.";
    }

    // Assigning Nothing or null restores the default validation.
    private static bool Resets(Expression value, int index) =>
        value.At(index + 1).Is("=") && value.At(index + 2) is { Kind: TokenKind.Word, Value: "Nothing" or "null" };

    private static Regex Create(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
}
