using System.Activities;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using Confluent.Kafka;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Xunit;

namespace Super.Messaging.Kafka.Activities.Tests;

/// <summary>
/// A workflow host loads activity assemblies from the NuGet folder. Nothing tells .NET about the native
/// files then. The child process works in the same way, unlike an ordinary test process.
/// </summary>
public sealed class NativeLibraryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheBundledLibraryIsFoundInThePackageFolder(bool clientInPackageFolder)
    {
        var tests = typeof(NativeLibraryTests).Assembly;
        var packages = tests.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "NuGetPackageRoot").Value!;
        var client = typeof(Library).Assembly;
        var path = clientInPackageFolder
            ? Path.Combine(packages, "confluent.kafka", client.GetName().Version!.ToString(3), "lib", $"net{Environment.Version.Major}.0", "Confluent.Kafka.dll")
            : client.Location;
        var dependencies = JsonNode.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(tests.Location, ".deps.json")))!;
        foreach (var libraries in dependencies["targets"]!.AsObject().Select(target => target.Value!).Append(dependencies["libraries"]!))
            foreach (var name in libraries.AsObject().Select(library => library.Key).Where(name =>
                name.StartsWith("Confluent.Kafka/") || name.StartsWith("librdkafka.redist/")).ToArray())
                libraries.AsObject().Remove(name);
        // .NET looks for the other assemblies next to this file.
        var file = Path.Combine(Path.GetDirectoryName(tests.Location)!, $"native-{Guid.NewGuid():N}.deps.json");
        await File.WriteAllTextAsync(file, dependencies.ToJsonString());
        try
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                ArgumentList =
                {
                    "exec", "--depsfile", file, "--runtimeconfig", Path.ChangeExtension(tests.Location, ".runtimeconfig.json"),
                    tests.Location, path
                },
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            // The second folder that the activity searches.
            start.Environment.Remove("NUGET_PACKAGES");
            if (!clientInPackageFolder) start.Environment.Add("NUGET_PACKAGES", packages);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(Job.Limit);
            Assert.Equal("", await errors);
            Assert.Equal(["not found without help", client.GetName().Version!.ToString(3), "received and acknowledged"],
                (await output).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void AMissingLibraryIsNamedWithItsPlatform()
    {
        foreach (var failure in new Exception[] { new DllNotFoundException("synthetic"), new BadImageFormatException("synthetic") })
        {
            var error = Assert.Throws<BrokerException>(() => KafkaNative.EnsureLoaded(() => throw failure));
            Assert.Matches("^(win|linux|osx)-(x64|x86|arm64)$", error.Code);
            Assert.Contains($"Restore the package librdkafka.redist and check that it contains runtimes/{error.Code}/native.", error.Message);
            Assert.DoesNotContain("synthetic", error.ToString());
        }
    }

    internal static void Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name == "Confluent.Kafka" ? context.LoadFromAssemblyPath(args[0]) : null;
        UseKafka();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UseKafka()
    {
        try { Library.Load(); }
        catch (DllNotFoundException) { Console.WriteLine("not found without help"); }
        KafkaNative.EnsureLoaded(Library.Load);
        Console.WriteLine(Library.VersionString);

        using var cluster = new MockCluster();
        var topic = cluster.Topic();
        var messages = new Variable<BrokerMessage[]>("messages");
        WorkflowInvoker.Invoke(ConsumerTests.Scope(cluster.Address, "robots", new System.Activities.Statements.Sequence
        {
            Variables = { messages },
            Activities =
            {
                new PublishMessage { Destination = topic, Body = new InArgument<object>(_ => "order") },
                new ReceiveMessages { Source = topic, Messages = messages },
                new AcknowledgeMessage { Message = new(context => messages.Get(context)[0]) }
            }
        }), Job.Limit);
        if (cluster.Committed("robots", topic) == 1) Console.WriteLine("received and acknowledged");
    }
}
