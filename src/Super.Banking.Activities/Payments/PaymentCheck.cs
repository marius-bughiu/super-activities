using System.Data;
using System.Globalization;

namespace Super.Banking.Activities;

internal sealed record PaymentOrder(string MessageId, string DebtorName, string DebtorIban, string? DebtorBic, string? DebtorTown, string? DebtorCountry, DateTime ExecutionDate, bool SingleBooking);

internal sealed record Payment(string Name, string Iban, decimal Amount, string EndToEndId, string? Bic, string? Remittance, string? CreditorReference, string? Town, string? Country);

/// <summary>Checks an order completely before a file is written. It never corrects a value.</summary>
internal static class PaymentCheck
{
    internal const int MaxPayments = 100_000;
    private const int MaxProblems = 20;
    private const decimal Largest = 999_999_999.99m;
    private static readonly string[] Needed = ["Name", "Iban", "Amount", "EndToEndId"];
    private static readonly string[] Known = [.. Needed, "Bic", "Currency", "Remittance", "CreditorReference", "Town", "Country"];

    /// <summary>Returns the payments, or fails with the first problems. Each one names the row and the column, but not the value.</summary>
    internal static List<Payment> Read(PaymentOrder order, PainVersion version, DataTable table, int? expectedCount, decimal? expectedTotal, DateTime today, CancellationToken cancellation)
    {
        var problems = new List<string>();
        void Check(string where, string? problem)
        {
            if (problem is not null) problems.Add($"{where} {problem}.");
        }
        Check("MessageId", SepaText.Id(order.MessageId));
        Check("DebtorName", SepaText.Text(order.DebtorName, 70));
        Check("DebtorIban", SepaText.Iban(order.DebtorIban));
        if (order.DebtorBic is not null) Check("DebtorBic", SepaText.Bic(order.DebtorBic, version));
        Address("DebtorTown", order.DebtorTown, "DebtorCountry", order.DebtorCountry, Check);
        if (order.ExecutionDate.Date < today) Check("ExecutionDate", "is before today");

        // Without the exact names, a misspelled column would leave the reference out of every payment.
        var columns = table.Columns.Cast<DataColumn>().Select(column => column.ColumnName).ToList();
        foreach (var name in Needed.Except(columns)) problems.Add($"The column {name} is missing.");
        int unknown = columns.Except(Known).Count();
        if (unknown > 0) problems.Add($"{unknown} columns are not known. Remove them or use the names {string.Join(", ", Known)}.");
        if (table.Rows.Count == 0) problems.Add("There are no payments.");
        if (table.Rows.Count > MaxPayments) problems.Add($"There are more than {MaxPayments} payments.");
        if (problems.Count > 0) throw Fail(problems);

        bool debtorOutside = SepaText.IsOutsideEea(order.DebtorIban);
        var payments = new List<Payment>(table.Rows.Count);
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int row = 1; row <= table.Rows.Count && problems.Count < MaxProblems; row++)
        {
            cancellation.ThrowIfCancellationRequested();
            var values = table.Rows[row - 1];
            int number = row;
            void CheckCell(string column, string? problem) => Check($"Row {number}, column {column}", problem);
            string? Optional(string column)
            {
                if (!columns.Contains(column) || values[column] is DBNull) return null;
                if (values[column] is string text) return text.Length > 0 ? text : null;
                CheckCell(column, "is not a text");
                return null;
            }
            string Required(string column, Func<string, string?> check)
            {
                int before = problems.Count;
                var text = Optional(column) ?? "";
                if (problems.Count == before) CheckCell(column, text.Length == 0 ? "is empty" : check(text));
                return text;
            }
            if (values.RowState == DataRowState.Deleted)
            {
                problems.Add($"Row {row} is deleted. Call AcceptChanges on the table first.");
                continue;
            }
            int start = problems.Count;
            var name = Required("Name", text => SepaText.Text(text, 70));
            var iban = Required("Iban", SepaText.Iban);
            bool ibanIsValid = problems.Count == start || SepaText.Iban(iban) is null;
            var amount = Amount(values["Amount"], out var problem);
            CheckCell("Amount", problem);
            var id = Required("EndToEndId", SepaText.Id);
            if (id.Length > 0 && !ids.TryAdd(id, row)) CheckCell("EndToEndId", $"is the same as in row {ids[id]}");
            var (bic, currency, remittance) = (Optional("Bic"), Optional("Currency"), Optional("Remittance"));
            var (reference, town, country) = (Optional("CreditorReference"), Optional("Town"), Optional("Country"));
            if (bic is not null) CheckCell("Bic", SepaText.Bic(bic, version));
            if (currency is not (null or "EUR")) CheckCell("Currency", "must be EUR for a SEPA payment");
            if (remittance is not null) CheckCell("Remittance", SepaText.Text(remittance, 140));
            if (reference is not null) CheckCell("CreditorReference", remittance is not null ? "cannot be used together with Remittance" : SepaText.CreditorReference(reference));
            Address($"Row {row}, column Town", town, $"Row {row}, column Country", country, Check);
            if (ibanIsValid && order.DebtorCountry is null && (debtorOutside || SepaText.IsOutsideEea(iban)))
                problems.Add($"Row {row} is a payment to or from a country outside the EEA. It needs DebtorTown and DebtorCountry.");
            payments.Add(new(name, iban, amount, id, bic, remittance, reference, town, country));
        }
        if (problems.Count == 0)
        {
            if (expectedCount is { } count && count != payments.Count) problems.Add("The number of payments is not ExpectedCount.");
            if (expectedTotal is { } total && total != payments.Sum(payment => payment.Amount)) problems.Add("The sum of the payments is not ExpectedTotal.");
        }
        return problems.Count == 0 ? payments : throw Fail(problems);
    }

    private static void Address(string townName, string? town, string countryName, string? country, Action<string, string?> check)
    {
        if (town is not null) check(townName, SepaText.Text(town, 35));
        if (country is not null) check(countryName, SepaText.Country(country));
        if (town is null != country is null) check(town is null ? townName : countryName, "is missing. An address needs the town and the country");
    }

    // A double cannot hold most amounts exactly, so it is not accepted even if it looks right.
    private static decimal Amount(object value, out string? problem)
    {
        decimal? amount = value switch
        {
            decimal number => number,
            int number => number,
            long number => number,
            string text => Money.Parse(text, '.', "EUR"),
            _ => null
        };
        problem = value switch
        {
            DBNull => "is empty",
            double or float => "is a floating point number. Convert it to a decimal first",
            string when amount is null => "must have the form 1234.56",
            _ when amount is null => "is not a number",
            _ when Money.Scale(amount.Value, 2) is null => "has more than two decimal places",
            _ => amount is >= 0.01m and <= Largest ? null : "must be between 0.01 and 999999999.99"
        };
        return problem is null ? amount!.Value : 0;
    }

    private static InvalidDataException Fail(List<string> problems) => new(
        $"No payment file was written. {string.Join(" ", problems.Take(MaxProblems))}{(problems.Count >= MaxProblems ? " There can be more problems." : "")}");
}
