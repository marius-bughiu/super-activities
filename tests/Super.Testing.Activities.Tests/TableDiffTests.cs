using System.Activities;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Xunit;

namespace Super.Testing.Activities.Tests;

public sealed class TableDiffTests
{
    private static DataTable Table(string columns, params object?[][] rows)
    {
        var table = new DataTable();
        foreach (var name in columns.Split(',')) table.Columns.Add(name, typeof(object));
        foreach (var row in rows) table.Rows.Add(row);
        return table;
    }

    private static TableDiff Compare(DataTable expected, DataTable actual, string keys = "", string ignored = "", bool order = false,
        int limit = 10_000, CellRules? rules = null) =>
        TableDiff.Compare(expected, actual, new()
        {
            KeyColumns = keys.Split(',', StringSplitOptions.RemoveEmptyEntries),
            IgnoredColumns = ignored.Split(',', StringSplitOptions.RemoveEmptyEntries),
            CheckRowOrder = order,
            MaxDifferences = limit,
            Rules = rules ?? new()
        });

    private static string[] Lines(TableDiff diff) => [.. diff.Differences.Rows.Cast<DataRow>().Select(row =>
        $"{row["Kind"]}|{row["RowKey"]}|{row["Column"]}|{CellComparer.Format(row["Expected"])}|{CellComparer.Format(row["Actual"])}|{row["ExpectedRow"]}|{row["ActualRow"]}")];

    private static bool Equal(object? expected, object? actual, CellRules? rules = null)
    {
        bool one = new CellComparer(rules ?? new()).AreEqual(expected, actual);
        Assert.Equal(one, new CellComparer(rules ?? new()).AreEqual(actual, expected));
        return one;
    }

    [Fact]
    public void OneDifferentCellUnderAKeyIsTheOnlyDifference()
    {
        var expected = Table("OrderId,Customer,Total", [1, "Example A", 10m], [2, "Example B", 20m], [3, "Example C", 30m]);
        var actual = Table("OrderId,Customer,Total", [3, "Example C", 30m], [1, "Example A", 10m], [2, "Example B", 21m]);
        var diff = Compare(expected, actual, "OrderId");
        Assert.Equal(["ChangedCell|OrderId=2|Total|20|21|1|2"], Lines(diff));
        Assert.Equal(1, diff.Count);
        Assert.Equal(0, diff.DuplicateKeys);
    }

    [Fact]
    public void RowsAndColumnsOnOneSideAreNamed()
    {
        var expected = Table("Region,Id,Old,Value", ["EU", 1, "x", 1], ["EU", 2, "x", 1]);
        var actual = Table("id,region,Value,New", [1, "EU", 1, "y"], [2, "US", 1, "y"]);
        Assert.Equal([
            "MissingColumn||Old|(null)|(null)||",
            "ExtraColumn||New|(null)|(null)||",
            "MissingRow|Region=EU; Id=2||(null)|(null)|1|",
            "ExtraRow|Region=US; Id=2||(null)|(null)||1"
        ], Lines(Compare(expected, actual, "Region,Id")));
        Assert.Equal(2, Compare(expected, actual, "Region,Id", "Old,New").Count);
    }

    [Fact]
    public void WithoutKeysThePositionDecides()
    {
        var expected = Table("A", [1], [2], [3]);
        Assert.Equal(["ChangedCell|row 1|A|2|9|1|1", "MissingRow|row 2||(null)|(null)|2|"], Lines(Compare(expected, Table("A", [1], [9]))));
        Assert.Equal(["ExtraRow|row 3||(null)|(null)||3"], Lines(Compare(expected, Table("A", [1], [2], [3], [4]))));
        Assert.Equal(0, Compare(new DataTable(), new DataTable()).Count);
    }

    [Fact]
    public void DuplicateKeysArePairedInOrderAndCounted()
    {
        var expected = Table("Id,V", [1, "a"], [1, "b"], [2, "c"], [DBNull.Value, "d"]);
        var actual = Table("Id,V", [1, "a"], [2, "c"], [1, "x"], [1, "y"], [2, "z"], [DBNull.Value, "d"]);
        var diff = Compare(expected, actual, "Id");
        Assert.Equal(2, diff.DuplicateKeys);
        Assert.Equal(["ChangedCell|Id=1 [2]|V|b|x|1|2", "ExtraRow|Id=1||(null)|(null)||3", "ExtraRow|Id=2||(null)|(null)||4"], Lines(diff));
    }

