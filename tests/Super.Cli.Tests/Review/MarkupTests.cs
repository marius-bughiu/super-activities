using Super.Cli.Review;
using Super.Cli.Xaml;
using Xunit;

namespace Super.Cli.Tests.Review;

/// <summary>Markup in attributes, such as {x:Type ui:Order}. The results are the ones of the XAML reader that UiPath's workflow runtime uses.</summary>
public sealed class MarkupTests
{
    // Two prefixes for each namespace.
    private const string Header = """
        <Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:ui="clr-namespace:Contoso;assembly=Contoso" xmlns:u2="clr-namespace:Contoso;assembly=Contoso"
          xmlns:other="clr-namespace:Contoso;assembly=Other" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:q="http://schemas.microsoft.com/winfx/2006/xaml">
        """;

    [Theory]
    [InlineData("{x:Array Type={x:Type x:String}}", "{q:Array Type={q:Type q:String}}")]
    [InlineData("{x:Array Type={x:Type x:String}}", "{x:Array x:String}")]
    [InlineData("{x:Array Type={x:Type ui:Order}}", "{x:Array {x:Type TypeName=u2:Order}}")]
    [InlineData("{x:Type ui:Order}", "{ q:Type  Type = 'u2:Order' }")]
    [InlineData("{x:Static ui:Level.Info}", "{q:Static Member=u2:Level.Info}")]
    [InlineData("{ui:Text Key=Title, Kind={x:Type ui:Order}}", "{u2:Text Kind='{q:Type u2:Order}',Key=\"Title\"}")]
    [InlineData("{ui:Text Key={ui:Text 'it\\'s'}}", "{ui:Text Key='{ui:Text \"it\\'s\"}'}")]
    [InlineData("{ui:Text 'a, b'}", "{ui:Text a\\, b}")]
    [InlineData("{ui:Text {}{0}}", "{ui:Text '{}{0}'}")]
    [InlineData("{ui:Text a{0}}", "{ui:Text \\a\\{0\\}}")]
    [InlineData("{ui:Range(x:Int32) 1, 2}", "{u2:Range(q:Int32) '1' ,2 }")]
    [InlineData("{ui:Text ui:Text.Key=Title}", "{ui:Text u2:Text.Key=Title}")]
    public void TheSameMarkupIsNoChange(string before, string after)
    {
        Assert.Empty(Diff(With(before), With(after)));
        Assert.Empty(Diff(With(after), With(before)));
    }

    [Theory]
    [InlineData("{ui:Text Key=Title}", "{ui:Text Key=Subject}", "Label.Key")]
    [InlineData("{ui:Text Key=Title}", "{ui:Text Name=Title}", "Label.Name", "Label.Key")]
    [InlineData("{ui:Text Title}", "{ui:Text Key=Title}", "Label.Key", "Label.Arguments")]
    [InlineData("{ui:Text Title}", "{other:Text Title}", "Label")]
    [InlineData("{ui:Text Kind={x:Type ui:Order}}", "{ui:Text Kind={x:Type other:Order}}", "Label.Kind")]
    [InlineData("{ui:Text Kind={x:Type ui:Order}}", "{ui:Text Kind={x:Static ui:Order}}", "Label.Kind")]
    [InlineData("{ui:Text Kind=ui:Order}", "{ui:Text Kind=u2:Order}", "Label.Kind")]
    [InlineData("{ui:Range(x:Int32) 1, 2}", "{ui:Range(x:Int32) 2, 1}", "Label.Arguments[0]", "Label.Arguments[1]")]
    [InlineData("{ui:Range(x:Int32) 1, 2}", "{ui:Range(x:Int64) 1, 2}", "Label.TypeArguments")]
    [InlineData("{ui:Text 'a '}", "{ui:Text a}", "Label.Arguments")]
    [InlineData("{ui:Text Key=a}", "{ui:Text Key=a, Key=a}", "Label.Key[1]", "Label.Set twice")]
    [InlineData("{ui:Text Key=a}", "{}{ui:Text Key=a}", "Label", "Label.Key")]
    public void AnotherArgumentIsNamed(string before, string after, params string[] names)
    {
        foreach (var changes in new[] { Diff(With(before), With(after)), Diff(With(after), With(before)) })
            Assert.Equal(names.Order(), Assert.Single(changes).Properties.Select(property => property.Name).Order());
    }

