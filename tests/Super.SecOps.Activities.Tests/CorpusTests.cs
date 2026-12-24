using Xunit;
using Xunit.Abstractions;

namespace Super.SecOps.Activities.Tests;

/// <summary>
/// Measures Extract IOCs on the labelled texts in Corpus. The .tsv file beside each text lists the type and
/// normalized value of every indicator in it.
/// </summary>
public sealed class CorpusTests(ITestOutputHelper output)
{
    // The texts are harder than an average report. Known mistakes stay in them, such as build.rs, which is a file
    // name and a valid Serbian domain. Raise the floors when the engine improves.
    private const double PrecisionFloor = 0.95;
    private const double RecallFloor = 0.99;

    private static IEnumerable<string> Names => Directory.GetFiles(Folder, "*.txt").Order().Select(path => Path.GetFileNameWithoutExtension(path));
    public static IEnumerable<object[]> Documents => Names.Select(name => new object[] { name });
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Corpus");

    [Fact]
    public void PrecisionAndRecallStayAboveTheFloor()
    {
        var (correct, wrong, missed) = (0, 0, 0);
        foreach (string name in Names)
        {
            var (expected, found) = Read(name);
            var (extra, lost) = (found.Except(expected).ToList(), expected.Except(found).ToList());
            (correct, wrong, missed) = (correct + expected.Count - lost.Count, wrong + extra.Count, missed + lost.Count);
            foreach (string one in extra)
                output.WriteLine($"{name}: wrong {one}");
            foreach (string one in lost)
                output.WriteLine($"{name}: missed {one}");
        }
        double precision = (double)correct / (correct + wrong), recall = (double)correct / (correct + missed);
        string result = $"Precision {precision:P1}, recall {recall:P1} on {correct + missed} indicators. {wrong} wrong, {missed} missed.";
        output.WriteLine(result);
        Assert.True(correct + missed >= 90, "The corpus is not complete.");
        Assert.True(precision >= PrecisionFloor && recall >= RecallFloor, result);
    }

    [Theory, MemberData(nameof(Documents))]
    public void DefangingADocumentKeepsItsIndicatorsAndEverythingElse(string name)
    {
        string text = File.ReadAllText(Path.Combine(Folder, name + ".txt"));
        string safe = IndicatorText.Defang(text, PublicSuffixList.Bundled, includeUncertain: false);
        Assert.Equal(Find(text), Find(safe));
        string live = IndicatorText.Refang(text, PublicSuffixList.Bundled);
        Assert.Equal(live, IndicatorText.Refang(IndicatorText.Defang(live, PublicSuffixList.Bundled, false), PublicSuffixList.Bundled));
        Assert.DoesNotContain(ExtractIocs.Find(safe, PublicSuffixList.Bundled, false),
            one => !one.IsDefanged && one.Type is not (IndicatorType.Md5 or IndicatorType.Sha1 or IndicatorType.Sha256 or IndicatorType.Cve or IndicatorType.AttackTechnique));
    }

    /// <summary>Build STIX Bundle checks each value again, so it has to accept everything that Extract IOCs finds.</summary>
    [Fact]
    public void EveryFoundValueIsValidOnItsOwn()
    {
        foreach (string name in Names)
            Assert.All(ExtractIocs.Find(File.ReadAllText(Path.Combine(Folder, name + ".txt")), PublicSuffixList.Bundled, includeUncertain: true), one =>
                Assert.Equal((one.Type, one.Normalized), IndicatorScanner.Read(one.Type, one.Normalized, PublicSuffixList.Bundled) is { } again ? (again.Type, again.Normalized) : default));
    }

    [Theory]
    [InlineData("tr-TR")] // Upper-case I has another lower-case form there.
    [InlineData("ar-SA")]
    public void TheCultureOfTheRobotChangesNothing(string culture)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        string text = File.ReadAllText(Path.Combine(Folder, "phishing-report.txt")) + " HTTPS://INFO.EXAMPLE.COM/I CVE-2026-31337";
        var expected = (Find(text), IndicatorText.Defang(text, PublicSuffixList.Bundled, true));
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new(culture);
            Assert.Equal(expected.Item1, Find(text));
            Assert.Equal(expected.Item2, IndicatorText.Defang(text, PublicSuffixList.Bundled, true));
            Assert.Contains("Url\thttps://info.example.com/I", expected.Item1);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    private static (List<string> Expected, List<string> Found) Read(string name)
    {
        string path = Path.Combine(Folder, name);
        return ([.. File.ReadAllLines(path + ".tsv").Distinct()], Find(File.ReadAllText(path + ".txt")));
    }

    private static List<string> Find(string text) =>
        [.. ExtractIocs.Find(text, PublicSuffixList.Bundled, includeUncertain: false).Select(one => $"{one.Type}\t{one.Normalized}").Distinct()];
}
