using System.Text;
using Super.Config.Activities.Flags;
using Xunit;

namespace Super.Config.Activities.Tests;

public sealed class FlagRulesTests
{
    // The flags and the expected variants of the fractional and sem_ver tests come from the public tests of flagd 0.20,
    // https://github.com/open-feature/flagd-testbed (Apache-2.0), which call these buckets fractional-v3. They must never change, because robots would then move to another variant.
    private const string Cards = """
        {"state":"ENABLED","variants":{"clubs":"clubs","diamonds":"diamonds","hearts":"hearts","spades":"spades","wild":"wild"},
        "defaultVariant":"wild","targeting":{"fractional":[{"cat":[SEED,{"var":"user.name"}]},["clubs",25],["diamonds",25],["hearts",25],["spades",25]]}}
        """;

    [Theory]
    [InlineData("jack", "diamonds")]
    [InlineData("queen", "diamonds")]
    [InlineData("ten", "clubs")]
    [InlineData("nine", "clubs")]
    [InlineData("3", "spades")]
    public void ARolloutGivesTheSameVariantAsFlagdForItsFlagKeyAndAnAttribute(string name, string expected) =>
        Assert.Equal(expected, Variant("fractional-flag", Cards.Replace("SEED", """{"var":"$flagd.flagKey"}"""), ("user.name", name)));

    [Theory]
    [InlineData("seven", "hearts")]
    [InlineData("eight", "hearts")]
    [InlineData("nine", "diamonds")]
    [InlineData("two", "diamonds")]
    public void ASharedSeedGivesTheSameVariantInEveryFlag(string name, string expected)
    {
        Assert.Equal(expected, Variant("one", Cards.Replace("SEED", "\"shared-seed\""), ("user.name", name)));
        Assert.Equal(expected, Variant("two", Cards.Replace("SEED", "\"shared-seed\""), ("user.name", name)));
    }

    [Theory]
    [InlineData("jon@company.com", "tails")]
    [InlineData("jane@company.com", "tails")]
    [InlineData("", "draw")]
    public void TheShortFormDividesTheTargetingKeyOfEachFlag(string key, string expected) =>
        Assert.Equal(expected, Variant("fractional-flag-shorthand",
            Flag("draw", """{"fractional":[["heads"],["tails",1]]}""", "heads", "tails", "draw"), ("targetingKey", key)));

    [Theory]
    [InlineData(true, "bucket5")]
    [InlineData(false, "bucket1")]
    [InlineData("user1", "bucket22")]
    [InlineData("user2", "bucket16")]
    [InlineData(123d, "bucket20")]
    [InlineData(456d, "bucket12")]
    [InlineData(1.23, "bucket14")]
    [InlineData(4.56, "bucket18")]
    [InlineData("123", "bucket22")]
    [InlineData("true", "bucket24")]
    [InlineData("false", "bucket1")]
    [InlineData("null", "bucket8")]
    public void ATextANumberAndABooleanValueHaveTheirOwnBuckets(object value, string expected)
    {
        string[] names = [.. Enumerable.Range(1, 25).Select(i => $"bucket{i}")];
        string rule = "{\"fractional\":[{\"var\":\"input\"}," + string.Join(",", names.Select(name => $"[\"{name}\",4]")) + "]}";
        Assert.Equal(expected, Variant("fractional-basic-flag", Flag("bucket1", rule, names), ("input", value)));
    }

    [Theory]
    // The tests of flagd name these texts for the edges of the range.
    [InlineData("ejOoVL", 0u)]
    [InlineData("bY9fO-", 1u)]
    [InlineData("SI7p-", 0x7FFFFFFFu)]
    [InlineData("6LvT0", 0x80000000u)]
    [InlineData("ceQdGm", 0xFFFFFFFFu)]
    [InlineData("", 0u)]
    [InlineData("test", 0xBA6BD213u)]
    [InlineData("Hello, world!", 0xC0363E43u)]
    [InlineData("The quick brown fox jumps over the lazy dog", 0x2E4FF723u)]
    public void TheHashIsMurmurHash3(string text, uint expected) =>
        Assert.Equal(expected, Buckets.Hash(Encoding.UTF8.GetBytes(text)));

