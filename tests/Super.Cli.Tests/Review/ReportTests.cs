using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Cli.Review;
using Super.Cli.Xaml;
using Xunit;
using static Super.Cli.Tests.Review.ReviewFixture;

namespace Super.Cli.Tests.Review;

/// <summary>What a reader sees. The text of a workflow can come from somebody else.</summary>
public sealed class ReportTests : IDisposable
{
    private const string Hostile = "a\u001b[31m\u202E`x`` <img src=x onerror=1> [l](https://example.invalid) ![i](http://example.invalid/p) @octocat #1 | ~~~ \n## Title\n\u2028- [x] $a$ <!-- super-diff --> \u200B";
    private readonly ReviewFixture _folder = new();

    private static string Workflow(string content, string attributes = "") =>
        $"""<Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:s="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" {attributes}>{content}</Activity>""";
    // XML cannot hold the escape character.
    private static string Xml(string text) => string.Concat(text.Where(c => c != '\u001b').Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : $"&#{(int)c};"));

    [Fact]
    public async Task HostileTextStaysInsideACodeSpan()
    {
        string text = Xml(Hostile);
        _folder.Write("a/Main.xaml", Workflow("<Sequence DisplayName=\"Root\" />"));
        _folder.Write("b/Main.xaml", Workflow($"""
            <x:Members><x:Property Name="{text}" Type="{text}" /></x:Members>
            <Sequence DisplayName="Root" s:Annotation.AnnotationText="{text}"><Sequence.Variables><Variable x:TypeArguments="{text}" Name="{text}" Default="{text}" /></Sequence.Variables>
            <Sequence DisplayName="{text}" s:WorkflowViewState.IdRef="{text}"><WriteLine x:Key="{text}" DisplayName="{text}" Text="[{text}]" /></Sequence></Sequence>
            """));
        string key = JsonEncodedText.Encode(Hostile).ToString();
        _folder.Write("a/project.json", "{}");
        _folder.Write("b/project.json", $$"""{ "{{key}}": "{{key}}", "dependencies": { "{{key}}": "{{key}}" } }""");
        _folder.Write("b/.objects/A/.metadata", $$"""{ "Name": "{{key}}", "Type": "{{key}}", "Id": "1", "{{key}}": "{{key}}" }""");
        _folder.Write("b/.objects/A/B/.metadata", $$"""{ "Name": "{{key}}", "Type": "{{key}}", "Id": "2" }""");
        if (!OperatingSystem.IsWindows()) _folder.Write("b/@octocat `#1` <b>/New\u001b.xaml", Workflow("<Sequence />"));

        string markdown = await DiffAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"), "--format", "markdown");
        AssertPlain(markdown);
        // A code span starts with a run of backticks and ends with the next run of the same length.
        string outside = Regex.Replace(markdown, "(?<!`)(`+)(?!`)(.+?)(?<!`)\\1(?!`)", "");
        Assert.DoesNotContain("`", outside);
        Assert.Matches(@"\A[\w \n#*.,>():\u2192-]*\z", outside);
        Assert.DoesNotMatch(@"(?m)^#{1,3} (?!Workflow changes)|#\d|@", outside);
        Assert.All(markdown.Split('\n'), line => Assert.Matches(@"\A(?:#{3,4} .*|(?:  )?- .*|[^#\s-].*)?\z", line));
        // GitHub turns a dollar sign next to a code span into a formula.
        Assert.DoesNotContain("$`", outside);

        string terminal = await DiffAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"));
        AssertPlain(terminal);
        AssertPlain(await DigestAsync(0, Path.Combine(_folder.Root, "b")));
        await JsonAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"));

        static void AssertPlain(string report)
        {
            Assert.Contains("\\u{202E}", report);
            Assert.DoesNotContain(report, c => char.IsControl(c) && c != '\n' || c is '\u202E' or '\u2028' or '\u200B');
            // A line break of the workflow is a sign, so nobody can add a line to the report.
            Assert.DoesNotContain("\n## Title", report);
        }
    }

    [Theory]
    [InlineData("", "`  `")]
    [InlineData("a", "`a`")]
    [InlineData("`", "`` ` ``")]
    [InlineData("a``b`", "``` a``b` ```")]
    [InlineData(" a ", "`  a  `")]
    [InlineData("a\r\n\tb", "`a\\u{D}\u21B5\\u{9}b`")]
    public void ACodeSpanCannotEndEarly(string text, string expected) => Assert.Equal(expected, SafeText.CodeSpan(text));

    // Each value has the shape of a secret and is made up here.
    [Fact]
    public async Task SecretsAreHiddenInEveryRenderer()
    {
        string aws = "AKIA" + "QYLPMN5HHHFPZAM2", password = "Kx7" + "!rainy-Tulip", token = "ghp_" + "9aB3dE5fG7hJ9kL1mN3pQ5rS7tU9vW1xY3zA";
        string[] secrets = [aws, password, token];
        static string Assign(string to, string value) => $"""<Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="x:String">[{to}]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">{value}</InArgument></Assign.Value></Assign>""";
        _folder.Write("a/Main.xaml", Workflow($"""<Sequence DisplayName="Root">{Assign("password", password)}<WriteLine DisplayName="W" Text="{aws}" /></Sequence>"""));
        _folder.Write("b/Main.xaml", Workflow($"""
            <x:Members><x:Property Name="in_Password" Type="InArgument(x:String)" /></x:Members>
            <Sequence DisplayName="Root" s:Annotation.AnnotationText="Use {token}"><Sequence.Variables><Variable x:TypeArguments="x:String" Name="dbPassword" Default="{password}" /></Sequence.Variables>
            {Assign("password", $"[&quot;{password}&quot;]")}<WriteLine DisplayName="W {aws}" Text="[&quot;Bearer &quot; &amp; &quot;{token}&quot;]" />
            <Sequence DisplayName="{token}"><WriteLine Text="password={password};" /></Sequence></Sequence>
            """, $"xmlns:this=\"clr-namespace:\" this:Main.in_Password=\"{password}\""));
        _folder.Write("a/project.json", "{}");
        _folder.Write("b/project.json", $$"""{ "description": "{{token}}", "password": "{{password}}", "dependencies": { "{{aws}}": "{{token}}" } }""");
        _folder.Write("b/.objects/A/.metadata", $$"""{ "Name": "{{token}}", "Type": "App", "Id": "1", "Password": "{{password}}" }""");
        _folder.Write($"b/{token}/New.xaml", Workflow("<Sequence />"));

        string a = Path.Combine(_folder.Root, "a"), b = Path.Combine(_folder.Root, "b");
        var reports = new List<string>
        {
            await DiffAsync(1, a, b), await DiffAsync(1, b, a), await DiffAsync(1, a, b, "--format", "markdown"),
            (await JsonAsync(1, a, b)).ToString(), (await JsonAsync(1, b, a)).ToString(), await DigestAsync(0, a), await DigestAsync(0, b)
        };
        foreach (string report in reports)
        {
            Assert.Contains("hidden", report);
            foreach (string secret in secrets) Assert.DoesNotContain(secret[..12], report);
        }
        // The change itself is still visible.
        Assert.Contains("Value: (hidden: password) -> (hidden: password)", reports[0]);
    }

    // The name of a dependency says what a text in the wrong place is. A version is no secret, whatever the package is called.
    [Fact]
    public async Task TheNameOfADependencyHidesAnythingButAVersion()
    {
        const string secret = "Kx7" + "!rainy-Tulip", vault = "Azure.Security.KeyVault.Secrets";
        static string With(string password, string version) => $$"""{ "dependencies": { "Password": "{{password}}", "{{vault}}": "{{version}}", "Contoso.Token": "{{version}}" } }""";
        _folder.Write("a/project.json", With("[1.0.0]", "[4.6.0]"));
        _folder.Write("b/project.json", With(secret, "4.7.0-beta.1"));
        _folder.Write("c/project.json", With("12345678", "[4.7,5.0)"));
        string a = Path.Combine(_folder.Root, "a"), b = Path.Combine(_folder.Root, "b"), c = Path.Combine(_folder.Root, "c");
        foreach (string report in new[] { await DiffAsync(1, a, b), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), await DigestAsync(0, b) })
        {
            Assert.DoesNotContain(secret, report);
            Assert.Contains("hidden", report);
            Assert.Contains("4.7.0-beta.1", report);
        }
        Assert.Contains("[4.6.0]", await DiffAsync(1, a, b));
        foreach (string report in new[] { await DiffAsync(1, a, c), await DigestAsync(0, c) })
        {
            Assert.DoesNotContain("12345678", report);
            Assert.Contains("[4.7,5.0)", report);
        }
        Assert.DoesNotContain("hidden", await DigestAsync(0, a));

        // Any other setting can also have a list for one text.
        _folder.Write("d/project.json", """{ "login": { "password": ["Kx7", "!q4"], "users": ["bob", "alice"] } }""");
        _folder.Write("e/project.json", """{ "login": { "password": ["Kx7", "?r5"], "users": ["bob", "eve"] } }""");
        string list = await DiffAsync(1, Path.Combine(_folder.Root, "d"), Path.Combine(_folder.Root, "e"));
        Assert.DoesNotContain("r5", list);
        Assert.Contains("hidden", list);
        Assert.Contains("'alice' -> 'eve'", list);
    }

    // Anybody can write a file in which an identifier is a secret. Names of types, members, keys and objects come from the file too.
    [Fact]
    public async Task ASecretInTheNameOfATypeIsHidden()
    {
        string aws = "AKIA" + "QYLPMN5HHHFPZAM2", token = "ghp_" + "9aB3dE5fG7hJ9kL1mN3pQ5rS7tU9vW1xY3zA";
        foreach (string secret in new[] { aws, token })
        {
            _folder.Write("a/Main.xaml", File("""<Sequence DisplayName="Root"><ui:Custom DisplayName="C" Kind="{x:Type ui:Order}" /></Sequence>"""));
            string[] parts =
            [
                $"""<ui:Custom DisplayName="C" Kind="{Braces($"x:Type ui:{secret}")}" />""",
                $"""<ui:Custom DisplayName="C" Kind="{Braces($"x:Static ui:Level.{secret}")}" />""",
                $"""<ui:Custom DisplayName="C" Kind="ui:{secret}" />""",
                $"""<ui:Custom DisplayName="C" x:TypeArguments="ui:{secret}" Kind="{Braces("x:Type ui:Order")}" />""",
                $"""<ui:Custom DisplayName="C" Kind="{Braces($"ui:{secret} a")}" />""",
                $"""<ui:Custom DisplayName="C"><ui:Custom.Kind><ui:{secret} Value="1" /></ui:Custom.Kind></ui:Custom>""",
                $"""<ui:Custom DisplayName="C"><ui:Custom.Map><x:String x:Key="{secret}">1</x:String></ui:Custom.Map></ui:Custom>""",
                $"""<ui:Custom DisplayName="C"><ui:Custom.Code><VisualBasicValue x:TypeArguments="ui:{secret}" ExpressionText="1" /></ui:Custom.Code></ui:Custom>""",
                $"""<ui:Custom DisplayName="C" {secret}="1" />""",
                $"""<ui:{secret} />""",
                $"""<ui:{secret} DisplayName="C" />""",
                $"""<Sequence><Sequence.Variables><Variable x:TypeArguments="ui:{secret}" Name="v" /></Sequence.Variables></Sequence>""",
                $"""<ui:Custom DisplayName="C"><ui:Custom.One><x:Reference>{secret}</x:Reference></ui:Custom.One></ui:Custom>""",
                $"""<ui:Custom DisplayName="C"><ui:Custom.One><ui:Settings x:Name="{secret}" /></ui:Custom.One><ui:Custom.Two><x:Reference>{secret}</x:Reference></ui:Custom.Two></ui:Custom>"""
            ];
            foreach (string part in parts)
            {
                _folder.Write("b/Main.xaml", File($"""<Sequence DisplayName="Root">{part}</Sequence>"""));
                await CheckAsync(part, secret);
            }
            _folder.Write("b/Main.xaml", File($"""<x:Members><x:Property Name="in_Order" Type="InArgument(ui:{secret})" /></x:Members><Sequence DisplayName="Root" />"""));
            await CheckAsync("argument", secret);
            _folder.Write("b/Main.xaml", File("<Sequence />", $"xmlns:o=\"clr-namespace:Orders;assembly={secret}\"").Replace("<Sequence />", """<Sequence DisplayName="Root"><o:Custom DisplayName="C" Kind="o:Order" /></Sequence>"""));
            await CheckAsync("assembly", secret, digest: false);
            foreach (string part in new[] { "Type", "Id", "Description", "Name" })
            {
                _folder.Write("b/.objects/A/.metadata", $$"""{ "{{part}}": "{{secret}}" }""");
                await CheckAsync("object " + part, secret, digest: false);
            }
            foreach (string kind in new[] { "Data", secret })
            {
                _folder.Write($"b/.objects/A/.data/{kind}/.content", $"<{secret} xmlns=\"ui\" />");
                await CheckAsync("descriptor " + kind, secret, digest: false);
            }
            Directory.Delete(Path.Combine(_folder.Root, "b", ".objects"), recursive: true);
        }

        static string File(string content, string attributes = "") => Workflow(content, "xmlns:ui=\"http://schemas.uipath.com/workflow/activities\" " + attributes);
        static string Braces(string text) => "{" + text + "}";
        async Task CheckAsync(string name, string secret, bool digest = true)
        {
            string a = Path.Combine(_folder.Root, "a"), b = Path.Combine(_folder.Root, "b");
            string[] reports = [await DiffAsync(1, a, b), await DiffAsync(1, b, a), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), (await JsonAsync(1, b, a)).ToString()];
            if (digest) reports = [.. reports, await DigestAsync(0, Path.Combine(b, "Main.xaml"))];
            foreach (string report in reports) Assert.False(report.Contains(secret[..12]), $"{name}\n{report}");
        }
    }

    // Names of types from UiPath packages and from .NET. A report without them would say nothing.
    [Theory]
    [InlineData("IEnumerable(Dictionary(String, Object))")]
    [InlineData("OutArgument(SecureString) with CSharpValue(PasswordCredential)")]
    [InlineData("{clr-namespace:UiPath.Core.Activities;assembly=UiPath.System.Activities}GetRobotCredential")]
    [InlineData("{http://schemas.uipath.com/workflow/activities}OrchestratorAPIHttpMethods.GET")]
    [InlineData("SAPSelectMenuItemClassicWindowsX")]
    public void TheNameOfATypeStaysVisible(string name) => Assert.Null(SafeText.Secret(new("Password", null, null), new XamlText(TextKind.Type, name)));

    // One edit can change what a value is assigned to and the value. The old value must stay hidden then.
    [Theory]
    [InlineData("password", "Kx7!rainy-Tulip", "userName", "bob-the-builder")]
    [InlineData("userName", "bob-the-builder", "password", "Kx7!rainy-Tulip")]
    [InlineData("password", "[&quot;Kx7!rainy-Tulip&quot;]", "userName", "[&quot;bob-the-builder&quot;]")]
    [InlineData("userName", "[&quot;bob&quot; &amp; suffix]", "password", "[&quot;Kx7!rainy-Tulip&quot; &amp; suffix]")]
    public async Task ASecretStaysHiddenWhenItsTargetChanges(string oldTarget, string oldValue, string newTarget, string newValue)
    {
        static string Assign(string to, string value) => Workflow($"""
            <Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="x:String">[{to}]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">{value}</InArgument></Assign.Value></Assign>
            """);
        // Multiple Assign keeps each pair in an object of its own.
        static string Many(string to, string value) => Workflow($"""
            <ui:MultipleAssign xmlns:ui="http://schemas.uipath.com/workflow/activities" DisplayName="Set"><ui:MultipleAssign.AssignOperations><ui:AssignOperation>
            <ui:AssignOperation.To><OutArgument x:TypeArguments="x:String">[{to}]</OutArgument></ui:AssignOperation.To><ui:AssignOperation.Value><InArgument x:TypeArguments="x:String">{value}</InArgument></ui:AssignOperation.Value>
            </ui:AssignOperation></ui:MultipleAssign.AssignOperations></ui:MultipleAssign>
            """);
        foreach (var write in new Func<string, string, string>[] { Assign, Many })
        {
            string a = _folder.Write("a/Main.xaml", write(oldTarget, oldValue)), b = _folder.Write("b/Main.xaml", write(newTarget, newValue));
            foreach (string report in new[] { await DiffAsync(1, a, b), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString() })
            {
                Assert.Contains("hidden", report);
                Assert.Contains("userName", report);
                Assert.DoesNotContain("Tulip", report);
            }
        }
    }

    // Studio writes a target as an expression. Other tools write objects, and a serializer defines a variable where it meets it first.
    [Theory]
    [InlineData("""<VariableReference x:TypeArguments="x:String" Variable="{x:Reference One}" />""")]
    [InlineData("""<VariableReference x:TypeArguments="x:String"><VariableReference.Variable><Variable x:TypeArguments="x:String" Name="dbPassword" /></VariableReference.Variable></VariableReference>""")]
    [InlineData("""<ArgumentReference x:TypeArguments="x:String" ArgumentName="in_Password" />""")]
    [InlineData("""<PropertyReference x:TypeArguments="x:String, x:Object" PropertyName="Password" Operand="[settings]" />""")]
    [InlineData("""<ui:SettingReference Path="{x:Reference password}" />""")]
    [InlineData("""<ui:SettingReference><ui:Setting x:Name="password" /></ui:SettingReference>""")]
    public async Task ASecretStaysHiddenWhenItsTargetIsAnObject(string target)
    {
        foreach (string value in new[] { "{0}", "[&quot;{0}&quot;]", "[&quot;{0}&quot; &amp; suffix]", """<CSharpValue x:TypeArguments="x:String">"{0}" + suffix</CSharpValue>""", """<Literal x:TypeArguments="x:String" Value="{0}" />""", """<Add x:TypeArguments="x:String, x:String, x:String" Left="{0}" Right="{0}" />""", """<ui:Decoded><ui:Text Content="{0}" /></ui:Decoded>""", """<ui:Text CodeName="{0}" />""" })
            await HiddenAsync(value, text => $"""<Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="x:String">{target}</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">{text}</InArgument></Assign.Value></Assign>""");
    }

    // The value of an argument with such a name can be an object or an activity too.
    [Theory]
    [InlineData("""<ui:Login DisplayName="Set"><ui:Login.Password><InArgument x:TypeArguments="x:String">{0}</InArgument></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login DisplayName="Set"><ui:Login.Password>{0}</ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Invoke DisplayName="Set"><ui:Invoke.Arguments><InArgument x:TypeArguments="x:String" x:Key="in_Password">{0}</InArgument></ui:Invoke.Arguments></ui:Invoke>""")]
    [InlineData("""<ui:Invoke DisplayName="Set"><ui:Invoke.Options><ui:Options><ui:Options.Password>{0}</ui:Options.Password></ui:Options></ui:Invoke.Options></ui:Invoke>""")]
    // Neither a key nor the name of an inner property says that the value is a password.
    [InlineData("""<ui:Login DisplayName="Set"><ui:Login.Password><InArgument x:TypeArguments="x:String" x:Key="first">{0}</InArgument></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login DisplayName="Set"><ui:Login.Password><ui:Entry x:Key="first"><ui:Entry.Content>{0}</ui:Entry.Content></ui:Entry></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login DisplayName="Set"><ui:Login.Password><ui:Entry><ui:Entry.Content>{0}</ui:Entry.Content></ui:Entry><ui:Entry /></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login DisplayName="Set"><ui:Login.Password><ui:Entry><ui:Entry.Items><ui:Item x:Key="1" /><ui:Item x:Key="2"><ui:Item.Content>{0}</ui:Item.Content></ui:Item></ui:Entry.Items></ui:Entry></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login DisplayName="Set"><ui:Login.Password><l:List x:TypeArguments="x:Object" xmlns:l="clr-namespace:System.Collections.Generic;assembly=mscorlib"><l:List.Rest>{0}</l:List.Rest></l:List></ui:Login.Password></ui:Login>""")]
    public async Task ASecretStaysHiddenInsideTheValueOfAnArgument(string activity)
    {
        foreach (string value in new[] { "[prefix &amp; &quot;{0}&quot;]", """<Add x:TypeArguments="x:String, x:String, x:String" Left="{0}" Right="{0}" />""", """<ui:Text Content="{0}" />""" })
            await HiddenAsync(value, text => activity.Replace("{0}", text));
    }

    // Each part is too short for a credential. The Assign writes all of them to its target.
    [Theory]
    [InlineData("""[&quot;Kx7&quot; &amp; &quot;!q4&quot; &amp; &quot;Lz8&quot;]""")]
    [InlineData("""<CSharpValue x:TypeArguments="x:String">"Kx7" + "!q4" + "Lz8"</CSharpValue>""")]
    public async Task ASecretInShortPartsIsHidden(string value)
    {
        string File(string name, string text) => _folder.Write(name, Workflow($"""
            <Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="x:String">[password]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">{text}</InArgument></Assign.Value></Assign>
            """));
        string a = File("a.xaml", value), b = File("b.xaml", value.Replace("!q4", "?r5"));
        foreach (string report in new[] { await DiffAsync(1, a, b), await DiffAsync(1, b, a, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), await DigestAsync(0, a) })
        {
            Assert.Contains("hidden", report);
            foreach (string part in new[] { "Kx7", "!q4", "?r5", "Lz8" }) Assert.DoesNotContain(part, report);
        }
    }

    // The parts can also be separate values, and an edit can change only one of them.
    [Theory]
    [InlineData("""<Assign><Assign.To><OutArgument x:TypeArguments="x:String">[password]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String"><Add x:TypeArguments="x:String, x:String, x:String" Left="Kx7" Right="{0}" /></InArgument></Assign.Value></Assign>""")]
    [InlineData("""<InvokeMethod MethodName="Concat"><InvokeMethod.Result><OutArgument x:TypeArguments="x:String">[password]</OutArgument></InvokeMethod.Result><InArgument x:TypeArguments="x:String">Kx7</InArgument><InArgument x:TypeArguments="x:String">[&quot;{0}&quot; &amp; suffix]</InArgument></InvokeMethod>""")]
    [InlineData("""<ui:Login><ui:Login.Password><x:Array Type="x:String"><x:String>Kx7</x:String><x:String>{0}</x:String></x:Array></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login><ui:Login.Password><x:String>Kx7</x:String><x:String>{0}</x:String></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login><ui:Login.Password><x:String x:Key="first">Kx7</x:String><x:String x:Key="second">{0}</x:String></ui:Login.Password></ui:Login>""")]
    [InlineData("""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:Object" Name="password"><Variable.Default><ui:Text First="Kx7" Second="{0}" /></Variable.Default></Variable></Sequence.Variables></Sequence>""")]
    public async Task ASecretInSeveralValuesIsHidden(string activity)
    {
        string File(string name, string part) => _folder.Write(name, Workflow(activity.Replace("{0}", part), "xmlns:ui=\"http://schemas.uipath.com/workflow/activities\""));
        string a = File("a.xaml", "!q4"), b = File("b.xaml", "?r5");
        foreach (string report in new[] { await DiffAsync(1, a, b), await DiffAsync(1, b, a, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), await DigestAsync(0, a), await DigestAsync(0, b) })
        {
            Assert.True(report.Contains("hidden"), report);
            foreach (string part in new[] { "Kx7", "!q4", "?r5" }) Assert.DoesNotContain(part, report);
        }
        // Here the only change is a part that is too short alone, and the report does not show the other one.
        string rest = File("rest.xaml", "");
        foreach (string report in new[] { await DiffAsync(1, a, rest), await DiffAsync(1, rest, a, "--format", "markdown"), (await JsonAsync(1, a, rest)).ToString() })
        {
            Assert.True(report.Contains("hidden"), report);
            Assert.DoesNotContain("!q4", report);
        }
    }

    // Three characters are too short for a credential, also next to the name of a method. The name of the target is no part of it.
    [Theory]
    [InlineData("""<Assign><Assign.To>{target}</Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">S/4</InArgument></Assign.Value></Assign>""", "Value=S/4")]
    [InlineData("""<InvokeMethod MethodName="ReadFromVault"><InvokeMethod.Result>{target}</InvokeMethod.Result><InArgument x:TypeArguments="x:String">S/4</InArgument></InvokeMethod>""", "Parameters=S/4")]
    [InlineData("""<Assign><Assign.To>{target}</Assign.To><Assign.Value><InArgument x:TypeArguments="x:String"><InvokeMethod x:TypeArguments="x:String" MethodName="ReadFromVault"><InArgument x:TypeArguments="x:String">SAP</InArgument></InvokeMethod></InArgument></Assign.Value></Assign>""", "MethodName=ReadFromVault Parameters=SAP")]
    public async Task AShortValueForACredentialStaysVisible(string activity, string expected)
    {
        string file = _folder.Write("Main.xaml", Workflow(activity.Replace("{target}", """<OutArgument x:TypeArguments="x:String">[row("Password")]</OutArgument>""")));
        string digest = await DigestAsync(0, file);
        Assert.Contains(expected, digest);
        Assert.DoesNotContain("hidden", digest);
    }

    private async Task HiddenAsync(string value, Func<string, string> activity)
    {
        const string attributes = "xmlns:ui=\"http://schemas.uipath.com/workflow/activities\"";
        string File(string name, string? secret) => _folder.Write(name, Workflow($"""
            <Sequence DisplayName="Root"><Sequence.Variables><Variable x:TypeArguments="x:String" x:Name="One" Name="password" /></Sequence.Variables>{(secret == null ? "" : activity(value.Replace("{0}", secret)))}</Sequence>
            """, attributes));
        string none = File("none.xaml", null), a = File("a.xaml", "Kx7!rainy-Tulip"), b = File("b.xaml", "Zq4!sunny-Tulip");
        string[] reports = [await DiffAsync(1, a, b), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), await DiffAsync(1, none, a), (await JsonAsync(1, a, none)).ToString(), await DigestAsync(0, a)];
        foreach (string report in reports)
        {
            Assert.True(report.Contains("hidden"), $"{value}\n{report}");
            Assert.False(report.Contains("Tulip"), $"{value}\n{report}");
        }
    }

    [Fact]
    public async Task ATargetHidesNeitherNamesNorTheValuesOfOthers()
    {
        static string With(string method, string value) => Workflow($"""
            <Sequence DisplayName="Root"><Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="x:String"><ArgumentReference x:TypeArguments="x:String" ArgumentName="in_Password" /></OutArgument></Assign.To>
            <Assign.Value><InArgument x:TypeArguments="x:String"><InvokeMethod x:TypeArguments="x:String" MethodName="{method}" /></InArgument></Assign.Value></Assign>
            <Assign DisplayName="Other"><Assign.To><OutArgument x:TypeArguments="x:String"><ArgumentReference x:TypeArguments="x:String" ArgumentName="out_User" /></OutArgument></Assign.To>
            <Assign.Value><InArgument x:TypeArguments="x:String">{value}</InArgument></Assign.Value></Assign></Sequence>
            """);
        string report = await DiffAsync(1, _folder.Write("a.xaml", With("ReadFromVault", "bob-the-builder")), _folder.Write("b.xaml", With("ReadFromFile", "alice-the-builder")));
        Assert.Contains("ReadFromVault", report);
        Assert.Contains("ReadFromFile", report);
        Assert.Contains("alice-the-builder", report);
        Assert.DoesNotContain("hidden", report);
    }

    // Nobody reads a large target for each assignment. The value is hidden then.
    [Fact]
    public async Task ATargetWithTooManyObjectsHidesItsValue()
    {
        static string With(int count, string value) => Workflow($"""
            <Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="x:String"><ui:Many>{string.Concat(Enumerable.Repeat("<ui:One><ui:Two /></ui:One>", count))}</ui:Many></OutArgument></Assign.To>
            <Assign.Value><InArgument x:TypeArguments="x:String">{value}</InArgument></Assign.Value></Assign>
            """, "xmlns:ui=\"http://schemas.uipath.com/workflow/activities\"");
        Assert.Contains("bob-the-builder", await DiffAsync(1, _folder.Write("a.xaml", With(30, "bob-the-builder")), _folder.Write("b.xaml", With(30, "alice-the-builder"))));
        Assert.Contains("Value: (hidden: password) -> (hidden: password)", await DiffAsync(1, _folder.Write("a.xaml", With(60, "bob-the-builder")), _folder.Write("b.xaml", With(60, "alice-the-builder"))));
    }

    // A transition also has a member To. It is the next state and no target.
    [Fact]
    public async Task TheNextStateHidesNothing()
    {
        static string File(string text) => Workflow($"""
            <StateMachine><StateMachine.InitialState><State><State.Transitions><Transition>
              <Transition.Action><WriteLine Text="{text}" /></Transition.Action>
              <Transition.To><State IsFinal="True"><State.Entry>
                <Assign><Assign.To><OutArgument x:TypeArguments="x:String">[password]</OutArgument></Assign.To></Assign>
              </State.Entry></State></Transition.To>
            </Transition></State.Transitions></State></StateMachine.InitialState></StateMachine>
            """);
        string a = _folder.Write("a.xaml", File("The first text")), b = _folder.Write("b.xaml", File("The second text"));
        Assert.Contains("Text: 'The first text' -> 'The second text'", await DiffAsync(1, a, b));
        Assert.Contains("Text=\"The second text\"", await DigestAsync(0, b));
    }

    // The credential is often only a part of the expression. Each language writes a text in several ways.
    [Theory]
    [InlineData("VB", """ "Kx7!rainy-Tulip" & suffix """)]
    [InlineData("VB", """ prefix & "Kx7!rainy-Tulip" """)]
    [InlineData("VB", """ If(test, "Kx7!rainy-Tulip", other) """)]
    [InlineData("VB", """ String.Concat("Kx7!rainy-Tulip", suffix) """)]
    [InlineData("VB", """ "Kx7!rainy-Tulip".Trim() """)]
    [InlineData("VB", """" "say ""Kx7!rainy""" & suffix """")]
    [InlineData("VB", """ $"Kx7!rainy-Tulip{suffix}" """)]
    [InlineData("VB", """ $"{Decode("Kx7!rainy-Tulip")}{suffix}" """)]
    [InlineData("VB", " \u201CKx7!rainy-Tulip\u201D & suffix ")]
    [InlineData("VB", """ "Kx7!rainy-Tulip & suffix """)]
    [InlineData("VB", """ suffix & 20260724 """)]
    [InlineData("VB", """ "Kx7" & "!q4" & "Lz8" """)]
    [InlineData("VB", """ "Kx7" & suffix & "!q4" """)]
    [InlineData("VB", """ "Kx" & 74 & "!" """)]
    [InlineData("VB", """ String.Join("", {"Kx7", suffix, "!q4"}) """)]
    [InlineData("VB", """ If(test, "Kx7", "!q4") """)]
    [InlineData("C#", """ "Kx7!rainy-Tulip" + suffix """)]
    [InlineData("C#", """ test ? "Kx7!rainy-Tulip" : other """)]
    [InlineData("C#", """ "say \"Kx7!rainy\"" + suffix """)]
    [InlineData("C#", """ @"Kx7!rainy-Tulip" """)]
    [InlineData("C#", """ @"Kx7!rainy-Tulip\" + suffix """)]
    [InlineData("C#", """ $"{prefix}Kx7!rainy-Tulip" """)]
    [InlineData("C#", """" """Kx7!rainy-Tulip""" + suffix """")]
    [InlineData("C#", """ "Kx7" + "!q4" + "Lz8" """)]
    [InlineData("C#", """ $"Kx7{suffix}!q4" """)]
    [InlineData("C#", """ new string(new[] { 'K', 'x', '7', '!' }) """)]
    public void ATextInTheExpressionForACredentialIsHidden(string language, string expression)
    {
        Assert.Equal("password", SafeText.Secret(expression, Kind(language), "userName", "password"));
        Assert.Null(SafeText.Secret(expression, Kind(language), "userName"));
    }

    // The expression itself says what the text is.
    [Theory]
    [InlineData("VB", """ "password=" & "Kx7!rainy-Tulip" & suffix """)]
    [InlineData("VB", """ New NetworkCredential("bob", "Kx7!rainy-Tulip" & suffix).SecurePassword """)]
    [InlineData("VB", """ Connect(password:="Kx7!rainy-Tulip") """)]
    [InlineData("VB", """ Connect(password:="Kx7" & suffix & "!q4") """)]
    [InlineData("VB", """ "{ ""password"": ""Kx7!rainy-Tulip"" }" """)]
    [InlineData("C#", """ Connect(password: "Kx7!rainy-Tulip") """)]
    [InlineData("C#", """ "{ \"password\": \"Kx7!rainy-Tulip\" }" """)]
    [InlineData("C#", """ new Login { Password = first ? "Kx7!rainy-Tulip" : other } """)]
    // A call can return one of its texts or build a new one.
    [InlineData("VB", """ "Basic " & Convert.ToBase64String(Encoding.UTF8.GetBytes("bob:Kx7!rainy-Tulip")) """)]
    [InlineData("VB", """ Connect(password:=Tools.Decode("Kx7!rainy-Tulip").Trim) """)]
    // In Visual Basic this can also be the entry of a variable. Nothing here tells them apart.
    [InlineData("VB", """ Connect(password:=Decode("Kx7!rainy-Tulip")) """)]
    [InlineData("VB", """ "Pass" & "word=" & Decode("Kx7!rainy-Tulip") """)]
    [InlineData("VB", """ Connect(password:=Tools.Build("Kx7", suffix, "!q4")) """)]
    [InlineData("VB", """ New NetworkCredential("bob", Tools.Decode("Kx7!rainy-Tulip")) """)]
    [InlineData("VB", """ "https://bob:" & Uri.EscapeDataString("Kx7!rainy-Tulip") & "@example.com" """)]
    [InlineData("VB", """ String.Concat("Server=", host, ";Password=", "Kx7!rainy-Tulip") """)]
    [InlineData("VB", """ String.Format("{0}={1}", "password", "Kx7!rainy-Tulip") """)]
    [InlineData("VB", """ "Login=[X]".Replace("Login", "password").Replace("[X]", "Kx7!rainy-Tulip") """)]
    [InlineData("VB", """ {"-User", user, "-Password", "Kx7!rainy-Tulip"} """)]
    [InlineData("C#", """ Connect(password: Decode("Kx7!rainy-Tulip")) """)]
    [InlineData("C#", """ Connect(password: Decode<string>("Kx7!rainy-Tulip")) """)]
    [InlineData("C#", """ new StringBuilder("Server=").Append(host).Append(";Password=").Append("Kx7!rainy-Tulip") """)]
    public void ACredentialThatTheExpressionNamesIsHidden(string language, string expression) =>
        Assert.EndsWith("password", SafeText.Secret(expression, Kind(language), "Text"));

    // The text in a call can be the name of an entry, a column or an encoding.
    [Theory]
    [InlineData("VB", """ "Basic " & Convert.ToBase64String(Encoding.GetEncoding("ISO-8859-1").GetBytes(Config.Item("User").ToString & ":" & row.Item("Login").ToString)) """)]
    [InlineData("VB", """ "Basic " & Encode(rows(0)("Login").ToString, row.Field(Of String)("Secret name")) """)]
    [InlineData("VB", """ "Bearer " & JObject.Parse(response).SelectToken("access_token").ToString """)]
    [InlineData("VB", """ table.DefaultView.ToTable(False, "User", "Password", "Server") """)]
    [InlineData("VB", """ Connect(server:=Tools.Decode("Kx7!rainy-Tulip"), password:=Tools.Decode(code)) """)]
    [InlineData("C#", """ "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(config["User"] + ":" + row["Login"])) """)]
    [InlineData("C#", """ Connect(password: Decode(code), port: Parse(4821, 10)) """)]
    public void ANameInACallStaysVisible(string language, string expression) => Assert.Null(SafeText.Secret(expression, Kind(language), "Text"));

    [Theory]
    [InlineData("VB", """ Config("DbPassword").ToString """)]
    [InlineData("VB", """ row!Password.ToString.Trim """)]
    [InlineData("VB", """ Config("Db" & "Password").ToString """)]
    [InlineData("VB", """ Split(line, ";")(3).Substring(4, 16) """)]
    [InlineData("C#", """ row["id"].ToString().Substring(10, 20) """)]
    [InlineData("VB", """ in_Password.Length > 8 """)]
    [InlineData("VB", """ "The password is wrong." """)]
    [InlineData("VB", """ prefix & in_Password & suffix """)]
    [InlineData("VB", """ $"{user}-{domain}" """)]
    [InlineData("VB", """ New NetworkCredential("", secure).Password """)]
    [InlineData("C#", """ Config["DbPassword"].ToString() """)]
    [InlineData("C#", """ $"{user}/{domain}" """)]
    [InlineData("C#", """ test ? in_Password : null """)]
    public void AnExpressionThatOnlyNamesASecretStaysVisible(string language, string expression)
    {
        foreach (string name in new[] { "Value", "password" }) Assert.Null(SafeText.Secret(expression, Kind(language), name));
    }

    // Invoke Code has its statements in a plain text.
    [Theory]
    [InlineData(true, "", "Dim password As String = \"Kx7!rainy-Tulip\"")]
    [InlineData(true, "", "Dim user = \"bob\"\r\npassword &= \"Kx7!rainy-Tulip\"\r\n")]
    [InlineData(true, "", "Dim password = \"Kx7\" & suffix & \"!q4\"")]
    [InlineData(true, "Language=\"VBNet\"", "Dim login = New NetworkCredential(\"bob\", \"Kx7!rainy-Tulip\")")]
    [InlineData(true, "Language=\"VBNet\"", "Dim sql = \"DELETE FROM Orders;\r\nSELECT 1;\"\r\nDim password As String = \"Kx7!rainy-Tulip\"")]
    [InlineData(true, "Language=\"VBNet\"", "connection.Open(\"Password=Kx7 rainy Tulip\")")]
    [InlineData(true, "Language=\"CSharp\"", "string user = \"bob\";\r\nstring password = Prefix(user) + \"Kx7!rainy-Tulip\"; // first\r\n")]
    [InlineData(true, "Language=\"CSharp\"", "string text = \"\\\"\";\npassword += \"Kx7!rainy-Tulip\";")]
    [InlineData(false, "", "password = Config(\"DbPassword\").ToString 'the robot's vault\nDim text = \"Kx7!rainy-Tulip\" 'it's a plant")]
    [InlineData(false, "Language=\"CSharp\"", "string password = Config[\"DbPassword\"]; // the robot's vault\nstring text = \"Kx7!rainy-Tulip\";")]
    public async Task TheSourceInInvokeCodeIsReadLikeAnExpression(bool hidden, string language, string code)
    {
        string File(string code) => Workflow($"<ui:InvokeCode DisplayName=\"Run\" {language} Code=\"{System.Security.SecurityElement.Escape(code).Replace("\r", "&#xD;").Replace("\n", "&#xA;")}\" />", "xmlns:ui=\"http://schemas.uipath.com/workflow/activities\"");
        string a = _folder.Write("a.xaml", File("Return")), b = _folder.Write("b.xaml", File(code));
        foreach (string report in new[] { await DiffAsync(1, a, b), await DiffAsync(1, b, a, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), await DigestAsync(0, b) })
        {
            Assert.Equal(hidden, report.Contains("hidden"));
            Assert.Equal(!hidden, report.Contains("Tulip"));
        }
    }

    [Fact]
    public void ALongSourceIsCheckedToItsEnd()
    {
        string many = string.Concat(Enumerable.Repeat("total = total + 1\n", 10_000));
        Assert.Equal("password", SafeText.Secret(many + "password = \"Kx7!rainy-Tulip\"", TextKind.VisualBasic, "Code"));
        Assert.Equal("password", SafeText.Secret(many + "\"Kx7!rainy-Tulip\"", TextKind.VisualBasic, "password"));
        Assert.Null(SafeText.Secret(many + "text = \"Kx7!rainy-Tulip\"", TextKind.VisualBasic, "Code"));
        Assert.Equal("long text", SafeText.Secret(many + many, TextKind.VisualBasic, "Code"));
    }

    private static TextKind Kind(string language) => language == "VB" ? TextKind.VisualBasic : TextKind.CSharp;

    [Theory]
    [InlineData("text")]
    [InlineData("markdown")]
    public async Task ALongReportEndsWithAClearSentence(string format)
    {
        string wide = string.Concat(Enumerable.Repeat("\u202E", 90));
        string Steps(string value) => Workflow($"<Sequence>{string.Concat(Enumerable.Range(0, 400).Select(i => $"<WriteLine DisplayName=\"{i} {wide}\" Text=\"{value}\" />"))}</Sequence>");
        string a = Path.Combine(_folder.Root, "a"), b = Path.Combine(_folder.Root, "b");
        _folder.Write("a/Main.xaml", Steps("1"));
        _folder.Write("b/Main.xaml", Steps("2"));
        for (int i = 0; i < 60; i++) _folder.Write($"b/Broken {i}.xaml", "<");
        foreach (int size in new[] { DiffCommand.MinSize, 20_000, 60_000 })
        {
            string report = await DiffAsync(1, a, b, "--format", format, "--max-size", size.ToString());
            Assert.InRange(Encoding.UTF8.GetByteCount(report), size / 3, size);
            Assert.Matches(@"\n\n\d+ more changes not shown, because the report has a size limit\. Run super diff on your machine to see all\.\n\z", report);
            Assert.Contains("Not compared", report);
        }
        // Without an option only Markdown has a limit. GitHub counts characters, which are never more than the bytes.
        string full = await DiffAsync(1, a, b, "--format", format);
        Assert.Equal(format == "text", Encoding.UTF8.GetByteCount(full) > DiffCommand.DefaultMarkdownSize);
        Assert.Equal(format == "text", !full.Contains("not shown"));
    }

    [Fact]
    public async Task ALongValueShowsTheDifference()
    {
        string text = new string('x', 900);
        string a = _folder.Write("a/Main.xaml", Workflow($"<WriteLine Text=\"{text}OLD{text}\" />")), b = _folder.Write("b/Main.xaml", Workflow($"<WriteLine Text=\"{text}NEW{text}\" />"));
        string report = await DiffAsync(1, a, b);
        Assert.Matches(@"Text: '\.{3}x{50}OLDx+\.{3}' -> '\.{3}x{50}NEWx+\.{3}'", report);
        var json = await JsonAsync(1, a, b);
        Assert.Equal(1803, json.GetProperty("files")[0].GetProperty("changes")[0].GetProperty("properties")[0].GetProperty("after").GetProperty("text").GetString()!.Length);

        string huge = new string('y', 30_000);
        json = await JsonAsync(1, a, _folder.Write("b/Main.xaml", Workflow($"<WriteLine Text=\"{huge}\" />")));
        var value = json.GetProperty("files")[0].GetProperty("changes")[0].GetProperty("properties")[0].GetProperty("after");
        Assert.Equal((20_003, 30_000), (value.GetProperty("text").GetString()!.Length, value.GetProperty("length").GetInt32()));
    }

    // A type, markup and a step can look the same and be something else.
    [Fact]
    public async Task ValuesThatLookTheSameAreToldApart()
    {
        static string Method(string type) => Workflow($"<InvokeMethod MethodName=\"Parse\" TargetType=\"{type}\" />",
            "xmlns:a=\"clr-namespace:System;assembly=mscorlib\" xmlns:b=\"clr-namespace:Contoso;assembly=Contoso\"");
        string a = _folder.Write("a/Main.xaml", Method("a:Version")), b = _folder.Write("b/Main.xaml", Method("b:Version"));
        Assert.Contains("TargetType: '{clr-namespace:System;core}Version' -> '{clr-namespace:Contoso;assembly=Contoso}Version'", await DiffAsync(1, a, b));
        var property = await PropertyAsync(a, b);
        Assert.Equal(["Version {clr-namespace:System;core}Version", "Version {clr-namespace:Contoso;assembly=Contoso}Version"],
            new[] { "before", "after" }.Select(side => $"{property.GetProperty(side).GetProperty("text")} {property.GetProperty(side).GetProperty("canonical")}"));
        // Different names speak for themselves.
        string c = _folder.Write("c/Main.xaml", Method("b:Uri"));
        Assert.Contains("TargetType: 'Version' -> 'Uri'", await DiffAsync(1, a, c));

        // Long names that differ at the end.
        static string Long(string end) => Method("b:Version").Replace("clr-namespace:Contoso", $"clr-namespace:{new string('n', 300)}{end}");
        (a, b) = (_folder.Write("a/Main.xaml", Long("One")), _folder.Write("b/Main.xaml", Long("Two")));
        Assert.Matches(@"TargetType: '\.{3}n{50}One;assembly=Contoso}Version' -> '\.{3}n{50}Two;assembly=Contoso}Version'", await DiffAsync(1, a, b));

        // Two steps with one name.
        static string Flow(int start) => Workflow($"""
            <Flowchart><Flowchart.StartNode><x:Reference>s{start}</x:Reference></Flowchart.StartNode>
              <FlowStep x:Name="s1"><WriteLine DisplayName="Log" Text="1" s:WorkflowViewState.IdRef="WriteLine_1" /></FlowStep>
              <FlowStep x:Name="s2"><WriteLine DisplayName="Log" Text="2" s:WorkflowViewState.IdRef="WriteLine_2" /></FlowStep>
            </Flowchart>
            """);
        (a, b) = (_folder.Write("a/Main.xaml", Flow(1)), _folder.Write("b/Main.xaml", Flow(2)));
        Assert.Contains("StartNode: 'Log' (line 2) -> 'Log' (line 3)", await DiffAsync(1, a, b));
        property = await PropertyAsync(a, b);
        Assert.Equal(["Log 2 ", "Log 3 "], new[] { "before", "after" }.Select(side => $"{property.GetProperty(side).GetProperty("text")} {property.GetProperty(side).GetProperty("line")} "));

        async Task<JsonElement> PropertyAsync(string before, string after) => (await JsonAsync(1, before, after)).GetProperty("files")[0].GetProperty("changes")[0].GetProperty("properties")[0];
    }

    [Fact]
    public async Task ASecondDifferenceInALongValueIsNotHidden()
    {
        static string Code(string second, string last) => Workflow($"<WriteLine Text=\"{string.Join("&#10;", Enumerable.Range(1, 60).Select(i => i == 2 ? second : i == 50 ? last : $"line{i} = {i}"))}\" />");
        string a = _folder.Write("a/Main.xaml", Code("line2 = 2", "line50 = 50"));
        const string note = " (more differences behind this part, use --format json)";
        // Only one place differs, although the value is cut.
        string one = _folder.Write("b/Main.xaml", Code("line2 = 22", "line50 = 50"));
        Assert.DoesNotContain(note, await DiffAsync(1, a, one));
        string both = _folder.Write("b/Main.xaml", Code("line2 = 22", "Process.Start"));
        Assert.Contains("...'" + note + "\n", await DiffAsync(1, a, both));
        Assert.Contains("...`" + note + "\n", await DiffAsync(1, a, both, "--format", "markdown"));
        Assert.Contains("Process.Start", (await JsonAsync(1, a, both)).ToString());
        // One change that is longer than the space.
        string long1 = _folder.Write("b/Main.xaml", Code(new string('z', 300), "line50 = 50"));
        Assert.Contains(note, await DiffAsync(1, a, long1));
    }

    [Fact]
    public async Task TheJsonReportShowsADifferenceAtTheEndOfAVeryLongValue()
    {
        static string Long(string first, string last) => Workflow($"<WriteLine Text=\"{first}{new string('x', 50_000)}{last}{new string('x', 3_000)}\" />");
        string a = _folder.Write("a/Main.xaml", Long("A", "B"));
        var property = await PropertyAsync(Long("A", "C"));
        Assert.Matches(@"\A\.{3}x{5000}Bx{3000}\z", property.GetProperty("before").GetProperty("text").GetString());
        Assert.Matches(@"\A\.{3}x{5000}Cx{3000}\z", property.GetProperty("after").GetProperty("text").GetString());
        Assert.Equal(53_002, property.GetProperty("after").GetProperty("length").GetInt32());
        Assert.False(property.TryGetProperty("moreDifferences", out _));
        property = await PropertyAsync(Long("D", "C"));
        Assert.StartsWith("Dx", property.GetProperty("after").GetProperty("text").GetString());
        Assert.True(property.GetProperty("moreDifferences").GetBoolean());

        async Task<JsonElement> PropertyAsync(string text) => (await JsonAsync(1, a, _folder.Write("b/Main.xaml", text)))
            .GetProperty("files")[0].GetProperty("changes")[0].GetProperty("properties")[0];
    }

    public void Dispose() => _folder.Dispose();
}
