using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>What a token must match. Every value comes from the author, never from the token.</summary>
internal sealed class JwtRules
{
    internal JwtAlgorithm[] Algorithms { get; init; } = [];
    internal string Issuer { get; init; } = "";
    internal string Audience { get; init; } = "";
    internal int ToleranceSeconds { get; init; }

    /// <summary>Read the allow-list. Its members use either shared secrets or public keys, never both.</summary>
    internal static JwtAlgorithm[] Allow(string? list)
    {
        var names = (list ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        // Enum.Parse would also accept a number.
        var algorithms = names.Select(name => Array.IndexOf(Enum.GetNames<JwtAlgorithm>(), name)).ToArray();
        if (algorithms.Length == 0 || algorithms.Contains(-1))
            throw new SignatureSettingsException("List the allowed algorithms by name, such as RS256 or ES256.");
        var result = algorithms.Select(index => (JwtAlgorithm)index).Distinct().ToArray();
        return result.All(item => item.IsSecret()) || !result.Any(item => item.IsSecret()) ? result
            : throw new SignatureSettingsException("The allowed algorithms mix shared secrets with public keys. Use one kind.");
    }
}

/// <summary>A signed token in compact form. RFC 7515 and RFC 7519.</summary>
internal sealed class JwtToken
{
    internal const int MaxLength = 64 * 1024;
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    internal JwtAlgorithm Algorithm { get; private init; }
    internal string? KeyId { get; private init; }
    internal string HeaderJson { get; private init; } = "";
    internal string ClaimsJson { get; private init; } = "";
    internal byte[] Data { get; private init; } = [];
    internal byte[] Signature { get; private init; } = [];
    internal DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>Read the parts of a token without trusting them. The algorithm must be in the author's list.</summary>
    internal static JwtToken Read(string? text, JwtAlgorithm[] allowed)
    {
        var parts = text is { Length: > 0 and <= MaxLength } ? text.Split('.') : [];
        if (parts.Length != 3) throw Malformed();
        string header = Part(parts[0]);
        byte[] signature = SecretText.Base64Url(parts[2]) ?? throw Malformed();
        using var document = Parse(header) ?? throw Malformed();
        var root = document.RootElement;
        // A critical extension changes the meaning of the token. None is supported here.
        if (root.TryGetProperty("crit", out _)) throw new SignatureRejectedException("The token needs an extension that is not supported.");
        string? name = Text(root, "alg");
        var algorithm = allowed.Where(item => item.ToString() == name).ToArray();
        if (algorithm.Length == 0) throw new SignatureRejectedException("The token uses an algorithm that is not allowed.");
        if (signature.Length == 0) throw new SignatureRejectedException("The token has no signature.");
        return new JwtToken
        {
            Algorithm = algorithm[0], KeyId = Text(root, "kid"), HeaderJson = header, ClaimsJson = Part(parts[1]),
            Data = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Signature = signature
        };
    }

    /// <summary>Check the claims after the signature.</summary>
    internal void CheckClaims(JwtRules rules, DateTimeOffset now)
    {
        using var document = Parse(ClaimsJson) ?? throw Malformed();
        var claims = document.RootElement;
        if (Text(claims, "iss") != rules.Issuer) throw new SignatureRejectedException("The token has another issuer.");
        bool addressed = claims.TryGetProperty("aud", out var audience) && (audience.ValueKind == JsonValueKind.Array
            ? audience.EnumerateArray().Any(item => IsText(item, rules.Audience)) : IsText(audience, rules.Audience));
        if (!addressed) throw new SignatureRejectedException("The token is for another audience.");
        double seconds = now.ToUnixTimeMilliseconds() / 1000d;
        double expires = Time(claims, "exp") ?? throw new SignatureRejectedException("The token has no expiry time.");
        if (seconds >= expires + rules.ToleranceSeconds) throw new SignatureRejectedException("The token has expired.");
        if (Time(claims, "nbf") is { } start && seconds < start - rules.ToleranceSeconds)
            throw new SignatureRejectedException("The token is not valid yet.");
        ExpiresAt = DateTimeOffset.UnixEpoch.AddSeconds(Math.Floor(expires));
    }

    /// <summary>Create a token. The caller signs the text that this method passes.</summary>
    internal static string Create(JwtAlgorithm algorithm, string? keyId, string? issuer, string? subject, string? audience,
        string? claimsJson, int lifetimeSeconds, DateTimeOffset now, Func<byte[], byte[]> sign)
    {
        using var more = string.IsNullOrWhiteSpace(claimsJson) ? null : Parse(claimsJson) ??
            throw new SignatureSettingsException("The additional claims are not one JSON object with unique names.");
        long issued = now.ToUnixTimeSeconds();
        string claims = Json(writer =>
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var claim in more?.RootElement.EnumerateObject().ToArray() ?? [])
            {
                names.Add(claim.Name);
                claim.WriteTo(writer);
            }
            void Add(string name, string? value)
            {
                if (string.IsNullOrEmpty(value)) return;
                if (!names.Add(name)) throw new SignatureSettingsException($"The claim {name} is set twice.");
                writer.WriteString(name, value);
            }
            Add("iss", issuer);
            Add("sub", subject);
            Add("aud", audience);
            if (!names.Contains("iat")) writer.WriteNumber("iat", issued);
            if (names.Contains("exp")) throw new SignatureSettingsException("Set the expiry time with the lifetime, not with a claim.");
            writer.WriteNumber("exp", issued + lifetimeSeconds);
            if (!names.Contains("jti")) writer.WriteString("jti", Guid.NewGuid());
        });
        string header = Json(writer =>
        {
            writer.WriteString("alg", algorithm.ToString());
            writer.WriteString("typ", "JWT");
            if (!string.IsNullOrEmpty(keyId)) writer.WriteString("kid", keyId);
        });
        string text = Encode(header) + "." + Encode(claims);
        string token = text + "." + SecretText.ToBase64Url(sign(Encoding.ASCII.GetBytes(text)));
        return token.Length <= MaxLength ? token : throw new SignatureSettingsException("The token is larger than 64 KB.");
    }

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Encode(string text) => SecretText.ToBase64Url(Encoding.UTF8.GetBytes(text));

    private static string Part(string text)
    {
        try { return Strict.GetString(SecretText.Base64Url(text) ?? throw Malformed()); }
        catch (DecoderFallbackException) { throw Malformed(); }
    }

    // One object without a repeated name. Two readers of a repeated name can see different values.
    private static JsonDocument? Parse(string json)
    {
        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.EnumerateObject().All(property => names.Add(property.Name))) return document;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        document?.Dispose();
        return null;
    }

    private static string? Text(JsonElement root, string name)
    {
        try { return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null; }
        catch (InvalidOperationException) { throw Malformed(); }
    }

    private static bool IsText(JsonElement value, string expected) =>
        value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);

    private static double? Time(JsonElement claims, string name)
    {
        if (!claims.TryGetProperty(name, out var value)) return null;
        // The limit is the end of the year 9999.
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double seconds) && seconds is >= 0 and <= 253402300799
            ? seconds : throw new SignatureRejectedException($"The time {name} in the token is not valid.");
    }

    private static SignatureRejectedException Malformed() => new("The text is not a signed JSON Web Token.");
}
