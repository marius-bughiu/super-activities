using System.Text.RegularExpressions;

namespace Super.Banking.Activities;

/// <summary>Reads MT940 customer statements, with or without the envelope of the SWIFT network.</summary>
internal static class Mt940
{
    private const string Name = "MT940";
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly Regex Header = new(@"\A\{1:[^{}]*\}\{2:([^{}]*)\}(\{3:(\{[^{}]*\})*\})?\{4:\z", Options);
    // Interface software adds the block S after the last one of the network.
    private static readonly Regex Trailer = new(@"\A-\}(\{5:(\{[^{}]*\})*\})?(\{S:(\{[^{}]*\})*\})?\z", Options);
    private static readonly Regex Tag = new(@"\A:([0-9A-Z]{2,3}):(.*)\z", Options);
    private static readonly Regex Number = new(@"\A([0-9]{1,5})(/([0-9]{1,5}))?\z", Options);
    private static readonly Regex Balance = new(@"\A([CD])([0-9]{6})([A-Z]{3})([0-9]+,[0-9]*)\z", Options);
    private static readonly Regex Entry = new(@"\A([0-9]{6})([0-9]{4})?(RC|RD|C|D)([A-Z])?([0-9]+,[0-9]*)([NFS][A-Z0-9]{3})(.*)\z", Options);

    private sealed record Field(string Name, int Line, List<string> Lines)
    {
        internal string Text => string.Join('\n', Lines);
        internal string Single => Lines.Count == 1 ? Lines[0] : throw Fail("must have one line");
        internal InvalidDataException Fail(string problem) => BankFile.Fail(Mt940.Name, Line, $"The field {Name} {problem}.");
    }

    /// <summary>Page that another page must continue.</summary>
    private sealed record Page(string Account, string Number, string Currency, decimal Closing);

    /// <summary>True if the first line that is not empty can start an MT940 file.</summary>
    internal static bool Matches(List<string> lines) => lines.Find(line => line.Trim().Length > 0) is { } first && (first.StartsWith("{1:") || first.StartsWith(":20:"));

    internal static string Read(List<string> lines, StatementTables tables, CancellationToken cancellation)
    {
        List<Field>? fields = null;
        bool envelope = false;
        Page? open = null;
        void End()
        {
            if (fields is not null) open = ReadMessage(fields, tables, open, cancellation);
            fields = null;
        }
        for (int i = 0; i < lines.Count; i++)
        {
            if ((i & 0xFFF) == 0) cancellation.ThrowIfCancellationRequested();
            var line = lines[i].TrimEnd();
            if (envelope ? Trailer.IsMatch(line) : line == "-")
            {
                if (envelope && fields is not { Count: > 0 }) throw BankFile.Fail(Name, i + 1, "The message is empty.");
                End();
                envelope = false;
            }
            else if (envelope && line.StartsWith("-}", StringComparison.Ordinal)) throw BankFile.Fail(Name, i + 1, "The message has an unknown trailer.");
            else if (Header.Match(line) is { Success: true } header)
            {
                if (envelope) throw BankFile.Fail(Name, i + 1, "A message starts before the previous one ended.");
                End();
                if (!Regex.IsMatch(header.Groups[1].Value, @"\A[IO]940", Options)) throw BankFile.Fail(Name, i + 1, "The message is not an MT940.");
                (fields, envelope) = ([], true);
            }
            else if (Tag.Match(line) is { Success: true } tag)
            {
                var name = tag.Groups[1].Value;
                if (!envelope && name == "20") End();
                if (fields is null && name != "20") throw BankFile.Fail(Name, i + 1, "A statement must start with the field 20.");
                (fields ??= []).Add(new(name, i + 1, [tag.Groups[2].Value]));
            }
            else if (fields is { Count: > 0 })
            {
                if (line.StartsWith('{') || line.StartsWith(':')) throw BankFile.Fail(Name, i + 1, "The line is neither a field nor the text of one.");
                fields[^1].Lines.Add(line);
            }
            else if (line.Length > 0) throw BankFile.Fail(Name, i + 1, "The line does not belong to a statement.");
        }
        if (envelope) throw BankFile.Fail(Name, lines.Count, "The file ends in the middle of a message.");
        End();
        if (tables.Statements.Rows.Count == 0) throw new InvalidDataException("MT940: The file has no statement.");
        return Name;
    }

