using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.Http.Activities;

/// <summary>Sender whose signature format the step knows.</summary>
public enum WebhookPreset
{
    /// <summary>Standard Webhooks with a shared secret, signature version v1. The default.</summary>
    StandardWebhooks,
    /// <summary>GitHub with the header X-Hub-Signature-256.</summary>
    GitHub,
    /// <summary>Stripe with the header Stripe-Signature.</summary>
    Stripe,
    /// <summary>Slack with the header X-Slack-Signature.</summary>
    Slack,
    /// <summary>Shopify with the header X-Shopify-Hmac-SHA256.</summary>
    Shopify,
    /// <summary>Another sender that uses HMAC. Describe its format in the custom properties.</summary>
    Custom
}

/// <summary>Hash of a custom webhook signature.</summary>
public enum WebhookHash
{
    /// <summary>HMAC with SHA-256. The default.</summary>
    Sha256,
    /// <summary>HMAC with SHA-384.</summary>
    Sha384,
    /// <summary>HMAC with SHA-512.</summary>
    Sha512
}

/// <summary>How the header of a custom webhook writes the signature.</summary>
public enum WebhookSignatureEncoding
{
    /// <summary>Hexadecimal digits. The default.</summary>
    Hex,
    /// <summary>Base64 with the standard alphabet.</summary>
    Base64
}

/// <summary>Checks the HMAC signature of a request that the workflow received.</summary>
internal sealed class WebhookVerifier
{
    private const string BodyMark = "{body}", TimeMark = "{timestamp}", IdMark = "{id}";
    private const int MaxHeader = 8192;

    internal string SignatureHeader { get; init; } = "";
    internal string Prefix { get; init; } = "";
    internal string? TimestampHeader { get; init; }
    internal string? IdHeader { get; init; }
    internal string Template { get; init; } = BodyMark;
    /// <summary>No separator stands between the timestamp and the body, so only a timestamp of one length shows where it ends.</summary>
    internal bool OnlyMilliseconds { get; init; }
    internal HashAlgorithmName Hash { get; init; } = HashAlgorithmName.SHA256;
    internal WebhookSignatureEncoding Encoding { get; init; }
    internal SecretEncoding SecretEncoding { get; init; }
    /// <summary>Separates several signatures in one header, for a sender that changes its secret.</summary>
    internal char? Separator { get; init; }
    /// <summary>Stripe puts the time into the signature header, as in t=1,v1=ab.</summary>
    internal bool TimeInSignature { get; init; }

    internal bool HasTime => TimestampHeader != null || TimeInSignature;

    internal static WebhookVerifier For(WebhookPreset preset) => preset switch
    {
        WebhookPreset.StandardWebhooks => new()
        {
            SignatureHeader = "webhook-signature", Prefix = "v1,", Separator = ' ', IdHeader = "webhook-id",
            TimestampHeader = "webhook-timestamp", Template = "{id}.{timestamp}.{body}",
            Encoding = WebhookSignatureEncoding.Base64, SecretEncoding = SecretEncoding.Base64
        },
        WebhookPreset.GitHub => new() { SignatureHeader = "X-Hub-Signature-256", Prefix = "sha256=" },
        WebhookPreset.Stripe => new()
        {
            SignatureHeader = "Stripe-Signature", Prefix = "v1=", Separator = ',', TimeInSignature = true, Template = "{timestamp}.{body}"
        },
        WebhookPreset.Slack => new()
        {
            SignatureHeader = "X-Slack-Signature", Prefix = "v0=", TimestampHeader = "X-Slack-Request-Timestamp",
            Template = "v0:{timestamp}:{body}"
        },
        WebhookPreset.Shopify => new() { SignatureHeader = "X-Shopify-Hmac-SHA256", Encoding = WebhookSignatureEncoding.Base64 },
        _ => throw new SignatureSettingsException("Choose one of the listed senders.")
    };

    /// <summary>The format of another sender. A timestamp that the signature does not cover proves nothing, so it is refused.</summary>
    internal static WebhookVerifier Custom(string? header, string? prefix, WebhookSignatureEncoding encoding, WebhookHash hash,
        string? timestampHeader, string? template, SecretEncoding secretEncoding)
    {
        template = string.IsNullOrEmpty(template) ? BodyMark : template;
        timestampHeader = string.IsNullOrWhiteSpace(timestampHeader) ? null : timestampHeader;
        if (string.IsNullOrWhiteSpace(header)) throw new SignatureSettingsException("Name the header that has the signature.");
        if (template.Split(BodyMark).Length != 2)
            throw new SignatureSettingsException("The signed content must contain {body} exactly once.");
        if (template.Contains(TimeMark, StringComparison.Ordinal) != (timestampHeader != null))
            throw new SignatureSettingsException("Set the timestamp header and use {timestamp} in the signed content, or leave out both.");
        return new()
        {
            SignatureHeader = header, Prefix = prefix ?? "", TimestampHeader = timestampHeader, Template = template,
            // A digit separates nothing, because the timestamp has only digits.
            OnlyMilliseconds = Regex.IsMatch(template, @"\{timestamp\}[0-9]*\{body\}|\{body\}[0-9]*\{timestamp\}"),
            Encoding = Enum.IsDefined(encoding) ? encoding : throw new SignatureSettingsException("Choose one of the listed encodings."),
            SecretEncoding = secretEncoding,
            Hash = hash switch
            {
                WebhookHash.Sha256 => HashAlgorithmName.SHA256, WebhookHash.Sha384 => HashAlgorithmName.SHA384,
                WebhookHash.Sha512 => HashAlgorithmName.SHA512, _ => throw new SignatureSettingsException("Choose one of the listed hashes.")
            }
        };
    }

