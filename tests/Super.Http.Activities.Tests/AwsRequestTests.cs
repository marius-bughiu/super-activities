using System.Text;
using Super.Shared;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class AwsRequestTests
{
    private const string Bucket = "https://examplebucket.s3.amazonaws.com";
    private static readonly AwsKeys Storage = new("AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", null);
    private static readonly AwsKeys Suite = new("AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY", null);
    private static readonly DateTimeOffset StorageTime = new(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SuiteTime = new(2015, 8, 30, 12, 36, 0, TimeSpan.Zero);

    private static Dictionary<string, string> Sign(string method, string url, string service, AwsKeys keys, DateTimeOffset now,
        string body = "", params (string, string)[] headers) =>
        AwsRequest.Sign(method, url, "us-east-1", service, headers.ToDictionary(h => h.Item1, h => h.Item2), Encoding.UTF8.GetBytes(body), keys, now);

    // The four examples of "Signature Calculations for the Authorization Header" in the Amazon S3 API Reference.
    [Theory]
    [InlineData("GET", "/test.txt", "", "host;range;x-amz-content-sha256;x-amz-date", "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", "Range", "bytes=0-9")]
    [InlineData("PUT", "/test$file.text", "Welcome to Amazon S3.", "date;host;x-amz-content-sha256;x-amz-date;x-amz-storage-class",
        "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd", "Date", "Fri, 24 May 2013 00:00:00 GMT", "x-amz-storage-class", "REDUCED_REDUNDANCY")]
    [InlineData("GET", "/?lifecycle", "", "host;x-amz-content-sha256;x-amz-date", "fea454ca298b7da1c68078a5d1bdbfbbe0d65c699e0f91ac7a200a0136783543")]
    [InlineData("GET", "/?prefix=J&max-keys=2", "", "host;x-amz-content-sha256;x-amz-date", "34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7")]
    public void MatchesThePublishedStorageExamples(string method, string path, string body, string signed, string signature, params string[] headers)
    {
        var given = headers.Chunk(2).Select(pair => (pair[0], pair[1])).ToArray();
        var result = Sign(method, Bucket + path, "s3", Storage, StorageTime, body, given);
        Assert.Equal("AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request, SignedHeaders=" +
            $"{signed}, Signature={signature}", result["Authorization"]);
        Assert.Equal("20130524T000000Z", result["x-amz-date"]);
        Assert.Equal(64, result["x-amz-content-sha256"].Length);
        // The request gets everything that the signature covers, except the host, which the client writes itself.
        Assert.Equal(signed.Split(';').Where(name => name != "host").Append("authorization").Order(),
            result.Keys.Select(name => name.ToLowerInvariant()).Order());
    }

    // The example of the IAM User Guide for a request with Signature Version 4.
    [Fact]
    public void MatchesThePublishedQueryExample()
    {
        var result = Sign("GET", "https://iam.amazonaws.com/?Action=ListUsers&Version=2010-05-08", "iam", Suite, SuiteTime, "",
            ("Content-Type", "application/x-www-form-urlencoded; charset=utf-8"));
        Assert.EndsWith("SignedHeaders=content-type;host;x-amz-date, Signature=5d672d79c15b13162d9279b0855cfba6789a8edb4c82c400e06b5924a6f2b5d7",
            result["Authorization"]);
        Assert.False(result.ContainsKey("x-amz-content-sha256"));
    }

    // AWS: "Each path segment must be URI-encoded twice (except for Amazon S3 which only gets URI-encoded once)."
    // The first encoding is the one that the client sends. An own calculation in Python with the path
    // /prod/a%2520b/%25E1%2588%25B4%21 made the expected value.
    [Theory]
    [InlineData("/prod/a%20b/%E1%88%B4!")]
    [InlineData("/prod/a%20b/ሴ!")]
    [InlineData("/prod//x/../a%20b/ሴ!")]
    public void EncodesThePathTwiceOutsideStorage(string path) =>
        Assert.EndsWith("Signature=a702c66adc964d462b1f3e61b52c25559bc668fa8846ea516431b02670366e6d",
            Sign("GET", "https://example.amazonaws.com" + path, "execute-api", Suite, SuiteTime)["Authorization"]);

    // By the S3 API Reference, the canonical request never encodes the slash of an object key. An address can have it as %2F,
    // for example if a workflow encodes the whole key at once.
    [Fact]
    public void ASlashOfAnObjectKeyIsSignedAsASlash()
    {
        string Of(string service, string path) => Sign("GET", Bucket + path, service, Storage, StorageTime)["Authorization"];
        foreach (string service in new[] { "s3", "s3-object-lambda", "s3-outposts" })
        {
            Assert.Equal(Of(service, "/photos/Jan/a%20b.jpg"), Of(service, "/photos%2FJan%2fa%20b.jpg"));
            Assert.Equal(Of(service, "/photos//a/"), Of(service, "/photos%2F%2Fa%2F"));
            // A key can also contain the text %2F itself.
            Assert.NotEqual(Of(service, "/photos/a"), Of(service, "/photos%252Fa"));
        }
        // For the other services these are two different paths.
        Assert.NotEqual(Of("execute-api", "/photos/a"), Of("execute-api", "/photos%2Fa"));
    }

    // S3 reads a plain plus sign in the path as a space, so the request would be for another object.
    [Fact]
    public void APlainPlusSignInAnObjectKeyIsAnError()
    {
        string Of(string service, string path) => Sign("GET", Bucket + path, service, Storage, StorageTime)["Authorization"];
        Assert.Equal("Write a space in the address as %20 and a plus sign as %2B.",
            Assert.Throws<SignatureSettingsException>(() => Of("s3", "/a+b.txt")).Message);
        Assert.NotEqual(Of("s3", "/a%20b.txt"), Of("s3", "/a%2Bb.txt"));
        Assert.NotEmpty(Of("execute-api", "/a+b"));
    }

    [Fact]
    public void AQuestionMarkInTheQueryIsSigned()
    {
        string Of(string query) => Sign("GET", "https://example.amazonaws.com/" + query, "service", Suite, SuiteTime)["Authorization"];
        Assert.Equal(Of("?%3Fa=1"), Of("??a=1"));
        Assert.NotEqual(Of("?a=1"), Of("??a=1"));
        Assert.Equal(Of(""), Of("?"));
    }

    // An own calculation in Python made these two signatures of a request with a body.
    private const string Document = "{\"title\":\"a\"}", DocumentHash = "c66a6f9e3a6339f6c80c5fb40a9c15c11878e8aae519469861478ff8643b0f4f";

    [Theory]
    [InlineData(null)]
    [InlineData(DocumentHash)]
    public void OpenSearchServerlessGetsTheHashOfTheBody(string? given)
    {
        var result = Sign("POST", "https://id.us-east-1.aoss.amazonaws.com/index/_doc", "aoss", Suite, SuiteTime, Document,
            given == null ? [] : [("X-Amz-Content-Sha256", given)]);
        Assert.Equal(DocumentHash, result["x-amz-content-sha256"]);
        Assert.EndsWith("SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature=1e5705d1cbc28e5f56ee2488c331318f483ecfa36aef9e6a94c98fef2ac229b7",
            result["Authorization"]);
    }

    [Fact]
    public void TheAuthorCanLeaveTheBodyOutOfTheSignature()
    {
        Dictionary<string, string> Unsigned(string body) => Sign("POST", "https://service.vpc-lattice-svcs.us-east-1.on.aws/index/_doc",
            "vpc-lattice-svcs", Suite, SuiteTime, body, ("x-amz-content-sha256", "UNSIGNED-PAYLOAD"));
        var result = Unsigned(Document);
        Assert.Equal("UNSIGNED-PAYLOAD", result["x-amz-content-sha256"]);
        Assert.EndsWith("Signature=794b0a10eba44ada2bbcc4901d1db4d65eb2c06eaadb915778ea46fdfef6393e", result["Authorization"]);
        Assert.Equal(result["Authorization"], Unsigned("other")["Authorization"]);
    }

    [Theory]
    [InlineData("service")]
    [InlineData("s3")]
    [InlineData("aoss")]
    public void RefusesTheHashOfAnotherBody(string service)
    {
        foreach (string value in new[] { "", "unsigned-payload", DocumentHash.ToUpperInvariant(), "STREAMING-AWS4-HMAC-SHA256-PAYLOAD", new string('0', 64) })
            Assert.Contains("must be the SHA-256 hash of the body", Assert.Throws<SignatureSettingsException>(() =>
                Sign("POST", Bucket + "/a", service, Storage, StorageTime, Document, ("X-Amz-Content-Sha256", value))).Message);
    }

    [Fact]
    public void ASessionTokenIsSentAndSigned()
    {
        var keys = new AwsKeys(Suite.Id, Suite.Secret, "session-token");
        var result = Sign("GET", "https://example.amazonaws.com/", "service", keys, SuiteTime);
        Assert.Equal("session-token", result["x-amz-security-token"]);
        Assert.Contains("SignedHeaders=host;x-amz-date;x-amz-security-token,", result["Authorization"]);
        Assert.DoesNotContain(Suite.Secret, string.Join(' ', result.Values));
    }

    [Theory]
    [InlineData("http://example.amazonaws.com/")]
    [InlineData("https://user@example.amazonaws.com/")]
    [InlineData("https://example.amazonaws.com/?a=1#part")]
    [InlineData("https://example.amazonaws.com/?a=b+c")]
    [InlineData("https://example.amazonaws.com/a b")]
    [InlineData("example.amazonaws.com")]
    [InlineData(null)]
    public void RefusesAnAddressThatItCannotSign(string? url) =>
        Assert.Throws<SignatureSettingsException>(() => Sign("GET", url!, "service", Suite, SuiteTime));

    [Theory]
    [InlineData("Authorization", "x")]
    [InlineData("X-Amz-Date", "20150830T123600Z")]
    [InlineData("X-Amz-Security-Token", "x")]
    [InlineData("X-Amz-Content-Sha256", "x")]
    [InlineData("Host", "example.org")]
    [InlineData("X-Name", "ü")]
    [InlineData("X-Name", "a\r\nX-Other: b")]
    [InlineData("X Name", "a")]
    [InlineData("", "a")]
    public void RefusesAHeaderThatItAddsOrThatIsUnsafe(string name, string value) =>
        Assert.Throws<SignatureSettingsException>(() => Sign("GET", "https://example.amazonaws.com/", "service", Suite, SuiteTime, "", (name, value)));

    [Fact]
    public void RefusesIncompleteInputs()
    {
        void Refuse(string method = "GET", string region = "us-east-1", string service = "s3", string id = "AKID", string secret = "secret", string? token = null) =>
            Assert.Throws<SignatureSettingsException>(() => AwsRequest.Sign(method, Bucket, region, service, null, [], new(id, secret, token), SuiteTime));
        Refuse(method: "get");
        Refuse(method: "");
        Refuse(region: "US East");
        Refuse(region: "us-east-1\n");
        Refuse(service: "");
        Refuse(id: "a/b");
        Refuse(secret: "");
        Refuse(secret: "with space");
        Refuse(token: "");
        Assert.NotEmpty(AwsRequest.Sign("GET", Bucket, "us-east-1", "s3", null, [], Suite, SuiteTime));
    }
}