    [Fact]
    public void MovedRowsAreReportedOnRequest()
    {
        var expected = Table("Id", [1], [2], [3], [4], [5]);
        var actual = Table("Id", [2], [3], [9], [1], [5], [4]);
        Assert.Equal(["ExtraRow|Id=9||(null)|(null)||2"], Lines(Compare(expected, actual, "Id")));
        var lines = Lines(Compare(expected, actual, "Id", order: true));
        // Only 1 and one of 4 and 5 have to move.
        Assert.Equal(3, lines.Length);
        Assert.Equal("MovedRow|Id=1||(null)|(null)|0|3", lines[0]);
        Assert.StartsWith("MovedRow|Id=", lines[1]);
    }

    [Fact]
    public void DeletedRowsDoNotCountAndRowNumbersStay()
    {
        var expected = Table("Id,V", [1, 1], [2, 1]);
        expected.AcceptChanges();
        expected.Rows[0].Delete();
        Assert.Equal(["ChangedCell|Id=2|V|1|5|1|0"], Lines(Compare(expected, Table("Id,V", [2, 5]), "Id")));
        Assert.Equal(0, Compare(expected, Table("Id,V", [2, 1])).Count);
    }

    [Fact]
    public void NumbersOfDifferentTypesCompareByValue()
    {
        var twice = new DataTable { Columns = { { "Id", typeof(int) }, { "V", typeof(double) } } };
        twice.Rows.Add(1, 0.1);
        Assert.Equal(0, Compare(twice, Table("Id,V", [1L, 0.1m]), "Id").Count);
        Assert.True(Equal((byte)1, 1.0));
        Assert.True(Equal(1.1F, 1.1));
        Assert.True(Equal(123456789012345678L, 123456789012345678m));
        Assert.False(Equal(9007199254740993L, 9007199254740992.0));
        Assert.True(Equal(double.NaN, double.NaN));
        Assert.True(Equal(double.PositiveInfinity, double.PositiveInfinity));
        Assert.False(Equal(double.PositiveInfinity, double.NegativeInfinity));
        Assert.False(Equal(1, "1"));
        Assert.False(Equal(1, true));
        Assert.False(Equal(0, null));
        Assert.True(Equal(0.0, -0.0));
    }

    [Fact]
    public void ANumberKeepsAllItsDigits()
    {
        Assert.False(Equal(1.0000000000000002, 1.0));
        Assert.False(Equal(0.1 + 0.2, 0.3));
        Assert.True(Equal(0.1 + 0.2, 0.30000000000000004m));
        Assert.True(Equal(0.1 + 0.2, 0.3, new() { NumericTolerance = 1e-15 }));
        Assert.False(Equal(0.1234567890123456789m, 0.12345678901234568));
        // Whole numbers near and beyond the largest decimal.
        double large = Math.Pow(2, 93);
        Assert.True(Equal(large, (decimal)new BigInteger(large)));
        Assert.False(Equal(large, (decimal)new BigInteger(large) + 1));
        Assert.True(Equal((float)large, new BigInteger(large)));
        Assert.False(Equal(Math.Pow(2, 96), decimal.MaxValue));
        Assert.True(Equal(Math.Pow(2, 96), BigInteger.Pow(2, 96)));
        Assert.False(Equal(Math.Pow(2, 96), BigInteger.Pow(2, 96) + 1));
        Assert.True(Equal(1e300, new BigInteger(1e300)));
        Assert.True(Equal(5, new BigInteger(5)));
        Assert.True(Equal(BigInteger.Pow(2, 96), 1e28, new() { NumericTolerance = 7.9e28 }));
        // Fractions near and below the smallest decimal.
        Assert.True(Equal(1e-28, 1e-28m));
        Assert.True(Equal(1.5e-30F, 1.5e-30));
        Assert.False(Equal(1.2345678901234567e-15, 0.0000000000000012345678901235m));
        Assert.False(Equal(double.Epsilon, 0));
        Assert.True(Equal(float.NaN, double.NaN));
        Assert.True(Equal(float.PositiveInfinity, double.PositiveInfinity));
        Assert.False(Equal(double.PositiveInfinity, new BigInteger(double.MaxValue), new() { NumericTolerance = 1 }));
        Assert.False(Equal(0.1234567890123456789012345678m, 0.1234567890123456789012345679m));

        Assert.Equal(2, Compare(Table("Id", [1.0000000000000002]), Table("Id", [1.0]), "Id").Count);
        Assert.Equal(0, Compare(Table("Id", [large]), Table("Id", [(decimal)new BigInteger(large)]), "Id").Count);
    }

