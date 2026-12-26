using System.Text.RegularExpressions;

namespace Super.Banking.Activities;

/// <summary>Reads BAI2 cash management files.</summary>
internal static class Bai2
{
    private const string Name = "BAI2";

    internal static bool Matches(List<string> lines) => lines.Find(line => line.Trim().Length > 0)?.StartsWith("01,") == true;

    internal static string Read(List<string> lines, string? defaultCurrency, StatementTables tables, CancellationToken cancellation)
    {
        // Records count as lines. Spaces at the end only fill a line to a fixed length.
        var records = new List<(int Line, string Text)>();
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].TrimEnd() is { Length: > 0 } text) records.Add((i + 1, text));
        int next = 0;
        Record Take(params string[] codes)
        {
            cancellation.ThrowIfCancellationRequested();
            if (next == records.Count) throw BankFile.Fail(Name, records[^1].Line, "The file ends too early.");
            int first = next;
            var (line, text) = records[next++];
            if (text.Length < 3 || text[2] != ',' || !codes.Contains(text[..2])) throw BankFile.Fail(Name, line, $"The record must be {string.Join(" or ", codes)}.");
            while (next < records.Count && records[next].Text.StartsWith("88,")) next++;
            return new(text[..2], line, records.GetRange(first, next - first).ConvertAll(record => record.Text[3..]));
        }

        var file = Take("01");
        for (int i = 0; i < 4; i++) file.Next();
        var fileId = file.Next();
        file.Next();
        file.Next();
        if (file.Next() != "2") throw file.Fail("The version of the file must be 2");
        file.End();
        decimal fileTotal = 0;
        int groups = 0;
        Record record;
        while ((record = Take("02", "99")).Code == "02")
        {
            groups++;
            fileTotal += ReadGroup(record);
        }
        if (next < records.Count) throw BankFile.Fail(Name, records[next].Line, "There is a record after the end of the file.");
        Check(record, "The file total", fileTotal, (groups, "groups"), records.Count);
        if (tables.Statements.Rows.Count == 0) throw new InvalidDataException("BAI2: The file has no account.");
        return Name;

        decimal ReadGroup(Record group)
        {
            int start = next - group.Count;
            group.Next();
            var bank = group.Next();
            var status = group.Next();
            // A deletion, a correction or a test must not look like new transactions.
            if (status != "1") throw group.Fail("Only groups with the status 1 (update) are supported");
            var date = Dates.Short(group.Next()) ?? throw group.Fail("The as-of date is not valid");
            group.Next();
            var currency = group.HasMore ? group.Next() : "";
            // 1 and 2 are for the previous day, 3 and 4 for the same day.
            bool? interim = (group.HasMore ? group.Next() : "") switch
            {
                "" => null,
                "1" or "3" => true,
                "2" or "4" => false,
                _ => throw group.Fail("The as-of-date modifier is not known")
            };
            group.End();
            decimal total = 0;
            int accounts = 0;
            Record record;
            while ((record = Take("03", "98")).Code == "03")
            {
                accounts++;
                total += ReadAccount(record, bank, date, interim, currency);
            }
            Check(record, "The group total", total, (accounts, "accounts"), next - start);
            return total;
        }

        decimal ReadAccount(Record account, string bank, DateTime date, bool? interim, string groupCurrency)
        {
            int start = next - account.Count;
            var number = account.Next();
            if (number.Length == 0) throw account.Fail("The account number is missing");
            var own = account.HasMore ? account.Next() : "";
            var currency = own.Length > 0 ? own : groupCurrency.Length > 0 ? groupCurrency : defaultCurrency ?? throw account.Fail("The account has no currency. Set Default currency if the bank told you which one it is");
            if (Money.DecimalPlaces(currency) is not { } places) throw account.Fail("The currency of the account is not known");
            var statement = new StatementRow(tables, number, currency)
            {
                ["SequenceNumber"] = fileId.Length > 0 ? fileId : null,
                ["IsInterim"] = interim,
                ["Bank"] = bank.Length > 0 ? bank : null,
                ["ToDate"] = date
            };
            decimal total = 0;
            while (account.HasMore)
            {
                var code = account.Next();
                var text = account.HasMore ? account.Next() : "";
                var items = account.HasMore ? account.Next() : "";
                if (account.HasMore) FundsType(account);
                if (code.Length == 0)
                {
                    if (text.Length > 0 || items.Length > 0) throw account.Fail("A balance has no type code");
                    continue;
                }
                bool summary = IsSummary(code) ?? throw account.Fail("A balance has an unknown type code");
                int? count = items.Length == 0 ? null : int.TryParse(items, System.Globalization.NumberStyles.None, null, out int parsed) ? parsed : throw account.Fail("An item count is not a number");
                if (text.Length == 0) continue;
                var units = Money.Units(text) ?? throw account.Fail("A balance has an amount that is not a whole number");
                if (summary && text[0] == '-') throw account.Fail("A total has a negative amount");
                total += units;
                var amount = Money.FromUnits(units, places);
                statement.Balance(code switch
                {
                    "010" => "Opening",
                    "015" => "Closing",
                    "030" => "Interim",
                    "040" => "OpeningAvailable",
                    "045" => "ClosingAvailable",
                    "060" => "InterimAvailable",
                    "100" => "TotalCredits",
                    "400" => "TotalDebits",
                    _ => "Other"
                }, code, date, amount, count);
                if (code == "010") statement["OpeningBalance"] = amount;
                if (code == "015") statement["ClosingBalance"] = amount;
            }
            Record record;
            while ((record = Take("16", "49")).Code == "16") total += ReadTransaction(record, statement, date, places);
            Check(record, "The account total", total, null, next - start);
            statement.Complete();
            return total;
        }
    }

    private static decimal ReadTransaction(Record record, StatementRow statement, DateTime date, int places)
    {
        var code = record.Next();
        var text = record.HasMore ? record.Next() : "";
        var valueDate = record.HasMore ? FundsType(record) : null;
        var bankReference = record.HasMore ? record.Next() : "";
        var customerReference = record.HasMore ? record.Next() : "";
        var description = record.Rest();
        decimal units = 0;
        decimal? amount = null;
        if (code == "890")
        {
            if (text.Length > 0 && text.Trim('0').Length > 0) throw record.Fail("A message with the type code 890 has an amount");
        }
        else
        {
            int sign = Regex.IsMatch(code, @"\A([123][0-9]{2}|9[2-5][0-9])\z") && code != "100" ? 1
                : Regex.IsMatch(code, @"\A([456][0-9]{2}|9[6-9][0-9])\z") && code != "400" ? -1
                : throw record.Fail("The type code does not say whether the transaction is a credit or a debit");
            if (text.Length == 0 || text[0] == '-' || Money.Units(text) is not { } value) throw record.Fail("The transaction has no amount, or it is not a whole number without a minus");
            (units, amount) = (value, sign * Money.FromUnits(value, places));
        }
        statement.Transaction(amount, amount is null ? "Information" : "Booked",
            ("BookingDate", date), ("ValueDate", valueDate), ("BankTransactionCode", code), ("BankReference", bankReference.Length > 0 ? bankReference : null),
            ("CustomerReference", customerReference.Length > 0 ? customerReference : null), ("Description", description.Length > 0 ? description : null));
        return units;
    }

    // False for a status, which can be negative, true for a total and null for an unknown code.
    private static bool? IsSummary(string code) => !Regex.IsMatch(code, @"\A[0-9]{3}\z") || code is "000" or "890" ? null
        : code[0] == '0' || code[..2] is "90" or "91" ? false : code[0] == '8' ? null : true;

    /// <summary>Reads the availability of an amount and returns its value date, if it has one.</summary>
    private static DateTime? FundsType(Record record)
    {
        void Skip(int count, bool amounts)
        {
            for (int i = 0; i < count; i++)
            {
                var text = record.Next();
                if (text.Length > 0 && Money.Units(text) is null || text.Length == 0 && !amounts) throw record.Fail("The funds type has a field that is not a number");
            }
        }
        switch (record.Next())
        {
            case "" or "Z" or "0" or "1" or "2":
                return null;
            case "S":
                Skip(3, amounts: true);
                return null;
            case "D":
                if (!int.TryParse(record.Next(), System.Globalization.NumberStyles.None, null, out int parts) || parts > 1000) throw record.Fail("The funds type D has no number of parts");
                Skip(2 * parts, amounts: false);
                return null;
            case "V":
                var date = Dates.Short(record.Next()) ?? throw record.Fail("The value date is not valid");
                if (record.Next() is { Length: > 0 } time && !Regex.IsMatch(time, @"\A[0-9]{4}\z")) throw record.Fail("The value time is not valid");
                return date;
            default:
                throw record.Fail("The funds type is not known");
        }
    }

    private static void Check(Record trailer, string what, decimal total, (int Count, string Of)? parts, int records)
    {
        if (Money.Units(trailer.Next()) != total) throw trailer.Fail($"{what} does not match the amounts");
        if (parts is { } part && Money.Units(trailer.Next()) != part.Count) throw trailer.Fail($"The number of {part.Of} is wrong");
        if (Money.Units(trailer.Next()) != records) throw trailer.Fail("The number of records is wrong");
        trailer.End();
    }

    /// <summary>One record with its 88 continuations. Fields end at a comma. A slash ends a line that has no text.</summary>
    private sealed class Record
    {
        private readonly List<string> _parts;
        private readonly int _line;
        private int _part, _position;

        internal Record(string code, int line, List<string> parts) => (Code, _line, _parts) = (code, line, parts);

        internal string Code { get; }
        internal int Count => _parts.Count;
        internal bool HasMore => _part < _parts.Count;

        internal string Next()
        {
            if (!HasMore) throw Fail("The record has too few fields");
            var part = _parts[_part];
            int comma = part.IndexOf(',', _position);
            if (comma >= 0)
            {
                var field = part[_position..comma];
                _position = comma + 1;
                return field.Trim();
            }
            var last = part[_position..];
            (_part, _position) = (_part + 1, 0);
            return (last.EndsWith('/') ? last[..^1] : last).Trim();
        }

        internal void End()
        {
            if (HasMore) throw Fail("The record has too many fields");
        }

        /// <summary>The text at the end. It can contain commas and slashes.</summary>
        internal string Rest()
        {
            if (!HasMore) return "";
            var lines = _parts.Skip(_part).ToList();
            lines[0] = lines[0][_position..];
            _part = _parts.Count;
            // A slash alone stands for no text.
            return lines.Count == 1 && lines[0] == "/" ? "" : string.Join('\n', lines);
        }

        internal InvalidDataException Fail(string problem) => BankFile.Fail(Name, _line, $"{problem}.");
    }
}
