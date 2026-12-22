using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using Super.TestFixtures;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

[assembly: Super.Extensions.SuperExtension(typeof(RecordingExtension))]
[assembly: Super.Extensions.SuperExtension(typeof(ThrowingConstructorExtension))]
[assembly: Super.Extensions.SuperExtension(typeof(CollidingDisposableExtension))]

namespace Super.Extensions.Tests;

public sealed class ProjectDiscoveryTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;
    private readonly IExecutorRuntime _host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    private RecordingExecutorRuntime Host => (RecordingExecutorRuntime)_host;

    public ProjectDiscoveryTests()
    {
        SuperExtensions.Clear();
        Host.JobInformation = FakeJobInformation.Create(_directory);
    }

    public void Dispose()
    {
        SuperExtensions.Clear();
        Directory.Delete(_directory, recursive: true);
    }

    private IReadOnlyList<IActivityExtension> Run(string manifest, string? allowed = null)
    {
        File.WriteAllText(Path.Combine(_directory, "project.json"), manifest);
        if (allowed != null)
            Host.Settings = new DictionarySettingsReader(new Dictionary<string, object>
            {
                [SuperExtensionsSettingKeys.AllowedExtensionTypes] = allowed,
            });

        var probe = new Probe();
        var second = new Probe();
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), probe, new SuperInitialize(), second,
                new WriteMessage { DisplayName = "Greet", Message = "hi" } },
        };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_host);
        invoker.Invoke(TimeSpan.FromSeconds(10));
        Assert.Same(probe.Snapshot, second.Snapshot);
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        return probe.Snapshot!;
    }

    private sealed class Probe : CodeActivity
    {
        public IReadOnlyList<IActivityExtension>? Snapshot { get; private set; }
        protected override void Execute(CodeActivityContext context) => Snapshot = SuperExtensions.ForRun(context);
    }

    [Fact]
    public void DeclaredProjectExtensionsAreSealedAndIsolatedAcrossJobs()
    {
        var list = Run("""{"dependencies":{"Super.Extensions.Tests":"[1.2.3]"}}""", typeof(RecordingExtension).FullName);
        var recording = Assert.IsType<RecordingExtension>(Assert.Single(list));
        Assert.Contains(recording.Events, e => e.Name == "Greet" && e.State == "Closed");
        Assert.DoesNotContain(Host.Messages, m => m.Contains("constructor failure"));
        Assert.Throws<NotSupportedException>(() => ((IList<IActivityExtension>)list).Clear());
        Assert.Empty(SuperExtensions.All);
        Assert.Empty(Run("""{"dependencies":{}}"""));
        Assert.Empty(Run("""{"dependencies":{"Super.Extensions.Tests":"1.0"}}""", "Other.Extension"));
        Assert.Equal(3, Host.Messages.Count(s => s.Contains("extension inventory")));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"dependencies":[]}""")]
    [InlineData("""{"dependencies":{"Super.Extensions.Tests":false}}""")]
    [InlineData("""{"dependencies":{"Super.Extensions.Tests, Version=1.0.0.0":"1"}}""")]
    [InlineData("""{"dependencies":{"../Super.Extensions.Tests":"1"}}""")]
    [InlineData("""{"dependencies":{"M.Super.Absent":"1"}}""")]
    public void BrokenOrMissingDependenciesDoNotActivateLoadedExtensions(string manifest)
        => Assert.Empty(Run(manifest));

    [Fact]
    public void UnknownProjectDirectoryDoesNotAuthorizeDiscovery()
    {
        Host.JobInformation = FakeJobInformation.Create(null);
        Assert.Empty(Run("""{"dependencies":{"Super.Extensions.Tests":"1"}}"""));
        Assert.Empty(ExtensionDiscovery.Dependencies("."));
    }

    [Fact]
    public void AnUndeclaredAssemblyInTheApplicationDirectoryIsNeverLoaded()
    {
        // A genuine managed assembly with a unique simple name. The old directory scan would load it.
        string name = "Super.Unregistered." + Guid.NewGuid().ToString("N");
        string path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0), default, default, 0, AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder())
            .Serialize(image);
        try
        {
            File.WriteAllBytes(path, image.ToArray());
            Assert.Equal(name, AssemblyName.GetAssemblyName(path).Name);
            Assert.Empty(Run("""{"dependencies":{"M.Super.Extensions":"[1.0.0]"}}"""));
            Assert.DoesNotContain(AssemblyLoadContext.All.SelectMany(c => c.Assemblies), a => a.GetName().Name == name);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TerminalRecordAndFailedAttachBothReleaseOwnedInstances()
    {
        var before = CollidingDisposableExtension.Disposed;
        const string manifest = """{"dependencies":{"Super.Extensions.Tests":"1"}}""";
        var extensions = Run(manifest, typeof(CollidingDisposableExtension).FullName);
        Assert.IsType<CollidingDisposableExtension>(Assert.Single(extensions));
        Assert.Equal(before + 1, CollidingDisposableExtension.Disposed);
        try
        {
            LiveExecutionHook.Resolver = new FaultyResolver("_trackingProvider");
            var invoker = new WorkflowInvoker(new Sequence { Activities = { new FallbackInitialize() } });
            invoker.Extensions.Add(_host);
            invoker.Invoke();
            Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
            Assert.Equal(before + 2, CollidingDisposableExtension.Disposed);
        }
        finally { LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance; }
    }

    [Fact]
    public void EmptyRestrictionSkipsAssemblyResolution()
    {
        var resolved = false;
        IEnumerable<Assembly> Dependencies()
        {
            resolved = true;
            yield return typeof(ProjectDiscoveryTests).Assembly;
        }
        Assert.Empty(ExtensionDiscovery.Discover(Dependencies(), new HashSet<string>()));
        Assert.False(resolved);
    }

    [Fact]
    public void PublicApiDoesNotExposeGlobalMutation()
    {
        Assert.Null(typeof(SuperExtensions).GetMethod("Register"));
        Assert.Null(typeof(SuperExtensions).GetMethod("Clear"));
#pragma warning disable CS0618 // The compatibility facade must never expose writable shared state.
        Assert.Null(typeof(SuperRuntime).GetProperty(nameof(SuperRuntime.Host))!.SetMethod);
        Assert.Null(typeof(SuperRuntime).GetProperty(nameof(SuperRuntime.ProjectSettings))!.SetMethod);
        Assert.True(typeof(SuperRuntime).IsDefined(typeof(ObsoleteAttribute), false));
#pragma warning restore CS0618
    }

    [Fact]
    public void DesignExtensionsAreIndependentOfTheRobot()
    {
        var designer = new RecordingExtension();
#pragma warning disable CS0618 // Verify legacy registrations remain separate from Robot jobs.
        SuperExtensions.EnableDesignTime([designer]);
        Assert.Same(designer, Assert.Single(SuperExtensions.All));
        Assert.Throws<InvalidOperationException>(() => SuperExtensions.EnableDesignTime([designer]));
#pragma warning restore CS0618
        Assert.Empty(Run("""{"dependencies":{}}"""));
        Assert.Empty(designer.Events);
    }
}