    /// <summary>The bytes of a secret as the sender hands it out.</summary>
    internal byte[] Secret(string? text)
    {
        const string prefix = "whsec_";
        // Standard Webhooks puts this prefix before the Base64 text. For Stripe it is a part of the secret.
        if (IdHeader != null && text?.StartsWith(prefix, StringComparison.Ordinal) == true) text = text[prefix.Length..];
        return SecretText.Decode(text, SecretEncoding);
    }

    /// <summary>Compare the signatures in the headers with those of the body. Throws a rejection if none matches.</summary>
    internal void Check(IReadOnlyDictionary<string, string>? headers, byte[] body, byte[][] secrets, int toleranceSeconds, DateTimeOffset now)
    {
        string header = Header(headers, SignatureHeader);
        string[] parts = Separator is { } separator
            ? header.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [header];
        string? time = null;
        if (TimeInSignature)
        {
            var times = parts.Where(part => part.StartsWith("t=", StringComparison.Ordinal)).ToArray();
            time = times.Length == 1 ? times[0][2..] : throw new SignatureRejectedException("The signature header has no single timestamp.");
        }
        else if (TimestampHeader != null) time = Header(headers, TimestampHeader);
        // Check the form first. Only digits can be a part of the signed text. The parser alone also takes NUL characters at the end.
        long? stamp = time == null ? null : time.Length <= 13 && time.All(c => c is >= '0' and <= '9')
            && long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out long value)
            ? value : throw new SignatureRejectedException("The timestamp is not a Unix time.");
        // HubSpot and Cashfree send 13 digits here. If 10 digits were valid too, three digits could move from the body into the timestamp or back
        // and the signature would still match.
        if (OnlyMilliseconds && stamp is not >= 1_000_000_000_000)
            throw new SignatureRejectedException("The signed content has no separator between the timestamp and the body, so the timestamp must be in milliseconds.");
        string? id = IdHeader == null ? null : Header(headers, IdHeader);
        // The full stop separates the parts of the signed text. An ID with one could move the border between them.
        if (id?.Contains('.') == true) throw new SignatureRejectedException("The message ID contains a full stop.");

        byte[] content = Content(body, time, id);
        var expected = secrets.Select(secret => JwtAlgorithms.Hmac(Hash, secret, content)).ToArray();
        bool matches = false;
        foreach (string part in parts)
        {
            if (!part.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            string text = part[Prefix.Length..];
            byte[]? given = Encoding == WebhookSignatureEncoding.Hex ? SecretText.Hex(text) : SecretText.Base64(text);
            // No early exit: the time shows neither which secret matches nor how many bytes are right.
            foreach (byte[] mac in expected) matches |= given != null && CryptographicOperations.FixedTimeEquals(given, mac);
        }
        if (!matches) throw new SignatureRejectedException("The signature does not match the body and the secret.");
        if (stamp is not { } seconds) return;
        // Some senders count milliseconds. In seconds such a number would be after the year 5000.
        double age = now.ToUnixTimeMilliseconds() / 1000d - (seconds >= 100_000_000_000 ? seconds / 1000d : seconds);
        if (Math.Abs(age) > toleranceSeconds) throw new SignatureRejectedException("The timestamp is outside the replay window.");
    }

    // Replace each mark once, so that a value never becomes a mark.
    private byte[] Content(byte[] body, string? time, string? id)
    {
        int split = Template.IndexOf(BodyMark, StringComparison.Ordinal);
        byte[] Text(string part) => System.Text.Encoding.UTF8.GetBytes(string.Join(time, part.Split(TimeMark).Select(item => id == null ? item : item.Replace(IdMark, id))));
        return [.. Text(Template[..split]), .. body, .. Text(Template[(split + BodyMark.Length)..])];
    }

    private static string Header(IReadOnlyDictionary<string, string>? headers, string name)
    {
        var values = (headers ?? new Dictionary<string, string>()).Where(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
            .Select(header => header.Value).ToArray();
        if (values.Length > 1) throw new SignatureRejectedException($"The header {name} is there more than once.");
        return values.Length == 1 && values[0] is { Length: > 0 and <= MaxHeader } value && !string.IsNullOrWhiteSpace(value) ? value.Trim()
            : throw new SignatureRejectedException($"The header {name} is missing.");
    }
}