    [Theory]
    // Examples from appendix A of RFC 8949.
    [InlineData(0d, "00")]
    [InlineData(23d, "17")]
    [InlineData(24d, "1818")]
    [InlineData(1000d, "1903E8")]
    [InlineData(1000000d, "1A000F4240")]
    [InlineData(1000000000000d, "1B000000E8D4A51000")]
    [InlineData(-1d, "20")]
    [InlineData(-1000d, "3903E7")]
    [InlineData(true, "F5")]
    [InlineData(false, "F4")]
    [InlineData("IETF", "6449455446")]
    [InlineData("\u6c34", "63E6B0B4")]
    [InlineData(18446744073709551616d, "FA5F800000")]
    [InlineData(1.5, "F93E00")]
    [InlineData(1.1, "FB3FF199999999999A")]
    [InlineData(1.0e+300, "FB7E37E43C8800759C")]
    [InlineData(3.4028234663852886e+38, "FA7F7FFFFF")]
    [InlineData(double.NaN, null)]
    [InlineData(null, null)]
    public void ABucketKeyHasTheBytesOfCbor(object? value, string? expected) =>
        Assert.Equal(expected, Buckets.Encode(value) is { } bytes ? Convert.ToHexString(bytes) : null);

    [Fact]
    public void ALongBucketKeyHasTheRightLengthInFrontOfIt()
    {
        Assert.Equal("7818", Convert.ToHexString(Buckets.Encode(new string('a', 24))!)[..4]);
        Assert.Equal("790100", Convert.ToHexString(Buckets.Encode(new string('a', 256))!)[..6]);
    }

    [Fact]
    public void ARolloutIsCloseToItsShareAndOnlyAddsRobotsWhenItGrows()
    {
        string At(int share) => Flag("off", "{\"fractional\":[[\"on\"," + share + "],[\"off\"," + (100 - share) + "]]}", "on", "off");
        var robots = Enumerable.Range(0, 2000).Select(i => $"robot-{i}").ToArray();
        string[] Chosen(int share) => [.. robots.Where(robot => Variant("rollout", At(share), ("targetingKey", robot)) == "on")];
        var (few, many) = (Chosen(20), Chosen(50));
        Assert.InRange(few.Length, 340, 460);
        Assert.InRange(many.Length, 920, 1080);
        Assert.Empty(few.Except(many));
        Assert.Empty(Chosen(0));
        Assert.Equal(robots.Length, Chosen(100).Length);
    }

    [Theory]
    [InlineData("""["one",0],["two",0]""")]
    [InlineData("""["one",1.5],["two",50]""")]
    [InlineData("""["one",2147483647],["two",1]""")]
    [InlineData("""["one","50"]""")]
    [InlineData("""[]""")]
    public void AWrongShareUsesTheDefaultVariant(string shares) =>
        Assert.Equal("fallback", Variant("flag",
            Flag("fallback", "{\"fractional\":[{\"var\":\"targetingKey\"}," + shares + "]}", "one", "two", "fallback"), ("targetingKey", "robot")));

    [Fact]
    public void ANegativeShareIsEmpty() =>
        Assert.Equal("two", Variant("flag",
            Flag("fallback", """{"fractional":[["one",-50],["two",100]]}""", "one", "two", "fallback"), ("targetingKey", "robot")));

    [Theory]
    [InlineData("2.0.0", "=", "2.0.0", true)]
    [InlineData("2.1.0", ">", "2.0.0", true)]
    [InlineData("1.9.0", "<", "2.0.0", true)]
    [InlineData("1.10.0", ">", "1.9.0", true)]
    [InlineData("2.0.0-alpha", "<", "2.0.0", true)]
    [InlineData("2.0.0-alpha.2", "<", "2.0.0-alpha.10", true)]
    [InlineData("2.0.0-alpha.1", "<", "2.0.0-alpha.beta", true)]
    [InlineData("2.0.0-rc", ">", "2.0.0-beta.9", true)]
    [InlineData("3.0.1", "~", "3.0.0", true)]
    [InlineData("3.1.0", "~", "3.0.0", false)]
    [InlineData("3.1.0", "^", "3.0.0", true)]
    [InlineData("4.0.0", "^", "3.0.0", false)]
    [InlineData("V1.0.0", "=", "v1.0.0", true)]
    [InlineData("1.0", "=", "1", true)]
    [InlineData(1.2, ">", "1.1", true)]
    [InlineData(2d, ">", "1.1", true)]
    [InlineData("1.0.0+other", "=", "1.0.0+build", true)]
    [InlineData("1.0.0", "!=", "1.0.1", true)]
    [InlineData("1.0.1", ">=", "1.0.1", true)]
    [InlineData("1.0.1", "<=", "1.0.0", false)]
    [InlineData("2.0.0.0", "=", "2.0.0", null)]
    [InlineData("not-a-version", "=", "1.0.0", null)]
    [InlineData("1.0.0", "===", "1.0.0", null)]
    [InlineData(null, "=", "1.0.0", null)]
    // A number has no leading zero, and no part is empty. Build metadata can have the zero.
    [InlineData("1.0.0-0", "<", "1.0.0-0a", true)]
    [InlineData("1.0.0-01", "=", "1.0.0-1", null)]
    [InlineData("1.0.0-rc.00", "<", "1.0.0", null)]
    [InlineData("1.0.0+a..b", "=", "1.0.0", null)]
    [InlineData("1.0.0+007", "=", "1.0.0", true)]
    public void VersionsFollowSemanticVersioning(object? actual, string comparison, string target, bool? expected) =>
        Assert.Equal(expected, VersionRule.Compare(actual, comparison, target));