    [Fact]
    public void EqualityOfNumbersAgreesWithTheHashInBothDirections()
    {
        var random = new Random(33);
        var numbers = new List<object>
        {
            0, 0.0, -0.0, -0.0F, 0m, new decimal(0, 0, 0, true, 5), 1.0m, 1.000m, double.NaN, float.NaN, double.PositiveInfinity, float.NegativeInfinity,
            double.MaxValue, double.Epsilon, float.MaxValue, float.Epsilon, decimal.MaxValue, decimal.MinValue, ulong.MaxValue, long.MinValue, 1e-28m
        };
        for (int i = 0; i < 400; i++)
        {
            double one = i % 4 switch
            {
                0 => random.Next(-50, 50) / 10.0,
                1 => BitConverter.Int64BitsToDouble(random.NextInt64()),
                2 => Math.ScaleB(random.Next(1, 100), random.Next(40, 110)),
                _ => random.NextDouble() * Math.Pow(10, random.Next(-32, 32))
            };
            if (double.IsFinite(one))
            {
                Assert.False(Equal(one, Math.BitIncrement(one)));
                if (Math.Truncate(one) == one) Assert.True(Equal(one, new BigInteger(one)));
                else if (Math.Abs(one) > 1e-11) Assert.True(Equal(one, decimal.Parse(one.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture)));
            }
            // The same or almost the same number in every type that can hold it.
            numbers.AddRange([one, (float)one, Math.BitIncrement(one)]);
            if (double.IsFinite(one) && Math.Truncate(one) == one) numbers.Add(new BigInteger(one));
            if (Math.Abs(one) < 7e28) numbers.AddRange([(decimal)one, decimal.Parse(one.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture)]);
            if (Math.Abs(one) < 1e9) numbers.AddRange([(int)one, (long)one, (short)(one % 1000)]);
        }

        var cells = new CellComparer(new());
        IEqualityComparer<object?> keys = cells;
        var forms = numbers.ConvertAll(cells.Normalize);
        int equal = 0;
        for (int i = 0; i < numbers.Count; i++)
        {
            for (int j = 0; j < numbers.Count; j++)
            {
                bool same = cells.AreEqual(numbers[i], numbers[j]);
                if (same != cells.AreEqual(numbers[j], numbers[i]) || same != keys.Equals(forms[i], forms[j]) || i == j && !same ||
                    same && keys.GetHashCode(forms[i]) != keys.GetHashCode(forms[j]))
                    Assert.Fail($"{numbers[i]} ({numbers[i].GetType()}) and {numbers[j]} ({numbers[j].GetType()})");
                if (same && numbers[i].GetType() != numbers[j].GetType()) equal++;
            }
        }
        Assert.True(equal > 1000, $"{equal} equal pairs of different types");
    }

