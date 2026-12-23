using System.Net;
using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class StepOutputsTests
{
    public static TheoryData<object?> Values => new()
    {
        null, "", "Grüße \U0001F600 \0 \r\n\t\"'\\", """{"items":[1,2.50]}""", true, false, int.MinValue, long.MaxValue, 0.1 + 0.2, double.NaN,
        double.NegativeInfinity, double.Epsilon, 12.50m, decimal.MinValue,
        new DateTime(2026, 12, 23, 10, 11, 12, DateTimeKind.Utc).AddTicks(1234567), new DateTime(2026, 7, 1, 2, 30, 0, DateTimeKind.Local),
        DateTime.MaxValue, new DateTimeOffset(2026, 12, 23, 10, 11, 12, 345, TimeSpan.FromHours(-3.5))
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void ValueComesBackExactly(object? value)
    {
        var stored = StepOutputs.Write(Make.Values("Ergebnis für \"A\"", value!));
        Assert.All(stored, letter => Assert.InRange(letter, ' ', '~'));
        var (name, read) = Assert.Single(StepOutputs.Read(stored));
        Assert.Equal("Ergebnis für \"A\"", name);
        Assert.Equal(value, read);
        Assert.Equal(value?.GetType(), read?.GetType());
        // Equality ignores the zeros of a decimal, the kind of a date and the zone of an offset.
        Assert.Equal((value as IFormattable)?.ToString(value is DateTime or DateTimeOffset ? "O" : null, null),
            (read as IFormattable)?.ToString(read is DateTime or DateTimeOffset ? "O" : null, null));
    }

    [Fact]
    public void FormatNeverChanges()
    {
        // Jobs with a newer version of this package read what an older one stored.
        const string stored = """{"a":["string","x"],"b":["bool","true"],"c":["int","1"],"d":["long","2"],"e":["double","0.5"],"f":["decimal","1.50"],"g":["date1","2026-12-23T00:00:00.0000000"],"h":["offset","2026-12-23T00:00:00.0000000+01:00"],"i":["null",""]}""";
        Assert.Equal(stored, StepOutputs.Write(StepOutputs.Read(stored)));
        Assert.Equal(DateTimeKind.Utc, ((DateTime)StepOutputs.Read(stored)["g"]).Kind);
    }

    [Fact]
    public void RefusesTypesThatAreNotPlain()
    {
        object[] values = [Make.Secret("hidden"), new NetworkCredential("robot", "hidden"), new byte[] { 1 }, new List<string> { "hidden" }, 'c', 1f, TimeSpan.Zero];
        foreach (var value in values)
        {
            var error = Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values("Result", value)));
            Assert.StartsWith($"The output 'Result' has the type {value.GetType().Name}.", error.Message);
            Assert.DoesNotContain("hidden", error.ToString());
        }
    }

    [Theory]
    [InlineData("Password")]
    [InlineData("db_PWD")]
    [InlineData("ClientSecret")]
    [InlineData("SessionCookie")]
    [InlineData("ApiKey")]
    [InlineData("x-api-key")]
    [InlineData("Private Key")]
    [InlineData("storage_access_key")]
    public void RefusesNamesOfSecrets(string name)
    {
        var error = Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values(name, "hidden")));
        Assert.Contains("name of a secret", error.Message);
        Assert.DoesNotContain("hidden", error.ToString());
    }

    [Theory]
    [InlineData("Account no., iban", "Customer IBAN")]
    [InlineData("[\"iban\"; 'account no.']", "ACCOUNT NO. 1")]
    public void RefusesNamesThatTheProjectAdds(string setting, string name)
    {
        var secrets = new SecretNames(setting);
        Assert.Contains("name of a secret", Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values(name, "hidden"), secrets)).Message);
        Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values("ApiKey", "hidden"), secrets));
        StepOutputs.Write(Make.Values(name, "x"));
        StepOutputs.Write(Make.Values("InvoiceKey", "x"), secrets);
    }

    [Fact]
    public void JsonTextUsesMostOfTheRoom()
    {
        // The guide promises that a quote takes two characters and "ü" six.
        var text = "[" + string.Join(',', Enumerable.Repeat("""{"id":4711,"name":"A & B's <item> + 1"}""", 300)) + "]";
        Assert.InRange(text.Length, 12_000, StepOutputs.MaxLength);
        var stored = StepOutputs.Write(Make.Values("Text", text));
        Assert.Equal("""{"Text":["string",""]}""".Length + text.Length + text.Count(letter => letter == '"'), stored.Length);
        Assert.Equal(text, StepOutputs.Read(stored)["Text"]);
        Assert.Equal("""{"Text":["string","\u00FC"]}""", StepOutputs.Write(Make.Values("Text", "ü")));
        Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values("Text", new string('ü', StepOutputs.MaxLength / 6))));
    }

    [Fact]
    public void LimitsTheStoredSize()
    {
        // The type, the name and the quotes also count.
        var most = new string('x', StepOutputs.MaxLength - """{"Text":["string",""]}""".Length);
        Assert.Equal(StepOutputs.MaxLength, StepOutputs.Write(Make.Values("Text", most)).Length);
        Assert.Contains("more than 16 KB", Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values("Text", most + "x"))).Message);
        Assert.Throws<StepOutputException>(() => StepOutputs.Write(Enumerable.Range(0, 5000).ToDictionary(one => $"{one}", one => (object)one)));
    }

    [Fact]
    public void RefusesALargeTextWithoutCopyingIt()
    {
        var text = new string('x', 10_000_000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Contains("more than 16 KB", Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values("Text", text))).Message);
        Assert.Contains("more than 16 KB", Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values(text, 1))).Message);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
    }

    [Fact]
    public void RefusesIncompleteCharacters()
    {
        // Half of a character pair cannot be stored without changing it. The halves of two texts are no pair.
        foreach (var (name, text) in new[] { ("Text", "\ud83d"), ("Text", "\ude00"), ("Text\ud83d", "x"), ("Text\ud83d", "\ude00") })
            Assert.Contains("incomplete Unicode", Assert.Throws<StepOutputException>(() => StepOutputs.Write(Make.Values(name, text))).Message);
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("""{"a":["matrix","hidden"]}""")]
    [InlineData("""{"a":["int","hidden"]}""")]
    public void UnreadableOutputsAreNotShown(string stored)
    {
        var error = Assert.Throws<StepOutputException>(() => StepOutputs.Read(stored));
        Assert.DoesNotContain("hidden", error.ToString());
    }
}
