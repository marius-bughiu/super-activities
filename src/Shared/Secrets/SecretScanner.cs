using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.Shared;

// Decides whether text written into a project is a credential. Callers get the kind of
// credential and never the value, so that a finding can be logged and published.
internal sealed class SecretScanner
{
    // Stands for a value that is only known at run time.
    internal const char Hole = '\0';
    internal const string DefaultNames =
        "password,passwd,pwd,passphrase,secret,token,apikey,accesskey,accountkey,privatekey,secretkey,subscriptionkey";
    internal const double DefaultEntropy = 3.5;
    // Longer values are embedded documents and images.
    internal const int MaxText = 250_000;

    private static readonly (SecretFormat Format, Regex Pattern)[] Formats =
        SecretFormats.All.Select(static format => (format, Create(format.Strict))).ToArray();

    // Name and value pairs in JSON, XML, scripts and form bodies.
    private static readonly Regex Pairs = Create(
        @"(?<![\w.-])(?<name>[A-Za-z_][\w.-]{1,63})[""']?\s*[:=]\s*(?:""(?<value>[^""\r\n]+)""|'(?<value>[^'\r\n]+)')" +
        @"|(?:\A|[?&])(?<name>[A-Za-z_][\w.-]{1,63})=(?<value>[^&\s]+)(?=&|\z)" +
        @"|<(?<name>[A-Za-z_][\w.:-]{1,63})>(?<value>[^<\r\n]+)</");
    private static readonly Regex Authorization = Create(@"(?i)\b(?:(?<basic>basic)|bearer)\s+(?<value>[a-z0-9+/=_.~-]{8,})");

    // Templates and references to a value that is stored somewhere else.
    private static readonly Regex Reference = Create(
        @"(?i)\0|\{\{|\{\d+\}|\$\{|\$\(|\A(?:asset|env|vault|keyvault|kv|op|arn|ssm|file|ref|@microsoft\.keyvault)[:(]" +
        @"|\A\W*(?:<[^<>]+>|\[[^\[\]]+\]|\{[^{}]+\}|%[^%]+%|__\w+__|\$[a-z_]\w*)\W*\z|\A\W*\z");
    // Eby8vdM02xNO starts the public key of the Azure Storage emulator.
    private static readonly Regex Sample = Create(
        @"(?i)example|sample|dummy|placeholder|change[ _-]?(?:me|it)|\byour|redacted|x{4}|\*{3}|\.{3}|\AEby8vdM02xNO" +
        @"|\A(?:none|null|nothing|empty|blank|default|undefined|n/?a|true|false|yes|no|optional|required|string|value|text|hidden|masked|tbd|todo)\z");
    // A display name or an asset name describes the credential instead of containing it.
    private static readonly Regex Label = Create("(?i)pass|pwd|secret|credential|token|api.?key|access.?key|private.?key");
    private static readonly Regex TypeWord = Create(@"(?:text|value|string|str|plain)?\d*\z");
    // These mark a position in a list, a cancellation or a parsed JSON value.
    private static readonly Regex OtherToken = Create(@"(?:page|next|continuation|cancellation|sync|delta|skip|json|\Aj)token\z");
    private static readonly Regex RandomText = Create(@"\A(?=.*[0-9])(?=.*[A-Za-z])[A-Za-z0-9+/=_.~:-]{20,}\z");
    private static readonly Regex Hex = Create(@"\A[0-9A-Fa-f]+\z");

    // Only ODBC reads braces as quotes. Its connection strings name a driver or a data source.
    private static readonly Regex Odbc = Create(@"(?i)\b(?:driver|(?:file)?dsn)\s*=");
    private static readonly Regex Word = Create(@"\A\w+\z");

    private static readonly string[] Kinds = ["token", "key", "secret"];

    private readonly string[] _names;
    private readonly double _entropy;

    internal SecretScanner(IEnumerable<string>? names = null, double entropy = DefaultEntropy)
    {
        _names = (names ?? []).Select(Normalize).Where(IsUsable).ToArray();
        if (_names.Length == 0)
            _names = DefaultNames.Split(',');
        _entropy = entropy;
    }

