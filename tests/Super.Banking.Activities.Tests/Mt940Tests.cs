using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class Mt940Tests : Folder
{
    private const string Start = $":20:REF1\n:25:{Iban}\n:28C:42/1\n:60F:C260302EUR1000,00\n", End = ":62F:C260303EUR900,00\n";
    private const string Fee = ":61:2603030303D100,NCHGNONREF\n";

    [Fact]
    public void ReadsBalancesMarksAndTexts()
    {
        var tables = Statement($"""
            :20:REF1
            :21:RELATED
            :25P:{Iban}
            TESTDEFFXXX
            :28C:00042/001
            :60F:D260102EUR100,5
            :61:2601050105C10,N123CUST//BANK1
            EXTRA
            :86:Line one
            Line two
            :61:260106RC4,N123NONREF
            :61:2512311231RDR6,50FMSCREF/1//
            :62F:D260107EUR88,
            :64:C260107EUR1,
            :65:C260108EUR2,
            :65:C260109EUR3,
            :86:Note of the bank
            -
            """);
        Assert.Equal(["REF1", "00042", 1, null, null, Iban, "EUR", null, "TESTDEFFXXX", null, new DateTime(2026, 1, 7), -100.50m, -88.00m, 3, 16.50m, 4.00m, "Note of the bank"],
            tables.Statements.Rows[0].ItemArray.Skip(1).Select(value => value is DBNull ? null : value));
        string[] columns = ["BookingDate", "ValueDate", "Amount", "IsReversal", "CustomerReference", "BankReference", "BankTransactionCode", "Description", "SupplementaryDetails", "Status"];
        Assert.Equal([new DateTime(2026, 1, 5), new DateTime(2026, 1, 5), 10.00m, false, "CUST", "BANK1", "N123", "Line one\nLine two", "EXTRA", "Booked"], tables.Transactions.Values(0, columns));
        // Without a booking date the file does not say one.
        Assert.Equal([null, new DateTime(2026, 1, 6), -4.00m, true, null, null, "N123", null, null, "Booked"], tables.Transactions.Values(1, columns));
        Assert.Equal([new DateTime(2025, 12, 31), new DateTime(2025, 12, 31), 6.50m, true, "REF/1", null, "FMSC", null, null, "Booked"], tables.Transactions.Values(2, columns));
        Assert.Equal(["Opening", "Closing", "ClosingAvailable", "ForwardAvailable", "ForwardAvailable"], tables.Balances.Rows.Cast<System.Data.DataRow>().Select(row => row["Type"]));
        Assert.Equal("100.50", (-(decimal)tables.Balances.Rows[0]["Amount"]).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ReadsMessagesOfTheSwiftNetworkAndSeveralPages()
    {
        string Message(string body) => "{1:F01TESTDEFFAXXX0000000000}{2:I940TESTDEFFXXXXN}{3:{108:MUR}}{4:\r\n" + body.Replace("\n", "\r\n") + "-}{5:{CHK:000000000000}}\r\n";
        var first = Start + Fee + ":62M:C260303EUR900,00\n";
        var second = $":20:REF1\n:25:{Iban}\n:28C:42/2\n:60M:C260303EUR900,00\n{Fee}:62F:C260303EUR800,00\n";
        var tables = Statement(Message(first) + Message(second));
        Assert.Equal([1000.00m, null, 1], tables.Statements.Values(0, "OpeningBalance", "ClosingBalance", "Page"));
        Assert.Equal([null, 800.00m, 2], tables.Statements.Values(1, "OpeningBalance", "ClosingBalance", "Page"));
        Assert.Equal([2, 1], tables.Transactions.Values(1, "Statement", "Transaction"));
        Assert.Contains("line 10: The field 60M does not continue", Error(first + second.Replace("60M:C260303EUR900", "60M:C260303EUR800").Replace("EUR800,00\n", "EUR700,00\n").Replace("60M:C260303EUR700", "60M:C260303EUR800")));
        Assert.Contains("line 10: The field 60M does not continue", Error(first + second.Replace("EUR", "USD")));
        Assert.Contains("line 1: The message is not an MT940", Error(Message(first).Replace("I940", "I942")));
        Assert.Contains("ends in the middle", Error(Message(first).Replace("-}{5:{CHK:000000000000}}", "")));
        Assert.Contains("starts before the previous one ended", Error(Message(first).Replace("-}{5:{CHK:000000000000}}\r\n", "") + Message(second)));
    }

    [Theory]
    [InlineData("-}")]
    [InlineData("-}{5:{CHK:000000000000}}")]
    [InlineData("-}{5:{CHK:000000000000}}{S:{SAC:}{COP:P}}")]
    [InlineData("-}{S:{SPD:}}")]
    public void AMessageCanEndWithTheBlocksOfTheInterfaceSoftware(string trailer)
    {
        var message = "{1:F01TESTDEFFAXXX0000000000}{2:O9401200260303TESTDEFFXXXX00000000002603031200N}{4:\n" + Start + Fee + End + trailer + "\n";
        Assert.Equal(2, Statement(message + message).Statements.Rows.Count);
        // A line with something else must not become the text of the last field.
        Assert.Contains("MT940, line 8: The message has an unknown trailer", Error(message.Replace(trailer, "-}{9:SECRET}")));
    }

    [Theory]
    [InlineData("UYU")]
    [InlineData("VED")]
    public void KnowsCurrenciesNextToTheirOldCodesAndIndexUnits(string currency) =>
        Assert.Equal([currency, 1000.00m], Statement((Start + Fee + End).Replace("EUR", currency)).Statements.Values(0, "Currency", "OpeningBalance"));

    [Fact]
    public void SeparatesStatementsWithoutAnEnvelope()
    {
        foreach (var separator in new[] { "", "-\n", "\n\n" })
            Assert.Equal(2, Statement(Start + Fee + End + separator + Start + Fee + End).Statements.Rows.Count);
    }

    [Theory]
    [InlineData(":62F:C260303EUR900,00", ":62F:C260303EUR900,01", "line 6: The field 62F does not match the opening balance and the transactions.")]
    [InlineData(":62F:C260303EUR", ":62F:C260303USD", "line 6: The field 62F has another currency")]
    [InlineData("EUR1000,00", "EUR1000,001", "line 4: The field 60F is not a balance")]
    [InlineData("EUR1000,00", "XXX1000,00", "line 4: The field 60F is not a balance")]
    [InlineData("EUR1000,00", "EUR1000.00", "line 4: The field 60F is not a balance")]
    [InlineData("C260302", "C260231", "line 4: The field 60F is not a balance")]
    [InlineData("D100,", "D100.00", "line 5: The field 61 is not a transaction")]
    [InlineData("D100,", "X100,", "line 5: The field 61 is not a transaction")]
    [InlineData("D100,", "DD100,", "line 5: The field 61 has another currency")]
    [InlineData("D100,", "D100,001", "line 5: The field 61 has no amount of its currency")]
    [InlineData("2603030303", "2602300303", "line 5: The field 61 has no valid value date")]
    [InlineData("2603030303", "2603030230", "line 5: The field 61 has no valid booking date")]
    [InlineData(":28C:42/1", ":28C:SECRET", "line 3: The field 28C has no statement number")]
    [InlineData(":28C:42/1\n", "", "line 3: The field 28C or 28 is missing here")]
    [InlineData(":25:", ":25:\n:NS:", "line 2: The field 25 has no account")]
    [InlineData("NONREF\n", "NONREF\n:NS:22SECRET\n", "line 6: The field 62F or 62M is missing here")]
    [InlineData(":62F:", ":86:SECRET\n:86:SECRET\n:62F:", "line 7: The field 62F or 62M is missing here")]
    [InlineData(":62F:C260303EUR900,00", "", "line 5: The statement has no closing balance")]
    [InlineData(":62F:C260303EUR900,00", ":62F:C260303EUR900,00\n:62F:C260303EUR900,00", "line 7: The field 62F is not known or not at its place")]
    [InlineData(":62F:C260303EUR900,00", ":62F:C260303EUR900,00\n-\nSECRET", "line 8: The line does not belong to a statement")]
    [InlineData("NONREF\n", "NONREF\n:SECRET\n", "line 6: The line is neither a field nor the text of one")]
    public void AContradictionNamesTheLineAndNoValue(string old, string changed, string expected)
    {
        var text = Start + Fee + End;
        Assert.Contains(old, text);
        Assert.Contains("MT940, " + expected, Error(text.Replace(old, changed)));
    }

    [Theory]
    [InlineData("JPY1000,", "JPY900,", "D100,", 1000)]
    [InlineData("KWD1000,000", "KWD899,999", "D100,001", 1000)]
    public void UsesTheDecimalPlacesOfTheCurrency(string opening, string closing, string amount, int expected)
    {
        var text = (Start + Fee + End).Replace("EUR1000,00", opening).Replace("EUR900,00", closing).Replace("D100,", amount);
        Assert.Equal((decimal)expected, Statement(text).Statements.Rows[0]["OpeningBalance"]);
        if (opening[0] == 'J') Error(text.Replace("D100,", "D100,5"));
    }

    // Every booking date of a year around a closing date in January finds the year that is closest.
    [Fact]
    public void ABookingDateGetsTheYearNextToTheClosingBalance()
    {
        Assert.Equal(new DateTime(2025, 12, 31), Dates.Nearest("1231", new(2026, 1, 2)));
        Assert.Equal(new DateTime(2026, 1, 2), Dates.Nearest("0102", new(2025, 12, 31)));
        Assert.Equal(new DateTime(2024, 2, 29), Dates.Nearest("0229", new(2025, 1, 5)));
        Assert.Null(Dates.Nearest("0229", new(2026, 6, 1)));
        Assert.Equal(new DateTime(1999, 12, 31), Dates.Short("991231"));
        Assert.Equal(new DateTime(2079, 12, 31), Dates.Short("791231"));
    }
}
