using System.Text;
using Super.Cli.Review;
using Xunit;
using static Super.Cli.Tests.Review.ReviewFixture;

namespace Super.Cli.Tests.Review;

// The files follow the layout that Studio writes. UiPath does not document it. See docs/diff.md.
public sealed class ObjectRepositoryTests : IDisposable
{
    private readonly ReviewFixture _folder = new();

    private void Add(string version, string folder, string id, string name, string type, string updated = "2026-01-01", string more = "") =>
        _folder.Write($"{version}/.objects/{folder}/.metadata", $$"""{ "Name": "{{name}}", "Type": "{{type}}", "Id": "{{id}}", "ParentRef": "x", "Updated": "{{updated}}", "UpdatedBy": "somebody"{{more}} }""");

    private void Target(string version, string folder, string selector, string capture) => File.WriteAllBytes(
        _folder.Write($"{version}/.objects/{folder}/.data/ObjectRepositoryTargetData/.content", ""), [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="utf-16"?>
        <ObjectRepositoryTargetData ContentHash="{capture}" Reference="{capture}" xmlns="http://schemas.uipath.com/workflow/activities/uix" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <ObjectRepositoryTargetData.Data>
            <TargetAnchorable x:Key="TargetAnchorable" DesignTimeRectangle="{capture}" DesignTimeScaleFactor="{capture}" FullSelectorArgument="{selector}">
              <imageRef attrName="InformativeScreenshot" xmlns="">{capture}</imageRef>
            </TargetAnchorable>
          </ObjectRepositoryTargetData.Data>
        </ObjectRepositoryTargetData>
        """)]);

    private Task<string> CompareAsync(int exit) => DiffAsync(exit, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"));

    private async Task<string> ChangesAsync()
    {
        string text = await CompareAsync(1);
        return text[(text.IndexOf(".objects\n", StringComparison.Ordinal) + ".objects\n".Length)..].TrimEnd();
    }

    [Fact]
    public async Task ObjectsKeepTheirIdentityWhenTheirFolderOrNameChanges()
    {
        foreach (string version in new[] { "a", "b" })
        {
            Add(version, "A", "app", "Shop", "App");
            Add(version, "A/S", "s1", "Login", "Screen");
            Add(version, "A/T", "s2", "Orders", "Screen");
            _folder.Write(version + "/.objects/A/.hash", version);
            _folder.Write(version + "/.objects/A/.images/1.png", version);
        }
        Add("a", "A/S/E1", "e1", "User", "Element", more: ", \"TaxonomyType\": \"InputBox\"");
        Add("a", "A/S/E2", "e2", "Password", "Element");
        Add("a", "A/S/E3", "e3", "Gone", "Element");
        Add("b", "A/S/E1", "e1", "User name", "Element", more: ", \"TaxonomyType\": \"InputBox\"");
        Add("b", "A/T/E2", "e2", "Password", "Element");
        Add("b", "A/T/E4", "e4", "New", "Element", more: ", \"Description\": \"A field\"");
        // A copied folder keeps the ID of its original.
        Add("b", "A/T/Z", "e1", "Copy", "Element");
        string text = await CompareAsync(1);
        Assert.Equal("""
            .objects
            - Renamed Element 'User' -> 'User name' in 'Shop' > 'Login'
            - Moved Element 'Password' from 'Shop' > 'Login' to 'Shop' > 'Orders'
            - Added Element 'New' in 'Shop' > 'Orders'
              - Description: 'A field'
            - Added Element 'Copy' in 'Shop' > 'Orders'
            - Removed Element 'Gone' in 'Shop' > 'Login'
            """.ReplaceLineEndings("\n"), text[(text.IndexOf("\n\n", StringComparison.Ordinal) + 2)..].TrimEnd());
    }

    // Copies of a folder repeat the ID of each object.
    [Fact]
    public async Task EveryCopyOfAnObjectHasOnePartner()
    {
        foreach (string version in new[] { "a", "b" })
        {
            Add(version, "A", "app", "Shop", "App");
            Add(version, "A/1", "same", "User", "Element");
            Add(version, "A/2", "same", "User", "Element");
            Add(version, "A/3", "same", "User", "Element", more: ", \"Description\": \"Third\"");
        }
        Assert.Contains("no changes", await CompareAsync(0));

        // The one in the middle is gone. The others are still where they were.
        Directory.Delete(Path.Combine(_folder.Root, "b", ".objects", "A", "2"), recursive: true);
        Assert.Equal("- Removed Element 'User' in 'Shop'", await ChangesAsync());
        // Another name for one copy says nothing about the others.
        Add("b", "A/1", "same", "User name", "Element");
        Assert.Equal("- Renamed Element 'User' -> 'User name' in 'Shop'\n- Removed Element 'User' in 'Shop'", await ChangesAsync());
        // The folders of two copies have new names.
        Add("b", "A/1", "same", "User", "Element");
        Directory.Move(Path.Combine(_folder.Root, "b", ".objects", "A", "3"), Path.Combine(_folder.Root, "b", ".objects", "A", "0"));
        Assert.Equal("- Removed Element 'User' in 'Shop'", await ChangesAsync());
    }

    // The name and the type come from a .metadata file. A merge can lose it.
    [Fact]
    public async Task ADescriptorWithoutItsObjectIsStillCompared()
    {
        foreach (string version in new[] { "a", "b" })
        {
            Add(version, "A", "app", "Shop", "App");
            Target(version, "A/S", "&lt;webctrl id='a' /&gt;", "1");
        }
        Assert.Contains("no changes", await CompareAsync(0));
        Target("b", "A/S", "&lt;webctrl id='b' /&gt;", "1");
        Assert.Equal("- Changed object 'A/S' in 'Shop'\n  - TargetAnchorable.FullSelectorArgument: '<webctrl id='a' />' -> '<webctrl id='b' />'", await ChangesAsync());
    }

    [Fact]
    public async Task DescriptorsWithTheSameNameInTwoFoldersAreBothCompared()
    {
        foreach (string version in new[] { "a", "b" })
        {
            Add(version, "A", "1", "Button", "Element");
            _folder.Write(version + "/.objects/A/.data/One/Text/.content", "one");
            _folder.Write(version + "/.objects/A/.data/Two/Text/.content", "two");
        }
        Assert.Contains("no changes", await CompareAsync(0));
        _folder.Write("b/.objects/A/.data/Two/Text/.content", "three");
        Assert.Equal("- Changed Element 'Button'\n  - Two/Text: 'two' -> 'three'", await ChangesAsync());
    }

    // Only a text is an ID, a name or a type, and an element of the same name in another namespace is no picture.
    [Fact]
    public void ValuesThatNobodyExpectsStayVisible()
    {
        const string metadata = """{ "Name": "1", "Type": "2", "Id": "3", "Updated": "4" }""",
            target = """<Target xmlns="http://schemas.uipath.com/workflow/activities/uix" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Target.Data><Anchor x:Key="Target" Selector="a"><imageRef attrName="InformativeScreenshot" xmlns="">1.png</imageRef></Anchor></Target.Data></Target>""";
        Assert.Equal(0, Changes(metadata, metadata.Replace("\"4\"", "5"), target, target.Replace("1.png", "2.png")));
        string other = target.Replace("xmlns=\"\"", "xmlns=\"urn:contoso\"");
        Assert.Equal(1, Changes(metadata, metadata, target, other));
        Assert.Equal(1, Changes(metadata, metadata, other, other.Replace("1.png", "2.png")));
        foreach (var (name, number) in new[] { ("Name", "1"), ("Type", "2"), ("Id", "3") })
        {
            string[] texts = [.. new[] { $"\"{number}\"", number, $"[\"{number}\"]", "null", "\"\"" }.Select(value => metadata.Replace($"\"{name}\": \"{number}\"", $"\"{name}\": {value}")), metadata.Replace($"\"{name}\": \"{number}\", ", "")];
            Assert.Equal(6, texts.Distinct().Count());
            Assert.All(texts, before => Assert.All(texts, after => Assert.Equal(before == after, Changes(before, after, target, target) == 0)));
        }

        static int Changes(string before, string after, string oldTarget, string newTarget) => ObjectRepository.Compare(Read(before, oldTarget), Read(after, newTarget)).Count;
        static List<RepositoryObject> Read(string metadata, string target) => ObjectRepository.Read(new Dictionary<string, string> { ["A/.metadata"] = metadata, ["A/.data/Target/.content"] = target });
    }

    [Fact]
    public void EveryChangeOfTheRepositoryIsReported()
    {
        const string metadata = "{ \"Name\": \"0\", \"Type\": \"1\", \"Id\": \"2\", \"Description\": \"d\", \"Tags\": [\"t\"] }";
        static string Target(string type, string text) => $"""<{type} xmlns="http://schemas.uipath.com/workflow/activities/uix" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Version="1"><{type}.Data><Anchor x:Key="Target" Selector="{text}"><Rule Name="a" /><Rule Name="b" /></Anchor><Anchor x:Key="Other" /></{type}.Data></{type}>""";
        var files = new Dictionary<string, string>();
        // Shop/2 is a copy of Shop/1, and Shop/3 differs from both only by its content.
        foreach (var (folder, id) in new[] { ("Shop", "a"), ("Shop/1", "b"), ("Shop/2", "b"), ("Shop/3", "b"), ("Bank", "c"), ("Bank/1", "d") })
        {
            files[folder + "/.metadata"] = metadata.Replace("0", "N" + id).Replace("1", folder.Contains('/') ? "Element" : "App").Replace("2", id);
            if (folder.Contains('/')) files[folder + "/.data/Target/.content"] = Target("Target", folder == "Shop/3" ? "3" : id);
        }
        files["Bank/1/.data/Name/.content"] = "Plain text";
        var before = ObjectRepository.Read(files);
        var hidden = new List<string>();
        int count = 0;

        foreach (string path in files.Keys)
        {
            string text = files[path];
            Check(path + " removed", copy => copy.Remove(path));
            foreach (string part in new[] { "\"Nb", "\"Nd", "Element", "App", "\"b\"", "\"d\"", "\"t\"", "[\"t\"]", "Description", "Selector", "=\"b\"", "=\"3\"", "Version=\"1\"", "Rule Name=\"a\"", "x:Key=\"Target\"", "x:Key=\"Other\"", "<Rule Name=\"a\" />", "Plain" })
                if (text.Contains(part)) Check($"{path} {part}", copy => copy[path] = text.Replace(part, part switch { "[\"t\"]" => "\"t\"", "<Rule Name=\"a\" />" => "", _ => part.Insert(part.LastIndexOfAny([.. "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"]), "X") }));
            if (!text.StartsWith("<Target ")) continue;
            Check(path + " another type", copy => copy[path] = text.Replace("<Target", "<Other").Replace("</Target", "</Other"));
            // The same name in another library.
            Check(path + " another namespace", copy => copy[path] = text.Replace("<Target ", "<t:Target xmlns:t=\"clr-namespace:Contoso;assembly=Contoso\" ").Replace("<Target.Data>", "<t:Target.Data>").Replace("</Target", "</t:Target"));
        }
        foreach (string folder in new[] { "Shop/1", "Shop/2", "Shop/3", "Bank/1", "Shop" })
        {
            Check(folder + " removed", copy => Move(copy, folder, null));
            foreach (string target in new[] { "Bank/9", "Shop/9", "Bank/1/9", "9" })
            {
                Check($"{folder} copied to {target}", copy => Move(copy, folder, target, keep: true));
                // The name of a folder has no meaning, only its place.
                if (folder.LastIndexOf('/') < 0 && target == "9" || folder.Contains('/') && target.LastIndexOf('/') == folder.LastIndexOf('/') && target[..4] == folder[..4]) continue;
                Check($"{folder} moved to {target}", copy => Move(copy, folder, target));
            }
        }
        Assert.Empty(hidden);
        Assert.InRange(count, 80, 500);
        var renamed = new Dictionary<string, string>(files);
        Move(renamed, "Shop", "Store");
        Move(renamed, "Bank/1", "Bank/7");
        Assert.Empty(ObjectRepository.Compare(before, ObjectRepository.Read(renamed)));

        void Check(string name, Action<Dictionary<string, string>> change)
        {
            var copy = new Dictionary<string, string>(files);
            change(copy);
            var after = ObjectRepository.Read(copy);
            if (ObjectRepository.Compare(before, after).Count == 0 || ObjectRepository.Compare(after, before).Count == 0) hidden.Add(name);
            count++;
        }
        static void Move(Dictionary<string, string> files, string folder, string? target, bool keep = false)
        {
            foreach (string path in files.Keys.Where(path => path.StartsWith(folder + "/", StringComparison.Ordinal)).ToArray())
            {
                if (target != null) files[target + path[folder.Length..]] = files[path];
                if (!keep) files.Remove(path);
            }
        }
    }

    [Fact]
    public async Task ANewPictureOrDateIsNoChangeAndANewSelectorIsOne()
    {
        Add("a", "A", "1", "Button", "Element");
        Add("b", "A", "1", "Button", "Element", updated: "2026-02-02");
        Target("a", "A", "&lt;webctrl id='a' /&gt;", "1");
        Target("b", "A", "&lt;webctrl id='a' /&gt;", "2");
        Assert.Contains("1 other file differs only in layout", await CompareAsync(0));
        Target("b", "A", "&lt;webctrl id='b' /&gt;", "2");
        Assert.Contains("TargetAnchorable.FullSelectorArgument: '<webctrl id='a' />' -> '<webctrl id='b' />'", await CompareAsync(1));
        _folder.Write("b/.objects/A/.data/ObjectSelectionName/.content", "Post button");
        Assert.Contains("ObjectSelectionName: (not set) -> 'Post button'", await CompareAsync(1));
    }

    [Fact]
    public async Task TheTypeOfADescriptorIsReportedIfItSaysMoreThanItsName()
    {
        foreach (string version in new[] { "a", "b" })
        {
            Add(version, "A", "1", "Button", "Element");
            Target(version, "A", "&lt;webctrl /&gt;", "1");
        }
        string path = Path.Combine(_folder.Root, "b", ".objects", "A", ".data", "ObjectRepositoryTargetData", ".content");
        File.WriteAllText(path, File.ReadAllText(path).Replace("xmlns=\"http://schemas.uipath.com/workflow/activities/uix\"", "xmlns=\"clr-namespace:Contoso;assembly=Contoso\""));
        Assert.Contains("  - ObjectRepositoryTargetData type: '{http://schemas.uipath.com/workflow/activities/uix}ObjectRepositoryTargetData' -> '{clr-namespace:Contoso;assembly=Contoso}ObjectRepositoryTargetData'", await ChangesAsync());
        // The type of a new descriptor repeats its name.
        Directory.Delete(Path.Combine(_folder.Root, "a", ".objects", "A", ".data"), recursive: true);
        Target("b", "A", "&lt;webctrl /&gt;", "1");
        Assert.Equal("- Changed Element 'Button'\n  - TargetAnchorable.FullSelectorArgument: (not set) -> '<webctrl />'", await ChangesAsync());
        File.WriteAllText(path, File.ReadAllText(path).Replace("ObjectRepositoryTargetData", "Other"));
        Assert.Contains("\n  - ObjectRepositoryTargetData type: (not set) -> 'Other'", await ChangesAsync());
    }

    [Fact]
    public async Task ANewRepositoryListsItsObjectsAndARemovedOneCountsThem()
    {
        Directory.CreateDirectory(Path.Combine(_folder.Root, "a"));
        Add("b", "A", "1", "Shop", "App");
        Assert.Contains(".objects added, 1 object\n- Added App 'Shop'", await CompareAsync(1));
        string removed = await DiffAsync(1, Path.Combine(_folder.Root, "b"), Path.Combine(_folder.Root, "a"));
        Assert.Contains(".objects removed, 1 object\n", removed);
    }

    public void Dispose() => _folder.Dispose();
}