    // No reader of XAML accepts these. A robot does not load the file, so it must not look like the one with the right braces.
    [Theory]
    [InlineData("{ui:Text Key=Title} ")]
    [InlineData("{ui:Text Key=Title}}")]
    [InlineData("{ui:Text Key=Title")]
    [InlineData("{ui:Text Key='Title}")]
    [InlineData("{ui:Text Key=Title, }")]
    [InlineData("{ui:Text Key=}")]
    [InlineData("{ui:Text Key==Title}")]
    [InlineData("{ui:Text ,Key=Title}")]
    [InlineData("{ui:Text Key=Title Name=a}")]
    [InlineData("{ui:Text \\Key=Title}")]
    [InlineData("{ui:Text {}Key=Title}")]
    [InlineData("{ui:Text 'Key'=Title}")]
    [InlineData("{ui:Text 1Key=Title}")]
    [InlineData("{ui:Text missing:Key=Title}")]
    [InlineData("{ui:Text,Key=Title}")]
    [InlineData("{ui:Text&#9;Key=Title}")]
    [InlineData("{ui:Te-xt Key=Title}")]
    [InlineData("{:Text Key=Title}")]
    [InlineData("{missing:Text Key=Title}")]
    [InlineData("{ui:Text(x:Int32 Key=Title}")]
    [InlineData("{ui:Text(1) Key=Title}")]
    [InlineData("{ui:Text Key={ui:Text}")]
    [InlineData("{ui:Text Key={ui:}}")]
    [InlineData("{ui:Text Key='{ui:Text}}'}")]
    [InlineData("{}")]
    [InlineData("{")]
    public void BracesThatNoReaderAcceptsAreComparedAsTheyAre(string text)
    {
        const string right = "{ui:Text Key=Title}";
        var change = Assert.Single(Assert.Single(Diff(With(right), With(text))).Properties, property => property.Name == "Label");
        var value = Assert.IsType<XamlText>(change.After);
        if (text != "{}") Assert.Equal((TextKind.Markup, text.Replace("&#9;", "\t")), (value.Kind, value.Text));
        Assert.NotEmpty(Diff(With(text), With(right)));
        Assert.Empty(Diff(With(text), With(text)));
        // A type in it can belong to another library.
        if (text.Contains("ui:Text")) Assert.NotEmpty(Diff(With(text), With(text).Replace("xmlns:ui=\"clr-namespace:Contoso;", "xmlns:ui=\"clr-namespace:Fabrikam;")));
    }

    [Fact]
    public void MarkupHoldsReferences()
    {
        static string Settings(string first, string second, string used) => Header + $$"""
            <Sequence><ui:Custom DisplayName="Custom" Filter="{ui:Only Settings={x:Reference {{used}}}, Name=Shared}" /><ui:Settings x:Name="{{first}}" Folder="In" /><ui:Settings x:Name="{{second}}" Folder="Out" /></Sequence></Activity>
            """;
        Assert.Empty(Diff(Settings("a", "b", "a"), Settings("c", "d", "c")));
        // The markup has the same text, and it leads to the other object.
        Assert.Equal("Filter.Settings", Assert.Single(Assert.Single(Diff(Settings("a", "b", "a"), Settings("b", "a", "a"))).Properties).Name);
        Assert.Equal("Filter.Settings", Assert.Single(Assert.Single(Diff(Settings("a", "b", "a"), Settings("a", "b", "b"))).Properties).Name);
        // Brackets belong to the name here.
        Assert.NotEmpty(Diff(Settings("a", "b", "a"), Settings("a", "b", "[a]")));
    }