    private static Page? ReadMessage(List<Field> fields, StatementTables tables, Page? previous, CancellationToken cancellation)
    {
        // Empty lines at the end of a file or between two statements belong to no field.
        foreach (var field in fields)
            while (field.Lines.Count > 1 && field.Lines[^1].Length == 0) field.Lines.RemoveAt(field.Lines.Count - 1);
        int next = 0;
        bool At(params string[] names) => next < fields.Count && names.Contains(fields[next].Name);
        Field Take(params string[] names) => At(names) ? fields[next++]
            : throw BankFile.Fail(Name, fields[Math.Min(next, fields.Count - 1)].Line, $"The field {string.Join(" or ", names)} is missing here.");

        var id = Take("20").Single;
        if (At("21")) _ = Take("21").Single;
        var account = Take("25", "25P");
        if (account.Lines[0].Length == 0 || account.Lines.Count != (account.Name == "25P" ? 2 : 1)) throw account.Fail("has no account in the right form");
        var numberField = Take("28C", "28");
        var number = Number.Match(numberField.Single);
        if (!number.Success) throw numberField.Fail("has no statement number");
        var openingField = Take("60F", "60M");
        var opening = ReadBalance(openingField);
        if (openingField.Name == "60M" && previous is not null && previous.Account == account.Lines[0] && previous.Number == number.Groups[1].Value &&
            (previous.Closing, previous.Currency) != (opening.Amount, opening.Currency))
            throw openingField.Fail("does not continue the balance of the previous page");
        // The booking dates have no year. The closing balance has one.
        var closingField = fields.Find(field => field.Name is "62F" or "62M") ?? throw BankFile.Fail(Name, fields[^1].Line, "The statement has no closing balance.");
        var closing = ReadBalance(closingField);

        var statement = new StatementRow(tables, account.Lines[0], opening.Currency)
        {
            ["StatementId"] = id,
            ["SequenceNumber"] = number.Groups[1].Value,
            ["Page"] = number.Groups[3].Success ? int.Parse(number.Groups[3].Value) : null,
            ["Bank"] = account.Name == "25P" ? account.Lines[1] : null,
            ["ToDate"] = closing.Date
        };
        void Add(Field field, string type, (decimal Amount, DateTime Date, string Currency) balance)
        {
            if (balance.Currency != opening.Currency) throw field.Fail("has another currency than the opening balance");
            statement.Balance(type, field.Name, balance.Date, balance.Amount);
        }
        Add(openingField, openingField.Name == "60F" ? "Opening" : "Interim", opening);
        if (openingField.Name == "60F") statement["OpeningBalance"] = opening.Amount;
        while (At("61"))
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = Take("61");
            ReadEntry(entry, At("86") ? Take("86").Text : null, statement, closing.Date);
        }
        if (Take("62F", "62M") != closingField) throw closingField.Fail("appears twice");
        Add(closingField, closingField.Name == "62F" ? "Closing" : "Interim", closing);
        if (closingField.Name == "62F") statement["ClosingBalance"] = closing.Amount;
        if (At("64")) Add(fields[next], "ClosingAvailable", ReadBalance(Take("64")));
        while (At("65")) Add(fields[next], "ForwardAvailable", ReadBalance(Take("65")));
        if (At("86")) statement["Information"] = Take("86").Text;
        if (next < fields.Count) throw fields[next].Fail("is not known or not at its place");
        if (opening.Amount + statement.Booked != closing.Amount) throw closingField.Fail("does not match the opening balance and the transactions");
        statement.Complete();
        return closingField.Name == "62M" ? new(account.Lines[0], number.Groups[1].Value, closing.Currency, closing.Amount) : null;
    }

    private static (decimal Amount, DateTime Date, string Currency) ReadBalance(Field field)
    {
        var match = Balance.Match(field.Single);
        if (!match.Success || Dates.Short(match.Groups[2].Value) is not { } date || Money.Parse(match.Groups[4].Value, ',', match.Groups[3].Value) is not { } amount)
            throw field.Fail("is not a balance with a known currency");
        return (match.Groups[1].Value == "C" ? amount : -amount, date, match.Groups[3].Value);
    }

    private static void ReadEntry(Field field, string? description, StatementRow statement, DateTime closing)
    {
        var match = Entry.Match(field.Lines[0]);
        if (!match.Success) throw field.Fail("is not a transaction");
        if (Dates.Short(match.Groups[1].Value) is not { } valueDate) throw field.Fail("has no valid value date");
        DateTime? booked = match.Groups[2].Success ? Dates.Nearest(match.Groups[2].Value, closing) ?? throw field.Fail("has no valid booking date") : null;
        // The optional letter repeats the third one of the currency.
        if (match.Groups[4].Success && match.Groups[4].Value[0] != statement.Currency[2]) throw field.Fail("has another currency than the balance");
        if (Money.Parse(match.Groups[5].Value, ',', statement.Currency) is not { } amount) throw field.Fail("has no amount of its currency");
        var mark = match.Groups[3].Value;
        var references = match.Groups[7].Value.Split("//", 2);
        static string? Text(string text) => text.Trim() is { Length: > 0 } value && value != "NONREF" ? value : null;
        // A reversal of a credit takes money from the account.
        statement.Transaction(mark is "C" or "RD" ? amount : -amount, "Booked",
            ("BookingDate", booked), ("ValueDate", valueDate), ("IsReversal", mark[0] == 'R'), ("CustomerReference", Text(references[0])),
            ("BankReference", references.Length > 1 ? Text(references[1]) : null), ("BankTransactionCode", match.Groups[6].Value),
            ("Description", description is { Length: > 0 } ? description : null),
            ("SupplementaryDetails", field.Lines.Count > 1 ? string.Join('\n', field.Lines.Skip(1)) : null));
    }
}
