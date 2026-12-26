using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Super.Shared;

namespace Super.Http.Activities;

/// <summary>Headers of an AWS request that another activity sends.</summary>
internal static class AwsRequest
{
    // These services read the path once. Every other service reads it twice.
    private static readonly string[] Storage = ["s3", "s3-object-lambda", "s3-outposts"];
    private static readonly string[] Reserved = ["host", "authorization", "x-amz-date", "x-amz-security-token"];

    // The hash of the body as a header is a requirement of S3 and of OpenSearch Serverless.
    // https://docs.aws.amazon.com/opensearch-service/latest/developerguide/serverless-clients.html#serverless-signing
    private const string Search = "aoss";
    // VPC Lattice accepts only this text instead of the hash.
    // https://docs.aws.amazon.com/vpc-lattice/latest/ug/sigv4-authenticated-requests.html
    private const string Unsigned = "UNSIGNED-PAYLOAD";

    /// <summary>The given headers together with the new ones.</summary>
    internal static Dictionary<string, string> Sign(string? method, string? address, string? region, string? service,
        IReadOnlyDictionary<string, string>? headers, byte[] body, AwsKeys keys, DateTimeOffset now)
    {
        Uri url;
        try { url = OAuthEndpoint.Https(address); }
        catch (OAuthFailure) { throw Invalid("The URL is not an HTTPS address, or it contains a space, a user name or a fragment."); }
        bool storage = Storage.Contains(service);
        // Services read a plain plus sign in the query in different ways. S3 reads one in the path as a space.
        if ((storage ? url.PathAndQuery : url.Query).Contains('+')) throw Invalid("Write a space in the address as %20 and a plus sign as %2B.");
        if (!Regex.IsMatch(method ?? "", @"^[A-Z]{1,20}\z")) throw Invalid("Write the method in capital letters, such as GET.");
        if (!Regex.IsMatch(region ?? "", @"^[a-z0-9-]{1,64}\z") || !Regex.IsMatch(service ?? "", @"^[a-z0-9-]{1,64}\z"))
            throw Invalid("Check the region and the service, such as eu-central-1 and execute-api.");
        if (!Regex.IsMatch(keys.Id, @"^\w{1,128}\z", RegexOptions.ECMAScript) || !Visible(keys.Secret) || keys.Token != null && !Visible(keys.Token))
            throw Invalid("Check the access key ID, the secret access key and the session token.");

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            // AWS and the client can treat other characters in different ways. Then the signature is wrong or covers another value.
            if (!Regex.IsMatch(name, @"^[A-Za-z0-9-]{1,128}\z") || value == null || value.Any(c => c is < ' ' or > '~'))
                throw Invalid("A header has a name or a value that AWS cannot check.");
            if (Reserved.Contains(name, StringComparer.OrdinalIgnoreCase)) throw Invalid($"Leave out the header {name.ToLowerInvariant()}. This step adds it.");
            if (!result.TryAdd(name, value)) throw Invalid("A header is there more than once.");
        }
        string payload = AwsSignature.Hex(SHA256.HashData(body));
        if (result.TryGetValue(AwsSignature.ContentHash, out string? given))
        {
            if (given != payload && given != Unsigned)
                throw Invalid($"The header {AwsSignature.ContentHash} must be the SHA-256 hash of the body in lower case or {Unsigned}.");
            payload = given;
        }
        else if (storage || service == Search) result.Add(AwsSignature.ContentHash, payload);
        foreach (var (name, value) in AwsSignature.Headers(method!, url, storage ? AwsSignature.Path(url) : AwsSignature.PathTwice(url),
                     result.ToArray(), payload, keys, region!, service!, now.UtcDateTime))
            result.Add(name, value);
        return result;
    }

    private static bool Visible(string text) => text.Length is > 0 and <= 16384 && text.All(c => c is >= '!' and <= '~');

    private static SignatureSettingsException Invalid(string message) => new(message);
}
