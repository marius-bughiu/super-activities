using System.Text;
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