    // Two Latin letters end too many ordinary words. A Chinese or Japanese word can be that short.
    private static bool IsUsable(string name) =>
        name.Length > 2 || name.Length == 2 && name.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter);

    // Kinds of credentials in one literal or configuration value. A recognized format says
    // more than the name of the value, so the general checks only run without one.
    internal IReadOnlyList<string> Find(string text, string? name = null)
    {
        if (text.Length > MaxText)
            text = text[..MaxText];
        var kinds = Formats.Where(entry => entry.Format.MayMatch(text) && entry.Pattern.Matches(text).Any(match =>
        {
            string secret = SecretFormat.Secret(match).Value;
            return entry.Format.Detector == "password" ? IsPassword(Unquote(secret, text)) : !IsPlaceholder(secret, random: true);
        })).Select(entry => entry.Format.Kind).Distinct().ToArray();
        return kinds.Length > 0 ? kinds
            : (Named(name, text) ?? Header(text) ?? Pair(text)) is { } kind ? [kind] : [];
    }

    // Passwords and secrets can be short words. Tokens and keys are random text, so an
    // ordinary identifier with such a name stays quiet.
    private string? Named(string? name, string value)
    {
        if (CredentialName(name) is not { } credential)
            return null;
        value = value.Trim();
        string kind = Array.Find(Kinds, kind => credential.EndsWith(kind, StringComparison.Ordinal)) ?? "password";
        return (kind is "token" or "key" ? IsRandom(value) : IsPassword(value)) ? kind : null;
    }

    private string? Header(string text)
    {
        foreach (Match match in Authorization.Matches(text))
            if (match.Groups["value"].Value is var value && (match.Groups["basic"].Success ? IsBasic(value) : IsRandom(value)))
                return match.Groups["basic"].Success ? "password" : "token";
        return null;
    }

    private string? Pair(string text)
    {
        if (text.AsSpan().IndexOfAny(':', '=', '<') >= 0)
            foreach (Match match in Pairs.Matches(text))
                if (Named(match.Groups["name"].Value, match.Groups["value"].Value) is { } kind)
                    return kind;
        return null;
    }

    internal bool IsCredentialName(string? name) => CredentialName(name) is not null;

    // "in_ApiToken2" and "Client certificate password" name a credential. "TokenUrl",
    // "PasswordHash" and "SecretName" do not, because only the end of the name counts.
    internal string? CredentialName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        string normalized = TypeWord.Replace(Normalize(name), "", 1);
        return OtherToken.IsMatch(normalized) ? null
            : Array.Find(_names, sensitive => normalized.EndsWith(sensitive, StringComparison.Ordinal));
    }

    private static bool IsPassword(string value) =>
        value.Length > 3 && !IsPlaceholder(value, random: false) && (!Label.IsMatch(value) || value.Any(char.IsDigit));

    // {Tulip-River-4821} is an ODBC value. {name} and {db_password1} are more likely templates.
    private static string Unquote(string value, string text)
    {
        if (value.Length < 3 || value[0] != '{' || value[^1] != '}' || !Odbc.IsMatch(text))
            return value;
        string password = value[1..^1].Replace("}}", "}", StringComparison.Ordinal);
        return Word.IsMatch(password) && (Label.IsMatch(password) || !password.Any(char.IsDigit)) ? value : password;
    }

    private bool IsRandom(string value) =>
        RandomText.IsMatch(value) && !value.Contains("://", StringComparison.Ordinal) && !Label.IsMatch(value)
        && !IsPlaceholder(value, random: true) && Entropy(value) >= _entropy - (Hex.IsMatch(value) ? 0.5 : 0);

    private static bool IsBasic(string value)
    {
        var bytes = new byte[value.Length];
        if (!Convert.TryFromBase64String(value, bytes, out int count))
            return false;
        string text = Encoding.UTF8.GetString(bytes, 0, count);
        int colon = text.IndexOf(':');
        return colon >= 0 && !text.Any(char.IsControl) && IsPassword(text[(colon + 1)..]);
    }

    private static bool IsPlaceholder(string value, bool random)
    {
        value = value.Trim(' ', '\t', '"', '\'');
        return Reference.IsMatch(value) || Sample.IsMatch(value) || Guid.TryParseExact(value, "D", out _)
            || value.ToLowerInvariant().Distinct().Take(3).Count() < 3 || random && HasRun(value);
    }

    // Random text has no eight equal or consecutive characters, such as 00000000 or 12345678.
    private static bool HasRun(string value)
    {
        int equal = 1, ascending = 1;
        for (int i = 1; i < value.Length && equal < 8 && ascending < 8; i++)
        {
            equal = value[i] == value[i - 1] ? equal + 1 : 1;
            ascending = value[i] == value[i - 1] + 1 ? ascending + 1 : 1;
        }
        return equal >= 8 || ascending >= 8;
    }

    // Shannon entropy in bits per character.
    private static double Entropy(string value) =>
        -value.GroupBy(c => c).Sum(group => (double)group.Count() / value.Length * Math.Log2((double)group.Count() / value.Length));

    private static string Normalize(string name) =>
        string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static Regex Create(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