    [Fact]
    public void TolerancesIncludeTheirLimit()
    {
        var cent = new CellRules { NumericTolerance = 0.01, DateTolerance = TimeSpan.FromSeconds(1) };
        Assert.True(Equal(10.00, 10.01, cent));
        Assert.False(Equal(10.00m, 10.0101m, cent));
        Assert.False(Equal(10.00, 10.01));
        Assert.False(Equal(decimal.MaxValue, decimal.MinValue, cent));
        Assert.True(Equal(0m, 1e-20, cent));
        Assert.False(Equal(0m, 1e-20));
        Assert.False(Equal(1e30, 1.1e30, new() { NumericTolerance = 1e27 }));
        Assert.False(Equal(double.NaN, 1.0, cent));
        var noon = new DateTime(2026, 1, 2, 12, 0, 0);
        Assert.True(Equal(noon, noon.AddSeconds(1), cent));
        Assert.False(Equal(noon, noon.AddSeconds(1.1), cent));
        Assert.False(Equal(noon, noon.AddTicks(1)));
        Assert.True(Equal(new DateOnly(2026, 1, 2), new DateTime(2026, 1, 2)));
        Assert.True(Equal(new DateTimeOffset(noon, TimeSpan.Zero), new DateTimeOffset(noon.AddHours(1), TimeSpan.FromHours(1))));
        // A key inside the tolerance is still another key.
        Assert.Equal(2, Compare(Table("Id", [1.00]), Table("Id", [1.01]), "Id", rules: cent).Count);
    }

    [Fact]
    public void AToleranceKeepsItsValueAndNoDigitIsLostBeforeIt()
    {
        static CellRules Within(double tolerance) => new() { NumericTolerance = tolerance };
        Assert.True(Equal(0.0, 1e-30, Within(1e-30)));
        Assert.False(Equal(0.0, 1e-30, Within(9e-31)));
        Assert.True(Equal(double.Epsilon, 0, Within(double.Epsilon)));
        Assert.True(Equal(0m, 1e30, Within(1e30)));
        var large = BigInteger.Pow(2, 96);
        Assert.False(Equal(large, large + 1000, Within(1)));
        Assert.True(Equal(large, large + 1000, Within(1000)));
        Assert.False(Equal(large, large + 1000, Within(999.5)));
        // One below the first is the largest decimal, and the Double has the same value as the first.
        Assert.True(Equal(large, decimal.MaxValue, Within(1)));
        Assert.False(Equal(large + 1, decimal.MaxValue, Within(1)));
        Assert.True(Equal(Math.Pow(2, 96), large + 1, Within(1)));
        Assert.False(Equal(Math.Pow(2, 96), large + 2, Within(1)));
        Assert.True(Equal(large, long.MaxValue, Within(1e29)));
        // The difference has more digits than a decimal.
        Assert.False(Equal((decimal)BigInteger.Pow(2, 89), -0.0001m, Within(Math.Pow(2, 89))));
        Assert.True(Equal((decimal)BigInteger.Pow(2, 89), 0.0001m, Within(Math.Pow(2, 89))));
    }

