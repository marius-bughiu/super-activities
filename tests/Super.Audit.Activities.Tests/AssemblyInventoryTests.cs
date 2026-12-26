using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class AssemblyInventoryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Inventory automation ");
    // Model the runtime keeping assemblies loaded until the next dispatcher callback.
    private readonly List<ImageAssembly> _loaded = [];
    private const string Package = "orders/1.2.3-beta";

    [Theory]
    [InlineData(null)]
    [InlineData("relative/project")]
    public void OnlyDirectExtensionsAreKnownWithoutAnAbsoluteProject(string? directory)
    {
        var direct = Image("plugins/Observer.dll", "Observer");
        using var inventory = new AssemblyInventory(directory, [direct, direct]);
        var item = Assert.Single(inventory.Drain());
        Assert.Equal(LoadedAssembly.Read(direct), item);
        Assert.Equal(64, item.Sha256.Length);
        inventory.Enqueue(Image("unrelated/Other.dll", "Other"));
        Assert.Empty(inventory.Drain());
    }

    [Theory]
    [InlineData("content", "lib/net8.0-windows7.0/Orders.dll", ".nupkg.metadata")]
    [InlineData("lib/net8.0", "content/Orders.dll", "orders.nuspec")]
    [InlineData("", "lib/net8.0/Orders.dll", "orders.1.2.3-beta.nupkg")]
    public void IncludesOnlyTheSelectedPackageVersionAndDirectExtensions(string project, string path, string marker)
    {
        var directory = _root.CreateSubdirectory($"{Package}/{project}");
        File.WriteAllText(Path.Combine(_root.FullName, Package, marker), "synthetic");
        var direct = Image("other/packages/Observer.dll", "Observer");
        using var inventory = new AssemblyInventory(directory.FullName, [direct]);
        var eligible = Image($"{Package}/{path}", "Orders");
        inventory.Enqueue(eligible);
        inventory.Enqueue(direct);
        inventory.Enqueue(Image("orders/1.2.3-beta2/lib/net8.0/Orders.dll", "SiblingVersion"));
        inventory.Enqueue(Image("invoices/1.2.3-beta/lib/net8.0/Invoices.dll", "SiblingProject"));
        inventory.Enqueue(Image($"{Package}/lib/net8.0/Host.dll", "UiPath.Executor"));
        inventory.Enqueue(Image($"{Package}/lib/net8.0/Runtime.dll", "System.Activities"));
        inventory.Enqueue(Image($"{Package}/AnotherProject/Workflow.dll", "OtherProject"));
        inventory.Enqueue(Image($"{Package}/runtimes/linux/lib/net8.0/Native.dll", "OtherRuntime"));
        inventory.Enqueue(Image($"{Package}/lib/network/Other.dll", "NotAFramework"));
        if (project == "lib/net8.0")
            inventory.Enqueue(Image($"{Package}/lib/net6.0/Order.dll", "OtherTarget"));
        Assert.Equal(["Observer", "Orders"], inventory.Drain().Select(x => x.Name));
        Assert.False(inventory.Truncated);
        Assert.Empty(inventory.Drain());
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("content", false)]
    [InlineData("lib/net8.0", false)]
    public void PackageRootFilesRequireTheExecutorToSelectThatRoot(string project, bool selected)
    {
        var directory = _root.CreateSubdirectory($"{Package}/{project}");
        File.WriteAllText(Path.Combine(_root.FullName, Package, ".nupkg.metadata"), "synthetic");
        using var inventory = new AssemblyInventory(directory.FullName, []);
        inventory.Enqueue(Image($"{Package}/Orders.dll", "Orders"));
        inventory.Enqueue(Image($"{Package}/other/Other.dll", "Other"));
        var names = inventory.Drain().Select(x => x.Name);
        if (selected) Assert.Equal("Orders", Assert.Single(names));
        else Assert.Empty(names);
    }

    [Theory]
    [InlineData("Studio", "Content")]
    [InlineData("Studio/1.2.3", "Content")]
    [InlineData("Studio/1.2.3", "content")]
    public void AStudioProjectNamedContentCannotExpandIntoItsParent(string parent, string project)
    {
        var directory = _root.CreateSubdirectory($"{parent}/{project}");
        using var inventory = new AssemblyInventory(directory.FullName, []);
        inventory.Enqueue(Image($"{parent}/{project}/Workflow.dll", "Workflow"));
        inventory.Enqueue(Image($"{parent}/lib/net6.0/Other.dll", "Unrelated"));
        inventory.Enqueue(Image($"{parent}/AnotherProject/Workflow.dll", "AnotherProject"));
        inventory.Enqueue(Image($"{parent}/Content2/Workflow.dll", "Sibling"));
        var excluded = new ImageAssembly("Ignored", Path.Combine(directory.FullName, ".git", "Ignored.dll"));
        inventory.Enqueue(excluded);
        Assert.Equal("Workflow", Assert.Single(inventory.Drain()).Name);
        Assert.Equal(0, excluded.IdentityReads);
    }

    [Fact]
    public void ALinkCannotImportAnUnrelatedWorkflow()
    {
        if (OperatingSystem.IsWindows()) return; // Windows CI may lack symlink privileges.
        var directory = _root.CreateSubdirectory("project");
        using var inventory = new AssemblyInventory(directory.FullName, []);
        var other = Image("other/Workflow.dll", "Other");
        var link = File.CreateSymbolicLink(Path.Combine(directory.FullName, "Link.dll"), other.Location);
        var image = new ImageAssembly("Linked", link.FullName);
        _loaded.Add(image);
        inventory.Enqueue(image);
        Assert.Empty(inventory.Drain());
    }

    [Fact]
    public void LinkedNuGetMarkersAndLibraryDirectoriesCannotWidenTheProject()
    {
        if (OperatingSystem.IsWindows()) return; // Windows CI may lack symlink privileges.
        var content = _root.CreateSubdirectory($"{Package}/content");
        string marker = Path.Combine(content.Parent!.FullName, ".nupkg.metadata");
        var other = Image("unrelated/Workflow.dll", "Other");
        File.CreateSymbolicLink(marker, other.Location);
        using (var inventory = new AssemblyInventory(content.FullName, []))
        {
            inventory.Enqueue(Image($"{Package}/lib/net8.0/Outside.dll", "Outside"));
            Assert.Empty(inventory.Drain());
        }
        File.Delete(marker);
        File.WriteAllText(marker, "synthetic");
        var link = Directory.CreateSymbolicLink(Path.Combine(content.Parent!.FullName, "lib", "net6.0"),
            Path.GetDirectoryName(other.Location)!);
        var image = new ImageAssembly("Linked", Path.Combine(link.FullName, "Workflow.dll"));
        _loaded.Add(image);
        using var installed = new AssemblyInventory(content.FullName, []);
        installed.Enqueue(image);
        Assert.Empty(installed.Drain());
    }

    [Fact]
    public void AMarkerInTheCloudBelongsToItsPackage()
    {
        if (!OperatingSystem.IsWindows()) return;
        var content = _root.CreateSubdirectory($"{Package}/content");
        string marker = Path.Combine(content.Parent!.FullName, ".nupkg.metadata");
        File.WriteAllText(marker, "synthetic");
        CloudFile.Mark(marker);
        using var inventory = new AssemblyInventory(content.FullName, []);
        inventory.Enqueue(Image($"{Package}/lib/net8.0/Orders.dll", "Orders"));
        Assert.Equal("Orders", Assert.Single(inventory.Drain()).Name);
    }

    [Fact]
    public void LoaderQueuesNoMetadataAndOnlyNewIdentitiesReachTheDispatcher()
    {
        var first = Image("project/Widget.dll", "Widget");
        var replacement = Image("project/new/Widget.dll", "Widget");
        using var inventory = new AssemblyInventory(Path.Combine(_root.FullName, "project"), []);
        Assert.Empty(inventory.Drain());
        inventory.Enqueue(first);
        Assert.Equal(0, first.LocationReads);
        Assert.Equal(0, first.IdentityReads);
        var old = Assert.Single(inventory.Drain());
        inventory.Enqueue(first);
        inventory.Enqueue(replacement);
        inventory.Enqueue(replacement);
        var changed = Assert.Single(inventory.Drain());
        Assert.Equal(old.Name, changed.Name);
        Assert.NotEqual(old.Sha256, changed.Sha256);
        Assert.Empty(inventory.Drain());

        inventory.Enqueue(Image("project/Unreported.dll", "Unreported"));
        inventory.Dispose();
        inventory.Dispose();
        inventory.Enqueue(first);
        Assert.Empty(inventory.Drain());
    }

    [Fact]
    public void BothTheNotificationQueueAndIdentitySetAreBounded()
    {
        var image = Image("job/Process.dll", "Process");
        using var queue = new AssemblyInventory(_root.FullName, []);
        for (int i = 0; i < 513; i++) queue.Enqueue(image);
        Assert.True(queue.Truncated);
        Assert.Equal(0, image.LocationReads);
        Assert.Single(queue.Drain());
        Assert.True(queue.Truncated);
        using var inventory = new AssemblyInventory(null, Enumerable.Range(1, 513)
            .Select(i => new ImageAssembly($"Plugin{i}", image.Location)));
        Assert.True(inventory.Truncated);
        Assert.Equal(512, inventory.Drain().Length);
        Assert.Empty(inventory.Drain());
    }

    [Fact]
    public void ProcessNotificationsDoNotRootAWorkflowOrCollectibleAssemblies()
    {
        using var live = new AssemblyInventory(_root.FullName, []);
        var queued = QueueTemporary(live);
        var abandoned = Abandon(_root.FullName);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(queued.IsAlive);
        Assert.False(abandoned.IsAlive);
        Assert.Empty(live.Drain());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference QueueTemporary(AssemblyInventory inventory)
        {
            var image = new ImageAssembly("Temporary", "");
            inventory.Enqueue(image);
            return new WeakReference(image);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Abandon(string project) => new(new AssemblyInventory(project, []));
    }

    private ImageAssembly Image(string relative, string name)
    {
        string path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relative);
        var image = new ImageAssembly(name, path);
        _loaded.Add(image);
        return image;
    }

    private sealed class ImageAssembly(string name, string location) : Assembly
    {
        internal int LocationReads { get; private set; }
        internal int IdentityReads { get; private set; }
        public override bool IsDynamic => false;
        public override string Location { get { LocationReads++; return location; } }
        public override AssemblyName GetName()
        {
            IdentityReads++;
            return new AssemblyName(name) { Version = new Version(1, 0, 0, 0) };
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
