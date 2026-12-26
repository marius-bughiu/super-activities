using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Schema;
using Super.Shared;

namespace Super.Banking.Activities;

/// <summary>Writes checked payments as a pain.001 message.</summary>
internal static class PaymentFile
{
    internal static void Write(string path, PaymentOrder order, List<Payment> payments, PainVersion version, string? schemaFile, DateTime utcNow, CancellationToken cancellation)
    {
        // The move at the end checks it again. This one comes before the work.
        if (File.Exists(path)) throw new IOException("The payment file exists already. Use another name, or remove the file if it was never sent.");
        var ns = "urn:iso:std:iso:20022:tech:xsd:pain.001.001." + (version == PainVersion.V09 ? "09" : "03");
        using var content = new MemoryStream();
        using (var xml = XmlWriter.Create(content, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\n", CloseOutput = false }))
            Message(xml, ns, order, payments, version, utcNow, cancellation);
        if (schemaFile is not null) Validate(content, ns, schemaFile, cancellation);
        ReplacedFile.Write(path, "super-banking", file =>
        {
            content.WriteTo(file);
            return true;
        }, cancellation, overwrite: false);
    }

    private static void Message(XmlWriter xml, string ns, PaymentOrder order, List<Payment> payments, PainVersion version, DateTime utcNow, CancellationToken cancellation)
    {
        void Element(string name, string value) => xml.WriteElementString(name, ns, value);
        void Open(params string[] names)
        {
            foreach (var name in names) xml.WriteStartElement(name, ns);
        }
        void Close(int count)
        {
            for (int i = 0; i < count; i++) xml.WriteEndElement();
        }
        void Party(string name, string? town, string? country)
        {
            Element("Nm", name);
            if (town is null) return;
            Open("PstlAdr");
            Element("TwnNm", town);
            Element("Ctry", country!);
            Close(1);
        }
        void Bank(string element, string? bic)
        {
            Open(element, "FinInstnId");
            if (bic is not null) Element(version == PainVersion.V09 ? "BICFI" : "BIC", bic);
            else
            {
                Open("Othr");
                Element("Id", "NOTPROVIDED");
                Close(1);
            }
            Close(2);
        }
        void Account(string element, string iban)
        {
            Open(element, "Id");
            Element("IBAN", iban);
            Close(2);
        }
        var count = payments.Count.ToString(CultureInfo.InvariantCulture);
        var sum = Euros(payments.Sum(payment => payment.Amount));

        xml.WriteStartDocument();
        Open("Document", "CstmrCdtTrfInitn", "GrpHdr");
        Element("MsgId", order.MessageId);
        Element("CreDtTm", utcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        Element("NbOfTxs", count);
        Element("CtrlSum", sum);
        Open("InitgPty");
        Element("Nm", order.DebtorName);
        Close(2);

        Open("PmtInf");
        Element("PmtInfId", order.MessageId);
        Element("PmtMtd", "TRF");
        if (order.SingleBooking) Element("BtchBookg", "false");
        Element("NbOfTxs", count);
        Element("CtrlSum", sum);
        Open("PmtTpInf", "SvcLvl");
        Element("Cd", "SEPA");
        Close(2);
        var date = order.ExecutionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (version == PainVersion.V09)
        {
            Open("ReqdExctnDt");
            Element("Dt", date);
            Close(1);
        }
        else Element("ReqdExctnDt", date);
        Open("Dbtr");
        Party(order.DebtorName, order.DebtorTown, order.DebtorCountry);
        Close(1);
        Account("DbtrAcct", order.DebtorIban);
        Bank("DbtrAgt", order.DebtorBic);
        Element("ChrgBr", "SLEV");
        foreach (var payment in payments)
        {
            cancellation.ThrowIfCancellationRequested();
            Open("CdtTrfTxInf", "PmtId");
            Element("EndToEndId", payment.EndToEndId);
            Close(1);
            Open("Amt", "InstdAmt");
            xml.WriteAttributeString("Ccy", "EUR");
            xml.WriteString(Euros(payment.Amount));
            Close(2);
            if (payment.Bic is not null) Bank("CdtrAgt", payment.Bic);
            Open("Cdtr");
            Party(payment.Name, payment.Town, payment.Country);
            Close(1);
            Account("CdtrAcct", payment.Iban);
            if (payment.Remittance is not null)
            {
                Open("RmtInf");
                Element("Ustrd", payment.Remittance);
                Close(1);
            }
            else if (payment.CreditorReference is not null)
            {
                Open("RmtInf", "Strd", "CdtrRefInf", "Tp", "CdOrPrtry");
                Element("Cd", "SCOR");
                Close(2);
                Element("Ref", payment.CreditorReference);
                Close(3);
            }
            Close(1);
        }
        Close(3);
        xml.WriteEndDocument();
    }

    private static string Euros(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    // The errors of the validator contain the values of the file, so only the position is used.
    private static void Validate(MemoryStream content, string ns, string schemaFile, CancellationToken cancellation)
    {
        var schemas = new XmlSchemaSet { XmlResolver = null };
        try
        {
            using var file = File.OpenRead(schemaFile);
            if (file.Length > BankFile.MaxBytes) throw new InvalidDataException($"No payment file was written. SchemaFile is larger than {BankFile.MaxBytes >> 20} MiB.");
            using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            schemas.Add(null, reader);
            schemas.Compile();
        }
        catch (Exception error) when (error is XmlException or XmlSchemaException)
        {
            throw new InvalidDataException("No payment file was written. SchemaFile is not a complete XSD file.");
        }
        if (!schemas.Contains(ns)) throw new InvalidDataException($"No payment file was written. SchemaFile does not describe {ns[(ns.LastIndexOf(':') + 1)..]}.");
        content.Position = 0;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, ValidationType = ValidationType.Schema, Schemas = schemas };
        string element = "";
        using var message = XmlReader.Create(content, settings);
        try
        {
            while (message.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                if (message.NodeType == XmlNodeType.Element) element = message.LocalName;
            }
        }
        catch (XmlSchemaValidationException error)
        {
            throw new InvalidDataException($"No payment file was written. The message does not match SchemaFile at line {error.LineNumber}, at or after the element {element}.");
        }
    }
}
