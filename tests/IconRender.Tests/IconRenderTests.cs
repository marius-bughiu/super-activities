using System.Globalization;
using Xunit;

public sealed class IconRenderTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ro-RO")]
    public void FractionalRadiusProducesTheSamePngAsEnglish(string locale)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var expected = Render("reference.png", "64");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(locale);
            Assert.Equal(expected, Render("localized.png", "64"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ReplacingALargerPngLeavesOnlyTheNewBytes()
    {
        var expected = Render("fresh.png", "64");
        var larger = Render("output.png", "256");
        Assert.True(larger.Length > expected.Length);
        Assert.Equal(expected, Render("output.png", "64"));
    }

    private byte[] Render(string filename, string size)
    {
        var input = Path.Combine(AppContext.BaseDirectory, "icon-og.png");
        var output = Path.Combine(_temp.FullName, filename);
        Assert.Equal(0, Program.Main([input, output, size, "12.5"]));
        return File.ReadAllBytes(output);
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
