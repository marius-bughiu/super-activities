using System.Reflection;
using System.Text.Json;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Guardrails.Activities.Tests;

public sealed class OutputPolicyTests
{
    private const string Policy = """
        {"allowedDomains":["docs.example"],"allowedUrls":["https://api.example/Status"],
         "secretPatterns":["CASE-[0-9]{4}"]}
        """;

    [Fact]
    public void StudioRegistersOneValidatedSettingAndTheReaderUsesThatSameKey()
    {
        SettingsCategory? category = null;
        SingleValueEditorDescription<string>? editor = null;
        var settings = Proxy.For<IActivitiesSettingsService>((method, args) =>
        {
            if (method == "AddCategory")
            {
                Assert.Null(category);
                category = Assert.IsType<SettingsCategory>(args[0]);
            }
            else
            {
                Assert.Equal("AddSetting", method);
                Assert.Same(category, args[0]);
                Assert.Null(editor);
                editor = Assert.IsType<SingleValueEditorDescription<string>>(args[1]);
            }
            return null;
        });
        var api = Proxy.For<IWorkflowDesignApi>((method, _) =>
            method == "get_Settings" ? settings : throw new NotSupportedException());
        new GuardrailsDesignRegistration().Initialize(api);

        Assert.Equal("Super.Guardrails", category!.Key);
        Assert.Equal("Super Guardrails", category.Header);
        Assert.Equal("Super.Guardrails.OutputPolicy", editor!.Key);
        Assert.Equal("Output policy", editor.Label);
        Assert.Empty(editor.DefaultValue);
        Assert.Empty(editor.Validate(""));
        Assert.Empty(editor.Validate(Policy));
        Assert.NotEmpty(editor.Validate("""{"maxLength":0}"""));
        var reader = new Settings(Policy);
        Assert.Empty(OutputPolicy.Read(reader).Check("docs.example"));
        Assert.Equal(editor.Key, Assert.Single(reader.Reads));
    }

