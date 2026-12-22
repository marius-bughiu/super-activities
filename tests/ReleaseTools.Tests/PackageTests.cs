using System.IO.Compression;
using Xunit;

namespace ReleaseTools.Tests;

public sealed class PackageTests
{
    private const string Pin = """<dependency id="M.Super.Extensions" version="1.0.1" />""";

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

    private static void Verify(string dependencies)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "consumer.nupkg");
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("consumer.nuspec").Open()))
                writer.Write($"""
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata><dependencies>{dependencies}</dependencies></metadata>
                    </package>
                    """);
            DependencyPin.Verify(file, "M.Super.Extensions", "1.0.1");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
