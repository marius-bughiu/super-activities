using System.Text.RegularExpressions;

namespace Super.Shared;

// One recognizable credential format. Redaction must not miss a value, so it uses the Broad
// pattern when there is one. A design-time rule has to stay quiet about ordinary text, so its
// Strict pattern also checks length and boundaries. Text with a match always contains the Mark
// and, in some letter case, one of the Hints. Looking for those first keeps most text away from
// Regex. Redaction checks every name and value of an event, so its cost matters.
internal readonly record struct SecretFormat(
    string Detector, string Kind, char Mark, string[] Hints, string Strict, string? Broad = null)
{
    internal bool MayMatch(string text)
    {
        if (!text.Contains(Mark))
            return false;
        foreach (var hint in Hints)
            if (text.Contains(hint, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    // A label such as "Password=" is part of the match but not of the secret.
    internal static Capture Secret(Match match) => match.Groups["value"] is { Success: true } value ? value : match;
}

// docs/security-rules.md records where each format is published and which ones are only observed.
internal static class SecretFormats
{
    private const string Start = "(?<![A-Za-z0-9])";
    private const string End = "(?![A-Za-z0-9])";
    private const string AzureKey = "(?<value>[A-Za-z0-9+/]{43,86}={1,2})";
    // "password == null" and "if (password==expected)" compare. An ODBC password can still start with an equals
    // sign, as in Pwd==Tulip. With a bracket or another sign of code behind it, ODBC requires braces around it.
    private const string PasswordLabel = @"(?i:(?:password|pwd)\s*=(?!=(?:[\s=""']|null\b|(?>[\w.\[\]]+(?:\(\))?)"
        + @"(?:\s*(?:&&|\|\||\)(?=[\s;,.{)&|]|\z))|\s+\?)))\s*)";
    // A quoted value and an ODBC value in braces can contain separators. Any other value ends at the next one. The
    // limit keeps many open braces from searching the rest of the text again and again.
    private const string Password = PasswordLabel + @"(?<value>""[^""]+""|'[^']+'|\{(?>(?:[^}\r\n]|\}\}){1,256})\}(?=\s*(?:;|\z))|[^\s;&""'][^;&""'\r\n]*)";
    // The whole value as connection strings write it. ADO.NET doubles a quote inside quotes and ODBC
    // a brace inside braces. JSON, XML and source code can escape the quotes once more. A value without
    // its closing quote was cut off, so the rest of the text belongs to it. Any other value runs to the
    // semicolon or the end of the line, because "&" and quotes can be part of it.
    private const string WholePassword = PasswordLabel + "(?<value>"
        + @"(?<quote>""""(?!" + Stop + @")|\\*[""']|\\+u002[27]|&(?:quot|apos|#3[49]|#x2[27]);)(?!\k<quote>(?!\k<quote>)" + Stop + ")"
        + @"(?>(?:(?!\k<quote>)[\s\S]|\k<quote>\k<quote>)*)(?:\k<quote>(?:(?=" + Stop + ")|" + Rest + @")|\z)"
        + @"|\{(?!\}(?!\})" + Stop + @")(?>(?:[^}]+|\}\})*)(?:\}" + Rest + @"|\z)"
        + @"|(?=[^\s;""'{])" + Rest + ")";
    // Quotes mean nothing to ODBC. Other text right after a closing quote is still the password.
    private const string Stop = @"(?:[\s;,)\]}>/\\""']|\z)";
    private const string Rest = @"(?>(?:[^;&\r\n]+|&(?:amp|quot|apos|lt|gt|#\w+);|&)*)";

    internal static readonly SecretFormat[] All =
    [
        new("jwt", "JSON Web Token", '.', ["ey", "ew"],
            @"(?<![\w-])eyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{20,}",
            @"(?<![\w-])e[yw][A-Za-z0-9_-]+\.[A-Za-z0-9_-]*\.[A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+)?"),
        // Code that strips a PEM header names it without any key material.
        new("pem", "private key", '-', ["-----BEGIN "],
            @"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----(?:(?!-----)[\s\S]){0,200}?(?<value>[A-Za-z0-9+/]{40})",
            @"-----BEGIN (?<label>[A-Za-z0-9 .-]{1,128}?)-----[\s\S]*?(?:-----END \k<label>-----|\z)"),
        new("cloud-key", "AWS access key ID", 'A', ["AKIA", "ASIA", "ABIA", "ACCA"],
            Start + "(?:AKIA|ASIA|ABIA|ACCA)[A-Z2-7]{16}" + End, "(?:AKIA|ASIA|ABIA|ACCA)[A-Z0-9]{16,}"),
        Labeled("AWS secret access key", "aws_secret_access_key", @"[""']?(?<value>[A-Za-z0-9/+]{40})(?![A-Za-z0-9/+])"),
        Labeled("Azure access key", "accountkey", AzureKey),
        Labeled("Azure access key", "sharedaccesskey", AzureKey),
        // Newer Azure keys carry a fixed signature and need no label.
        new("cloud-key", "Azure access key", '=', ["+ASt", "ACDb"],
            @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{76}(?:\+ASt|ACDb)[A-Za-z0-9+/]{5}[AQgw]=="),
        new("cloud-key", "Azure access key", 'J', ["JQQJ9"],
            "(?<![A-Za-z0-9+/])[A-Za-z0-9]{52}JQQJ9[A-Za-z0-9]{27,29}"),
        new("cloud-key", "Google API key", 'A', ["AIza", "AQ."],
            @"(?<![\w-])(?:AIza[A-Za-z0-9_-]{35}(?![\w-])|AQ\.[A-Za-z0-9_-]{40,})",
            @"AIza[A-Za-z0-9_-]{35,}|\bAQ\.[A-Za-z0-9_-]{40,}"),
        new("github", "GitHub token", '_', ["gho_", "ghp_", "ghu_", "ghs_", "ghr_", "github_pat_"],
            Start + @"(?:gh[opur]_[A-Za-z0-9]{36,255}" + End + "|ghs_[A-Za-z0-9_.-]{36,}|github_pat_[A-Za-z0-9_]{60,})",
            @"(?:gh[opusr]_|github_pat_)[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*"),
        new("sas", "Azure shared access signature", '=', ["sig="],
            @"(?i:[?&]sig=)(?<value>[A-Za-z0-9%+/]{40,}(?:=|%3[Dd]))", @"(?i:(?<=\bsig=))[^\s&#""'<>]+"),
        new("token", "GitLab token", '-', ["gl"],
            Start + "gl(?:pat|oas|dt|rtr?|cbt|jsrt|ptt|ft|imt|agent|wt|soat|ffct|hcat)-[A-Za-z0-9_.-]{20,}"),
        new("token", "Slack token", '-', ["xox", "xapp-", "xwfp-"],
            Start + @"(?:xox[abeoprs](?:\.xox[bp])?|xapp|xwfp)-[A-Za-z0-9-]{20,}"),
        new("token", "Slack webhook URL", '/', ["hooks.slack.com/"],
            @"hooks\.slack\.com/(?:services|workflows|triggers)/[A-Za-z0-9/_-]{20,}"),
        new("token", "Stripe key", '_', ["sk_", "rk_"], Start + "[sr]k_(?:org_)?(?:live|test)_[A-Za-z0-9]{16,}"),
        new("token", "Anthropic API key", '-', ["sk-ant-"], Start + "sk-ant-[a-z0-9]+-[A-Za-z0-9_-]{20,}"),
        new("token", "OpenAI API key", '-', ["sk-"],
            Start + "sk-(?:(?:proj|svcacct|admin)-[A-Za-z0-9_-]{40,}|[A-Za-z0-9]{20}T3BlbkFJ[A-Za-z0-9]{20}" + End + ")"),
        new("token", "npm token", '_', ["npm_"], Start + "npm_[A-Za-z0-9]{36}" + End),
        new("token", "SendGrid API key", '.', ["SG."], Start + @"SG\.[A-Za-z0-9_.-]{66}(?![\w-])"),
        new("token", "Microsoft Entra client secret", '~', ["Q~"],
            @"(?<![\w~.-])[A-Za-z0-9_~.-]{3}[0-9]Q~[A-Za-z0-9_~.-]{31,34}(?![\w~.-])"),
        new("token", "UiPath personal access token", '_', ["rt_"], Start + "rt_[0-9A-Fa-f]{32,}(?:-[0-9]+)?"),
        // The last @ ends the password. A port in front of a path is no password. Redaction also
        // covers a slash that should have been escaped.
        new("password", "URL password", '@', ["://"], @"://[^\s/:@?#""'<>]*:(?<value>[^\s/?#""'<>]+)(?=@)",
            @"://[^\s/:@?#""'<>]*:(?![0-9]*(?:[/?#\s]|\z))(?<value>[^\s/""<>]+|[^\s""<>]{1,256})(?=@)"),
        // "Password=" alone also occurs in prose. A rule needs a second connection keyword anywhere in the text. A
        // placeholder can come first, so each further match starts where the last one ended.
        new("password", "connection string password", '=', ["password", "pwd"],
            @"(?:\A(?=[\s\S]*?(?i:\b(?:data source|server|host|address|user id|uid|user|username|database|" +
            @"initial catalog|driver|dsn)\s*=))|\G(?!\A))[\s\S]*?" + Password, WholePassword),
    ];

    // Every label has its own pattern. In a shared one, a value that runs into the next label hides it.
    private static SecretFormat Labeled(string kind, string label, string value) =>
        new("cloud-key", kind, '=', [label], $@"(?i:\b{label}\s*=(?!=)\s*){value}", $@"(?i:\b{label}\s*=(?!=)\s*\\*[""']?)[^\s;""'&]+");
}