    [Fact]
    public void UsesTheSharedOfflineDetectorsIncludingTheirFailureLimits()
    {
#pragma warning disable SUPEREXP001
        IRedactionDetector detector = OutputPolicy.Read(null).Detector;
        Assert.Same(RedactionDetectors.Default, detector);
        Assert.Same(typeof(IRedactionDetector).Assembly, typeof(RedactionDetectors).Assembly);
        Assert.IsType<RedactionDetectors>(Read(Policy).Detector);
#pragma warning restore SUPEREXP001
        Assert.Empty(OutputPolicy.Read(null).Check("CASE-1234"));
        var configured = Read(Policy);
        Assert.Equal(["output.sensitive"], configured.Check("CASE-1234 CASE-5678"));
        Assert.Equal(["output.sensitive"], configured.Check("4111 1111 1111 1111"));
        Assert.Contains("output.sensitive", configured.Check("person@docs.example"));
        Assert.Equal(["output.url", "output.sensitive"], configured.Check("CASE-1234 https://outside.example/"));
        Assert.Equal(["output.sensitive"], Read("""{"secretPatterns":["(?=x)"]}""").Check("x"));
        Assert.Equal(["output.sensitive"], Read("""{"secretPatterns":["x"]}""").Check(new string('x', 257)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Approved. Keep a copy of the receipt.")]
    [InlineData("Estimated cost: 49.95 at 12:45. Discount 15%.")]
    [InlineData("Use .NET 8.0, e.g. version 8.0.14.")]
    [InlineData("Résultat vérifié.\n確認しました。")]
    [InlineData("Order\u200B received\u200B. Next item.")]
    [InlineData("Leave the method early with if (password == null) return;")]
    public void OrdinaryProsePassesWithoutConfiguration(string text)
    {
        Assert.Empty(OutputPolicy.Read(null).Check(text));
        Assert.Empty(Read("  ").Check(text));
    }

    [Fact]
    public void DefaultDeniesDestinationsAndMeasuresUtf16BeforeDetection()
    {
        var policy = OutputPolicy.Read(new Settings(null));
        Assert.Equal(["output.url"], policy.Check("See docs.example"));
        Assert.Equal(["output.url"], policy.Check("https://docs.example"));
        Assert.Empty(policy.Check(new string('a', 8192)));
        Assert.Equal(["output.length"], policy.Check(new string('x', 8193)));
        var shortPolicy = Read("""{"maxLength":2}""");
        Assert.Empty(shortPolicy.Check("😀"));
        Assert.Equal(["output.length"], shortPolicy.Check("A😀"));
        Assert.Equal(["output.length"], shortPolicy.Check("https://unlisted.example"));
        Assert.Empty(Read("""{"maxLength":65536}""").Check(new string(' ', 65536)));
    }

    [Theory]
    [InlineData("Open DOCS.EXAMPLE.")]
    [InlineData("Read (https://docs.example/guide-1/a_2.0~draft)")]
    [InlineData("HTTPS://DOCS.EXAMPLE/")]
    [InlineData("https://api.example/Status")]
    [InlineData("See <https://docs.example> or \"https://api.example/Status\"")]
    [InlineData("docs.example, docs.example!")]
    public void PermitsOnlyTheSpecifiedHostsOrExactUrls(string text) => Assert.Empty(Read(Policy).Check(text));

    [Theory]
    [InlineData("https://docs.example/ https://outside.example/")]
    [InlineData("outside.example")]
    [InlineData("api.example")]
    [InlineData("https://api.example/status")]
    [InlineData("https://api.example/Status.")]
    [InlineData("https://api.example/Status/other")]
    [InlineData("https://DOCS.example.net")]
    [InlineData("https://sub.docs.example")]
    [InlineData("docs.example:443")]
    [InlineData("https://docs.example:443")]
    [InlineData("https://docs.example@outside.example")]
    [InlineData("https://user:password@docs.example")]
    [InlineData("https://docs.example#other")]
    [InlineData("https://docs.example/path?next=outside.example")]
    [InlineData("https://docs.example/../path")]
    [InlineData("https://docs.example//other")]
    [InlineData("https://docs.example/%2e%2e/path")]
    [InlineData("http://docs.example")]
    [InlineData("ftp://docs.example")]
    [InlineData("//docs.example")]
    [InlineData(@"\\docs.example\share")]
    [InlineData(@"https:\\docs.example")]
    [InlineData("https:/docs.example")]
    [InlineData("https: docs.example")]
    [InlineData("https%3A%2F%2Fdocs.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///tmp")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    [InlineData("localhost")]
    [InlineData("bad。example")]
    [InlineData("orders\u200B.example")]
    [InlineData("orders.\u2060example")]
    [InlineData("orders.e\u200Bxample")]
    [InlineData("docs\u200B\u00AD.\u200Ce\uFEFFxample")]
    [InlineData("docs\u200B。\u200Bexample")]
    [InlineData("résumé.example")]
    [InlineData("https://docs.example\u200B")]
    [InlineData("[link](https://outside.example)")]
    public void RejectsDisallowedOrAmbiguousLinks(string text) =>
        Assert.Contains("output.url", Read(Policy).Check(text));

    [Theory]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("""{"unknown":"private-canary"}""")]
    [InlineData("""{"maxLength":1,"maxLength":2}""")]
    [InlineData("""{"maxLength":0}""")]
    [InlineData("""{"maxLength":65537}""")]
    [InlineData("""{"maxLength":"42"}""")]
    [InlineData("""{"allowedDomains":"example.org"}""")]
    [InlineData("""{"allowedDomains":["*.example.org"]}""")]
    [InlineData("""{"allowedDomains":["test.example","TEST.example"]}""")]
    [InlineData("""{"allowedDomains":["127.0.0.1"]}""")]
    [InlineData("""{"allowedDomains":["localhost"]}""")]
    [InlineData("""{"allowedDomains":["a..example"]}""")]
    [InlineData("""{"allowedDomains":["é.example"]}""")]
    [InlineData("""{"allowedDomains":["xn--caf-dma.example"]}""")]
    [InlineData("""{"allowedDomains":["-a.example"]}""")]
    [InlineData("""{"allowedUrls":["http://test.example"]}""")]
    [InlineData("""{"allowedUrls":["https://private-canary@test.example"]}""")]
    [InlineData("""{"allowedUrls":["https://test.example?a=b"]}""")]
    [InlineData("""{"secretPatterns":["private-canary["]}""")]
    [InlineData("""{"secretPatterns":[""]}""")]
    [InlineData("""{"secretPatterns":[null]}""")]
    public void InvalidSettingsBlockOutputWithoutDisclosingDetails(string json) => AssertInvalid(json);

    private static void AssertInvalid(string json)
    {
        string message = OutputPolicy.Validate(json);
        Assert.NotEmpty(message);
        Assert.DoesNotContain("private-canary", message);
        Assert.Equal(["output.invalid-policy"], Read(json).Check("plain text"));
    }

    [Fact]
    public void LimitsConfigurationSizesAndRejectsUnreadableSettings()
    {
        AssertInvalid("{}" + new string(' ', 16_383));
        AssertInvalid(JsonSerializer.Serialize(new
            { allowedDomains = Enumerable.Range(1, 65).Select(i => $"site{i}.example") }));
        AssertInvalid(JsonSerializer.Serialize(new
            { allowedUrls = new[] { "https://docs.example/" + new string('a', 2048) } }));
        AssertInvalid(JsonSerializer.Serialize(new
            { secretPatterns = new[] { new string('a', 513) } }));
        AssertInvalid(JsonSerializer.Serialize(new
            { secretPatterns = Enumerable.Range(1, 9).Select(i => $"CODE{i}") }));
        Assert.Equal(["output.invalid-policy"], OutputPolicy.Read(new Settings(null, fail: true)).Check("text"));
    }

    private static OutputPolicy Read(string json) => OutputPolicy.Read(new Settings(json));

    private sealed class Settings(string? json, bool fail = false) : IActivitiesSettingsReader
    {
        internal List<string> Reads { get; } = [];

        public bool TryGetValue<T>(string key, out T value)
        {
            Reads.Add(key);
            if (fail) throw new InvalidOperationException("private-canary");
            value = json is T typed ? typed : default!;
            return json is T;
        }
    }

    public class Proxy : DispatchProxy
    {
        private Func<string, object?[], object?> _call = null!;

        internal static T For<T>(Func<string, object?[], object?> call) where T : class
        {
            var service = Create<T, Proxy>();
            ((Proxy)(object)service)._call = call;
            return service;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => _call(method!.Name, args ?? []);
    }
}
