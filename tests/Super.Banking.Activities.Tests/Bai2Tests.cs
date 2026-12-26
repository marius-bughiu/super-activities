using System.Data;
using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class Bai2Tests : Folder
{
    // 500000 + 1234 + 900000 + 400000 + 250000 + 700 = 2051934
    private const string File = """
        01,TESTBANK,CUSTOMER,260303,0630,7,,,2/
        02,CUSTOMER,111000025,1,260302,2359,USD,2/
        03,0000012345,,010,+500000,,,015,1234,,,100,900000,2,S,1,2,3/
        88,400,400000,1,/
        16,165,250000,V,260304,1200,BREF1,CREF1,PAYMENT, WITH A COMMA/SLASH
        88,SECOND LINE
        16,475,700,0,,,/
        16,890,,,,,MESSAGE OF THE BANK
        49,2051934,7/
        98,2051934,1,9/
        99,2051934,1,11/

        """;

    [Fact]
    public void ReadsBalancesFundsAndText()
    {
        var tables = Statement(File);
        Assert.Equal(["7", "0000012345", "USD", "111000025", new DateTime(2026, 3, 2), 5000.00m, 12.34m, 3, 2500.00m, 7.00m],
            tables.Statements.Values(0, "SequenceNumber", "Account", "Currency", "Bank", "ToDate", "OpeningBalance", "ClosingBalance", "TransactionCount", "BookedCredits", "BookedDebits"));
        string[] columns = ["BookingDate", "ValueDate", "Amount", "Status", "BankTransactionCode", "BankReference", "CustomerReference", "Description"];
        Assert.Equal([new DateTime(2026, 3, 2), new DateTime(2026, 3, 4), 2500.00m, "Booked", "165", "BREF1", "CREF1", "PAYMENT, WITH A COMMA/SLASH\nSECOND LINE"], tables.Transactions.Values(0, columns));
        Assert.Equal([new DateTime(2026, 3, 2), null, -7.00m, "Booked", "475", null, null, null], tables.Transactions.Values(1, columns));
        Assert.Equal([new DateTime(2026, 3, 2), null, null, "Information", "890", null, null, "MESSAGE OF THE BANK"], tables.Transactions.Values(2, columns));
        Assert.Equal(["Opening", "Closing", "TotalCredits", "TotalDebits"], tables.Balances.Rows.Cast<DataRow>().Select(row => row["Type"]));
        Assert.Equal(["100", 9000.00m, 2], tables.Balances.Values(2, "Code", "Amount", "ItemCount"));
    }

    [Fact]
    public void ReferencesCanContinueInTheNextRecord()
    {
        var text = File.Replace("BREF1,CREF1,PAYMENT, WITH A COMMA/SLASH\n88,SECOND LINE", "BREF1/\n88,CREF1,TEXT/").Replace("16,475,700,0,,,/", "16,475,700,D,2,1,300,2,400,,,/  ");
        var tables = Statement(text);
        Assert.Equal(["BREF1", "CREF1", "TEXT/"], tables.Transactions.Values(0, "BankReference", "CustomerReference", "Description"));
    }

    // A file during the day has transactions that the final file has again.
    [Theory]
    [InlineData("USD,1/", true)]
    [InlineData("USD,2/", false)]
    [InlineData("USD,3/", true)]
    [InlineData("USD,4/", false)]
    [InlineData("USD,/", null)]
    [InlineData("USD/", null)]
    public void TheModifierSaysWhetherTheDataIsInterim(string end, bool? interim) =>
        Assert.Equal([interim], Statement(File.Replace("USD,2/", end)).Statements.Values(0, "IsInterim"));

    [Fact]
    public void AMissingCurrencyIsNotGuessed()
    {
        var text = File.Replace(",USD,", ",,");
        Assert.Contains("line 3: The account has no currency", Error(text));
        Assert.Equal(["USD", 5000.00m], Statement(text, "USD").Statements.Values(0, "Currency", "OpeningBalance"));
        // The currency decides where the decimal point is, and the one of the account comes first.
        Assert.Equal(["JPY", 500000m], Statement(File.Replace("0000012345,,", "0000012345,JPY,"), "USD").Statements.Values(0, "Currency", "OpeningBalance"));
        Assert.Equal(["KWD", 500.000m], Statement(File.Replace("USD", "KWD")).Statements.Values(0, "Currency", "OpeningBalance"));
    }

    [Theory]
    [InlineData("49,2051934,7", "49,2051935,7", "line 9: The account total does not match the amounts")]
    [InlineData("49,2051934,7", "49,2051934,8", "line 9: The number of records is wrong")]
    [InlineData("98,2051934,1", "98,-2051934,1", "line 10: The group total does not match")]
    [InlineData("98,2051934,1", "98,2051934,2", "line 10: The number of accounts is wrong")]
    [InlineData("99,2051934,1", "99,2051934,3", "line 11: The number of groups is wrong")]
    [InlineData("99,2051934,1,11", "99,2051934,1,12", "line 11: The number of records is wrong")]
    [InlineData("99,2051934,1,11/", "99,2051934,1,11/\n01,SECRET", "line 12: There is a record after the end")]
    [InlineData("99,2051934,1,11/\n", "", "line 10: The file ends too early")]
    [InlineData(",,2/", ",,1/", "line 1: The version of the file must be 2")]
    [InlineData("111000025,1", "111000025,2", "line 2: Only groups with the status 1")]
    [InlineData("111000025,1", "111000025,4", "line 2: Only groups with the status 1")]
    [InlineData("USD,2/", "USD,5/", "line 2: The as-of-date modifier is not known")]
    [InlineData("USD,2/", "USD,2,SECRET/", "line 2: The record has too many fields")]
    [InlineData(",,2/", ",,2,SECRET/", "line 1: The record has too many fields")]
    [InlineData("1,260302", "1,261302", "line 2: The as-of date is not valid")]
    [InlineData("16,475,700,0", "16,720,700,0", "line 7: The type code does not say")]
    [InlineData("16,475,700,0", "16,400,700,0", "line 7: The type code does not say")]
    [InlineData("16,475,700,0", "16,475,-700,0", "line 7: The transaction has no amount")]
    [InlineData("16,475,700,0", "16,475,7.00,0", "line 7: The transaction has no amount")]
    [InlineData("16,475,700,0", "16,475,,0", "line 7: The transaction has no amount")]
    [InlineData("16,475,700,0", "16,475,700,X", "line 7: The funds type is not known")]
    [InlineData("16,890,,", "16,890,5,", "line 8: A message with the type code 890 has an amount")]
    [InlineData("260304", "SECRET", "line 5: The value date is not valid")]
    [InlineData("16,475", "89,475", "line 7: The record must be 16 or 49")]
    [InlineData("100,900000", "100,-900000", "line 3: A total has a negative amount")]
    [InlineData("100,900000", "1X0,900000", "line 3: A balance has an unknown type code")]
    [InlineData("0000012345", "", "line 3: The account number is missing")]
    [InlineData("16,475,700,0,,,/", "16,475,700,V/", "line 7: The record has too few fields")]
    public void AContradictionNamesTheLineAndNoValue(string old, string changed, string expected)
    {
        Assert.Contains(old, File);
        Assert.Contains("BAI2, " + expected, Error(File.Replace(old, changed)));
    }
}
