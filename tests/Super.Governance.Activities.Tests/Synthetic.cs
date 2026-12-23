using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.Governance.Activities.Tests;

// Values that only look like credentials. They are assembled while a test runs, so the repository
// holds no token that a scanner has to report. Fixtures refer to them as @@name@@.
internal static partial class Synthetic
{
    private static readonly Dictionary<string, string> Values = new()
    {
        ["password"] = "Tulip" + "-River-" + "4821",
        ["random"] = Text(40),
        ["aws"] = "AKIA" + Text(16, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"),
        ["github"] = "ghp_" + Text(36),
        ["openai"] = "sk-proj-" + Text(48),
    };

    // One example per recognized format, with the part that has to stay out of every message.
    internal static readonly (string Kind, string Text, string Secret)[] Formats = Examples().ToArray();

    private static IEnumerable<(string Kind, string Text, string Secret)> Examples()
    {
        static (string, string, string) Whole(string kind, string token) => (kind, $"Use {token} here.", token);
        string password = Values["password"], random = Values["random"];
        string header = Url("""{"alg":"HS256","typ":"JWT"}"""), claims = Url("""{"sub":"orders","iat":1700000000}""");
        yield return Whole("JSON Web Token", $"{header}.{claims}.{Text(43)}");
        yield return ("private key", $"-----BEGIN RSA PRIVATE KEY-----\n{Text(64)}\n-----END RSA PRIVATE KEY-----", Text(64));
        yield return ("private key", $"-----BEGIN PRIVATE KEY-----\\n{Text(64)}\\n", Text(64));
        foreach (string prefix in new[] { "AKIA", "ASIA", "ABIA", "ACCA" })
            yield return Whole("AWS access key ID", prefix + Values["aws"][4..]);
        yield return ("AWS secret access key", "aws_secret_access_key = " + random, random);
        string azure = Convert.ToBase64String(SHA512.HashData(Encoding.UTF8.GetBytes("orders")));
        yield return ("Azure access key", $"DefaultEndpointsProtocol=https;AccountName=orders;AccountKey={azure}", azure);
        yield return ("Azure access key", $"Endpoint=sb://orders.contoso.com/;SharedAccessKey={azure[..43]}=", azure[..43]);
        foreach (string signature in new[] { "+ASt", "ACDb" })
            yield return Whole("Azure access key", Text(76) + signature + Text(5) + "Q==");
        yield return Whole("Azure access key", Text(52) + "JQQJ9" + Text(27));
        yield return Whole("Google API key", "AIza" + Text(35));
        yield return Whole("Google API key", "AQ." + Text(50));
        foreach (string prefix in new[] { "ghp_", "gho_", "ghu_", "ghr_", "ghs_" })
            yield return Whole("GitHub token", prefix + Text(36));
        yield return ("GitHub token", $"token: ghs_12345_{header}.{claims}.{Text(43)}", Text(43));
        yield return Whole("GitHub token", $"github_pat_{Text(22)}_{Text(59)}");
        string sas = Uri.EscapeDataString(Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("orders"))));
        yield return ("Azure shared access signature", $"https://orders.contoso.com/export?sv=2025-01-05&sig={sas}", sas);
        yield return Whole("GitLab token", "glpat-" + Text(20));
        yield return Whole("GitLab token", "glrt-" + Text(27) + ".01." + Text(9));
        yield return Whole("Slack token", $"xoxb-{Text(12, "0123456789")}-{Text(24)}");
        foreach (string prefix in new[] { "xoxe.xoxp-1-", "xapp-1-", "xwfp-" })
            yield return Whole("Slack token", prefix + Text(60));
        yield return Whole("Slack webhook URL", $"https://hooks.slack.com/services/T{Text(8)}/B{Text(8)}/{Text(24)}");
        yield return Whole("Stripe key", "sk_live_" + Text(24));
        yield return Whole("Stripe key", "rk_test_" + Text(24));
        yield return Whole("Stripe key", "sk_org_live_" + Text(24));
        yield return Whole("Anthropic API key", $"sk-ant-api03-{Text(93)}AA");
        yield return Whole("OpenAI API key", Values["openai"]);
        yield return Whole("OpenAI API key", $"sk-{Text(20)}T3BlbkFJ{Text(20)}");
        yield return Whole("npm token", "npm_" + Text(36));
        yield return Whole("SendGrid API key", $"SG.{Text(22)}.{Text(43)}");
        yield return Whole("Microsoft Entra client secret", $"Ab18Q~{Text(34)}");
        yield return Whole("UiPath personal access token", $"rt_{Text(64, "0123456789ABCDEF")}-1");
        yield return ("URL password", $"https://orders:{password}@files.contoso.com/export", password);
        yield return ("connection string password", $"Server=db;User Id=orders;Password={password};Encrypt=true", password);
        yield return ("connection string password", $"Data Source=db;Uid=orders;Pwd='{password}; x'", password);
    }

    private static string Url(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static string Get(string name) => Values[name];
    internal static string Fill(string text) => Placeholder().Replace(text, match => Values[match.Groups[1].Value]);
    internal static bool Reveals(string text) =>
        Values.Values.Concat(Formats.Select(format => format.Secret)).Any(value => text.Contains(value, StringComparison.Ordinal));

    // VB ignores the case of everything outside of text and comments, so a rule must say the same about both results.
    internal static string[] Recase(string code)
    {
        bool text = false, comment = false;
        var upper = new StringBuilder();
        var lower = new StringBuilder();
        foreach (char c in code)
        {
            text ^= c == '"' && !comment;
            comment = !text && (c == '\'' || comment && c != '\n');
            upper.Append(text || comment ? c : char.ToUpperInvariant(c));
            lower.Append(text || comment ? c : char.ToLowerInvariant(c));
        }
        return [upper.ToString(), lower.ToString()];
    }

    internal static string Text(int length, string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789")
    {
        var text = new StringBuilder();
        for (int block = 0; text.Length < length; block++)
            foreach (byte value in SHA256.HashData(Encoding.UTF8.GetBytes($"{length}/{alphabet.Length}/{block}")))
                text.Append(alphabet[value % alphabet.Length]);
        return text.ToString(0, length);
    }

    [GeneratedRegex("@@([a-z]+)@@")]
    private static partial Regex Placeholder();
}
