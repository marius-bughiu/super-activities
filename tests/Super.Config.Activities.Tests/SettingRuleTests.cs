using System.Globalization;
using System.Net;
using System.Security;
using System.Text.Json;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class SettingRuleTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n\t")]
    [InlineData("{}")]
    public void MissingDeclarationsAreOptional(string? input) => Assert.Empty(SettingRule.Parse(input));

    [Fact]
    public void PreservesExactKeysAndReadsUnorderedDeclarations()
    {
        var rules = SettingRule.Parse("""
            {
                "Message": {},
                "Retry.1-limit": {"max": 7, "min": -1, "required": true, "type": "integer"},
                "Rate": {"type": "DECIMAL", "min": 1.50e-2},
                "Run_A": {"required": false, "type": "Boolean"},
                "AccessToken": {"type": "Secret", "required": true}
            }
            """);
        Assert.Equal(5, rules.Count);
        Assert.False(rules.ContainsKey("message"));
        Assert.Equal(new SettingRule(), rules["Message"]);
        Assert.Equal(new SettingRule(SettingType.Integer, true, -1, 7), rules["Retry.1-limit"]);
        Assert.Equal(new SettingRule(SettingType.Decimal, Min: 0.015m), rules["Rate"]);
        Assert.Equal(new SettingRule(SettingType.Boolean), rules["Run_A"]);
        Assert.Equal(new SettingRule(SettingType.Secret, true), rules["AccessToken"]);
        foreach (var type in Enum.GetValues<SettingType>())
            Assert.Equal(type, SettingRule.ParseType(type.ToString().ToLowerInvariant()));
    }

    [Fact]
    public void AdditionalChecksUseTheLoadedTypeBeforeValidatingBounds()
    {
        var loaded = SettingRule.Parse("""
            {"Count":{"type":"Integer","max":10},"Rate":{"type":"Decimal"},
             "Enabled":{"type":"Boolean"},"Login":{"type":"Secret"}}
            """);
        var checks = SettingRule.Parse("""
            {"Count":{"max":5},"Rate":{"min":0.5},"Enabled":{"required":true},
             "Login":{"required":true},"Label":{}}
            """, loaded);
        Assert.Equal(new SettingRule(SettingType.Integer, Max: 5), checks["Count"]);
        Assert.Equal(new SettingRule(SettingType.Decimal, Min: 0.5m), checks["Rate"]);
        Assert.Equal(new SettingRule(SettingType.Boolean, Required: true), checks["Enabled"]);
        Assert.Equal(new SettingRule(SettingType.Secret, Required: true), checks["Login"]);
        Assert.Equal(new SettingRule(), checks["Label"]);
        Invalid(() => SettingRule.Parse("""{"Count":{"min":0.5}}""", loaded));
        Invalid(() => SettingRule.Parse("""{"Enabled":{"max":1}}""", loaded));
        Assert.Equal(new SettingRule(SettingType.Integer, Max: 10), loaded["Count"]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("17")]
    [InlineData("Integer, Decimal")]
    [InlineData(" Boolean")]
    [InlineData("String ")]
    [InlineData("Int32")]
    [InlineData("")]
    public void RejectsAnythingExceptATypeName(string type) => Invalid(() => SettingRule.ParseType(type));

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{Private")]
    [InlineData("""{"Private":{},"private":{}}""")]
    [InlineData("""{"A":{},"\u0041":{}}""")]
    [InlineData("""{"Invalid Key":{}}""")]
    [InlineData("""{"Private":null}""")]
    [InlineData("""{"Private":[]}""")]
    [InlineData("""{"Private":{"type":null}}""")]
    [InlineData("""{"Private":{"type":1}}""")]
    [InlineData("""{"Private":{"type":"Unknown"}}""")]
    [InlineData("""{"Private":{"Type":"String"}}""")]
    [InlineData("""{"Private":{"required":"true"}}""")]
    [InlineData("""{"Private":{"type":"String","type":"Secret"}}""")]
    [InlineData("""{"Private":{"min":1,"min":2,"type":"Integer"}}""")]
    [InlineData("""{"Private":{"required":true,"Required":false}}""")]
    [InlineData("""{"Private":{"default":"secret"}}""")]
    [InlineData("""{"Private":{"unexpected":{"secret":5}}}""")]
    [InlineData("""{"Private":{"required":true,}}""")]
    [InlineData("""{"Private":{}/* comment */}""")]
    [InlineData("""{"Private":{"min":1}}""")]
    [InlineData("""{"Private":{"type":"Boolean","max":0}}""")]
    [InlineData("""{"Private":{"type":"Secret","min":1}}""")]
    [InlineData("""{"Private":{"type":"Integer","min":1.5}}""")]
    [InlineData("""{"Private":{"type":"Integer","max":2147483648}}""")]
    [InlineData("""{"Private":{"type":"Integer","max":"5"}}""")]
    [InlineData("""{"Private":{"type":"Decimal","min":null}}""")]
    [InlineData("""{"Private":{"type":"Decimal","min":10,"max":9}}""")]
    [InlineData("""{"Private":{"type":"Decimal","min":1e-29}}""")]
    [InlineData("""{"Private":{"type":"Decimal","max":1e90}}""")]
    public void MalformedDeclarationsNeverIncludeParserDiagnostics(string json) =>
        Invalid(() => SettingRule.Parse(json));

    [Fact]
    public void BoundsSizeAndNumberOfDeclarations()
    {
        static string Settings(int count) => JsonSerializer.Serialize(
            Enumerable.Range(0, count).ToDictionary(i => $"Setting{i}", _ => new { required = false }));
        Assert.Equal(1024, SettingRule.Parse(Settings(1024)).Count);
        Invalid(() => SettingRule.Parse(Settings(1025)));
        Invalid(() => SettingRule.Parse(new string(' ', 256 * 1024) + "{}"));
        Invalid(() => SettingRule.Parse(new string('\u2002', 100_000)));
        Invalid(() => SettingRule.Parse("{\"" + new string('A', 161) + "\":{}}"));
    }

    [Fact]
    public void ConvertsNumbersAndFlagsWithoutConsultingTheMachineCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        var local = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        local.NumberFormat.NumberDecimalSeparator = ",";
        try
        {
            CultureInfo.CurrentCulture = local;
            var integer = new SettingRule(SettingType.Integer, Min: -5, Max: 6);
            Assert.Equal(-5, Assert.IsType<int>(integer.ConvertValue("-5")));
            Assert.Equal(6, Assert.IsType<int>(integer.ConvertValue("+006")));
            Invalid(() => integer.ConvertValue("-6"));
            Invalid(() => integer.ConvertValue("7"));
            var rate = new SettingRule(SettingType.Decimal, Min: -0.5m, Max: 10);
            Assert.Equal(-0.5m, Assert.IsType<decimal>(rate.ConvertValue("-0.50")));
            Assert.Equal(10m, Assert.IsType<decimal>(rate.ConvertValue("1.0E+1")));
            Invalid(() => rate.ConvertValue("-0.51"));
            Invalid(() => rate.ConvertValue("10.0001"));
            Invalid(() => rate.ConvertValue("1,2"));
            var flag = new SettingRule(SettingType.Boolean);
            Assert.True(Assert.IsType<bool>(flag.ConvertValue("TrUe")));
            Assert.False(Assert.IsType<bool>(flag.ConvertValue("FALSE")));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void EqualLimitsAndExtremeDecimalValuesRemainExact()
    {
        var fixedValue = new SettingRule(SettingType.Decimal, Min: 1, Max: 1);
        Assert.Equal(1m, fixedValue.ConvertValue("1.000"));
        Invalid(() => fixedValue.ConvertValue("1.00000000000000000000000000001"));
        var number = new SettingRule(SettingType.Decimal);
        Assert.Equal(decimal.MaxValue, number.ConvertValue("79228162514264337593543950335"));
        Assert.Equal(1e-28m, number.ConvertValue("1e-28"));
        Assert.Equal(0m, number.ConvertValue("-0.0000"));
    }

    [Theory]
    [InlineData("Integer", "1.2")]
    [InlineData("Integer", "1,000")]
    [InlineData("Integer", "2147483648")]
    [InlineData("Integer", "-2147483649")]
    [InlineData("Integer", "1\0")]
    [InlineData("Decimal", "1e-29")]
    [InlineData("Decimal", "NaN")]
    [InlineData("Decimal", "1e50")]
    [InlineData("Boolean", "1")]
    [InlineData("Boolean", "private")]
    public void InvalidValuesUseOneSafeError(string type, string input) =>
        Invalid(() => new SettingRule(SettingRule.ParseType(type)).ConvertValue(input));

    [Fact]
    public void PreservesLiteralStringsAndReturnsFreshReadOnlySecrets()
    {
        const string text = "  Fixture 42 \u03c0 ";
        Assert.Equal(text, new SettingRule().ConvertValue(text));
        Assert.Equal("", new SettingRule().ConvertValue(""));
        var rule = new SettingRule(SettingType.Secret, Required: true);
        using var first = Assert.IsType<SecureString>(rule.ConvertValue(text));
        using var second = Assert.IsType<SecureString>(rule.ConvertValue(text));
        Assert.NotSame(first, second);
        Assert.True(first.IsReadOnly());
        Assert.Equal(text, new NetworkCredential("", first).Password);
        Invalid(() => rule.ConvertValue(new string('x', 65537)));
        Invalid(() => new SettingRule(SettingType.Secret, Min: 0).ConvertValue(text));
    }

    private static void Invalid(Action action)
    {
        var error = Assert.Throws<FormatException>(action);
        Assert.Equal("Invalid configuration declaration or value.", error.Message);
        Assert.Null(error.InnerException);
    }
}
