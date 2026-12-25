using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using Super.Shared;
using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// On Windows the SQL Server driver uses a native library from a package of its own. The tests leave that library
/// out because of its license, so another one takes its place.
/// </summary>
public sealed class NativePackageTests : IDisposable
{
    private const string Client = "microsoft.data.sqlclient", Library = "Microsoft.Data.SqlClient.SNI.dll";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("super-native-");

    private string Write(string path, string content = "")
    {
        var file = new FileInfo(Path.Combine(_folder.FullName, path));
        file.Directory!.Create();
        File.WriteAllText(file.FullName, content);
        return file.FullName;
    }

    private static string Spec(string dependency) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>Microsoft.Data.SqlClient</id><version>6.1.8</version><dependencies>
        <group targetFramework="net8.0"><dependency id="Azure.Core" version="1.50.0" /><dependency id="Microsoft.Data.SqlClient.SNI.runtime" {dependency} exclude="Compile" /></group>
        </dependencies></metadata></package>
        """;

    // The driver and its native library have different versions. The package of the driver names the one that NuGet restores.
    [Theory]
    [InlineData("""version="6.0.3" """, "6.0.3 6.0.10 7.0.0")]
    [InlineData("""version="[6.0.3, 7.0.0)" """, "6.0.3 6.0.10")]
    [InlineData("""version="[6.0.3,7.0]" """, "6.0.3 6.0.10 7.0.0")]
    [InlineData("""version="(6.0.3, 7.0.0)" """, "6.0.10")]
    [InlineData("""version="[6.0.10]" """, "6.0.10")]
    [InlineData("""version="[6.0.4, 6.0.9]" """, "")]
    [InlineData("""version="[6.0.3, )" """, "6.0.3 6.0.10 7.0.0")]
    [InlineData("""version="(, 7.0.0)" """, "5.2.0 6.0.2 6.0.3 6.0.10")]
    [InlineData("""version="6.0.3-preview1.25" """, "6.0.3 6.0.10 7.0.0")]
    [InlineData("""version="(6.0.3-preview1.25, 7.0.0-0]" """, "6.0.3 6.0.10")]
    [InlineData("""version="5.2" """, "5.2.0 6.0.2 6.0.3 6.0.10 7.0.0")]
    [InlineData("""version="7" """, "7.0.0")]
    // Without a useful answer it is the version of the driver itself.
    [InlineData("", "6.0.10 7.0.0")]
    [InlineData("""version="[]" """, "6.0.10 7.0.0")]
    [InlineData("""version="[6.0.3" """, "6.0.10 7.0.0")]
    [InlineData("""version="[1.0, 2.0, 3.0]" """, "6.0.10 7.0.0")]
    [InlineData("""version="next" """, "6.0.10 7.0.0")]
    [InlineData("""version=6""", "6.0.10 7.0.0")]
    [InlineData(null, "6.0.10 7.0.0")]
    public void TheLowestVersionThatTheDriverAcceptsComesFirst(string? dependency, string expected)
    {
        foreach (string version in new[] { "7.0.0", "6.0.10", "6.0.3", "6.0.2", "6.1.0-preview1.25120.4", "5.2.0", "other" })
            Write($"{NetworkFolder}/{version}/runtimes/{NativePackage.Rid}/native/{Library}");
        if (dependency != null) Write($"{Client}/6.1.8/{Client}.nuspec", Spec(dependency));
        string driver = Write($"{Client}/6.1.8/runtimes/win/lib/net8.0/Microsoft.Data.SqlClient.dll");

        var files = Files(driver, new Version(6, 0, 10, 0));
        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(version => Path.Combine(_folder.FullName, NetworkFolder, version, "runtimes", NativePackage.Rid, "native", Library)), files);
    }

    [Fact]
    public void EachTargetFrameworkOfTheDriverCanHaveItsOwnRange()
    {
        foreach (string version in new[] { "5.2.0", "5.3.0", "6.0.3", "7.0.0" })
            Write($"{NetworkFolder}/{version}/runtimes/{NativePackage.Rid}/native/{Library}");
        string group = Spec("""version="[5.2.0]" """), other = """<group targetFramework="net9.0"><dependency id="microsoft.data.sqlclient.sni.runtime" version="[6.0.3, 7.0.0)" /></group>""";
        Write($"{Client}/6.1.8/{Client}.nuspec", group.Replace("</dependencies>", other + "</dependencies>"));
        string driver = Write($"{Client}/6.1.8/lib/net9.0/Microsoft.Data.SqlClient.dll");
        Assert.Equal(["5.2.0", "6.0.3"], Files(driver, new Version(6, 0, 0, 0)).Select(path => Path.GetRelativePath(Path.Combine(_folder.FullName, NetworkFolder), path).Split(Path.DirectorySeparatorChar)[0]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bin/Release/Microsoft.Data.SqlClient.dll")]
    [InlineData("other.package/6.1.8/lib/net8.0/Microsoft.Data.SqlClient.dll")]
    public void ADriverOutsideOfAPackageFolderHasNoOther(string location)
    {
        Write($"{NetworkFolder}/6.0.10/runtimes/{NativePackage.Rid}/native/{Library}");
        Assert.Empty(Files(location.Length == 0 ? "" : Write(location), new Version(6, 0, 0, 0)));
    }

    // This machine can have the package too.
    private string[] Files(string driver, Version version) => NativePackage.Files(driver, new AssemblyName("Microsoft.Data.SqlClient") { Version = version }, SqlDriver.NetworkPackage, Library)
        .Where(path => path.StartsWith(_folder.FullName, StringComparison.Ordinal)).ToArray();

    private static string NetworkFolder => SqlDriver.NetworkPackage.ToLowerInvariant();

    // A workflow host loads activity assemblies from the package folder, and nothing tells .NET about the native files then.
    // The child process works in the same way, unlike an ordinary test process.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheNetworkLibraryIsFoundInThePackageFolder(bool restored)
    {
        var tests = typeof(NativePackageTests).Assembly;
        string client = Path.Combine(_folder.FullName, Client, "6.1.8", "lib", "net8.0", "Microsoft.Data.SqlClient.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(client)!);
        File.Copy(typeof(Microsoft.Data.SqlClient.SqlClientFactory).Assembly.Location, client);
        Write($"{Client}/6.1.8/{Client}.nuspec", Spec("version=\"6.0.3\""));
        string library = Write($"{NetworkFolder}/{(restored ? "6.0.3" : "6.0.2")}/runtimes/{NativePackage.Rid}/native/{Library}");
        File.Copy(StandIn, library, overwrite: true);

        var dependencies = JsonNode.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(tests.Location, ".deps.json")))!;
        foreach (var libraries in dependencies["targets"]!.AsObject().Select(target => target.Value!).Append(dependencies["libraries"]!))
            foreach (string name in libraries.AsObject().Select(item => item.Key).Where(name => name.StartsWith("Microsoft.Data.SqlClient/")).ToArray())
                libraries.AsObject().Remove(name);
        // .NET looks for the other assemblies next to this file.
        string file = Path.Combine(Path.GetDirectoryName(tests.Location)!, $"native-{Guid.NewGuid():N}.deps.json");
        await File.WriteAllTextAsync(file, dependencies.ToJsonString());
        try
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                ArgumentList = { "exec", "--depsfile", file, "--runtimeconfig", Path.ChangeExtension(tests.Location, ".runtimeconfig.json"), tests.Location, "native", client },
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            // The other two folders that the activity searches.
            start.Environment["NUGET_PACKAGES"] = start.Environment["HOME"] = start.Environment["USERPROFILE"] = Path.Combine(_folder.FullName, "none");
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(Job.Limit);
            Assert.Equal("", await errors);
            Assert.Equal(["not found without help", client, restored ? "found with help" : "not found"], (await output).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
        finally { File.Delete(file); }
    }

    // Any native library that comes with .NET on every platform.
    private static string StandIn => Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!,
        (OperatingSystem.IsWindows() ? "" : "lib") + "System.IO.Compression.Native" + (OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so"));

    /// <summary>Runs in the child process.</summary>
    internal static void FindNetworkLibrary(string client)
    {
        AssemblyLoadContext.Default.Resolving += (context, name) => name.Name == "Microsoft.Data.SqlClient" ? context.LoadFromAssemblyPath(client) : null;
        var driver = Assembly.Load("Microsoft.Data.SqlClient");
        if (!NativeLibrary.TryLoad(Library, driver, null, out _)) Console.WriteLine("not found without help");
        // A second step of the job loads the driver again.
        for (int i = 0; i < 2; i++) driver = SqlDriver.LoadSqlServer().GetType().Assembly;
        Console.WriteLine(driver.Location);
        bool found = NativeLibrary.TryLoad(Library, driver, null, out var handle) && NativeLibrary.TryGetExport(handle, "CompressionNative_Crc32", out _);
        // A library of somebody else is none of ours. No machine has this one.
        Console.WriteLine(NativeLibrary.TryLoad("Synthetic." + Library, driver, null, out _) ? "found another one" : found ? "found with help" : "not found");
    }

    [Fact]
    public async Task AMissingNetworkLibraryIsNamedWithItsPlatform()
    {
        // .NET reports the first failure as the one of a type.
        foreach (var failure in new Exception[] { new DllNotFoundException("synthetic"), new BadImageFormatException("synthetic"),
            new TypeInitializationException("Driver", new TypeInitializationException("Library", new DllNotFoundException("synthetic"))) })
        {
            await using var store = new SqlStore("Server=db.example.test;Database=Locks", new FakeSql { Opening = _ => throw failure });
            var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.ConnectAsync(default));
            Assert.Matches("^The SQL Server driver could not load its native library for (win|linux|osx)-(x64|x86|arm64)\\. Restore the packages of this project\\.$", error.Message);
            Assert.DoesNotContain("synthetic", error.ToString());
        }
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
