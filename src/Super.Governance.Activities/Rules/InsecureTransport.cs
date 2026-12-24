using System.Net;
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
        "localhost", "*.localhost", "www.w3.org", "schemas.*", "xmlns.*", "tempuri.org", "purl.org", "ns.adobe.com",
        "example.com", "*.example.com", "example.org", "*.example.org", "example.net", "*.example.net", "*.example", "*.test", "*.invalid",
    ];

    // Text before the last @ can hold a password. Only a complete host after it is safe to show.
    private static readonly Regex Url = Create(
        @"\A\s*http://(?=[^\s/?#])(?:(?:[^\s/?#]*@)?(?<host>\[[0-9a-f:.]+\]|[\w.-]+)(?::[0-9]*)?(?![^\s/?#]))?");
    private static readonly Regex TrustsServer = Create(@"\btrust\s*server\s*certificate\s*=\s*[""']?\s*(?:true|yes)\b");
    // The first two are properties. The last one is a delegate type and also a property.
    private static readonly string[] Callbacks =
        ["ServerCertificateValidationCallback", "ServerCertificateCustomValidationCallback", "RemoteCertificateValidationCallback"];
    private const string AcceptsAll = "DangerousAcceptAnyServerCertificateValidator";
    // PowerShell and Python scripts are text to the workflow. A callback matters there when it gets
    // a value, as in Callback = { $true } or [Callback]{ $true }.
    private static readonly Regex ScriptCallback = Create(
        $@"\b(?:{AcceptsAll}\b|{Callbacks[2]}\]?(?>\s*)[({{]|(?:{Callbacks[2]}(?>[ \t]+\w+)|{string.Join('|', Callbacks)})(?>\s*)\+?=(?!=)(?>\s*)(?!\$?(?:null|nothing|none)\b))");

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        foreach (var (variable, activity) in scan.Variables)
            foreach (string problem in Problems(scan.ReadDefault(activity, variable), settings.Hosts))
                yield return new($"the default value of {variable.DisplayName} {problem}", activity, variable);

        foreach (var activity in scan.Activities)
        {
            foreach (var (type, names, value) in Switches)
                if (AnalyzerModels.TypeName(activity) == type && WorkflowScan.Member(activity, names) is { } option
                    && bool.TryParse(WorkflowScan.Unquote(option.Model.DefinedExpression?.Trim() ?? ""), out bool current) && current == value)
                    yield return new("certificate verification is turned off.", activity, option.Model);
            foreach (var member in WorkflowScan.Members(activity))
            {
                foreach (string problem in Problems(scan.ReadMember(activity, member.Model), settings.Hosts))
                    yield return new($"{member.Path} {problem}", activity, member.Model);
                if (scan.ReadAssignment(activity, member) is { } assignment && ReplacesValidation(assignment))
                    yield return new($"{member.Target!.DisplayName} {Replaced}", activity, member.Target);
            }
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
                else if (!IsLoopback(host) && !Ignored.Concat(allowed).Any(pattern => RuleSettings.Matches(pattern, host)))
                    yield return $"uses http:// without encryption for {host}.";
            }
            if (TrustsServer.IsMatch(literal.Text))
                yield return "accepts any server certificate through TrustServerCertificate.";
            if (ScriptCallback.IsMatch(literal.Text))
                yield return Replaced;
        }
        if (ReplacesValidation(value))
            yield return Replaced;
    }

    // 127.orders.contoso.com is an ordinary name.
    private static bool IsLoopback(string host) => IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);

    private const string Replaced = "replaces certificate validation.";

    private static bool ReplacesValidation(Expression code)
    {
        for (int i = 0; i < code.Tokens.Count; i++)
            if (code.IsWord(i, AcceptsAll) || code.IsWord(i, Callbacks) && (IsCreated(code, i) || IsAssigned(code, i)))
                return true;
        return false;
    }

    // New RemoteCertificateValidationCallback(AddressOf Accept), or a function that is cast to the type.
    private static bool IsCreated(Expression code, int index)
    {
        if (code.At(index + 1).Is("("))
            return code.IsWord(code.Start(index + 1), "New", "new");
        if (!code.At(index + 1).Is(")") || !code.IsWord(index, Callbacks[2]))
            return false;
        int open = code.Enclosing(index);
        return code.CSharp
            ? code.IsGroup(open) && code.Start(index + 1) == open + 1 && StartsValue(code.At(index + 2)) && IsFunction(code, index + 2)
            : code.IsWord(open - 1, Casts) && code.Argument(index) == 1 && IsFunction(code, open + 1);
    }

    private static readonly string[] Casts = ["CType", "DirectCast", "TryCast"];

    private static bool StartsValue(Token token) => token.Kind == TokenKind.Word || token.Is("(");

    // A property or a variable of the delegate type gets a function. Reading the callback changes
    // nothing, and Nothing or null restores the default validation.
    private static bool IsAssigned(Expression code, int index)
    {
        bool type = code.IsWord(index, Callbacks[2]);
        int next = index + 1;
        // RemoteCertificateValidationCallback? accept = ... in C#
        if (type && code.CSharp && code.At(next).Is("?"))
            next++;
        if (type && code.CSharp && code.At(next).Kind == TokenKind.Word)
            next++;
        return code.At(next) is { Kind: TokenKind.Symbol, Value: "=" or "+=" or "??=" } && IsFunction(code, next + 1, copies: !type);
    }

    // The value is neither empty nor, unless copies count, the callback of another object.
    private static bool IsFunction(Expression code, int start, bool copies = false)
    {
        // Look behind brackets and casts to the delegate type.
        while (true)
            if (code.CSharp && code.At(start).Is("(") && code.After(start) is var end && code.IsWord(end - 2, Callbacks[2]) && StartsValue(code.At(end)))
                start = end;
            else if (code.At(start).Is("("))
                start++;
            else if (!code.CSharp && code.IsWord(start, Casts) && code.At(start + 1).Is("("))
                start += 2;
            else
                break;
        if (code.IsNothing(start))
            return false;
        while (code.At(start).Kind == TokenKind.Word && code.At(start + 1).Is("."))
            start += 2;
        return copies || !code.IsWord(start, Callbacks);
    }

    private static Regex Create(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
}