    // The value is known from the start, so the expected answer needs nothing but whole numbers.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomNumbersAgreeWithWholeNumberArithmetic(bool text)
    {
        const int places = 40;
        var random = new Random(292);
        BigInteger Scaled(BigInteger digits, int power) => digits * BigInteger.Pow(10, places + power);
        // The same number in one of the types that hold it, or as text.
        object Cell(BigInteger digits, int power, bool asText)
        {
            string plain = power >= 0 ? digits.ToString(CultureInfo.InvariantCulture) + new string('0', digits.IsZero ? 0 : power)
                : (digits.Sign < 0 ? "-" : "") + BigInteger.Abs(digits).ToString(CultureInfo.InvariantCulture).PadLeft(1 - power, '0').Insert(Math.Max(1, BigInteger.Abs(digits).ToString(CultureInfo.InvariantCulture).Length + power), ".");
            if (asText) return plain;
            var types = new List<object>();
            if (power >= 0) types.Add(digits * BigInteger.Pow(10, power));
            if (power >= -28 && BigInteger.Abs(Scaled(digits, power)) <= Scaled(new BigInteger(decimal.MaxValue), 0) && BigInteger.Abs(digits) < BigInteger.Pow(10, 28))
                types.Add(decimal.Parse(plain, CultureInfo.InvariantCulture));
            // A Double keeps 15 digits of a fraction. A whole number counts with its exact value.
            double number = double.Parse(plain, CultureInfo.InvariantCulture);
            if (Math.Truncate(number) == number ? power >= 0 && new BigInteger(number) == digits * BigInteger.Pow(10, power) : BigInteger.Abs(digits) < BigInteger.Pow(10, 15)) types.Add(number);
            return types.Count > 0 ? types[random.Next(types.Count)] : plain;
        }

        var results = new int[2];
        for (int i = 0; i < 20_000; i++)
        {
            int power = random.Next(-places, 12);
            var first = new BigInteger(random.NextInt64()) * random.Next(-3, 4) * (random.Next(3) == 0 ? random.NextInt64() : 1) / BigInteger.Pow(10, random.Next(0, 19));
            // The tolerance is a Double of a few digits. The other number lies at its limit or one unit beside it.
            int limit = random.Next(1, 1000), limitPower = random.Next(Math.Max(power, -places), Math.Max(power, -places) + 12);
            double tolerance = double.Parse($"{limit}E{limitPower}", CultureInfo.InvariantCulture);
            if (Math.Truncate(tolerance) == tolerance && tolerance > 1e15) continue;
            var second = first + random.Next(-1, 2) * (limit * BigInteger.Pow(10, limitPower - power) + random.Next(-1, 2));
            // One side is a number of some type. Two texts are never read as numbers.
            object left = Cell(first, power, asText: false), right = Cell(second, power, text);
            if (left is string && right is string) continue;
            var rules = new CellRules { ConvertText = true, NumericTolerance = random.Next(4) == 0 ? 0 : tolerance };
            var difference = BigInteger.Abs(Scaled(first, power) - Scaled(second, power));
            bool expected = difference.IsZero || rules.NumericTolerance > 0 && difference <= Scaled(limit, limitPower);
            Assert.True(expected == Equal(left, right, rules), $"{left} ({left.GetType()}) and {right} ({right.GetType()}) with {rules.NumericTolerance}: {!expected}");
            results[expected ? 1 : 0]++;
        }
        Assert.All(results, count => Assert.True(count > 2000, string.Join(" and ", results)));
    }

    [Fact]
    public void TextRulesApplyToCellsAndKeys()
    {
        Assert.False(Equal("a", "A"));
        Assert.False(Equal("a", "a "));
        Assert.False(Equal("", null));
        Assert.False(Equal("", DBNull.Value));
        Assert.True(Equal(null, DBNull.Value));
        Assert.True(Equal('a', "a"));
        Assert.True(Equal("Straße", "straße", new() { IgnoreCase = true }));
        Assert.True(Equal(" a\t", "a", new() { TrimText = true }));
        Assert.True(Equal("", DBNull.Value, new() { EmptyEqualsNull = true }));
        Assert.False(Equal(" ", null, new() { EmptyEqualsNull = true }));
        Assert.True(Equal(" ", null, new() { EmptyEqualsNull = true, TrimText = true }));
        Assert.True(Equal(new byte[] { 1, 2 }, new byte[] { 1, 2 }));
        Assert.False(Equal(new byte[] { 1, 2 }, new byte[] { 1, 3 }));
        var rules = new CellRules { IgnoreCase = true, TrimText = true, EmptyEqualsNull = true };
        Assert.Equal(0, Compare(Table("Id", ["A "], [""]), Table("Id", [DBNull.Value], ["a"]), "Id", rules: rules).Count);
        Assert.Equal(4, Compare(Table("Id", ["A "], [""]), Table("Id", [DBNull.Value], ["a"]), "Id").Count);
    }

    [Fact]
    public void TheOrderOfTheRowsDoesNotDecideHowKeysAreRead()
    {
        var day = new DateTime(2026, 1, 2);
        var moment = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
        object[] values = [day, 1, moment], texts = ["2026-01-02", "1", "2026-01-02T03:04:05+02:00"];
        foreach (int[] order in new int[][] { [0, 1, 2], [1, 2, 0], [2, 0, 1] })
        {
            var typed = Table("Id", [.. order.Select(i => new[] { values[i] })]);
            // Each text needs a value of its kind somewhere in the column.
            Assert.Equal(0, Compare(typed, Table("Id", [day], ["1"], [moment]), "Id", rules: new() { ConvertText = true }).Count);
            Assert.Equal(0, Compare(typed, Table("Id", [.. texts.Take(2).Select(text => new object[] { text }), [moment]]), "Id", rules: new() { ConvertText = true }).Count);
        }
    }

