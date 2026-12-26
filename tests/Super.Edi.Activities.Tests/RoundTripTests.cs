using System.Text;
using System.Text.Json;
using Xunit;

namespace Super.Edi.Activities.Tests;

/// <summary>Random interchanges with fixed seeds. Reading and writing again must give the same text.</summary>
public sealed class RoundTripTests
{
    private const string Ordinary = "ABCxyz0189 .,-/()&%$#@!\"\\{}[]<>|;=_\u00e4\u20ac\t";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextJsonAndTablesGiveTheSameText(bool edifact)
    {
        for (int seed = 0; seed < 400; seed++)
        {
            var text = Create(new Random(seed), edifact);
            var document = Make.Read(text);
            Assert.True(text == document.ToText(), $"Text of seed {seed}");
            using var json = JsonDocument.Parse(DocumentJson.Write(document));
            Assert.True(text == DocumentJson.Read(json.RootElement, document.Format, []).ToText(), $"JSON of seed {seed}");
            Assert.True(text == DocumentTables.Read(DocumentTables.Write(document), document.Format).ToText(), $"Tables of seed {seed}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DamagedInputEndsWithAPlainError(bool edifact)
    {
        int refused = 0;
        for (int seed = 0; seed < 3000; seed++)
        {
            var random = new Random(seed);
            var text = new StringBuilder(Create(random, edifact));
            for (int change = random.Next(1, 6); change > 0 && text.Length > 1; change--)
            {
                int at = random.Next(text.Length);
                if (random.Next(3) == 0) text.Remove(at, Math.Min(random.Next(1, 40), text.Length - at));
                else if (random.Next(2) == 0) text[at] = text[random.Next(text.Length)];
                else text.Insert(at, text.ToString(at, Math.Min(random.Next(1, 40), text.Length - at)));
            }
            try
            {
                var issues = new Issues();
                var document = Make.Read(text.ToString(), issues);
                // Whatever is accepted without a problem can be written and read again.
                if (issues.Count == 0) Assert.Equal(document.ToText(), Make.Read(document.ToText()).ToText());
            }
            catch (InvalidDataException) { refused++; }
        }
        Assert.InRange(refused, 500, 3000);
    }

    [Theory]
    [InlineData(false, EdiSplitLevel.Transaction)]
    [InlineData(false, EdiSplitLevel.Group)]
    [InlineData(true, EdiSplitLevel.Transaction)]
    [InlineData(true, EdiSplitLevel.Interchange)]
    public void EveryPartIsValidAndNoTransactionIsLost(bool edifact, EdiSplitLevel by)
    {
        for (int seed = 0; seed < 200; seed++)
        {
            var text = Create(new Random(seed), edifact);
            using var source = new CharSource(text);
            var parts = Splitter.ToTexts(new SegmentReader(source), new Issues(), by);
            static IEnumerable<string> Contents(EdiDocument document) => document.Interchanges.SelectMany(one => one.Groups).SelectMany(one => one.Transactions)
                .Select(one => string.Join('\n', one.Segments.Select(segment => segment.Id + string.Join('\u0001', segment.Elements.SelectMany(element => element.Repetitions.SelectMany(part => part))))));
            Assert.Equal(Contents(Make.Read(text)), parts.SelectMany(part => Contents(Make.Read(part))));
        }
    }

    private static string Create(Random random, bool edifact)
    {
        var marks = "*+:~'^|\u001C\u001D\u001E\u001F?!;".ToCharArray().OrderBy(_ => random.Next()).Take(5).ToArray();
        var text = new StringBuilder();
        for (int count = random.Next(1, 3); count > 0; count--) Interchange(random, edifact, marks, text, count);
        return text.ToString();
    }

    private static void Interchange(Random random, bool edifact, char[] marks, StringBuilder text, int number)
    {
        var (element, component, repetition, release) = (marks[0], marks[1], marks[2], marks[3]);
        var segment = random.Next(3) == 0 && !edifact ? '\n' : marks[4];
        var newLine = segment == '\n' ? "" : new[] { "", "\n", "\r\n", "\r" }[random.Next(4)];
        bool version4 = random.Next(2) == 0;
        if (edifact) text.Append($"UNA{component}{element},{release}{(version4 ? repetition : ' ')}{segment}{newLine}");
        void Line(string id, params string[] elements) => text.Append(id).Append(string.Concat(elements.Select(one => element + one))).Append(segment).Append(newLine);

        string Value()
        {
            var value = new StringBuilder();
            for (int length = random.Next(0, 8); length > 0; length--)
            {
                char one = random.Next(6) == 0 ? marks[random.Next(marks.Length)] : Ordinary[random.Next(Ordinary.Length)];
                bool special = one == element || one == component || one == segment || one == release && edifact || one == repetition && (version4 || !edifact);
                if (!special) value.Append(one);
                else if (edifact) value.Append(release).Append(one);
            }
            return value.ToString();
        }
        string Repeat(char separator, Func<string> part, int most) => string.Join(separator, Enumerable.Range(0, random.Next(4) == 0 ? random.Next(1, most) : 1).Select(_ => part()));
        string Any() => version4 || !edifact ? Repeat(repetition, () => Repeat(component, Value, 4), 4) : Repeat(component, Value, 4);

        int Body()
        {
            int lines = random.Next(0, 6);
            for (int at = 0; at < lines; at++)
                Line(new[] { "N1", "REF", "X9Z" }[edifact ? random.Next(1, 3) : random.Next(3)], Enumerable.Range(0, random.Next(0, 6)).Select(_ => Any()).ToArray());
            return lines + 2;
        }

        int groups = random.Next(1, 4);
        if (edifact)
        {
            Line("UNB", $"UNOC{component}{(version4 ? 4 : 3)}", "A", "B", $"261201{component}0930", $"R{number}");
            bool grouped = random.Next(2) == 0;
            int total = 0;
            for (int group = 1; group <= (grouped ? groups : 1); group++)
            {
                if (grouped) Line("UNG", "X", "A", "B", $"261201{component}0930", group.ToString());
                int messages = random.Next(1, 4);
                for (int at = 1; at <= messages; at++)
                {
                    Line("UNH", (++total).ToString(), $"XTEST{component}D{component}1");
                    Line("UNT", Body().ToString(), total.ToString());
                }
                if (grouped) Line("UNE", messages.ToString(), group.ToString());
            }
            Line("UNZ", (grouped ? groups : total).ToString(), $"R{number}");
            return;
        }
        var control = number.ToString("D9");
        Line("ISA", "00", new string(' ', 10), "00", new string(' ', 10), "ZZ", "A".PadRight(15), "ZZ", "B".PadRight(15), "261201", "0930", repetition.ToString(), "00501", control, "0", "T", component.ToString());
        if (random.Next(3) == 0) Line("TA1", control, "x");
        for (int group = 1; group <= groups; group++)
        {
            Line("GS", "XX", "A", "B", "20261201", "0930", group.ToString(), "X", "005010");
            int transactions = random.Next(1, 4);
            for (int at = 1; at <= transactions; at++)
            {
                Line("ST", "100", at.ToString("D4"));
                Line("SE", Body().ToString(), at.ToString("D4"));
            }
            Line("GE", transactions.ToString(), group.ToString());
        }
        Line("IEA", groups.ToString(), control);
    }
}
