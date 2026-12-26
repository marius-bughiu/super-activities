using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class PaymentFileTests : Folder
{
    private static readonly DateTime Today = new(2026, 3, 2);
    private static readonly PaymentOrder Order = new("RUN-2026-03-02", "Example Company", Iban, null, null, null, Today, false);

    internal static DataTable Table(params (string Column, object? Value)[] changes)
    {
        var table = new DataTable();
        foreach (var column in new[] { "Name", "Iban", "Amount", "EndToEndId", "Bic", "Currency", "Remittance", "CreditorReference", "Town", "Country" })
            table.Columns.Add(column, typeof(object));
        table.Rows.Add("Example Supplier", OtherIban, 100.5m, "INV-1", null, "EUR", "Invoice 1", null, null, null);
        table.Rows.Add("Example Shop", Iban, 0.01m, "INV-2", "TESTDEFF", null, null, "RF10INV2026001", "Berlin", "DE");
        foreach (var (column, value) in changes) table.Rows[1][column] = value ?? DBNull.Value;
        return table;
    }

    private XDocument Write(PaymentOrder order, DataTable table, PainVersion version = PainVersion.V09, string? schema = null)
    {
        var payments = PaymentCheck.Read(order, version, table, 2, null, Today, default);
        PaymentFile.Write(At("pay.xml"), order, payments, version, schema, new DateTime(2026, 3, 2, 8, 30, 0, DateTimeKind.Utc), default);
        return XDocument.Load(At("pay.xml"));
    }

    private static string Fail(DataTable table, PaymentOrder? order = null, int? count = null, decimal? total = null, PainVersion version = PainVersion.V09)
    {
        var message = Assert.Throws<InvalidDataException>(() => PaymentCheck.Read(order ?? Order, version, table, count, total, Today, default)).Message;
        foreach (var secret in new[] { Iban, OtherIban, "SECRET", "Example" }) Assert.DoesNotContain(secret, message);
        Assert.StartsWith("No payment file was written. ", message);
        return message;
    }

    // The complete text, so that every change of the file is visible in a review.
    [Fact]
    public void WritesTheMessageOfTheSepaGuidelines()
    {
        // The amounts must not follow the culture of the robot.
        CultureInfo.CurrentCulture = new("de-DE");
        Write(Order, Table());
        const string expected = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:pain.001.001.09">
              <CstmrCdtTrfInitn>
                <GrpHdr>
                  <MsgId>RUN-2026-03-02</MsgId>
                  <CreDtTm>2026-03-02T08:30:00Z</CreDtTm>
                  <NbOfTxs>2</NbOfTxs>
                  <CtrlSum>100.51</CtrlSum>
                  <InitgPty>
                    <Nm>Example Company</Nm>
                  </InitgPty>
                </GrpHdr>
                <PmtInf>
                  <PmtInfId>RUN-2026-03-02</PmtInfId>
                  <PmtMtd>TRF</PmtMtd>
                  <NbOfTxs>2</NbOfTxs>
                  <CtrlSum>100.51</CtrlSum>
                  <PmtTpInf>
                    <SvcLvl>
                      <Cd>SEPA</Cd>
                    </SvcLvl>
                  </PmtTpInf>
                  <ReqdExctnDt>
                    <Dt>2026-03-02</Dt>
                  </ReqdExctnDt>
                  <Dbtr>
                    <Nm>Example Company</Nm>
                  </Dbtr>
                  <DbtrAcct>
                    <Id>
                      <IBAN>{Iban}</IBAN>
                    </Id>
                  </DbtrAcct>
                  <DbtrAgt>
                    <FinInstnId>
                      <Othr>
                        <Id>NOTPROVIDED</Id>
                      </Othr>
                    </FinInstnId>
                  </DbtrAgt>
                  <ChrgBr>SLEV</ChrgBr>
                  <CdtTrfTxInf>
                    <PmtId>
                      <EndToEndId>INV-1</EndToEndId>
                    </PmtId>
                    <Amt>
                      <InstdAmt Ccy="EUR">100.50</InstdAmt>
                    </Amt>
                    <Cdtr>
                      <Nm>Example Supplier</Nm>
                    </Cdtr>
                    <CdtrAcct>
                      <Id>
                        <IBAN>{OtherIban}</IBAN>
                      </Id>
                    </CdtrAcct>
                    <RmtInf>
                      <Ustrd>Invoice 1</Ustrd>
                    </RmtInf>
                  </CdtTrfTxInf>
                  <CdtTrfTxInf>
                    <PmtId>
                      <EndToEndId>INV-2</EndToEndId>
                    </PmtId>
                    <Amt>
                      <InstdAmt Ccy="EUR">0.01</InstdAmt>
                    </Amt>
                    <CdtrAgt>
                      <FinInstnId>
                        <BICFI>TESTDEFF</BICFI>
                      </FinInstnId>
                    </CdtrAgt>
                    <Cdtr>
                      <Nm>Example Shop</Nm>
                      <PstlAdr>
                        <TwnNm>Berlin</TwnNm>
                        <Ctry>DE</Ctry>
                      </PstlAdr>
                    </Cdtr>
                    <CdtrAcct>
                      <Id>
                        <IBAN>{Iban}</IBAN>
                      </Id>
                    </CdtrAcct>
                    <RmtInf>
                      <Strd>
                        <CdtrRefInf>
                          <Tp>
                            <CdOrPrtry>
                              <Cd>SCOR</Cd>
                            </CdOrPrtry>
                          </Tp>
                          <Ref>RF10INV2026001</Ref>
                        </CdtrRefInf>
                      </Strd>
                    </RmtInf>
                  </CdtTrfTxInf>
                </PmtInf>
              </CstmrCdtTrfInitn>
            </Document>
            """;
        Assert.Equal(expected, File.ReadAllText(At("pay.xml")));
        Assert.Equal(["pay.xml"], Names);
    }

    [Fact]
    public void TheOldVersionDiffersInTheDateAndTheBic()
    {
        var order = Order with { DebtorBic = "TESTDEFFXXX", DebtorTown = "Bonn", DebtorCountry = "DE", SingleBooking = true };
        var document = Write(order, Table(("Iban", SwissIban)), PainVersion.V03);
        XNamespace ns = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.03";
        var payment = document.Root!.Element(ns + "CstmrCdtTrfInitn")!.Element(ns + "PmtInf")!;
        Assert.Equal("2026-03-02", payment.Element(ns + "ReqdExctnDt")!.FirstNode!.ToString());
        Assert.Equal("false", payment.Element(ns + "BtchBookg")!.Value);
        Assert.Equal(["TESTDEFFXXX", "TESTDEFF"], document.Descendants(ns + "BIC").Select(bic => bic.Value));
        Assert.Equal("BonnDE", payment.Element(ns + "Dbtr")!.Element(ns + "PstlAdr")!.Value);
        Assert.Empty(document.Descendants(ns + "BICFI"));
    }

    [Theory]
    [InlineData("Name", null, "is empty")]
    [InlineData("Name", "", "is empty")]
    [InlineData("Name", 5, "is not a text")]
    [InlineData("Name", "SECRET Müller", "has a character at position 9 that SEPA does not allow")]
    [InlineData("Name", "SECRET\n", "has a character at position 7")]
    [InlineData("Name", "SECRET & Co", "has a character at position 8")]
    [InlineData("Name", " SECRET", "starts or ends with a space")]
    [InlineData("Name", "12345678901234567890123456789012345678901234567890123456789012345678901", "has 71 characters. The limit is 70")]
    [InlineData("Iban", "DE98999999990000012345", "has wrong IBAN check digits")]
    [InlineData("Iban", "DE9799999999000001234", "does not have the length")]
    [InlineData("Iban", "DE97 9999 9999 0000 0123 45", "must be an IBAN without spaces")]
    [InlineData("Iban", "de97999999990000012345", "must be an IBAN of a SEPA country in capital letters")]
    [InlineData("Iban", "US97999999990000012345", "must be an IBAN of a SEPA country")]
    [InlineData("Iban", "DE9799999999000001234\u0665", "has a character that an IBAN cannot have")]
    [InlineData("Amount", null, "is empty")]
    [InlineData("Amount", 100.5, "is a floating point number")]
    [InlineData("Amount", 100f, "is a floating point number")]
    [InlineData("Amount", "1,50", "must have the form 1234.56")]
    [InlineData("Amount", "-1.50", "must have the form")]
    [InlineData("Amount", "1.505", "must have the form")]
    [InlineData("Amount", true, "is not a number")]
    [InlineData("Amount", 0, "must be between 0.01 and 999999999.99")]
    [InlineData("Amount", "1000000000.00", "must be between")]
    [InlineData("EndToEndId", "INV-1", "is the same as in row 1")]
    [InlineData("EndToEndId", "/SECRET", "must not start or end with a slash")]
    [InlineData("EndToEndId", "SEC//RET", "must not start or end with a slash")]
    [InlineData("EndToEndId", "123456789012345678901234567890123456", "has 36 characters. The limit is 35")]
    [InlineData("Bic", "TESTDEF", "must be a BIC")]
    [InlineData("Bic", "testdeff", "must be a BIC")]
    [InlineData("Currency", "USD", "must be EUR")]
    [InlineData("Remittance", "SECRET", "CreditorReference cannot be used together with Remittance")]
    [InlineData("CreditorReference", "RF11INV2026001", "must be a creditor reference")]
    [InlineData("Town", null, "is missing. An address needs the town and the country")]
    [InlineData("Country", null, "is missing. An address needs the town and the country")]
    [InlineData("Country", "Germany", "must be a country code")]
    [InlineData("Iban", SwissIban, "Row 2 is a payment to or from a country outside the EEA. It needs DebtorTown and DebtorCountry")]
    public void AWrongPaymentNamesTheRowAndNoValue(string column, object? value, string expected)
    {
        var message = Fail(Table((column, value)));
        Assert.Contains(expected, message);
        Assert.Contains("Row 2", message);
    }

    // The BIC type of pain.001.001.03 has fewer characters than the one of pain.001.001.09.
    [Theory]
    [InlineData("T3STDEFF", false)]
    [InlineData("TESTDE0F", false)]
    [InlineData("TESTDE1FXXX", false)]
    [InlineData("TESTDEFO", false)]
    [InlineData("TESTDE20", true)]
    [InlineData("TESTDEOFO01", true)]
    public void TheOldVersionAllowsFewerBics(string bic, bool allowed)
    {
        var (order, table) = (Order with { DebtorBic = bic }, Table(("Bic", bic)));
        if (allowed)
        {
            Assert.Equal(2, PaymentCheck.Read(order, PainVersion.V03, table, null, null, Today, default).Count);
            return;
        }
        Assert.Contains("DebtorBic must be a BIC", Fail(Table(), order, version: PainVersion.V03));
        Assert.Contains("Row 2, column Bic must be a BIC", Fail(table, version: PainVersion.V03));
        Assert.Equal(2, PaymentCheck.Read(order, PainVersion.V09, table, null, null, Today, default).Count);
    }

    // 00, 01 and 99 have the same remainder as the right check digits 97, 98 and 02.
    [Theory]
    [InlineData("CreditorReference", "RF9772", "RF0072")]
    [InlineData("CreditorReference", "RF9854", "RF0154")]
    [InlineData("CreditorReference", "RF0236", "RF9936")]
    [InlineData("Iban", Iban, "DE00999999990000012345")]
    public void OnlyTheCalculatedCheckDigitsAreRight(string column, string right, string wrong)
    {
        Assert.Equal(2, PaymentCheck.Read(Order, PainVersion.V09, Table((column, right)), null, null, Today, default).Count);
        Assert.Contains("Row 2, column " + column, Fail(Table((column, wrong))));
    }

    [Fact]
    public void AcceptsExactAmountsOnly()
    {
        foreach (var (value, expected) in new (object, decimal)[] { (7, 7m), (7L, 7m), ("7", 7m), ("7.10", 7.10m), (7.100m, 7.1m), ("999999999.99", 999999999.99m) })
            Assert.Equal(expected, PaymentCheck.Read(Order, PainVersion.V09, Table(("Amount", value)), null, null, Today, default)[1].Amount);
        Assert.Contains("has more than two decimal places", Fail(Table(("Amount", 7.101m))));
    }

    [Fact]
    public void ChecksTheWholeOrder()
    {
        Assert.Contains("MessageId is empty.", Fail(Table(), Order with { MessageId = "" }));
        Assert.Contains("DebtorName has a character at position 1", Fail(Table(), Order with { DebtorName = "ÄSECRET" }));
        Assert.Contains("DebtorIban has wrong IBAN check digits.", Fail(Table(), Order with { DebtorIban = Iban[..^1] + "6" }));
        Assert.Contains("DebtorBic must be a BIC", Fail(Table(), Order with { DebtorBic = "SECRET" }));
        Assert.Contains("DebtorCountry is missing", Fail(Table(), Order with { DebtorTown = "Bonn" }));
        Assert.Contains("ExecutionDate is before today", Fail(Table(), Order with { ExecutionDate = Today.AddDays(-1) }));
        Assert.Contains("Row 1 is a payment to or from a country outside the EEA", Fail(Table(), Order with { DebtorIban = SwissIban }));
        Assert.Contains("The number of payments is not ExpectedCount.", Fail(Table(), count: 3));
        Assert.Contains("The sum of the payments is not ExpectedTotal.", Fail(Table(), total: 100.52m));
        Assert.Equal(2, PaymentCheck.Read(Order, PainVersion.V09, Table(), 2, 100.510m, Today, default).Count);
        var table = Table();
        table.Columns["Remittance"]!.ColumnName = "Remitance";
        Assert.Contains("1 columns are not known", Fail(table));
        table.Columns.Remove("EndToEndId");
        Assert.Contains("The column EndToEndId is missing.", Fail(table));
        table.Rows.Clear();
        Assert.Contains("There are no payments.", Fail(table));
        var deleted = Table();
        deleted.AcceptChanges();
        deleted.Rows[1].Delete();
        Assert.Contains("Row 2 is deleted", Fail(deleted));
    }

    [Fact]
    public void ManyProblemsGiveAShortMessage()
    {
        var table = Table();
        for (int i = 0; i < 1000; i++) table.Rows.Add("Ä", "x", "x", $"A{i}");
        var message = Fail(table);
        Assert.Contains("There can be more problems.", message);
        Assert.InRange(message.Length, 100, 3000);
    }

    [Fact]
    public void NeverReplacesAFile()
    {
        File.WriteAllText(At("pay.xml"), "sent");
        Assert.Contains("exists already", Assert.Throws<IOException>(() => Write(Order, Table())).Message);
        // Another process can create the file after the first check.
        Assert.ThrowsAny<IOException>(() => Super.Shared.ReplacedFile.Write(At("pay.xml"), "test", file => { file.WriteByte(1); return 1; }, overwrite: false));
        Assert.Equal("sent", File.ReadAllText(At("pay.xml")));
        Assert.Equal(["pay.xml"], Names);
    }

    // The schema is a small one of our own. The one of ISO 20022 is not part of the repository.
    [Fact]
    public void ASchemaCanStopTheFile()
    {
        static string Schema(string iban, string ns = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09") => $"""
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns="{ns}" targetNamespace="{ns}" elementFormDefault="qualified">
              <xs:element name="Document"><xs:complexType><xs:sequence><xs:any processContents="lax"/></xs:sequence></xs:complexType></xs:element>
              <xs:element name="IBAN"><xs:simpleType><xs:restriction base="xs:string"><xs:pattern value="{iban}"/></xs:restriction></xs:simpleType></xs:element>
            </xs:schema>
            """;
        File.WriteAllText(At("a.xsd"), Schema("DE.*"));
        var error = Assert.Throws<InvalidDataException>(() => Write(Order, Table(), schema: At("a.xsd")));
        Assert.Contains("does not match SchemaFile at line ", error.Message);
        Assert.Contains("element IBAN", error.Message);
        Assert.DoesNotContain("FR9", error.ToString());
        Assert.Equal(["a.xsd"], Names);
        File.WriteAllText(At("a.xsd"), Schema("DE.*|FR.*"));
        Write(Order, Table(), schema: At("a.xsd"));
        File.Delete(At("pay.xml"));
        File.WriteAllText(At("a.xsd"), Schema(".*", "urn:other"));
        Assert.Contains("does not describe pain.001.001.09", Assert.Throws<InvalidDataException>(() => Write(Order, Table(), schema: At("a.xsd"))).Message);
        File.WriteAllText(At("a.xsd"), "<!DOCTYPE a SYSTEM 'http://127.0.0.1:9/x'><a/>");
        Assert.Contains("is not a complete XSD file", Assert.Throws<InvalidDataException>(() => Write(Order, Table(), schema: At("a.xsd"))).Message);
        using (var large = File.OpenWrite(At("a.xsd"))) large.SetLength(BankFile.MaxBytes + 1L);
        Assert.Contains("SchemaFile is larger than 128 MiB", Assert.Throws<InvalidDataException>(() => Write(Order, Table(), schema: At("a.xsd"))).Message);
        Assert.Equal(["a.xsd"], Names);
    }

    [SchemaFact]
    public void MatchesTheOfficialSchemas()
    {
        var order = Order with { DebtorTown = "Bonn", DebtorCountry = "DE", SingleBooking = true };
        foreach (var (version, name) in new[] { (PainVersion.V03, "03"), (PainVersion.V09, "09") })
        {
            Write(order, Table(), version, Path.Combine(SchemaFactAttribute.Folder!, $"pain.001.001.{name}.xsd"));
            File.Delete(At("pay.xml"));
        }
    }
}

/// <summary>Runs with the schemas pain.001.001.03.xsd and pain.001.001.09.xsd of ISO 20022, which are not part of the repository.</summary>
public sealed class SchemaFactAttribute : FactAttribute
{
    internal static string? Folder => Environment.GetEnvironmentVariable("SUPER_BANKING_SCHEMAS");

    /// <summary>Skips the test without the variable.</summary>
    public SchemaFactAttribute()
    {
        if (string.IsNullOrEmpty(Folder)) Skip = "SUPER_BANKING_SCHEMAS is not set. See docs/robot-compatibility.md.";
    }
}
