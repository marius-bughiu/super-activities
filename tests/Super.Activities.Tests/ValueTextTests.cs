using System.Globalization;
using System.Net;
using System.Security;
using System.Text.Json;
using Xunit;

namespace Super.Activities.Tests;

public sealed class ValueTextTests
{
    private const string Secret = "synthetic-secret";

    public static TheoryData<object?, string> SimpleValues => new()
    {
        { null, "null" },
        { "Running", "\"Running\"" },
        { 'x', "\"x\"" },
        { true, "True" },
        { 42, "42" },
        { -1234.5, "-1234.5" },
        { 1.50m, "1.50" },
        { DayOfWeek.Monday, "Monday" },
        { Guid.Empty, "00000000-0000-0000-0000-000000000000" },
        { new DateTime(2026, 7, 6, 5, 4, 3, DateTimeKind.Utc), "2026-07-06T05:04:03.0000000Z" },
        { new DateTimeOffset(2026, 7, 6, 5, 4, 3, TimeSpan.FromHours(2)), "2026-07-06T05:04:03.0000000+02:00" },
        { new DateOnly(2026, 7, 6), "2026-07-06" },
        { new TimeOnly(5, 4, 3), "05:04:03.0000000" },
        { TimeSpan.FromSeconds(90), "00:01:30" }
    };

    [Theory]
    [MemberData(nameof(SimpleValues), DisableDiscoveryEnumeration = true)]
    public void SimpleValuesKeepTheirTextInEveryCulture(object? value, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try { Assert.Equal(expected, ValueText.Describe(value)); }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    public static TheoryData<object, string> OtherValues => new()
    {
        { new SecureString(), "System.Security.SecureString" },
        { new NetworkCredential("user", Secret), "System.Net.NetworkCredential" },
        { new[] { Secret }, "System.String[]" },
        { new Dictionary<string, object> { ["token"] = Secret }, "System.Collections.Generic.Dictionary`2[System.String,System.Object]" },
        { JsonSerializer.SerializeToElement(new { token = Secret }), "System.Text.Json.JsonElement" },
        { new Uri("https://example.invalid/?token=" + Secret), "System.Uri" },
        { new InvalidOperationException(Secret), "System.InvalidOperationException" },
        { new Response(Secret), "Super.Activities.Tests.ValueTextTests+Response" }
    };

    [Theory]
    [MemberData(nameof(OtherValues), DisableDiscoveryEnumeration = true)]
    public void OtherValuesAreNamedByTypeOnly(object value, string type) =>
        Assert.Equal($"[{type}]", ValueText.Describe(value));

    // A record prints every property in its own ToString.
    private sealed record Response(string Token);

    [Fact]
    public void LongTextIsCutWithoutSplittingACharacter()
    {
        var text = new string('a', ValueText.MaxLength - 1);
        Assert.Equal($"\"{text}b\"", ValueText.Describe(text + "b"));
        Assert.Equal($"\"{text}b\"...[truncated, 201 chars]", ValueText.Describe(text + "bc"));
        Assert.Equal($"\"{text}\"...[truncated, 201 chars]", ValueText.Describe(text + "\U0001F600"));
    }

    [Fact]
    public void TextStaysOnOneLine() =>
        Assert.Equal("\"a  b [31m c d e\"", ValueText.Describe("a\r\nb\u001b[31m\u2028c\u2029d\0e"));
}
