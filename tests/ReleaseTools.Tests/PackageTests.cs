using System.IO.Compression;
using Xunit;

namespace ReleaseTools.Tests;

public sealed class PackageTests
{
    private const string Pin = """<dependency id="M.Super.Extensions" version="1.0.1" />""";
    private const string Second = """<dependency id="m.super.extensions.abstractions" version="2.0.0-rc.1" />""";
    private const string External = """<dependency id="System.Text.Json" version="10.0.0" />""";
    private static readonly string[] Both = ["M.Super.Extensions", "1.0.1", "M.Super.Extensions.Abstractions", "2.0.0-rc.1"];

    [Theory]
    [InlineData(Pin)]
    [InlineData("<group>" + Pin + "</group><group>" + Pin + "</group>")]
    public void AcceptsThePinInFlatOrGroupedDependencies(string dependencies) => Verify(dependencies);

    [Theory]
    [InlineData("")]
    [InlineData(Pin + Pin)]
    [InlineData("<group>" + Pin + "</group><group />")]
    [InlineData(Pin + "<group>" + Pin + "</group>")]
    [InlineData("""<dependency id="M.Super.Extensions" version="1.0.2-alpha.1" />""")]
    [InlineData("""<dependency id="Other" version="1.0.1" />""")]
    public void RejectsMissingDuplicateOrWrongPins(string dependencies) =>
        Assert.Throws<InvalidDataException>(() => Verify(dependencies));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<group/>")]
    [InlineData(External)]
    public void AllowsPackagesWithNoSiblingDependencies(string? dependencies) => Verify(dependencies, []);

    [Fact]
    public void RequiresEveryPinInEveryFrameworkRegardlessOfIdCasingOrOrder()
    {
        Verify(Second + External + Pin, Both);
        Verify($"<group>{Pin}{Second}</group><group>{Second}{Pin}{External}</group>", Both);
        Assert.Throws<InvalidDataException>(() => Verify($"<group>{Pin}{Second}</group><group>{Second}</group>", Both));
        Assert.Throws<InvalidDataException>(() => Verify(Pin + Second.Replace("rc.1", "rc.2"), Both));
        Assert.Throws<InvalidDataException>(() => Verify(null, Both));
    }

    [Fact]
    public void RejectsUndeclaredAndDuplicateSiblings()
    {
        Verify(Pin + Second); // The legacy command still checks only the requested pin.
        Assert.Throws<InvalidDataException>(() => Verify(Second, []));
        Assert.Throws<InvalidDataException>(() => Verify(Pin + Second, ["M.Super.Extensions", "1.0.1"]));
        Assert.Throws<InvalidDataException>(() => Verify(Pin + Second + Pin.Replace("Super", "SUPER"), Both));
    }

    [Fact]
    public void RejectsMalformedPinArguments()
    {
        Assert.Throws<ArgumentException>(() => Verify(Pin, ["M.Super.Extensions"]));
        Assert.Throws<ArgumentException>(() => Verify(Pin, ["M.Super.Extensions", "1"]));
        Assert.Throws<ArgumentException>(() => Verify(Pin, ["Other", "1.0.0"]));
        Assert.Throws<ArgumentException>(() => Verify(Pin, [.. Both, "m.super.extensions", "1.0.1"]));
    }

    private static void Verify(string? dependencies, string[]? pins = null)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "consumer.nupkg");
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("consumer.nuspec").Open()))
                writer.Write($"""
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata>{(dependencies == null ? "" : $"<dependencies>{dependencies}</dependencies>")}</metadata>
                    </package>
                    """);
            if (pins == null) DependencyPin.Verify(file, "M.Super.Extensions", "1.0.1");
            else DependencyPin.VerifyPins(file, pins);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