    [Fact]
    public void MarkupCanHaveALabel()
    {
        static string With(string label) => Header + $$"""<Sequence><ui:Custom DisplayName="Custom" Label="{ui:Text Title, x:Name={{label}}}" /><WriteLine x:Name="b" /></Sequence></Activity>""";
        Assert.Empty(Diff(With("a"), With("c")));
        Assert.Equal("x:Name of another object", Assert.Single(Assert.Single(Diff(With("a"), With("b"))).Properties).Name);
    }

    // The property of a standard activity can hold another activity, but not in braces.
    [Fact]
    public void MarkupIsNoActivity()
    {
        static string With(string text) => Header + $"""<Sequence><WriteLine Text="{text}" /></Sequence></Activity>""";
        var tree = WorkflowTree.Parse(With("{ui:Text DisplayName=Title}"));
        Assert.Equal(["Sequence", "WriteLine"], tree.Nodes.Select(node => node.Type));
        Assert.Contains(" Text.DisplayName=Title\n", new Digest([], [new("Main.xaml", tree, null)]).Write(4000));
        var change = Assert.Single(Diff(With("a"), With("{ui:Text Key=Title}")));
        Assert.Equal((ChangeKind.Changed, "WriteLine"), (change.Kind, change.Type));
        Assert.Equal(["Text", "Text.Key"], change.Properties.Select(property => property.Name));
        // The loader looks for TextExtension first here, and for an element it looks for Text first.
        Assert.NotEmpty(Diff(With("{ui:Text}"), Header + "<Sequence><WriteLine><WriteLine.Text><ui:Text /></WriteLine.Text></WriteLine></Sequence></Activity>"));
    }

    [Fact]
    public void LimitsStopHostileMarkup()
    {
        // Each level takes a part of the stack.
        static string Nested(int levels) => string.Concat(Enumerable.Repeat("{ui:Text Key=", levels)) + "a" + new string('}', levels);
        Assert.Equal("Label.Key", Assert.Single(Assert.Single(Diff(With(Nested(1)), With(Nested(1).Replace("=a", "=b")))).Properties).Name);
        Assert.NotNull(MarkupExtension.Parse(Nested(32), 100));
        Assert.Null(MarkupExtension.Parse(Nested(33), 100));
        Assert.Equal("Label", Assert.Single(Assert.Single(Diff(With(Nested(33)), With(Nested(33).Replace("=a", "=b")))).Properties).Name);

        // Every value takes memory, also a very short one.
        string many = "{ui:Text " + string.Join(',', Enumerable.Repeat("1", 50_000)) + "}";
        Assert.Empty(Diff(With(many), With(many)));
        string two = With(many).Replace("</Sequence>", $"<ui:Custom Label=\"{many}\" /></Sequence>");
        Assert.Contains("100,000 values", Assert.Throws<InvalidDataException>(() => WorkflowTree.Parse(two)).Message);
        string inner = "{ui:Text '" + string.Concat(Enumerable.Repeat("{", 100_001)) + "'}";
        Assert.Equal(TextKind.Markup, Assert.IsType<XamlText>(WorkflowTree.Parse(With(inner)).Nodes[1].Properties[0].Items[0]).Kind);
        Assert.Throws<InvalidDataException>(() => MarkupExtension.Parse("{ui:Text {ui:Text}, '{ui:Text 1, 2}'}", 5));
        Assert.Equal(6, MarkupExtension.Parse("{ui:Text {ui:Text}, '{ui:Text 1, 2}'}", 6)?.Values);
    }

    private static string With(string label) => Header + $"""<Sequence><ui:Custom DisplayName="Custom" Label="{label.Replace("\"", "&quot;")}" /></Sequence></Activity>""";
    private static List<ItemChange> Diff(string before, string after) => WorkflowDiff.Compare(WorkflowTree.Parse(before), WorkflowTree.Parse(after));
}
