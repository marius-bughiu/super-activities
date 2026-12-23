namespace Super.AppInsights.Activities;

/// <summary>Validates the Studio setting before the SDK can select a destination.</summary>
internal sealed class AppInsightsConnection
{
    internal const int MaxLength = 4096;
    private const string KeyName = "InstrumentationKey";
    private const string KeyError = "InstrumentationKey must be a GUID with hyphens.";

    private AppInsightsConnection(string? error, string? value = null, bool global = false, Uri? endpoint = null)
        => (Error, Value, UsesGlobalEndpoint, Endpoint) = (error, value, global, endpoint);

    // Error messages are suitable for Studio and Robot logs. Never include a supplied name or value.
    internal string? Error { get; }
    internal string? Value { get; }
    internal bool UsesGlobalEndpoint { get; }
    internal Uri? Endpoint { get; }

    internal static AppInsightsConnection Parse(string input)
    {
        var text = input.Trim();
        if (text.Length > 0 && (text[0] is '"' or '\'' || text[^1] is '"' or '\''))
        {
            if (text.Length < 2 || text[0] != text[^1])
                return new("The quotes around the connection string do not match.");
            text = text[1..^1].Trim();
        }
        if (text.Length > MaxLength)
            return new("The connection string exceeds 4,096 characters.");
        if (!text.Contains('='))
        {
            if (!Guid.TryParseExact(text, "D", out _)) return new(KeyError);
            return new(null, $"{KeyName}={text}", global: true, endpoint: GlobalEndpoint);
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0].Equals(KeyName, StringComparison.OrdinalIgnoreCase) && parts[1].Length == 0)
                return new("InstrumentationKey is required.");
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0 || parts[0].Any(char.IsWhiteSpace))
                return new("Expected semicolon-separated name=value pairs with nonempty names and values.");
            if (!fields.TryAdd(parts[0], parts[1]))
                return new("A connection string field occurs more than once.");
        }

        if (!fields.TryGetValue(KeyName, out var key)) return new("InstrumentationKey is required.");
        if (!Guid.TryParseExact(key, "D", out _)) return new(KeyError);
        if (fields.TryGetValue("Authorization", out var auth) && !auth.Equals("ikey", StringComparison.OrdinalIgnoreCase))
            return new("Only Authorization=ikey is supported.");
        if (fields.TryGetValue("EndpointSuffix", out var suffix) && Uri.CheckHostName(suffix) != UriHostNameType.Dns)
            return new("EndpointSuffix must be a DNS suffix without a scheme, port or path.");
        if (suffix != null && fields.TryGetValue("Location", out var location) &&
            !location.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'))
            return new("Location must contain only letters and digits when using EndpointSuffix.");

        // The SDK also parses these endpoints when the corresponding services are unused.
        foreach (var name in new[] { "IngestionEndpoint", "LiveEndpoint", "ProfilerEndpoint", "SnapshotEndpoint" })
        {
            if (fields.TryGetValue(name, out var value) &&
                (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
                 uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
                 uri.Query.Length != 0 || uri.Fragment.Length != 0))
                return new($"{name} must be an absolute HTTP or HTTPS base URL without credentials, query or fragment.");
        }

        // Match Azure Monitor's connection string precedence and the path appended by
        // ApplicationInsightsRestClient. The probe never needs the instrumentation key.
        bool global = suffix == null && !fields.ContainsKey("IngestionEndpoint");
        var endpoint = GlobalEndpoint;
        if (!global)
        {
            var prefix = fields.TryGetValue("Location", out var region) ? region + "." : string.Empty;
            string url = fields.GetValueOrDefault("IngestionEndpoint") ?? $"https://{prefix}dc.{suffix}";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address))
                return new("The ingestion endpoint is invalid.");
            // The SDK treats "/" as an empty base path but retains every slash on
            // a non-root path before appending its own separator.
            string separator = address.AbsolutePath == "/" ? string.Empty : "/";
            endpoint = new Uri(address.AbsoluteUri + separator + "v2.1/track");
        }

        // Preserve portal-supplied fields such as ApplicationId and AADAudience.
        return new(null, string.Join(";", fields.Select(f => $"{f.Key}={f.Value}")),
            global, endpoint);
    }

    private static readonly Uri GlobalEndpoint = new("https://dc.services.visualstudio.com/v2.1/track");
}
