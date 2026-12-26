using System.Text.RegularExpressions;
using Super.Cli.Review;

namespace Super.Cli.Scan;

/// <summary>Counts the hosts in literal addresses and connection strings. The user, the path and the query of an address can be private and never leave this class.</summary>
internal sealed class HostReader
{
    internal const string Hidden = "(hidden)";
    private readonly SortedDictionary<string, int> _hosts = new(StringComparer.Ordinal);

    // A list ends an address where the next one starts.
    private static readonly Regex Address = Create(
        @"(?<![a-z0-9+.-])(?<scheme>[a-z][a-z0-9+.-]{1,19})://(?<authority>(?:(?!NEXT)[^\s/?#""'<>\\])*)(?<rest>(?:(?!NEXT)[^\s""'<>])*)"
            .Replace("NEXT", "[,;|][a-z][a-z0-9+.-]{1,19}://", StringComparison.Ordinal));
    private static readonly Regex Authority = Create(@"\A(?<host>\[[0-9a-f:.]+\]|[\w.-]*\w)(?::(?<port>[0-9]{1,5}))?(?=\z|[,;)}\]])");
    // Send Mail, FTP and database activities have the host without a scheme in a property such as Server.
    private static readonly Regex HostName = Create(@"(?:host|server|hostname|servername)\z");
    // A name without a dot needs a letter, because a number or a switch is no host.
    private static readonly Regex Name = Create(@"\A\s*(?<host>(?:[\w-]+\.)+[\w-]+|(?!(?:true|false)\s*\z)(?=[\w-]*\p{L})[\w-]{1,63})(?::(?<port>[0-9]{1,5}))?\s*\z");
    private static readonly Regex Connection = Create(
        @"(?:\A|;)\s*(?:server|data\s+source|host|addr(?:ess)?)\s*=\s*(?:tcp:)?(?<host>[\w.-]*\w)(?:[,:](?<port>[0-9]{1,5}))?\s*(?=[;\\]|\z)");

    // One address of these can name several servers. In any other address, the text behind a comma is no host and can be private.
    private static readonly string[] Clusters = ["mongodb", "mysql", "mariadb", "postgres", "postgresql", "redis", "rediss", "amqp", "amqps", "nats"];

    // Names of formats, not addresses that a process calls.
    private static readonly string[] Formats = ["www.w3.org", "tempuri.org", "purl.org", "purl.oclc.org", "ns.adobe.com", "json-schema.org"];

    internal IReadOnlyList<HostCount> Hosts => _hosts.Select(host => new HostCount(host.Key, host.Value)).ToArray();

    // name: What receives the text
    internal void Add(string text, string? name)
    {
        if (text.Contains("://", StringComparison.Ordinal))
            foreach (Match match in Address.Matches(text))
            {
                string scheme = match.Groups["scheme"].Value.ToLowerInvariant(), authority = match.Groups["authority"].Value, rest = match.Groups["rest"].Value;
                // In https://user:12/34@host the password has a slash. Its start must not pass for a host and a port, so an
                // address that could be one only counts. A query behind a path can have an e-mail address.
                if (rest.StartsWith('/')) rest = rest.Split('?', '#')[0];
                if (rest.Contains('@') && authority.Contains(':') && !authority.Contains('@'))
                {
                    Count(ScanText.Clean(scheme + "://" + Hidden));
                    continue;
                }
                authority = authority[(authority.LastIndexOf('@') + 1)..];
                foreach (string server in Clusters.Contains(scheme) ? authority.Split(',') : [authority])
                    if (Authority.Match(server) is { Success: true } host) Count(scheme + "://", host);
            }
        else if (text.Contains('=') && Connection.Match(text) is { Success: true } server) Count("", server);
        else if (name != null && HostName.IsMatch(name) && Name.Match(text) is { Success: true } host) Count("", host);
    }

    private void Count(string scheme, Match match)
    {
        string written = match.Groups["host"].Value, host = written.ToLowerInvariant();
        if (Formats.Contains(host) || host.StartsWith("schemas.", StringComparison.Ordinal) || host.StartsWith("xmlns.", StringComparison.Ordinal)) return;
        string address = scheme + host + (match.Groups["port"].Success ? ":" + match.Groups["port"].Value : "");
        // The format of some keys needs their capital letters.
        Count((SafeText.Secret(written) ?? SafeText.Secret(host)) != null ? scheme + Hidden : ScanText.Clean(address));
    }

    private void Count(string address)
    {
        _hosts[address] = _hosts.GetValueOrDefault(address) + 1;
    }

    private static Regex Create(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
}
