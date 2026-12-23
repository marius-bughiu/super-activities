using System.Activities;
using Xunit;

namespace Super.DataProtection.Activities.Tests;

public sealed class MaskTests
{
    private static string Mask(string value, MaskFormat format, string? pattern = null)
    {
        var step = new MaskValue { Value = value, Format = format };
        if (pattern != null) step.Pattern = pattern;
        return (string)Make.Run(step)["MaskedValue"];
    }

    [Theory]
    [InlineData("4111 1111 1111 1111", "411111******1111")]
    [InlineData(" 378282246310005 ", "378282*****0005")]
    [InlineData("4111 1111 1111 1112", "[redacted]")] // Wrong check digit.
    [InlineData("card 4111111111111111", "[redacted]")]
    [InlineData("411111", "[redacted]")]
    [InlineData("", "[redacted]")]
    public void CardKeepsTheFirstSixAndLastFourDigits(string value, string expected) =>
        Assert.Equal(expected, Mask(value, MaskFormat.Card));

    [Theory]
    [InlineData("ana@example.org", "a***@example.org")]
    [InlineData(" jean-luc@mail.example.org", "j***@mail.example.org")]
    [InlineData("al@example.org", "***@example.org")]
    [InlineData("Ana <ana@example.org>", "[redacted]")]
    [InlineData("ana@example.org, bob@example.org", "[redacted]")]
    [InlineData("ana at example.org", "[redacted]")]
    [InlineData("ana@localhost", "[redacted]")]
    [InlineData("", "[redacted]")]
    public void EmailKeepsTheFirstCharacterAndTheDomain(string value, string expected) =>
        Assert.Equal(expected, Mask(value, MaskFormat.Email));

    [Theory]
    [InlineData("+1 (202) 555-0143", "+* (***) ***-0143")]
    [InlineData("0044.20/7946 0958", "****.**/**** 0958")]
    [InlineData("20255501", "****5501")]
    [InlineData("5550143", "[redacted]")]
    [InlineData("1234567890123456", "[redacted]")]
    [InlineData("202-555-0143 ext. 7", "[redacted]")]
    [InlineData("202+5550143", "[redacted]")]
    [InlineData("٠١٢٣٤٥٦٧٨٩", "[redacted]")]
    public void PhoneKeepsTheLastFourDigits(string value, string expected) =>
        Assert.Equal(expected, Mask(value, MaskFormat.Phone));

    [Theory]
    [InlineData("RO-123456-77", "([A-Z]{2}-)[0-9]+(-[0-9]{2})", "RO-******-77")]
    [InlineData("order 99", "[a-z]+ [0-9]+", "********")]
    [InlineData("ab", "a|ab", "**")] // The whole value has to match, not its start.
    [InlineData("a1b2", "(?:([a-z])[0-9])+", "a*b*")]
    [InlineData("xRO-123456-77", "([A-Z]{2}-)[0-9]+(-[0-9]{2})", "[redacted]")]
    [InlineData("everything", "(.*)", "[redacted]")]
    [InlineData("private*", "(.*)", "[redacted]")]
    [InlineData("private*", "(pri).*", "pri*****")]
    [InlineData("a🙂c", "(..).(.)", "a**c")]
    [InlineData("", "(.*)", "[redacted]")]
    public void CustomKeepsOnlyTheGroupsOfAPatternForTheWholeValue(string value, string pattern, string expected) =>
        Assert.Equal(expected, Mask(value, MaskFormat.Custom, pattern));

    [Fact]
    public void CustomNeedsAValidPattern()
    {
        Assert.Contains("Custom needs a Pattern", Assert.Throws<InvalidWorkflowException>(() => Mask("x", MaskFormat.Custom)).Message);
        foreach (var pattern in new[] { "", "confidential(", new string('x', 513) })
        {
            var error = Assert.Throws<ArgumentException>(() => Mask("private", MaskFormat.Custom, pattern));
            Assert.Equal("Pattern", error.ParamName);
            Assert.DoesNotContain("confidential", error.ToString());
        }
    }

    [Fact]
    public void ASlowPatternHidesTheValue() =>
        Assert.Equal("[redacted]", Mask(new string('a', 500) + "!", MaskFormat.Custom, "(a+)+"));

    [Fact]
    public void RejectsAnUnknownFormatAndAMissingValue()
    {
        Assert.Throws<ArgumentException>(() => Mask("x", (MaskFormat)9));
        Assert.Throws<ArgumentNullException>(() => Mask(null!, MaskFormat.Card));
    }
}
