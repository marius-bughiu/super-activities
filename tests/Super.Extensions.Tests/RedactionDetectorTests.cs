using System.Data.Common;
using Xunit;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class RedactionDetectorTests
{
    [Theory]
    [InlineData("4111111111111111", "411111******1111")]
    [InlineData("4111 1111 1111 1111", "411111******1111")]
    [InlineData("4111  1111  1111  1111", "411111******1111")]
    [InlineData("4111 - 1111 - 1111 - 1111", "411111******1111")]
    [InlineData("4111\u00A0\u202F1111--1111 -\u00A01111", "411111******1111")]
    [InlineData("4111\u00A01111\u202F1111 1111", "411111******1111")]
    [InlineData("4242-4242-4242-4242", "424242******4242")]
    [InlineData("378282246310005", "378282*****0005")]
    [InlineData("4000000000000000006", "400000*********0006")]
    public void CardMasksUseOnlyTheApprovedDigits(string value, string expected)
    {
        string text = $"paid {value} today";
        var match = Assert.Single(RedactionDetectors.Default.Find(text));
        Assert.Equal(new RedactionMatch("card", 5, value.Length), match);
        Assert.Equal(expected, match.Mask(text));
        Assert.Equal("[redacted]", match.Mask($"paid {new string('x', value.Length)} today"));
        Assert.Equal("[redacted]", match.Mask("short"));
    }

    [Theory]
    [InlineData("email", "résumé+x@example.test")]
    [InlineData("iban", "GB82 WEST 1234 5698 7654 32")]
    [InlineData("iban", "GB82  WEST 1234 5698 7654 32")]
    [InlineData("iban", "GB82\u00A0\u202FWEST 1234  5698 \u00A07654 32")]
    [InlineData("iban", "de89370400440532013000")]
    [InlineData("iban", "NO93 8601 1117 947")]
    [InlineData("jwt", "eyJheader.eyJbody.example")]
    [InlineData("jwt", "eyJheader..iv.body.tag")]
    [InlineData("jwt", "ewogheader.eyJbody.example")]
    [InlineData("pem", "-----BEGIN PRIVATE KEY-----\nexample\n-----END PRIVATE KEY-----")]
    [InlineData("cloud-key", "AccountKey=example+/=")]
    [InlineData("cloud-key", "AWS_SECRET_ACCESS_KEY = example")]
    [InlineData("cloud-key", "AccountKey=\"example")]
    [InlineData("github", "github_pat_example_test")]
    [InlineData("github", "ghs_app_eyJheader.eyJbody.example")]
    [InlineData("github", "ghp_example")]
    public void MatchesHaveOffsetsButDoNotRetainValues(string name, string value)
    {
        string text = $"prefix {value} suffix";
        var match = Assert.Single(RedactionDetectors.Default.Find(text));
        Assert.Equal(new RedactionMatch(name, 7, value.Length), match);
        Assert.DoesNotContain(value, match.ToString());
        Assert.Equal("[redacted]", match.Mask(text));
    }

    [Theory]
    [InlineData("AKIA", 16)]
    [InlineData("ASIA", 16)]
    [InlineData("ABIA", 16)]
    [InlineData("ACCA", 16)]
    [InlineData("AIza", 35)]
    [InlineData("AQ.", 40)]
    [InlineData("SharedAccessKey=", 44)]
    public void CloudIdentifiers(string prefix, int count)
    {
        string text = prefix + new string('X', count);
        Assert.Equal(new RedactionMatch("cloud-key", 0, text.Length),
            Assert.Single(RedactionDetectors.Default.Find(text)));
    }

    [Theory]
    [InlineData("glpat-", 20)]
    [InlineData("xoxb-", 20)]
    [InlineData("hooks.slack.com/services/", 20)]
    [InlineData("sk_live_", 16)]
    [InlineData("sk-ant-api03-", 20)]
    [InlineData("sk-proj-", 40)]
    [InlineData("npm_", 36)]
    [InlineData("SG.", 66)]
    [InlineData("a1b2Q~", 31)]
    [InlineData("rt_", 32)]
    public void ProviderTokens(string prefix, int count)
    {
        string token = prefix + new string('a', count);
        Assert.Equal(new RedactionMatch("token", 4, token.Length),
            Assert.Single(RedactionDetectors.Default.Find($"Use {token} today")));
        Assert.Empty(RedactionDetectors.Default.Find($"Use {token[..(prefix.Length + 4)]} today"));
    }

    [Theory]
    [InlineData("Server=db;Password=", "example", ";Encrypt=true")]
    [InlineData("pwd = ", "'example; with a separator'", " next")]
    [InlineData("https://orders:", "example", "@db/export")]
    [InlineData("https://orders:", "exam@ple", "@db/export")]
    [InlineData("https://orders:", "exam/p@le", "@db/export")]
    [InlineData("<add password=", "\"example\"", " user=\"orders\"/>")]
    [InlineData("Sign in(password=", "'example'", ", user='orders')")]
    [InlineData("Password=", "exam&amp;ple", ";Encrypt=true")]
    [InlineData("Password=", "&quot;exam;ple&quot;", ";Encrypt=true")]
    [InlineData("{\"db\":\"Password=", "\\\"exam;p\\\"\\\"le\\\"", ";Encrypt=true\"}")]
    [InlineData("{\"db\":\"Password=", "\\u0022exam;p\\u0022\\u0022le\\u0022", ";Encrypt=true\"}")]
    [InlineData("db = @\"Password=", "\"\"exam;ple\"\"", ";Encrypt=true\"")]
    [InlineData("Password=", "\"exam;ple", "")]
    [InlineData("Pwd=", "{exam;ple", "")]
    [InlineData("Pwd=", "=example", ";Encrypt=true")]
    [InlineData("user=orders&password=", "example&\"more\"", "\nnext line")]
    public void PasswordsKeepTheTextAroundThem(string before, string password, string after) =>
        Assert.Equal(new RedactionMatch("password", before.Length, password.Length),
            Assert.Single(RedactionDetectors.Default.Find(before + password + after)));

    // ADO.NET puts an unusual value in quotes and doubles the quotes inside it. ODBC uses braces.
    [Theory]
    [InlineData("exam\"ple'17")]
    [InlineData("exam&ple17")]
    [InlineData("exam;ple17")]
    [InlineData("=exam ple17")]
    [InlineData("\"exam\"ple17")]
    [InlineData("'exam;ple'17")]
    [InlineData("''example17")]
    [InlineData("\"exam'ple;17")]
    [InlineData("}exam;ple17")]
    [InlineData("{}example17")]
    [InlineData("{example}),17")]
    [InlineData("{exam};ple}17")]
    [InlineData("exam}};{{ple17")]
    public void ConnectionStringsNeverKeepAPartOfThePassword(string password)
    {
        foreach (bool odbc in new[] { false, true })
        {
            string text = "Sign-in failed. " + new DbConnectionStringBuilder(odbc)
            {
                ["Server"] = "db", ["Password"] = password, ["Encrypt"] = "true"
            }.ConnectionString;
            var match = Assert.Single(RedactionDetectors.Default.Find(text));
            Assert.Equal("password", match.Detector);
            Assert.Equal("Sign-in failed. Server=db;Password=;Encrypt=true", text.Remove(match.Index, match.Length));
        }
    }

    // A log line or a JSON text shows a line break as \n. The letter is no part of the value after it.
    [Theory]
    [InlineData(@"\n")]
    [InlineData(@"\t")]
    [InlineData(@"\r\n")]
    [InlineData(@"\\n")]
    public void AValueAfterAWrittenLineBreakIsFound(string gap)
    {
        string token = "ghp" + "_" + new string('x', 36), before = "sent by" + gap;
        Assert.Equal(new RedactionMatch("github", before.Length, token.Length),
            Assert.Single(RedactionDetectors.Default.Find(before + token + gap + "next")));
        Assert.Equal(new RedactionMatch("card", before.Length, 16),
            Assert.Single(RedactionDetectors.Default.Find(before + "4111111111111111" + gap)));
        Assert.Equal(new RedactionMatch("regex-1", before.Length, 4),
            Assert.Single(new RedactionDetectors([@"\bC-\d+\b"]).Find(before + "C-17" + gap)));
        // The letter looks like a part of the address, so it is hidden too.
        Assert.Equal(new RedactionMatch("email", before.Length - 1, 16),
            Assert.Single(RedactionDetectors.Default.Find(before + "ana@example.org" + gap)));
        Assert.Empty(RedactionDetectors.Default.Find(before + "order 17" + gap));
    }

    [Fact]
    public void OneTokenEndsTheSearchOfSeveralTexts()
    {
        using var stop = new CancellationTokenSource();
        var detectors = new RedactionDetectors(["order"]);
        Assert.Single(detectors.Find("order 17", stop.Token));
        stop.Cancel();
        // A card number needs no expression.
        foreach (var text in new[] { "order 17", "4111111111111111", "", new string('x', 1_000_001) })
            Assert.Throws<OperationCanceledException>(() => detectors.Find(text, stop.Token));
        Assert.Throws<OperationCanceledException>(() => new RedactionDetectors(null, ["card"]).Find("4111111111111111", stop.Token));
        Assert.Throws<ArgumentNullException>(() => detectors.Find(null!, stop.Token));
    }

    // Each match alone is quick, so only a limit for all of them ends the search.
    [Fact]
    public void ManySlowMatchesEndWithTheTimeOfTheWholeSearch()
    {
        var detectors = new RedactionDetectors(["(a+)+b|x"]);
        string text = string.Concat(Enumerable.Repeat(new string('a', 12) + "!x ", 250));
        var limit = new RedactionMatch("limit", 0, text.Length);
        // On a busy machine another program can take the processor for longer than one match may need.
        Assert.Contains(Enumerable.Range(0, 20), _ => detectors.Find(text, TimeSpan.MaxValue).Count == 250);
        Assert.Equal([limit], detectors.Find(text, TimeSpan.FromMilliseconds(5)));
        Assert.Equal([limit], detectors.Find(text, TimeSpan.Zero));
        Assert.Equal([limit], detectors.Find(text, TimeSpan.MinValue));
        Assert.Equal([new RedactionMatch("limit", 0, 8)], detectors.Find("harmless", TimeSpan.Zero));
        // A search that needs no expression is complete without any time.
        Assert.Equal([new RedactionMatch("card", 0, 16)], RedactionDetectors.Default.Find("4111111111111111", TimeSpan.Zero));
        Assert.Empty(RedactionDetectors.Default.Find("harmless", TimeSpan.Zero));
        Assert.Throws<ArgumentNullException>(() => detectors.Find(null!, TimeSpan.Zero));
    }

    [Fact]
    public void AValueThatRunsIntoTheNextLabelDoesNotHideIt() => Assert.Equal(new RedactionMatch("overlap", 0, 44),
        Assert.Single(RedactionDetectors.Default.Find("SharedAccessKey=example=AccountKey = example")));

    [Theory]
    [InlineData("order .", 0, 8)]
    [InlineData(@"\uDE00", 6, 2)]
    [InlineData(@"\uD83D", 6, 2)]
    [InlineData("[^a-z ]", 6, 2)]
    public void ACustomPatternNeverLeavesHalfOfAnEmoji(string pattern, int index, int length) => Assert.Equal(new RedactionMatch("regex-1", index, length),
        Assert.Single(new RedactionDetectors([pattern]).Find("order \U0001F600x")));

    [Fact]
    public void ACustomPatternMasksItsWholeMatch() => Assert.Equal(new RedactionMatch("regex-1", 0, 8),
        Assert.Single(new RedactionDetectors([@"order (?<value>\d+)"]).Find("order 17")));

    [Theory]
    [InlineData("Password=")]
    [InlineData("Password=;Pwd=\"\";Password='';Pwd={};Encrypt=true")]
    [InlineData("Open(password=\"\", user=\"orders\", pwd='')")]
    [InlineData("<add connection='User=orders;Password=\"\"' />")]
    [InlineData("if (password == null || pwd==null) return;")]
    [InlineData("password == \"\" ? 1 : pwd === 'x'")]
    [InlineData("if (password==expected) return;")]
    [InlineData("if (password==expected){")]
    [InlineData("Assert.True(password==form.Password);")]
    [InlineData("valid = (pwd==Current())&&password==args[0] || password==other||x")]
    [InlineData("pwd==other ? 1 : 2")]
    [InlineData("return accountKey == other;")]
    [InlineData("https://contoso.test:8080/@orders")]
    [InlineData("https://contoso.test:8080?sort=@orders")]
    [InlineData("task-list sk-1 npm_config")]
    [InlineData("4111 1111 1111 1112")]
    [InlineData("4111 - 1111  1111 - 1112")]
    [InlineData("11111111111111111111")]
    [InlineData("GB81 WEST 1234 5698 7654 32")]
    [InlineData("GB81  WEST 1234  5698 7654 32")]
    [InlineData("GB82!WEST12345698765432")]
    [InlineData("cfcd4409c244a32f6d078f57b6e6bf6b")]
    [InlineData("not.an@email")]
    [InlineData("key.name.here")]
    [InlineData("design=blue")]
    [InlineData("task 17")]
    [InlineData("")]
    public void OrdinaryTextAndInvalidChecksumsAreUnmatched(string text) =>
        Assert.Empty(RedactionDetectors.Default.Find(text));

    [Theory]
    [InlineData("card", "4111", '-', "111111111111", "411111******1111")]
    [InlineData("iban", "GB82", '\u202F', "WEST12345698765432", "[redacted]")]
    public void LongSeparatorRunsAreIncludedOnlyBetweenGroups(
        string detector, string first, char separator, string last, string expected)
    {
        string gap = new(separator, 100_000);
        string value = first + gap + last;
        string text = gap + value + gap;
        var match = Assert.Single(RedactionDetectors.Default.Find(text));
        Assert.Equal(new RedactionMatch(detector, gap.Length, value.Length), match);
        Assert.Equal(expected, match.Mask(text));
    }

    [Fact]
    public void OnlyTheCanonicalEmptyGuidIsExcludedFromCardChecks()
    {
        var empty = Guid.Empty.ToString("D");
        var detectors = RedactionDetectors.Default;
        Assert.Empty(detectors.Find(empty));
        Assert.Empty(detectors.Find($"{{\"Id\":\"{empty}\"}}"));
        Assert.Equal("card", Assert.Single(detectors.Find("0000-0000-0000-0000")).Detector);
        Assert.NotEmpty(detectors.Find("00000000-0000-0000-0000-000000000001"));
        Assert.NotEmpty(detectors.Find(empty + "1"));
        Assert.Equal(new RedactionMatch("card", empty.Length + 1, 16),
            Assert.Single(detectors.Find($"{empty} 4111111111111111")));
        Assert.Equal("regex-1", Assert.Single(new RedactionDetectors([empty]).Find(empty)).Detector);
    }

    [Fact]
    public void IncompletePemWithholdsTheRemainder()
    {
        string text = "-----BEGIN RSA PRIVATE KEY-----\r\npartial";
        Assert.Equal(new RedactionMatch("pem", 0, text.Length),
            Assert.Single(RedactionDetectors.Default.Find(text)));
    }

    [Fact]
    public void MixedMatchesAreOrderedAndQueryParametersSurvive()
    {
        var detectors = new RedactionDetectors(["internal", @"order-\d+"]);
        const string text = "order-17, ?sig=test%2Btest%3D&sv=1 user@example.test internal order-18";
        var matches = detectors.Find(text);
        Assert.Equal(["regex-2", "sas", "email", "regex-1", "regex-2"], matches.Select(m => m.Detector));
        string result = text;
        foreach (var m in matches.Reverse())
            result = result.Remove(m.Index, m.Length).Insert(m.Index, m.Mask(text));
        Assert.Equal("[redacted], ?sig=[redacted]&sv=1 [redacted] [redacted] [redacted]", result);
    }

    [Fact]
    public void IntersectingPatternsMaskTheUnionEvenWhenTheyCoverVisibleDigits()
    {
        var detectors = new RedactionDetectors(["411111", "1111 tail", "tail end"]);
        const string text = "4111111111111111 tail end";
        var match = Assert.Single(detectors.Find(text));
        Assert.Equal(new RedactionMatch("overlap", 0, text.Length), match);
        Assert.Equal("[redacted]", match.Mask(text));
    }

    [Fact]
    public void ConstructorErrorsExcludeThePattern()
    {
        var error = Assert.Throws<ArgumentException>(() => new RedactionDetectors(["confidential("]));
        Assert.DoesNotContain("confidential", error.ToString());
        Assert.Throws<ArgumentException>(() => new RedactionDetectors([" "]));
        Assert.Throws<ArgumentException>(() => new RedactionDetectors([new string('x', 513)]));
        Assert.Throws<ArgumentException>(() => new RedactionDetectors(Enumerable.Repeat("x", 9)));
    }

    [Fact]
    public void SelectionRunsOnlyTheNamedDetectors()
    {
        const string text = "4111 1111 1111 1111 ana@example.org CUSTOMER-123456";
        Assert.Equal(["email"], new RedactionDetectors(null, ["email"]).Find(text).Select(match => match.Detector));
        Assert.Equal(["regex-1"], new RedactionDetectors(["CUSTOMER-[0-9]{6}"], []).Find(text).Select(match => match.Detector));
        Assert.Empty(new RedactionDetectors(null, []).Find(text));
        Assert.Equal(new RedactionDetectors().Find(text), new RedactionDetectors(null, RedactionDetectors.Names).Find(text));
        Assert.Contains("card", RedactionDetectors.Names);
        Assert.Equal(RedactionDetectors.Names.Count, RedactionDetectors.Names.Distinct().Count());
        var error = Assert.Throws<ArgumentException>(() => new RedactionDetectors(null, ["emails"]));
        Assert.Contains(string.Join(", ", RedactionDetectors.Names), error.Message);
        Assert.Throws<ArgumentNullException>(() => new RedactionDetectors(null, null!));
    }

    [Fact]
    public void ALongerTimeLimitChangesNothingElse()
    {
        const string text = "4111 1111 1111 1111 ana@example.org CUSTOMER-123456";
        string[] patterns = ["CUSTOMER-[0-9]{6}"];
        var limit = TimeSpan.FromSeconds(5);
        Assert.Equal(new RedactionDetectors(patterns).Find(text), new RedactionDetectors(patterns, null, limit).Find(text));
        Assert.Equal(["email"], new RedactionDetectors(null, ["email"], limit).Find(text).Select(match => match.Detector));
        var slow = new RedactionDetectors(["^(a+)+$"], [], TimeSpan.FromMilliseconds(20));
        Assert.Equal("limit", Assert.Single(slow.Find(new string('a', 500) + "!")).Detector);
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedactionDetectors(null, null, TimeSpan.Zero));
    }

    [Fact]
    public void LimitsWithholdTheWholeInput()
    {
        static void Check(RedactionDetectors detectors, string input)
        {
            var match = Assert.Single(detectors.Find(input));
            Assert.Equal(new RedactionMatch("limit", 0, input.Length), match);
            Assert.Equal("[redacted]", match.Mask(input));
        }

        Check(RedactionDetectors.Default, new string('x', 1_000_001));
        string oversized = "4111" + new string('-', 1_000_000) + "111111111111";
        Assert.Equal("[redacted]", new RedactionMatch("card", 0, oversized.Length).Mask(oversized));
        Check(RedactionDetectors.Default, string.Join(",", Enumerable.Repeat("4111111111111111", 257)));
        Check(new RedactionDetectors(["x"]), new string('x', 257));
        Check(new RedactionDetectors(["(?=x)"]), "x");
        Check(new RedactionDetectors(["^(a+)+$"]), new string('a', 500) + "!");
    }
}
#pragma warning restore SUPEREXP001