    [Theory]
    [InlineData("""{"==":[{"var":"text"},"Berlin"]}""", true)]
    [InlineData("""{"==":["1",1]}""", true)]
    [InlineData("""{"===":["1",1]}""", false)]
    [InlineData("""{"!=":[{"var":"missing"},"x"]}""", true)]
    [InlineData("""{"==":[{"var":"missing"},null]}""", true)]
    [InlineData("""{"==":[{"var":"missing"},0]}""", false)]
    [InlineData("""{"!==":[1,1]}""", false)]
    [InlineData("""{">":[{"var":"count"},4]}""", true)]
    [InlineData("""{"<":[{"var":"missing"},4]}""", false)]
    [InlineData("""{"<":["",4]}""", false)]
    [InlineData("""{"==":["",0]}""", false)]
    [InlineData("""{"<":[1,{"var":"count"},10]}""", true)]
    [InlineData("""{"<":[1,{"var":"count"},5]}""", false)]
    [InlineData("""{"<=":["a","b"]}""", true)]
    [InlineData("""{">=":["x",1]}""", false)]
    [InlineData("""{"in":["erl",{"var":"text"}]}""", true)]
    [InlineData("""{"in":[{"var":"text"},["Paris","Berlin"]]}""", true)]
    [InlineData("""{"in":[{"var":"count"},["5"]]}""", false)]
    [InlineData("""{"in":[{"var":"missing"},"abc"]}""", false)]
    [InlineData("""{"in":[{"var":"count"},"4,5,6"]}""", true)]
    [InlineData("""{"in":[true,"true or false"]}""", true)]
    [InlineData("""{"starts_with":[{"var":"text"},"Ber"]}""", true)]
    [InlineData("""{"ends_with":[{"var":"text"},"LIN"]}""", false)]
    [InlineData("""{"starts_with":[{"var":"count"},"5"]}""", null)]
    [InlineData("""{"!":{"var":"missing"}}""", true)]
    [InlineData("""{"!!":[[]]}""", false)]
    [InlineData("""{"!!":["0"]}""", true)]
    [InlineData("""{"and":[true,{"var":"count"},false]}""", false)]
    [InlineData("""{"or":[false,{"==":[1,1]}]}""", true)]
    [InlineData("""{"if":[false,"a",true,true,"c"]}""", true)]
    [InlineData("""{"if":[false,"a"]}""", null)]
    [InlineData("""{"var":["missing",true]}""", true)]
    [InlineData("""{"==":[{"cat":["a",1,true,null]},"a1true"]}""", true)]
    [InlineData("""{"==":[{"cat":[1234567890123450," ",123456789012345680000]},"1234567890123450 123456789012345680000"]}""", true)]
    [InlineData("""{"==":[{"cat":[-1234567890123456.8," ",0.000001]},"-1234567890123456.8 0.000001"]}""", true)]
    [InlineData("""{"==":[{"cat":[1e21," ",-1.5e300," ",1e-7," ",-2.5e-10," ",-0.0]},"1e+21 -1.5e+300 1e-7 -2.5e-10 0"]}""", true)]
    [InlineData("""{"$ref":"berlin"}""", true)]
    public void OperatorsFollowJsonLogic(string rule, bool? expected)
    {
        var flags = FlagSet.Parse("{\"flags\":{\"flag\":" + Flag("fallback", rule, "true", "false", "fallback") +
            "},\"$evaluators\":{\"berlin\":{\"==\":[{\"var\":[\"text\"]},\"Berlin\"]}}}");
        var result = FlagEvaluation.Evaluate(flags, "flag", FlagValueType.String,
            new Dictionary<string, object?> { ["text"] = "Berlin", ["count"] = 5d }, "Input");
        Assert.Equal(expected switch { true => "true", false => "false", _ => "fallback" }, result.Variant);
        Assert.Equal(expected is null ? "DEFAULT" : "TARGETING_MATCH", result.Reason);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"flags":[]}""")]
    [InlineData("""{"flags":{"a":{},"a":{}}}""")]
    [InlineData("""{"flags":{},"$evaluators":1}""")]
    [InlineData("private-canary")]
    public void ADocumentWithoutFlagsIsRefusedWithoutRepeatingIt(string text) =>
        Assert.DoesNotContain("canary", Assert.Throws<FlagException>(() => FlagSet.Parse(text)).Message);

    [Fact]
    public void LimitsApplyToTheSizeTheDepthAndTheNumberOfFlags()
    {
        Assert.Throws<FlagException>(() => FlagSet.Parse("{\"flags\":{}}" + new string(' ', FlagSet.MaxBytes)));
        Assert.Throws<FlagException>(() => FlagSet.Read(new MemoryStream(new byte[FlagSet.MaxBytes + 1])));
        Assert.Throws<FlagException>(() => FlagSet.Read(new MemoryStream([0x7B, 0xFF])));
        Assert.Throws<FlagException>(() => FlagSet.Parse("{\"flags\":" + string.Concat(Enumerable.Repeat("{\"a\":", 40)) + "1" + new string('}', 41)));
        string Many(int count) => "{\"flags\":{" + string.Join(",", Enumerable.Range(0, count).Select(i => $"\"f{i}\":1")) + "}}";
        FlagSet.Parse(Many(FlagSet.MaxFlags));
        Assert.Throws<FlagException>(() => FlagSet.Parse(Many(FlagSet.MaxFlags + 1)));
    }

    [Fact]
    public void AFileCanStartWithAByteOrderMark() =>
        Assert.Null(FlagSet.Read(new MemoryStream([0xEF, 0xBB, 0xBF, .. "{\"flags\":{}}"u8])).Find("flag"));

    [Theory]
    [InlineData("1")]
    [InlineData("""{"state":"enabled","variants":{"on":true}}""")]
    [InlineData("""{"state":"ENABLED"}""")]
    [InlineData("""{"state":"ENABLED","variants":{}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true,"on":false}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true,"off":"no"}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"a\nb":true}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"defaultVariant":"off"}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":"on"}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":{"if":[true,"on"],"and":[]}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":{"if":[false,{"map":[]},"on"]}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":{"if":[{},"on"]}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":{"var":"$flagd.timestamp"}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":{"var":[]}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":{"$ref":"missing"}}""")]
    [InlineData("""{"state":"ENABLED","variants":{"on":true},"targeting":{"$ref":"loop"}}""")]
    public void AWrongFlagIsRefusedAndDoesNotAffectTheNextOne(string flag)
    {
        var flags = FlagSet.Parse("{\"flags\":{\"broken\":" + flag + """
            ,"good":{"state":"ENABLED","variants":{"on":true},"defaultVariant":"on"}},"$evaluators":{"loop":{"$ref":"loop"}}}
            """);
        Assert.Throws<FlagException>(() => flags.Find("broken"));
        Assert.Equal("on", flags.Find("good")!.DefaultVariant);
        Assert.Null(flags.Find("GOOD"));
    }

    [Fact]
    public void ARuleThatGrowsByReferenceStops()
    {
        string many = string.Join(",", Enumerable.Repeat("""{"$ref":"big"}""", 2000));
        string big = string.Join(",", Enumerable.Repeat("1", 2000));
        var flags = FlagSet.Parse("{\"flags\":{\"steps\":" + Flag("on", "{\"and\":[" + many + "]}", "on") + ",\"text\":" +
            Flag("on", """{"cat":[{"$ref":"text"},{"$ref":"text"}]}""", "on") + "},\"$evaluators\":{\"big\":{\"!!\":[[" + big +
            "]]},\"text\":{\"cat\":[\"" + new string('a', 40_000) + "\"]}}}");
        foreach (string key in new[] { "steps", "text" })
            Assert.Contains("too", Assert.Throws<FlagException>(() => Evaluate(flags, key)).Message);
    }

    [Theory]
    [InlineData("""{"cat":["o","x"]}""")]
    [InlineData("1")]
    public void ARuleThatNamesNoVariantIsAnError(string result) =>
        Assert.Throws<FlagException>(() => Variant("flag", Flag("on", "{\"if\":[true," + result + "]}", "on")));

    private static FlagResult Evaluate(FlagSet flags, string key, params (string Name, object? Value)[] attributes) =>
        FlagEvaluation.Evaluate(flags, key, FlagValueType.String, attributes.ToDictionary(item => item.Name, item => item.Value), "Input");

    private static string? Variant(string key, string flag, params (string Name, object? Value)[] attributes) =>
        Evaluate(FlagSet.Parse("{\"flags\":{\"" + key + "\":" + flag + "}}"), key, attributes).Variant;

    private static string Flag(string standard, string targeting, params string[] variants) =>
        "{\"state\":\"ENABLED\",\"variants\":{" + string.Join(",", variants.Select(name => $"\"{name}\":\"{name}\"")) +
        "},\"defaultVariant\":\"" + standard + "\",\"targeting\":" + targeting + "}";
}
