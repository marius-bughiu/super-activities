using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using Xunit;

namespace ReleaseTools.Tests;

public sealed class ActivitiesPackageTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData("WriteMessage")]
    [InlineData("WriteMessageViewModel")]
    public void RejectsRetiredTypesEvenDuringDryRuns(string name)
    {
        var error = Assert.Throws<InvalidDataException>(() => Verify(name));
        Assert.Contains(name, error.Message);
    }

    [Fact]
    public void RejectsTestFixturesAnywhereInTheArchive() =>
        Assert.Throws<InvalidDataException>(() => Verify(fixture: true));

    [Fact]
    public void RejectsSiblingPackageReferences() =>
        Assert.Throws<InvalidDataException>(() => Verify(dependency: "m.super.extensions"));

    [Fact]
    public void RejectsSiblingAssemblyReferencesEvenWithoutANuGetDependency() =>
        Assert.Throws<InvalidDataException>(() => Verify("Probe", parent: Base("Super.TestFixtures", "ProbeBase")));

    [Fact]
    public void AllowsAnEmptyDryRun() => Verify(version: "1.0.2-alpha.1");

    [Theory]
    [InlineData(null)]
    [InlineData("PublicHelper")]
    public void RequiresAnActivityForPublication(string? name) =>
        Assert.Throws<InvalidDataException>(() => Verify(name, publish: true));

    [Theory]
    [InlineData(TypeAttributes.NotPublic)]
    [InlineData(TypeAttributes.Public | TypeAttributes.Abstract)]
    public void HiddenOrAbstractActivitiesCannotShipAlone(TypeAttributes attributes) =>
        Assert.Throws<InvalidDataException>(() =>
            Verify("Probe", Base(), publish: true, attributes: attributes));

    [Fact]
    public void RequiresANewMajorVersionEvenWithAnActivity() =>
        Assert.Throws<InvalidDataException>(() => Verify("Probe", Base(), publish: true, version: "1.9.9"));

    [Fact]
    public void RejectsAnUnrelatedBaseWithTheSameFullName() =>
        Assert.Throws<InvalidDataException>(() => Verify("Probe", Base("Other"), publish: true));

    [Fact]
    public void AllowsAStandaloneActivityInAPrerelease() =>
        Verify("Probe", Base(), publish: true, version: "2.0.0-rc.1");

    [Fact]
    public void AllowsAGenericActivityBase()
    {
        var definition = Base(name: "System.Activities.NativeActivity`1");
        Verify("Probe", definition.MakeGenericType(typeof(int)), publish: true);
    }

    // Generate the tiny test assemblies entirely in memory. The release tool has no UiPath dependency.
    private static Type Base(string assembly = "System.Activities", string name = "System.Activities.CodeActivity")
    {
        var builder = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assembly), AssemblyBuilderAccess.Run);
        var type = builder.DefineDynamicModule(assembly).DefineType(name, TypeAttributes.Public);
        if (name.EndsWith("`1")) type.DefineGenericParameters("T");
        return type.CreateType();
    }

    private void Verify(string? name = null, Type? parent = null, bool publish = false,
        string version = "2.0.0", bool fixture = false, string dependency = "System.Activities.ViewModels",
        TypeAttributes attributes = TypeAttributes.Public)
    {
        var file = Path.Combine(_directory.FullName, "activities.nupkg");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("activities.nuspec").Open()))
                writer.Write($"""
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata>
                        <id>M.Super.Activities</id><version>{version}</version>
                        <dependencies><group><dependency id="{dependency}" version="1.0.0"/></group></dependencies>
                      </metadata>
                    </package>
                    """);
            if (fixture) zip.CreateEntry("tools/super.testfixtures.dll");
            var assembly = new PersistedAssemblyBuilder(new AssemblyName("Super.Activities"), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule("Super.Activities");
            if (name != null) module.DefineType("Super.Activities." + name, attributes, parent).CreateType();
            using var output = zip.CreateEntry("lib/net6.0/Super.Activities.dll").Open();
            assembly.Save(output);
        }
        ActivitiesPackage.Verify(file, publish);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
