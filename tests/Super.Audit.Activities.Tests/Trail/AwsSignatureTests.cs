using System.Text;
using Super.Shared;
using Xunit;

namespace Super.Audit.Activities.Tests;

// The expected signatures come from the Signature Version 4 test suite that AWS publishes in
// https://github.com/awslabs/aws-c-auth/tree/main/tests/aws-signing-test-suite/v4 (Apache-2.0).
public sealed class AwsSignatureTests
{
    private static readonly DateTime Time = new(2015, 8, 30, 12, 36, 0, DateTimeKind.Utc);
    private static readonly AwsKeys Keys = new("AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY", null);

    private static string Sign(HttpRequestMessage request, AwsKeys? keys = null, byte[]? body = null)
    {
        AwsSignature.Sign(request, body ?? [], keys ?? Keys, "us-east-1", "service", Time);
        string value = Assert.Single(request.Headers.GetValues("Authorization"));
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, SignedHeaders=", value);
        Assert.Equal("20150830T123600Z", Assert.Single(request.Headers.GetValues("x-amz-date")));
        return value[(value.IndexOf("SignedHeaders=", StringComparison.Ordinal) + 14)..].Replace(" Signature=", "");
    }

    private static HttpRequestMessage Get(string path) => new(HttpMethod.Get, "https://example.amazonaws.com" + path);

    [Theory]
    [InlineData("/", "5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31")]
    [InlineData("/?Param-3=Value3&Param=Value2&%E1%88%B4=Value1", "371d3713e185cc334048618a97f809c9ffe339c62934c032af5a0e595648fcac")]
    [InlineData("/ሴ", "8318018e0b0f223aa2bbf98705b62bb787dc9c0e678f255a891fd03141be5d85")]
    [InlineData("/example space/", "652487583200325589f1fba4c7e578f72c47cb61beeca81406b39ddec1366741")]
    public void AGetHasThePublishedSignature(string path, string expected) =>
        Assert.Equal("host;x-amz-date," + expected, Sign(Get(path)));

    [Fact]
    public void ASessionTokenIsSigned() => Assert.Equal(
        "host;x-amz-date;x-amz-security-token,07ec1639c89043aa0e3e2de82b96708f198cceab042d4a97044c66dd9f74e7f8",
        Sign(Get("/"), new("AKIDEXAMPLE", Keys.Secret, "6e86291e8372ff2a2260956d9b8aae1d763fbf315fa00fa31553b73ebf194267")));

    [Fact]
    public void ABodyAndItsHeadersAreSigned()
    {
        byte[] body = Encoding.ASCII.GetBytes("Param1=value1");
        var request = new HttpRequestMessage(HttpMethod.Post, "https://example.amazonaws.com/") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/x-www-form-urlencoded");
        request.Content.Headers.ContentLength = body.Length;
        request.Headers.Add(AwsSignature.ContentHash, "9095672bbd1f56dfc5b65f3e153adc8731a4a654192329106275f4c7b24d0b6e");
        Assert.Equal("content-length;content-type;host;x-amz-content-sha256;x-amz-date," +
            "d3875051da38690788ef43de4db0d8f280229d82040bfac253562e56c3f20e0b", Sign(request, body: body));
    }

    [Fact]
    public void SpacesInAHeaderAreTrimmed()
    {
        var request = Get("/");
        request.Headers.TryAddWithoutValidation("My-Header1", " value1");
        request.Headers.TryAddWithoutValidation("My-Header2", " \"a   b   c\"");
        Assert.Equal("host;my-header1;my-header2;x-amz-date,acc3ed3afb60bb290fc8d2dd0098b9911fcaa05412b367055dee359757a9c736", Sign(request));
    }

    [Fact]
    public void ChinaHasItsOwnDomain()
    {
        Assert.Equal("https://kms.eu-central-1.amazonaws.com", AwsSignature.Endpoint("kms", "eu-central-1"));
        Assert.Equal("https://kms.cn-north-1.amazonaws.com.cn", AwsSignature.Endpoint("kms", "cn-north-1"));
    }

    [Fact]
    public void KeysNeverShowTheirValues() => Assert.DoesNotContain(Keys.Secret, Keys.ToString()!);
}
