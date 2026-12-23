using System.Numerics;
using Xunit;

namespace Super.Activities.Tests;

public sealed class TextFormatTests
{
    private const string UnknownCountry = "The value must be an IBAN that starts with a registered country code.";
    private const string WrongDigits = "The IBAN check digits do not match.";

    [Theory]
    [InlineData("name@example.com")]
    [InlineData("first.last+tag@sub.example.co.uk")]
    [InlineData("o'brien_1=x@example-host.org")]
    [InlineData("jörg@bücher.example")]
    [InlineData("a@1and1.123.x1")]
    public void EmailAcceptsOnePlainAddress(string text) => Assert.Null(TextFormats.Email(text));

    [Theory]
    [InlineData("name")]
    [InlineData("@example.com")]
    [InlineData("name@localhost")]
    [InlineData("name@example..com")]
    [InlineData("name@-example.com")]
    [InlineData("name@example.com.")]
    [InlineData("a@b@example.com")]
    [InlineData("a@example.com;b@example.com")]
    [InlineData("a@example.com, b@example.com")]
    [InlineData("Name <name@example.com>")]
    [InlineData("name@example.com ")]
    [InlineData("name@example.com\n")]
    [InlineData("na\u200Bme@example.com")]
    [InlineData(".name@example.com")]
    [InlineData("name.@example.com")]
    [InlineData("first..last@example.com")]
    [InlineData("name@192.0.2.1")]
    [InlineData("name@example.123")]
    public void EmailRejectsAnythingElse(string text) =>
        Assert.Equal("The value must be one email address such as name@example.com.", TextFormats.Email(text));

    [Fact]
    public void EmailHasTheLengthLimitsOfTheStandard()
    {
        var domain = string.Join('.', Enumerable.Repeat(new string('d', 62), 3));
        Assert.Null(TextFormats.Email(new string('a', 64) + "@" + domain));
        Assert.NotNull(TextFormats.Email(new string('a', 65) + "@" + domain));
        Assert.NotNull(TextFormats.Email(new string('a', 64) + "@" + domain + ".dd"));
        Assert.NotNull(TextFormats.Email("a@" + new string('d', 64) + ".com"));
        // The limits count bytes. This letter takes two.
        Assert.Null(TextFormats.Email(new string('ü', 32) + "@example.com"));
        Assert.NotNull(TextFormats.Email(new string('ü', 33) + "@example.com"));
        Assert.Null(TextFormats.Email("a@" + domain.Replace('d', 'ü')[..^63] + ".de"));
        Assert.NotNull(TextFormats.Email("a@" + domain.Replace('d', 'ü')));
        // Must stay fast without a match.
        Assert.NotNull(TextFormats.Email(new string('a', 1_000_000)));
    }

    [Theory]
    [InlineData("79927398713")]
    [InlineData("4111111111111111")]
    [InlineData("4111 1111-1111 1111")]
    [InlineData("18")]
    public void LuhnAcceptsAMatchingCheckDigit(string text) => Assert.Null(TextFormats.Luhn(text));

    [Theory]
    [InlineData("79927398710", "The Luhn check digit does not match.")]
    [InlineData("4111111111111112", "The Luhn check digit does not match.")]
    [InlineData("0", "The Luhn check digit does not match.")]
    [InlineData("0000 0000", "The Luhn check digit does not match.")]
    [InlineData("-- -", "The Luhn check digit does not match.")]
    [InlineData("4111.1111.1111.1111", "The value must contain only digits, spaces and hyphens.")]
    [InlineData("٧٩٩٢٧٣٩٨٧١٣", "The value must contain only digits, spaces and hyphens.")]
    public void LuhnExplainsTheProblem(string text, string message) => Assert.Equal(message, TextFormats.Luhn(text));

    // Published examples. The last one has the national format that Brazil introduced in 2026.
    [Theory]
    [InlineData("GB29NWBK60161331926819")]
    [InlineData("gb29 nwbk 6016 1331 9268 19")]
    [InlineData("DE89370400440532013000")]
    [InlineData("FR1420041010050500013M02606")]
    [InlineData("NO9386011117947")]
    [InlineData("BR6699999A03000010009795493C1")]
    public void IbanAcceptsPublishedExamples(string text) => Assert.Null(TextFormats.Iban(text));

    [Theory]
    [InlineData("", UnknownCountry)]
    [InlineData("GB", UnknownCountry)]
    [InlineData("ZZ29NWBK60161331926819", UnknownCountry)]
    [InlineData("MA64011519000001205000534921", UnknownCountry)]
    [InlineData("GB29NWBK6016133192681", "The IBAN does not have the length used by its country.")]
    [InlineData("GB29NWBK601613319268190", "The IBAN does not have the length used by its country.")]
    [InlineData("GB29NWBK6016133192681-", "The IBAN contains a character that is not allowed there.")]
    [InlineData("GB2ANWBK60161331926819", "The IBAN contains a character that is not allowed there.")]
    [InlineData("GB29NWBK6016133192681٩", "The IBAN contains a character that is not allowed there.")]
    [InlineData("GB30NWBK60161331926819", WrongDigits)]
    [InlineData("GB29NWBK60161331926891", WrongDigits)]
    public void IbanExplainsTheProblem(string text, string message) => Assert.Equal(message, TextFormats.Iban(text));

    [Fact]
    public void IbanChecksEveryRegisteredCountry()
    {
        Assert.Equal(89, TextFormats.IbanLengths.Count);
        foreach (var (country, length) in TextFormats.IbanLengths)
        {
            var account = "A1" + string.Concat(Enumerable.Range(0, length - 6).Select(index => index * 7 % 10));
            var check = 98 - Remainder(country + "00" + account);
            var iban = $"{country}{check:00}{account}";
            Assert.Equal(length, iban.Length);
            Assert.Null(TextFormats.Iban(iban));
            Assert.Equal(WrongDigits, TextFormats.Iban($"{country}{check:00}A2{account[2..]}"));
            Assert.Equal("The IBAN does not have the length used by its country.", TextFormats.Iban(iban + "0"));
        }
    }

    // 97 leaves the same remainder as 00, so three pairs of check digits satisfy the formula without being valid.
    [Theory]
    [InlineData(0, "97")]
    [InlineData(1, "98")]
    [InlineData(99, "02")]
    public void IbanRejectsCheckDigitsThatNoBankIssues(int digits, string issued)
    {
        var account = Enumerable.Range(0, 1000).Select(number => $"NWBK60161331926{number:000}").Select(text => text.PadRight(18, '0'))
            .First(text => Remainder($"GB{digits:00}{text}") == 1);
        Assert.Null(TextFormats.Iban($"GB{issued}{account}"));
        Assert.Equal(WrongDigits, TextFormats.Iban($"GB{digits:00}{account}"));
    }

    // The check of ISO 13616 with one large number, as the standard describes it.
    private static int Remainder(string iban) => (int)(BigInteger.Parse(string.Concat((iban[4..] + iban[..4])
        .Select(character => char.IsLetter(character) ? (character - 'A' + 10).ToString() : character.ToString()))) % 97);
}