    [Fact]
    public void ConvertTextReadsTheSameWayInEveryCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var rules = new CellRules { ConvertText = true };
            Assert.True(Equal("10.50", 10.5, rules));
            Assert.True(Equal("1e30", 1e30, rules));
            Assert.True(Equal("1E-30", 1e-30, rules));
            Assert.False(Equal("1E-30", 0, rules));
            Assert.True(Equal("1.2345678901234567E-15", 1.2345678901234567e-15, rules));
            Assert.True(Equal("0.1234567890123456789012345678", 0.1234567890123456789012345678m, rules));
            Assert.True(Equal("79228162514264337593543950335", decimal.MaxValue, rules));
            // Text has all its digits, also those that no Double and no Decimal can hold.
            var large = BigInteger.Pow(2, 96) + 1;
            foreach (string spelling in new[] { "79228162514264337593543950337", " +79228162514264337593543950337.00 ", "7.9228162514264337593543950337E+28" })
            {
                Assert.True(Equal(spelling, large, rules));
                Assert.False(Equal(spelling, large - 1, rules));
                Assert.False(Equal(spelling, Math.Pow(2, 96), rules));
                Assert.True(Equal(spelling, large - 1, new() { ConvertText = true, NumericTolerance = 1 }));
                Assert.Equal(0, Compare(Table("Id", [spelling]), Table("Id", [large]), "Id", rules: rules).Count);
                Assert.Equal(2, Compare(Table("Id", [spelling]), Table("Id", [large - 1]), "Id", rules: rules).Count);
            }
            Assert.False(Equal("79228162514264337593543950337.5", large, rules));
            Assert.False(Equal("0.12345678901234567890123456789", 0.1234567890123456789012345679m, rules));
            Assert.True(Equal("1" + new string('0', 400), BigInteger.Pow(10, 400), rules));
            // A Decimal and a Double are written like this.
            Assert.True(Equal("1E25", 10_000_000_000_000_000_000_000_000m, rules));
            Assert.True(Equal("1.7976931348623157E+308", double.MaxValue, rules));
            Assert.True(Equal("5E-324", double.Epsilon, rules));
            Assert.True(Equal("0E9", 0, rules));
            Assert.True(Equal("-0.0E-400", 0, rules));
            // No Double is as small as this, but it is not zero.
            foreach (string small in new[] { "1E-400", "-0.01e-399" })
            {
                Assert.False(Equal(small, 0, rules));
                Assert.Equal(2, Compare(Table("Id", [small]), Table("Id", [0]), "Id", rules: rules).Count);
            }
            // Not a number, or none that a Double could be.
            foreach (string word in new[] { "NaN", "Infinity", "1E400", "1E", ".", "-", "", "0x10", "1 0" }) Assert.False(Equal(word, 1, rules));
            Assert.False(Equal("NaN", double.NaN, rules));
            Assert.False(Equal("1.234567890123456789E-99999999999", 1, rules));
            Assert.False(Equal("10,50", 10.5, rules));
            Assert.False(Equal("1,050", 1050, rules));
            Assert.False(Equal("10.50", "10.5", rules));
            Assert.True(Equal("2026-01-02", new DateTime(2026, 1, 2), rules));
            Assert.True(Equal("2026-01-02 03:04:05.5", new DateTime(2026, 1, 2, 3, 4, 5, 500), rules));
            Assert.True(Equal("2026-01-02T03:04:05Z", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), rules));
            Assert.False(Equal("02.01.2026", new DateTime(2026, 1, 2), rules));
            Assert.False(Equal("text", 1, rules));

            // The key column of a file has text. A code such as 007 stays text while no table has a number there.
            Assert.Equal(0, Compare(Table("Id", ["1"], ["2.0"]), Table("Id", [2], [1L]), "Id", rules: rules).Count);
            Assert.Equal(2, Compare(Table("Id", ["007"]), Table("Id", ["7"]), "Id", rules: rules).Count);
            Assert.Equal(["ChangedCell|Id=1.5|V|2026-01-02T03:04:00|1.5|0|0"],
                Lines(Compare(Table("Id,V", [1.5, new DateTime(2026, 1, 2, 3, 4, 0)]), Table("Id,V", [1.5, 1.5]), "Id")));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void ColumnsThatDifferOnlyInCaseKeepTheirOwnPartner()
    {
        var table = Table("name,Name", ["a", "b"]);
        Assert.Equal(0, Compare(table, table.Copy()).Count);
        Assert.Equal(["MissingColumn||Name|(null)|(null)||"], Lines(Compare(table, Table("name", ["a"]))));
    }

    [Theory]
    [InlineData("A,a")]
    [InlineData("a,A")]
    public void AnExactColumnNameGoesFirst(string names)
    {
        var both = Table("Id," + names, names == "A,a" ? [1, 1, 2] : [1, 2, 1]);
        var one = Table("Id,a", [1, 2]);
        Assert.Equal(["MissingColumn||A|(null)|(null)||"], Lines(Compare(both, one)));
        Assert.Equal(["ExtraColumn||A|(null)|(null)||"], Lines(Compare(one, both)));
        // Neither may a name in an input select the partner of another column.
        Assert.Equal(0, Compare(both, one, ignored: "A").Count);
        Assert.Equal(["ChangedCell|row 0|a|2|3|0|0"], Lines(Compare(both, Table("Id,a", [1, 3]), ignored: "A")));
        Assert.Equal(["ChangedCell|row 0|a|3|2|0|0"], Lines(Compare(Table("Id,a", [1, 3]), both, ignored: "A")));
        Assert.Contains("Actual has no column A", Assert.Throws<ArgumentException>(() => Compare(both, one, "A")).Message);
        Assert.Contains("Expected has no column A", Assert.Throws<ArgumentException>(() => Compare(one, both, "A")).Message);
        Assert.Equal(["MissingColumn||A|(null)|(null)||"], Lines(Compare(both, one, "a")));
        // Two columns that differ only in case are no partner for a third spelling.
        Assert.Equal(["ExtraColumn||Aa|(null)|(null)||", "ExtraColumn||aA|(null)|(null)||"],
            Lines(Compare(Table("Id,AA", [1, 2]), Table("Id,Aa,aa,aA", [1, 2, 2, 2]), ignored: "aa")));
        // Without an exact partner the case still does not matter.
        Assert.Equal(0, Compare(one, Table("ID,A", [1, 2]), "id").Count);
    }

    [Fact]
    public void WrongColumnNamesAreErrors()
    {
        var table = Table("Id", [1]);
        Assert.Contains("Expected", Assert.Throws<ArgumentException>(() => Compare(Table("X"), table, "Id")).Message);
        Assert.Contains("Actual", Assert.Throws<ArgumentException>(() => Compare(table, Table("X"), "Id")).Message);
        Assert.Contains("Idd", Assert.Throws<ArgumentException>(() => Compare(table, table, ignored: "Idd")).Message);
    }

    [Fact]
    public void AMillionCellsTakeLinearTime()
    {
        // All rows changed, in reverse order, with 5 rows per key.
        DataTable Large(int offset) => Table("Id,A,B,C,D", [.. Enumerable.Range(0, 100_000).Select(i =>
            new object?[] { offset == 0 ? i / 5 : (99_999 - i) / 5, i + offset, "text", 1.5, DBNull.Value })]);
        var (expected, actual) = (Large(0), Large(1_000_000));
        var watch = Stopwatch.StartNew();
        var diff = Compare(expected, actual, "Id", order: true, limit: 50);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(20));
        Assert.Equal((20_000, 50), (diff.DuplicateKeys, diff.Differences.Rows.Count));
        // Each cell of A changed. Within one key the 5 rows keep their order, so all others moved.
        Assert.Equal(100_000 + 100_000 - 5, diff.Count);
    }

    [Fact]
    public void ManyBinaryKeysOfTheSameLengthTakeLinearTime()
    {
        DataTable Large(int count) => Table("Version,A", [.. Enumerable.Range(0, count).Select(i =>
            new object?[] { BitConverter.GetBytes((long)i), i })]);
        var (expected, actual) = (Large(50_000), Large(49_999));
        var watch = Stopwatch.StartNew();
        var diff = Compare(expected, actual, "Version");
        // One bucket for all keys needs about a minute.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));
        var row = Assert.Single(diff.Differences.Rows.Cast<DataRow>());
        Assert.Equal(("MissingRow", "Version=0x4FC3000000000000"), (row["Kind"], row["RowKey"]));
    }

    [Fact]
    public void TheActivityReturnsTheResultAndLogsNothing()
    {
        using var job = new TestJob();
        var outputs = job.Run(new DiffDataTables
        {
            Expected = new InArgument<DataTable>(_ => Table("Id,Mail", new object?[] { 1, "ada@example.com" }, new object?[] { 2, "x" })),
            Actual = new InArgument<DataTable>(_ => Table("Id,Mail", new object?[] { 1, "grace@example.com" })),
            KeyColumns = new InArgument<IEnumerable<string>>(_ => new[] { "Id" }),
            MaxDifferences = 1
        });
        Assert.Equal((false, 2L, 0), (outputs["AreEqual"], outputs["DifferenceCount"], outputs["DuplicateKeys"]));
        var row = Assert.Single(((DataTable)outputs["Differences"]).Rows.Cast<DataRow>());
        Assert.Equal(("ada@example.com", "grace@example.com"), (row["Expected"], row["Actual"]));
        Assert.Empty(job.Messages);
        outputs = job.Run(new DiffDataTables
        {
            Expected = new InArgument<DataTable>(_ => Table("V", new object?[] { "a" })), Actual = new InArgument<DataTable>(_ => Table("V", new object?[] { "a" }))
        });
        Assert.Equal((true, 0L), (outputs["AreEqual"], outputs["DifferenceCount"]));
        Assert.Empty(((DataTable)outputs["Differences"]).Rows);
    }

    [Theory]
    [InlineData(0, 1e-30, 1e-30, true)]
    [InlineData(0, 1e-30, 9e-31, false)]
    [InlineData(0, 1e-30, 0, false)]
    [InlineData(1e30, 2e30, 1.1e30, true)]
    [InlineData(1e30, 2e30, 9e29, false)]
    public void TheActivityUsesTheWholeTolerance(double expected, double actual, double tolerance, bool equal)
    {
        var outputs = WorkflowInvoker.Invoke(new DiffDataTables
        {
            Expected = new InArgument<DataTable>(_ => Table("V", new object?[] { expected })),
            Actual = new InArgument<DataTable>(_ => Table("V", new object?[] { actual })), NumericTolerance = tolerance
        });
        Assert.Equal(equal, outputs["AreEqual"]);
    }

    [Theory]
    [InlineData(-0.1, 0, 1, "NumericTolerance")]
    [InlineData(double.PositiveInfinity, 0, 1, "NumericTolerance")]
    [InlineData(double.NaN, 0, 1, "NumericTolerance")]
    [InlineData(0, -1, 1, "DateTolerance")]
    [InlineData(0, 0, 0, "MaxDifferences")]
    public void InvalidLimitsAreErrors(double number, int seconds, int limit, string property)
    {
        var activity = new DiffDataTables
        {
            Expected = new InArgument<DataTable>(_ => new DataTable()), Actual = new InArgument<DataTable>(_ => new DataTable()),
            NumericTolerance = number, DateTolerance = TimeSpan.FromSeconds(seconds), MaxDifferences = limit
        };
        Assert.Equal(property, Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(activity)).ParamName);
    }

    [Fact]
    public void AMissingTableIsNamed()
    {
        var activity = new DiffDataTables { Expected = new InArgument<DataTable>(_ => null!), Actual = new InArgument<DataTable>(_ => null!) };
        Assert.Equal("Expected", Assert.Throws<ArgumentNullException>(() => WorkflowInvoker.Invoke(activity)).ParamName);
    }
}
