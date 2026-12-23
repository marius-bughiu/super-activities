using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Finds credentials that a workflow holds as plain text. It follows String variables through
// the Assign activities of one workflow. Invoked workflows and code are out of reach.
internal sealed class CredentialText
{
    private const string Secure = "System.Security.SecureString";
    private readonly WorkflowScan _scan;
    private readonly SecretScanner _names;
    private readonly HashSet<string> _plain;

    internal CredentialText(WorkflowScan scan, SecretScanner names)
    {
        (_scan, _names) = (scan, names);
        _plain = new(scan.CSharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        // A String with a credential name, and one that receives an output with such a name.
        foreach (var (variable, _) in scan.Variables)
            if (IsText(variable.Type) && names.IsCredentialName(variable.DisplayName))
                _plain.Add(variable.DisplayName);
        foreach (var activity in scan.Activities)
            foreach (var member in WorkflowScan.Members(activity))
                if (member.Model is IArgumentModel { Direction: ArgumentDirection.Out } output && IsText(output.Type)
                    && names.IsCredentialName(member.Name) && scan.Read(output).Variable is { } name)
                    _plain.Add(name);
        // Each pass adds at least one name or is the last one.
        while (scan.Values.Count(entry => IsText(scan.TypeOf(entry.Name)) && !_plain.Contains(entry.Name)
            && Find(entry.Value) is not null && _plain.Add(entry.Name)) > 0) { }
    }

    // Describes the first plain-text credential that the expression reveals, or null.
    internal string? Find(Expression value)
    {
        for (int i = 0; i < value.Tokens.Count; i++)
        {
            if (!value.IsReference(i))
                continue;
            string name = value.Tokens[i].Value;
            if (_plain.Contains(name) && !OnlyChecks(value, i, i + 1))
                return name;
            // Config("ApiToken") reads a credential from a dictionary or a row.
            if (value.At(i + 1).IsOpen && value.At(i + 2) is { Kind: TokenKind.Text } key && value.At(i + 3).IsClose
                && _names.IsCredentialName(key.Value) && !OnlyChecks(value, i, i + 4))
                return $"{name}(\"{key.Value}\")";
        }
        return Conversions(value).Any(range => !OnlyChecks(value, range.Start.Value, range.End.Value)) ? "a converted SecureString" : null;
    }

    // Tokens that turn a protected credential into text. ST-SEC-009 covers SecureString variables
    // and arguments, so skipDeclared leaves them out.
    internal IEnumerable<Range> Conversions(Expression value, bool skipDeclared = false)
    {
        for (int i = 0; i < value.Tokens.Count; i++)
        {
            var token = value.Tokens[i];
            if (token.Kind != TokenKind.Word)
                continue;
            int end = value.At(i + 1).Is("(") ? value.After(i + 1) : i + 1;
            bool password = value.At(end).Is(".") && value.At(end + 1).Value is "Password";
            // The output of Get Username/Password, or a .NET credential.
            if (password && !token.Member && _scan.TypeOf(token.Value) is "UiPath.Core.Activities.PasswordCredentials" or "System.Net.NetworkCredential")
                yield return i..(end + 2);
            else if (password && token.Value == "NetworkCredential" || token.Value.StartsWith("PtrToString", StringComparison.Ordinal))
            {
                var sources = Enumerable.Range(i + 1, end - i - 1).Where(value.IsReference).Select(index => value.Tokens[index].Value).ToArray();
                if (sources.Length > 0 && !(skipDeclared && sources.Any(source => _scan.TypeOf(source) == Secure)))
                    yield return i..(password ? end + 2 : end);
            }
        }
    }

    private static bool IsText(string? type) => WorkflowScan.TypeName(type) is "System.String" or "System.Object";

    // A length, a null check or a comparison reveals nothing worth reporting.
    private static bool OnlyChecks(Expression value, int start, int end)
    {
        Token before = value.At(start - 1), next = value.At(end);
        return next.Is(".") && value.At(end + 1).Value is "Length" or "Equals" or "Contains" or "StartsWith" or "EndsWith"
            || IsComparison(next) || IsComparison(before)
            || before.Is("(") && value.At(start - 2).Value is "IsNullOrEmpty" or "IsNullOrWhiteSpace" or "IsNothing" or "Len";
    }

    private static bool IsComparison(Token token) => token is { Kind: TokenKind.Symbol, Value: "=" or "==" or "!=" or "<>" }
        or { Kind: TokenKind.Word, Value: "Is" or "IsNot" or "is" };
}
