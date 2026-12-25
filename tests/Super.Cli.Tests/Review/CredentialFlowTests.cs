using System.Diagnostics;
using Super.Cli.Review;
using Super.Cli.Xaml;
using Xunit;
using static Super.Cli.Tests.Review.ReviewFixture;

namespace Super.Cli.Tests.Review;

/// <summary>A property such as Password can take its value from another place of the file. Nothing there says what the value is.</summary>
public sealed class CredentialFlowTests : IDisposable
{
    private const string First = "Kx7!rainy-Tulip", Second = "Zq4!sunny-Tulip";
    private const string Shared = """<InArgument x:TypeArguments="x:String" x:Name="shared">{0}</InArgument>""", Use = """<ui:Login DisplayName="Use" Password="{x:Reference shared}" />""";
    private const string Kennwort = """<Sequence.Variables><Variable x:TypeArguments="x:String" Name="kennwort" /></Sequence.Variables>""";
    private readonly ReviewFixture _folder = new();

    private static string Workflow(string content, string attributes = "") => $"""
        <Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ui="http://schemas.uipath.com/workflow/activities"
          xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib" xmlns:this="clr-namespace:" {attributes}>{content}</Activity>
        """;
    private static string Steps(string steps) => $"""<Sequence DisplayName="Root">{steps}</Sequence>""";
    private static string Holder(string value) => $"""<ui:Custom DisplayName="Holder"><ui:Custom.Other>{value}</ui:Custom.Other></ui:Custom>""";
    private static string Assign(string to, string value) => $"""
        <Assign><Assign.To><OutArgument x:TypeArguments="x:String">{to}</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">{value}</InArgument></Assign.Value></Assign>
        """;

    // The file can define the object before or behind its use, in the same activity or in another one.
    [Theory]
    [InlineData("""<ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other><ui:Custom.Password><x:Reference>shared</x:Reference></ui:Custom.Password></ui:Custom>""")]
    [InlineData("""<ui:Custom Password="{x:Reference shared}"><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom><ui:Login Password="{x:Reference shared}" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><x:Reference Name="shared" /></ui:Login.Password></ui:Login><ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Invoke><ui:Invoke.Arguments><x:Reference x:Key="in_Password">shared</x:Reference></ui:Invoke.Arguments></ui:Invoke><ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Login><ui:Login.Password><ui:Decoded Source="{x:Reference shared}" /></ui:Login.Password></ui:Login><ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom><Assign><Assign.To><OutArgument x:TypeArguments="x:String">[password]</OutArgument></Assign.To><Assign.Value><x:Reference>shared</x:Reference></Assign.Value></Assign>""")]
    // An object that is the display name of an activity, or the key of an entry.
    [InlineData("""<WriteLine><WriteLine.DisplayName><x:String x:Name="shared">{0}</x:String></WriteLine.DisplayName></WriteLine><ui:Login Password="{x:Reference shared}" />""")]
    [InlineData("""<ui:Custom><ui:Custom.Values><ui:Entry Text="a"><x:Key><x:String x:Name="shared">{0}</x:String></x:Key></ui:Entry></ui:Custom.Values></ui:Custom><ui:Login Password="{x:Reference shared}" />""")]
    public async Task AnObjectThatAPasswordRefersToIsHidden(string steps)
    {
        foreach (string shared in (string[])[Shared, """<x:String x:Name="shared">{0}</x:String>""", """<Literal x:TypeArguments="x:String" x:Name="shared" Value="{0}" />""",
            """<CSharpValue x:TypeArguments="x:String" x:Name="shared">"{0}" + suffix</CSharpValue>""", """<ui:Settings x:Name="shared" Content="{0}" />""",
            """<scg:List x:TypeArguments="x:String" x:Name="shared"><x:String>{0}</x:String></scg:List>"""])
            await HiddenAsync(Workflow(Steps(steps.Replace("{shared}", shared))));
    }

    [Theory]
    // An activity inside the object, which has a place of its own in the outline.
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Body><ui:Read DisplayName="Inner" Content="{0}" /></ui:Settings.Body></ui:Settings>""")]
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Body><ui:Read x:Name="inner" DisplayName="Inner" Content="{0}" /></ui:Settings.Body></ui:Settings>""")]
    // The object refers to the next one, also from an inner one or in a circle.
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Next><ui:Settings x:Name="inner"><ui:Settings.Next><x:Reference>third</x:Reference></ui:Settings.Next></ui:Settings></ui:Settings.Next></ui:Settings><ui:Settings x:Name="third" Content="{0}" />""")]
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Next><x:Reference>second</x:Reference></ui:Settings.Next></ui:Settings><ui:Settings x:Name="second"><ui:Settings.Next><x:Reference>third</x:Reference></ui:Settings.Next></ui:Settings><ui:Settings x:Name="third" Content="{0}" />""")]
    [InlineData("""<ui:Settings x:Name="second" Content="{0}"><ui:Settings.Next><x:Reference>shared</x:Reference></ui:Settings.Next></ui:Settings><ui:Settings x:Name="shared"><ui:Settings.Next><x:Reference>second</x:Reference></ui:Settings.Next></ui:Settings>""")]
    [InlineData("""<ui:Settings x:Name="outer"><ui:Settings.Next><ui:Settings x:Name="shared"><ui:Settings.Next><x:Reference>outer</x:Reference></ui:Settings.Next></ui:Settings></ui:Settings.Next><ui:Settings.Content>{0}</ui:Settings.Content></ui:Settings>""")]
    public Task EverythingBehindTheObjectIsHidden(string objects) => HiddenAsync(Workflow(Steps(Holder(objects) + Use)));

    [Theory]
    [InlineData("""<ui:Login Password="[kennwort]" />""")]
    [InlineData("""<ui:Login Password="[KENNWORT.Trim]" />""")]
    [InlineData("""<ui:Login Password="[New NetworkCredential(&quot;bob&quot;, kennwort).Password]" />""")]
    [InlineData("""<ui:Login Password="[kennwort.Split(&quot;,&quot;)(0)]" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><InArgument x:TypeArguments="x:String"><CSharpValue x:TypeArguments="x:String">kennwort + suffix</CSharpValue></InArgument></ui:Login.Password></ui:Login>""")]
    // An index can only find a part of a text. Another variable with the same name can have entries.
    [InlineData("""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">kennwort["Password=".Length..]</CSharpValue></ui:Login.Password></ui:Login>""")]
    [InlineData("""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:Object" Name="kennwort" /></Sequence.Variables><ui:Login Password="[kennwort.Split(&quot;;&quot;c).ToDictionary(Key, Value)(&quot;Password&quot;)]" /></Sequence>""")]
    [InlineData("""<ui:Login><ui:Login.Password><OutArgument x:TypeArguments="x:String">[kennwort]</OutArgument></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Invoke><ui:Invoke.Arguments><InArgument x:TypeArguments="x:String" x:Key="in_Password">[kennwort]</InArgument></ui:Invoke.Arguments></ui:Invoke>""")]
    // Over another variable, one step at a time.
    [InlineData("""<Assign><Assign.To><OutArgument x:TypeArguments="x:String">[other]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">[kennwort]</InArgument></Assign.Value></Assign><ui:Login Password="[other]" />""")]
    [InlineData("""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="other" Default="[kennwort]" /></Sequence.Variables><ui:Login Password="[other]" /></Sequence>""")]
    [InlineData("""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" Default="[kennwort]" /></Sequence.Variables></Sequence>""")]
    public async Task AVariableThatAPasswordReadsIsHidden(string use)
    {
        const string Declared = """<x:Members><x:Property Name="other" Type="InArgument(x:String)" /></x:Members>""";
        await HiddenAsync(Workflow(Declared + Steps(Kennwort.Replace("\" />", "\" Default=\"{0}\" />") + use)));
        await HiddenAsync(Workflow(Declared + Steps(Kennwort + Assign("[kennwort]", "{0}") + use)));
        await HiddenAsync(Workflow(Declared + Steps(Kennwort + Assign("[Kennwort]", "[&quot;{0}&quot; &amp; suffix]") + use)));
        // An argument has its default value at the first element.
        const string argument = """<x:Members><x:Property Name="other" Type="InArgument(x:String)" /><x:Property Name="kennwort" Type="InArgument(x:String)" /></x:Members>""";
        await HiddenAsync(Workflow(argument + Steps(use), "this:Main.kennwort=\"{0}\""));
        await HiddenAsync(Workflow(argument + """<this:Main.kennwort><InArgument x:TypeArguments="x:String"><ui:Text Content="{0}" /></InArgument></this:Main.kennwort>""" + Steps(use)));
        await HiddenAsync(Workflow(argument + "<this:Main.kennwort><x:Reference>shared</x:Reference></this:Main.kennwort>" + Steps(use + Holder(Shared))));
    }

    // A variable hides a function, a type or a keyword with the same name.
    [Theory]
    [InlineData("Text", "[Text]")]
    [InlineData("Path", "[path.Trim]")]
    [InlineData("Order", "[Decode(Order)]")]
    [InlineData("Date", "[[Date].ToString]")]
    [InlineData("Convert", "[Convert &amp; suffix]")]
    public async Task ANameOfTheLanguageCanBeAVariable(string name, string read)
    {
        string variable = Kennwort.Replace("kennwort", name), use = $"""<ui:Login Password="{read}" />""";
        await HiddenAsync(Workflow(Steps(variable.Replace("\" />", "\" Default=\"{0}\" />") + use)));
        await HiddenAsync(Workflow(Steps(variable + Assign($"[{name}]", "{0}") + use)));
        await HiddenAsync(Workflow($"""<x:Members><x:Property Name="{name}" Type="InArgument(x:String)" /></x:Members>""" + Steps(use), $"this:Main.{name}=\"{{0}}\""));
        await HiddenAsync(Workflow(Steps(variable.Replace("\" />", "\" Default=\"{0}\" />") + $"""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">Decode({name})</CSharpValue></ui:Login.Password></ui:Login>""")));
    }

    // Vowel marks, letter numbers and connectors can be part of a name. C# ignores invisible signs and can write a letter as a code.
    [Theory]
    [InlineData("รหัสผ่าน", "รหัสผ่าน", "รหัสผ่าน")]
    [InlineData("पासवर्ड", "पासवर्ड", "पासवर्ड")]
    [InlineData("kenn&#x301;wort", "Kenn&#x301;wort", "kenn&#x301;wort")]
    [InlineData("&#x2177;&#x203F;a", "&#x2177;&#x203F;a", "&#x2177;&#x203F;a")]
    [InlineData("رمز&#x200C;عبور", "رمز&#x200C;عبور", "رمزعبور")]
    [InlineData("kennwort", "[kennwort]", "kenn&#xAD;wort")]
    [InlineData("kennwort", "kennwort", @"kenn\u0077ort")]
    [InlineData("kennwort", "kennwort", @"\u006Bennwort")]
    [InlineData("kennwort", "kennwort", @"\U0000006Benn\u0077\u006Frt")]
    [InlineData("Kennwort", "kennwort", "@Kennwort")]
    public async Task EveryKindOfNameIsRead(string name, string basic, string csharp)
    {
        string variable = Kennwort.Replace("kennwort", name).Replace("\" />", "\" Default=\"{0}\" />");
        await HiddenAsync(Workflow(Steps(variable + $"""<ui:Login Password="[Decode({basic})]" />""")));
        await HiddenAsync(Workflow(Steps(variable + $"""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">Decode({csharp})</CSharpValue></ui:Login.Password></ui:Login>""")));
    }

    // A parameter in the code can have the name of the variable.
    [Theory]
    [InlineData("""<ui:Login Password="[Join(ids.Select(Function(kennwort As Integer) kennwort)) &amp; kennwort]" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">Join(ids.Select((int kennwort) =&gt; kennwort)) + kennwort</CSharpValue></ui:Login.Password></ui:Login>""")]
    public Task AParameterWithTheSameNameChangesNothing(string use) => HiddenAsync(Workflow(Steps(Kennwort.Replace("\" />", "\" Default=\"{0}\" />") + use)));

    // {blanks} and {text} are longer than the text that a check for secrets reads, such as an embedded document.
    [Theory]
    [InlineData("""<ui:Login Password="[{blanks}kennwort]" />""")]
    [InlineData("""<ui:Login Password="[Decode(&quot;{text}&quot;, kennwort)]" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">Decode("{text}", kennwort)</CSharpValue></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Custom Value="[&quot;Body={text};Server=&quot; &amp; host &amp; &quot;;Password=&quot; &amp; kennwort]" />""")]
    [InlineData("""<ui:Custom Value="[Send(&quot;{text}&quot;, host, password:=kennwort)]" />""")]
    public async Task TheEndOfALongExpressionCounts(string use)
    {
        use = use.Replace("{blanks}", new(' ', 250_000)).Replace("{text}", string.Concat(Enumerable.Repeat("text ", 60_000)));
        string variables = """<Sequence.Variables><Variable x:TypeArguments="x:String" Name="host" Default="rainy-Fern" /><Variable x:TypeArguments="x:String" Name="kennwort" Default="{0}" /></Sequence.Variables>""";
        await HiddenAsync(Workflow(Steps(variables + use)));
        Assert.Contains("var host String = rainy-Fern", await DigestAsync(0, _folder.Write("Main.xaml", Workflow(Steps(variables + use)))));
        await HiddenAsync(Workflow(Steps(Kennwort + Assign($"[kennwort{new string(' ', 250_000)}]", "{0}") + use)));
    }

    // No useful expression has as many parts, so any variable can be in the rest. Rather hide too much then.
    [Theory]
    [InlineData("""<ui:Login Password="[{many}kennwort]" />""")]
    [InlineData("""<ui:Login Password="[{nested}kennwort{end}]" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">{nested}kennwort{end}</CSharpValue></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Custom Value="[{many}Connect(password:=kennwort)]" />""")]
    [InlineData("""<ui:Custom Value="[{nested}Connect(password:=kennwort){end}]" />""")]
    [InlineData("""<Assign To="[values({many}1)]" Value="[kennwort]" />""")]
    public Task TheRestOfAnExpressionCanNameAnyVariable(string use) => HiddenAsync(Workflow(Steps(Kennwort.Replace("\" />", "\" Default=\"{0}\" />") + Many(use))));

    [Theory]
    [InlineData("""<ui:Login Password="[{nested}&quot;{0}&quot;{end}]" />""")]
    [InlineData("""<ui:Custom Value="[{nested}Connect(password:=&quot;{0}&quot;){end}]" />""")]
    [InlineData("""<Assign To="[values({many}1)]" Value="{0}" />""")]
    [InlineData("""<Assign To="[values(&quot;Password&quot;{blanks})]" Value="{0}" />""")]
    public Task ATextThatIsHardToReadIsHidden(string use) => HiddenAsync(Workflow(Steps(Many(use))));

    private static string Many(string use) => use.Replace("{many}", string.Concat(Enumerable.Repeat("1+", 30_000))).Replace("{nested}", string.Concat(Enumerable.Repeat("$&quot;{", 17)))
        .Replace("{end}", string.Concat(Enumerable.Repeat("}&quot;", 17))).Replace("{blanks}", new(' ', 300));

    [Fact]
    public Task TheNameOfAnArgumentCanBeLong()
    {
        string name = "in_" + new string('n', 300);
        return HiddenAsync(Workflow($"""<x:Members><x:Property Name="{name}" Type="InArgument(x:String)" /></x:Members><this:Main.{name}><x:Reference>shared</x:Reference></this:Main.{name}>"""
            + Steps($"""<ui:Login Password="[{name}]" />""" + Holder(Shared))));
    }

    // The code around a variable can say what it is, as it does for a text. &#123; keeps the {0} of a format apart from the credential.
    [Theory]
    [InlineData("""Connect(password:=kennwort)""", """Connect(password: kennwort)""")]
    [InlineData("""Connect(user, password:=If(live, kennwort, &quot;&quot;))""", """Connect(user, password: live ? kennwort : &quot;&quot;)""")]
    [InlineData("""New Account With {.Name = &quot;bob&quot;, .Password = Kennwort.Trim}""", """new Account { Name = &quot;bob&quot;, Password = kennwort.Trim() }""")]
    [InlineData("""New NetworkCredential(&quot;bob&quot;, kennwort)""", """new NetworkCredential(&quot;bob&quot;, kennwort)""")]
    [InlineData("""New Dictionary(Of String, String) From {{&quot;Password&quot;, kennwort}}""", """new Dictionary&lt;string, string&gt; { { &quot;Password&quot;, kennwort } }""")]
    [InlineData("""&quot;Server=db1;User Id=sa;Password=&quot; &amp; kennwort &amp; &quot;;&quot;""", """&quot;Server=db1;User Id=sa;Password=&quot; + kennwort + &quot;;&quot;""")]
    [InlineData("""$&quot;https://bob:{kennwort}@example.com&quot;""", """$&quot;https://bob:{kennwort}@example.com&quot;""")]
    [InlineData("""&quot;Basic &quot; &amp; kennwort""", """&quot;Basic &quot; + kennwort""")]
    [InlineData("""&quot;https://example.com/a?sv=1&amp;sig=&quot; &amp; kennwort""", """&quot;https://example.com/a?sv=1&amp;sig=&quot; + kennwort""")]
    [InlineData("""Connect(password:=Prefix() &amp; kennwort)""", """Connect(password: Prefix() + kennwort)""")]
    [InlineData("""String.Format(&quot;Server=&#123;0};User Id={1};Password={2}&quot;, host, &quot;sa&quot;, kennwort)""", """string.Format(&quot;Server=&#123;0};User Id={1};Password={2}&quot;, host, &quot;sa&quot;, kennwort)""")]
    [InlineData("""text.AppendFormat(&quot;Password={0:N2};Server={1,10}&quot;, Prefix() &amp; kennwort.Trim, host)""", """text.AppendFormat(&quot;Password={0:N2};Server={1,10}&quot;, Prefix() + kennwort.Trim(), host)""")]
    [InlineData("""String.Format(&quot;Driver={{SQL Server}};Pwd={{&#123;0}}};Server={1};{2}{9}&quot;, kennwort, host, live)""", """string.Format(&quot;\u0001Password=&#123;0};Server={1};{2}{9}&quot;, kennwort, host)""")]
    // The server is no password, although its text has one. Another secret in the text does not hide this one.
    [InlineData("""&quot;Server=&quot; &amp; host &amp; &quot;;Password=&quot; &amp; kennwort &amp; &quot;;App=&quot; &amp; host""", """&quot;Server=&quot; + host + &quot;;Password=&quot; + kennwort + &quot;;App=&quot; + host""")]
    [InlineData("""&quot;Server=&quot; &amp; host &amp; &quot;;Password=Wq5!windy-Fern;Pwd=&quot; &amp; kennwort""", """&quot;Server=&quot; + host + &quot;;Password=Wq5!windy-Fern;Pwd=&quot; + kennwort""")]
    [InlineData("""&quot;Password=&quot; &amp; Uri.EscapeDataString(CStr(kennwort)) &amp; &quot;;Server=&quot; &amp; host""", """&quot;Password=&quot; + Uri.EscapeDataString((string)kennwort) + &quot;;Server=&quot; + host""")]
    [InlineData("""&quot;https://bob:&quot; &amp; Uri.EscapeDataString(kennwort) &amp; &quot;@&quot; &amp; host""", """&quot;https://bob:&quot; + Uri.EscapeDataString(kennwort) + &quot;@&quot; + host""")]
    [InlineData("""&quot;Basic &quot; &amp; Convert.ToBase64String(Encoding.UTF8.GetBytes(&quot;bob:&quot; &amp; kennwort)).Trim""", """&quot;Basic &quot; + Convert.ToBase64String(Encoding.UTF8.GetBytes(&quot;bob:&quot; + kennwort))?.Trim()""")]
    [InlineData("""&quot;Password=&quot; &amp; If(live, kennwort.Trim, &quot;a;b&quot;) &amp; &quot;;Server=&quot; &amp; host""", """&quot;Password=&quot; + (live ? kennwort.Trim() : &quot;a;b&quot;) + &quot;;Server=&quot; + host""")]
    [InlineData("""$&quot;Password={If(kennwort, &quot;a;b&quot;)};Server={host}&quot;""", """$&quot;Password={(kennwort ?? &quot;a;b&quot;)};Server={host}&quot;""")]
    [InlineData("""Connect(password:=Decode(kennwort).Trim, server:=Decode(host))""", """Connect(password: Decode(kennwort).Trim(), server: Decode(host))""")]
    [InlineData("""New NetworkCredential(&quot;bob&quot;, Decode(kennwort), host)""", """new NetworkCredential(&quot;bob&quot;, Decode(kennwort), host)""")]
    [InlineData("""New Dictionary(Of String, String) From {{&quot;Password&quot;, Decode(kennwort)}, {&quot;Server&quot;, host}}""", """new Dictionary&lt;string, string&gt; { [&quot;Password&quot;] = Decode(kennwort), [&quot;Server&quot;] = host }""")]
    [InlineData("""&quot;Password=&quot; &amp; Read(Of String)(kennwort) &amp; &quot;;Server=&quot; &amp; host""", """&quot;Password=&quot; + Read&lt;Dictionary&lt;string, int[]&gt;&gt;(kennwort) + &quot;;Server=&quot; + host""")]
    [InlineData("""String.Format(CultureInfo.InvariantCulture, &quot;Server=&#123;0};Password={1}&quot;, host, Decode(kennwort))""", """string.Format(CultureInfo.InvariantCulture, &quot;Server=&#123;0};Password={1}&quot;, host, Decode(kennwort))""")]
    [InlineData("""String.Format(CultureInfo.InvariantCulture, (&quot;Server=&#123;0};&quot; &amp; &quot;Password={1}&quot;), host, kennwort)""", """string.Format(CultureInfo.InvariantCulture, (&quot;Server=&#123;0};&quot; + &quot;Password={1}&quot;), host, kennwort)""")]
    [InlineData("""String.Format(&quot;Server=&#123;0};Password={10}&quot;, host, 1, 2, 3, 4, 5, 6, 7, 8, 9, kennwort)""", """string.Format(&quot;Server=&#123;0};Password={10}&quot;, host, 1, 2, 3, 4, 5, 6, 7, 8, 9, kennwort)""")]
    [InlineData("""String.Format(&quot;Server=&#123;0};Password={1}&quot;, New Object() {host, kennwort})""", """string.Format(&quot;Server=&#123;0};Password={1}&quot;, new object[] { host, kennwort })""")]
    [InlineData("""String.Format(&quot;Server=&#123;0};&quot; &amp; &quot;Password={1}&quot;, host, kennwort)""", """string.Format(&quot;Server=&#123;0};&quot; + (&quot;Password={1}&quot;), host, kennwort)""")]
    [InlineData("""String.Format(&quot;&#123;0}={1};Server={2}&quot;, &quot;Password&quot;, kennwort, host)""", """string.Format(&quot;&#123;0}={1};Server={2}&quot;, &quot;Password&quot;, kennwort, host)""")]
    [InlineData("""String.Format(arg0:=kennwort, format:=&quot;Password=&#123;0}&quot;)""", """string.Format(arg0: kennwort, format: &quot;Password=&#123;0}&quot;)""")]
    [InlineData("""String.Concat(&quot;Server=&quot;, host, &quot;;Password=&quot;, Decode(kennwort))""", """string.Concat(&quot;Server=&quot;, host, &quot;;Password=&quot;, Decode(kennwort))""")]
    [InlineData("""Connect(&quot;Password=&quot; &amp; kennwort, &quot;Server=&quot; &amp; host)""", """Connect(&quot;Password=&quot; + kennwort, &quot;Server=&quot; + host)""")]
    [InlineData("""New StringBuilder(&quot;Server=&quot;).Append(host).Append(&quot;;Password=&quot;).Append(kennwort).ToString()""", """new StringBuilder(&quot;Server=&quot;).Append(host).Append(&quot;;Password=&quot;).Append(kennwort).ToString()""")]
    [InlineData("""&quot;Password=[P];Server=[S]&quot;.Replace(&quot;[S]&quot;, host).Replace(&quot;[P]&quot;, Decode(kennwort))""", """&quot;Password=[P];Server=[S]&quot;.Replace(&quot;[S]&quot;, host).Replace(&quot;[P]&quot;, Decode(kennwort))""")]
    [InlineData("""{&quot;-Server&quot;, host, &quot;-Password&quot;, kennwort}""", """new[] { &quot;-Server&quot;, host, &quot;-Password&quot;, kennwort }""")]
    [InlineData("""String.Format(format:=&quot;Password=&#123;0};Port={1}&quot;, arg1:=live, arg0:=kennwort)""", """string.Format(format: &quot;Password=&#123;0};Port={1}&quot;, arg1: live, arg0: kennwort)""")]
    [InlineData("""String.Concat(If(live, &quot;a&quot;, &quot;b&quot;), &quot;;Password=&quot;, &quot;x&quot;, kennwort)""", """string.Concat(live ? &quot;a&quot; : &quot;b&quot;, &quot;;Password=&quot;, &quot;x&quot;, kennwort)""")]
    public async Task CodeCanSayThatAVariableIsAPassword(string basic, string csharp)
    {
        const string declared = """<x:Members><x:Property Name="other" Type="InArgument(x:String)" /></x:Members>""",
            variables = """<Sequence.Variables><Variable x:TypeArguments="x:String" Name="host" Default="rainy-Fern" /><Variable x:TypeArguments="x:String" Name="kennwort" /></Sequence.Variables>""";
        foreach (string use in (string[])[$"""<ui:Custom Value="[{basic}]" />""", $"""<ui:Custom><ui:Custom.Value><CSharpValue x:TypeArguments="x:String">{csharp}</CSharpValue></ui:Custom.Value></ui:Custom>"""])
        {
            string value = variables.Replace("""Name="kennwort" """, """Name="kennwort" Default="{0}" """);
            await HiddenAsync(Workflow(declared + Steps(value + use)));
            await HiddenAsync(Workflow(declared + Steps(variables + use + Assign("[kennwort]", "[other]") + Assign("[other]", "{0}"))));
            Assert.Contains("var host String = rainy-Fern", await DigestAsync(0, _folder.Write("Main.xaml", Workflow(declared + Steps(value + use)))));
        }
    }

    // No useful expression has as many calls. All of its values then count as a password.
    [Theory]
    [InlineData(16, 1, false)]
    [InlineData(17, 1, true)]
    [InlineData(10, 100, false)]
    [InlineData(10, 1000, true)]
    public async Task TooManyCallsHideEachValue(int depth, int count, bool hidden)
    {
        string Code(string value) => string.Join(" & ", Enumerable.Repeat(string.Concat(Enumerable.Repeat("Decode(", depth)) + value + new string(')', depth), count));
        string digest = await DigestAsync(0, _folder.Write("Main.xaml", Workflow(Steps(Kennwort.Replace("\" />", $"\" Default=\"{First}\" />") + $"""<ui:Custom Value="[{Code("kennwort").Replace("&", "&amp;")}]" />"""))));
        Assert.Equal(hidden, !digest.Contains(First));
        Assert.Equal(hidden, SafeText.Secret(Code($"a, \"{First}\""), TextKind.VisualBasic, "Text") != null);
    }

    // Each argument is read once, however many texts and places a call has.
    [Fact]
    public void ManyFormatsInACallNeedLittleTimeAndMemory()
    {
        const int Count = 8_000;
        string Many(string part, string sign) => string.Join(sign, Enumerable.Repeat(part, Count));
        foreach (string source in (string[])[
            $"F({Many("\"Password={0};\"", " & ")}, {{{Many("code", ", ")}}})",
            $"F({Many("\"Password={0};\"", ", ")}, {Many("code", ", ")})",
            $"F(format:=\"{Many("Password={0};", "")}\", {Many("value:=code", ", ")})",
            // No value stands behind these formats, and the number of the last one has no end.
            $"F({Many("code", ", ")}, password:=code, {Many("\"{0}\"", " & ")})",
            $"F(\"Password={{{new string('1', 100 * Count)}\", code)"])
        {
            var code = Super.Shared.Expression.Whole(source, csharp: false);
            int[] values = [.. Enumerable.Range(0, code.Tokens.Count).Where(i => code.At(i).Value == "code")];
            long before = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            var credentials = new CodeValues(code, values).Credentials;
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 150_000_000);
            Assert.NotEmpty(credentials);
            Assert.InRange(credentials.Sum(found => found.Values.Length), 1, 3 * Count);
        }
    }

    // C# can write a letter of a name as its code, and a comment is no part of a name.
    [Theory]
    [InlineData("""Settings.p\u0061ssword""")]
    [InlineData("""row["P\u0061ssword"]""")]
    [InlineData("""Settings.password /* old */""")]
    public Task EveryWayToWriteATargetCounts(string target) => HiddenAsync(Workflow(Steps(
        $"""<Assign><Assign.To><OutArgument x:TypeArguments="x:String"><CSharpReference x:TypeArguments="x:String">{target}</CSharpReference></OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">{"{0}"}</InArgument></Assign.Value></Assign>""")));

    // The search marks each variable with a control character. A text can have the same one as an escape sequence.
    [Theory]
    [InlineData(@"\u0001-1\u0001")]
    [InlineData(@"\u00017\u0001")]
    [InlineData(@"\u0001x\u0001")]
    [InlineData(@"\x01")]
    public Task AControlCharacterIsAnOrdinaryPartOfAText(string text) => HiddenAsync(Workflow(Steps(Kennwort.Replace("\" />", "\" Default=\"{0}\" />")
        + $"""<ui:Custom><ui:Custom.Value><CSharpValue x:TypeArguments="x:String">Connect(password: kennwort + "{text}")</CSharpValue></ui:Custom.Value></ui:Custom>""")));

    // As for a text, a token must be random.
    [Fact]
    public async Task ARandomValueBehindBearerIsHidden()
    {
        string Main(string value, string use) => Workflow(Steps(Kennwort.Replace("\" />", $"\" Default=\"{value}\" />") + $"""<ui:Custom Value="[{use}]" />"""));
        const string Token = "a8f3Kd92mfl20dQf93jf0193kz";
        Assert.Contains("var kennwort String = (hidden: token)", await DigestAsync(0, _folder.Write("Main.xaml", Main(Token, "&quot;Bearer &quot; &amp; kennwort"))));
        Assert.Contains("var kennwort String = staging", await DigestAsync(0, _folder.Write("Main.xaml", Main("staging", "&quot;Bearer &quot; &amp; kennwort"))));
        Assert.Contains($"var kennwort String = {Token}", await DigestAsync(0, _folder.Write("Main.xaml", Main(Token, "&quot;Order &quot; &amp; kennwort"))));
    }

    [Fact]
    public void TheSampleIsASecretOnlyWhereATextWouldBeOne()
    {
        const string Sample = CodeValues.Sample;
        Assert.Null(SafeText.Secret(Sample));
        Assert.Null(SafeText.Secret("Order " + Sample + " is done.", names: "Message"));
        foreach (string name in (string[])["Password", "ApiToken", "AccessKey", "ClientSecret"]) Assert.NotNull(SafeText.Secret(Sample, names: name));
        foreach (string text in (string[])["Basic ", "Bearer ", "Server=a;Password=", "password=", "?access_token="]) Assert.NotNull(SafeText.Secret(text + Sample));
    }

    // Other tools write objects instead of expressions.
    [Theory]
    [InlineData("""<VariableValue x:TypeArguments="x:String" Variable="{x:Reference v}" />""", """<VariableReference x:TypeArguments="x:String" Variable="{x:Reference v}" />""")]
    [InlineData("""<ArgumentValue x:TypeArguments="x:String" ArgumentName="kennwort" />""", """<ArgumentReference x:TypeArguments="x:String" ArgumentName="kennwort" />""")]
    [InlineData("[kennwort]", """<VariableReference x:TypeArguments="x:String" Variable="{x:Reference v}" />""")]
    [InlineData("""<VariableValue x:TypeArguments="x:String" Variable="{x:Reference v}" />""", "[kennwort]")]
    public async Task AVariableBehindAnObjectIsHidden(string read, string write)
    {
        string use = $"""<ui:Login><ui:Login.Password><InArgument x:TypeArguments="x:String">{read}</InArgument></ui:Login.Password></ui:Login>""", named = Kennwort.Replace("<Variable ", "<Variable x:Name=\"v\" ");
        await HiddenAsync(Workflow(Steps(named.Replace("\" />", "\" Default=\"{0}\" />") + use)));
        await HiddenAsync(Workflow(Steps(named + use + Assign(write, "{0}"))));
        await HiddenAsync(Workflow(Steps(named + use + $"""
            <ui:MultipleAssign><ui:MultipleAssign.AssignOperations><ui:AssignOperation><ui:AssignOperation.To><OutArgument x:TypeArguments="x:String">{write}</OutArgument></ui:AssignOperation.To><ui:AssignOperation.Value>{Shared}</ui:AssignOperation.Value></ui:AssignOperation></ui:MultipleAssign.AssignOperations></ui:MultipleAssign>
            """)));
    }

    // Nothing says which entry is the password, so each of them can be.
    [Theory]
    [InlineData("name")]
    [InlineData("1")]
    public Task AnyEntryCanBeThePassword(string key) =>
        HiddenAsync(Workflow(Steps(Kennwort.Replace("x:String", "x:Object") + Assign("[kennwort(&quot;first&quot;)]", "{0}") + $"""<ui:Login Password="[kennwort({key})]" />""")));

    // The text in a call is an argument and no key.
    [Theory]
    [InlineData("""kennwort.Replace("Password", "")""")]
    [InlineData("""kennwort.ToString().Replace("Password", "").Trim()""")]
    [InlineData("""kennwort.ToString().Substring("Password=".Length)""")]
    public async Task ACallReadsTheWholeVariable(string code)
    {
        string variable = Kennwort.Replace("x:String", "x:Object").Replace("\" />", "\" Default=\"{0}\" />");
        await HiddenAsync(Workflow(Steps(variable + $"""<ui:Login Password="[{code.Replace("\"", "&quot;")}]" />""")));
        await HiddenAsync(Workflow(Steps(variable + $"""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">{code}</CSharpValue></ui:Login.Password></ui:Login>""")));
        await HiddenAsync(Workflow(Steps(variable + $"""<ui:Custom Value="[&quot;Password=&quot; &amp; {code.Replace("\"", "&quot;")}]" />""")));
    }

    // One edit can remove the use and change the value.
    [Fact]
    public async Task AUseInOneVersionIsEnough()
    {
        string with = Workflow(Steps(Kennwort.Replace("\" />", "\" Default=\"{0}\" />") + Holder(Shared) + Use + """<ui:Login DisplayName="Read" Password="[kennwort]" />""")),
            without = with.Replace("Password=\"[kennwort]\"", "").Replace("Password=\"{x:Reference shared}\"", "");
        string a = _folder.Write("a.xaml", with.Replace("{0}", First)), b = _folder.Write("b.xaml", without.Replace("{0}", Second));
        foreach (string report in (string[])[await DiffAsync(1, a, b), await DiffAsync(1, b, a), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, b, a)).ToString()]) Assert.DoesNotContain("Tulip", report);
        Assert.Contains(Second, await DigestAsync(0, b));
    }

    // A wrong guess must not hide the rest of a workflow.
    [Theory]
    [InlineData("""<ui:Login Password="[data(&quot;DbPassword&quot;).ToString]" />""")]
    [InlineData("""<ui:Login Password="[data.Item(&quot;Login&quot;).ToString]" />""")]
    [InlineData("""<ui:Login Password="[data.Rows(0)(&quot;Password&quot;).ToString]" />""")]
    [InlineData("""<ui:Login Password="[data.First()(&quot;Password&quot;).ToString]" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><InArgument x:TypeArguments="x:String"><CSharpValue x:TypeArguments="x:String">data["Password"].ToString()</CSharpValue></InArgument></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login Password="[New String(&quot;x&quot;c, data.Length)]" />""")]
    [InlineData("""<ui:Login Password="data" User="[data]" PasswordLength="[data]" />""")]
    [InlineData("""<ui:Login User="{x:Reference shared}" />""")]
    // In C# the name of a type is not the one of a variable with other letters. A server is no password, although the text has one.
    [InlineData("""<ui:Login><ui:Login.Password><CSharpValue x:TypeArguments="x:String">Data.Read(Path.Combine("a", "b"))</CSharpValue></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Custom Value="[&quot;Server=&quot; &amp; data.ToString &amp; &quot;;Password=Wq5!windy-Fern&quot;]" />""")]
    [InlineData("""<ui:Custom Value="[&quot;Password=Wq5!windy-Fern;Server=&quot; &amp; data.ToString]" />""")]
    [InlineData("""<ui:Custom Value="[&quot;Password for &quot; &amp; data.ToString]" />""")]
    [InlineData("""<ui:Custom><ui:Custom.Value><CSharpValue x:TypeArguments="x:String">Connect(user: data, password: "\u00010\u0001")</CSharpValue></ui:Custom.Value></ui:Custom>""")]
    [InlineData("""<ui:Custom Value="[&quot;Password=&quot; &amp; data(&quot;DbPassword&quot;).ToString]" />""")]
    [InlineData("""<ui:Custom Value="[Format(&quot;Password=&#123;0};Server={1};{x}&quot;, code, data)]" />""")]
    [InlineData("""<ui:Custom Value="[Connect(password:=code, user:=data)]" />""")]
    [InlineData("""<ui:Custom Value="[Connect(password:=Decode(code), user:=Decode(data))]" />""")]
    [InlineData("""<ui:Custom Value="[String.Format(CultureInfo.InvariantCulture, &quot;Password=&#123;0};Server={1}&quot;, code, data)]" />""")]
    [InlineData("""<ui:Custom Value="[String.Format(&quot;Password=&#123;0};Server={1}&quot;, {code, data})]" />""")]
    [InlineData("""<ui:Custom Value="[String.Format(&quot;Server=&#123;0};Password={1}&quot;, {data, code})]" />""")]
    [InlineData("""<ui:Custom Value="[If(live, &quot;Password=&quot; &amp; Decode(code), Decode(data))]" />""")]
    [InlineData("""<ui:Custom Value="[&quot;Password=&quot; &amp; Decode(data(&quot;DbPassword&quot;).ToString)]" />""")]
    [InlineData("""<ui:Custom Value="[String.Concat(&quot;Password=&quot;, code, &quot;;Server=&quot;, data)]" />""")]
    [InlineData("""<ui:Custom Value="[Send(&quot;Password=&quot; &amp; code, &quot;Server=&quot; &amp; data)]" />""")]
    [InlineData("""<ui:Custom Value="[&quot;Password=[P];Server=[S]&quot;.Replace(&quot;[P]&quot;, code).Replace(&quot;[S]&quot;, data)]" />""")]
    [InlineData("""<ui:Custom Value="[{&quot;-Password&quot;, code, &quot;-Server&quot;, data}]" />""")]
    [InlineData("""<ui:Custom Value="[&quot;Password=&quot; &amp; Decode(data.Length)]" />""")]
    // The value of a case is a condition, and a reference to a step is a connection.
    [InlineData("""<Switch x:TypeArguments="x:String"><Assign x:Key="Password"><Assign.To><OutArgument x:TypeArguments="x:String">[data]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">[data]</InArgument></Assign.Value></Assign></Switch>""")]
    [InlineData("""<Flowchart StartNode="{x:Reference one}"><FlowSwitch x:TypeArguments="x:String" x:Name="one"><FlowStep x:Key="Password" x:Name="two"><Assign><Assign.To><OutArgument x:TypeArguments="x:String">[data]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">[data]</InArgument></Assign.Value></Assign></FlowStep><x:Reference x:Key="DbPassword">two</x:Reference></FlowSwitch></Flowchart>""")]
    public async Task OtherValuesStayVisible(string use)
    {
        string file = _folder.Write("Main.xaml", Workflow(Steps("""<Sequence.Variables><Variable x:TypeArguments="x:Object" Name="data" Default="rainy-Tulip" /><Variable x:TypeArguments="x:String" Name="code" /></Sequence.Variables>""" + Holder(Shared.Replace("{0}", "sunny-Tulip")) + Assign("[data]", "windy-Tulip") + use)));
        string digest = await DigestAsync(0, file);
        foreach (string value in (string[])["rainy-Tulip", "sunny-Tulip", "windy-Tulip"]) Assert.True(digest.Contains(value), digest);
    }

    [Fact]
    public async Task AVariableOfAnotherWorkflowStaysVisible()
    {
        _folder.Write("p/project.json", """{ "name": "p", "main": "One.xaml" }""");
        _folder.Write("p/One.xaml", Workflow(Steps(Kennwort + """<ui:Login Password="[kennwort]" />""" + Assign("[kennwort]", First))));
        _folder.Write("p/Two.xaml", Workflow(Steps(Kennwort + Assign("[kennwort]", Second))));
        string digest = await DigestAsync(0, System.IO.Path.Combine(_folder.Root, "p"));
        Assert.DoesNotContain(First, digest);
        Assert.Contains(Second, digest);
    }

    // The label of a reference stands where the object is used, and a property of a package can hold any value.
    [Fact]
    public async Task AReferenceShowsNoValueOfItsObject()
    {
        string digest = await DigestAsync(0, _folder.Write("Main.xaml", Workflow(Steps(Holder($"""<ui:Settings x:Name="shared" Name="{First}" />""") + Use + """<ui:Custom User="{x:Reference shared}" />"""))));
        Assert.DoesNotContain("Tulip", digest);
        Assert.Contains("User=-> \"Settings\"", digest);
    }

    // The list of invoked workflows shows nothing that the activity hides.
    [Fact]
    public async Task TheListOfInvokedWorkflowsHidesTheSameValues()
    {
        string Invoke(string file) => $"""<ui:InvokeWorkflowFile DisplayName="Invoke" WorkflowFileName="{file}" />""";
        string digest = await DigestAsync(0, _folder.Write("Main.xaml", Workflow(Steps(
            Invoke("One.xaml") + Assign("[password]", Invoke(First)) + Assign("[password]", Invoke(Second)) + Invoke("[folder + &quot;/Two.xaml&quot;]") + Invoke("Process Invoice.xaml") + Invoke("One.xaml")))));
        Assert.Contains("\n invokes One.xaml, (hidden: password), [folder + \"/Two.xaml\"], Process Invoice.xaml\n", digest);
        Assert.DoesNotContain("Tulip", digest);
    }

    [Fact]
    public async Task ATextWithALabelIsNoActivity()
    {
        string digest = await DigestAsync(0, _folder.Write("Main.xaml", Workflow(Steps("""<WriteLine><WriteLine.Text><InArgument x:TypeArguments="x:String" x:Name="a">One</InArgument></WriteLine.Text><WriteLine.DisplayName><x:String x:Name="b">Two</x:String></WriteLine.DisplayName></WriteLine>"""))));
        Assert.Contains("Main.xaml: 2 activities", digest);
        Assert.Contains("WriteLine @2 Text.Expression=One DisplayName.content=Two", digest);
    }

    // Each value leads to the next one, or all of them to the same one. The time must grow with the size of the file only.
    [Fact]
    public void LongChainsAndManyUsesAreFast()
    {
        const int Count = 12_000;
        string chain = string.Concat(Enumerable.Range(0, Count).Select(i => $"""<Assign To="[v{i + 1}]" Value="[v{i}]" />""")), names = string.Join(" &amp; ", Enumerable.Range(0, Count + 1).Select(i => $"v{i}"));
        string variables = Variables(Count + 1), filler = new('x', 60), text = string.Join(" &amp; ", Enumerable.Range(0, 3_000).Select(i => $"v{i} &amp; &quot;{filler}&quot;"));
        string objects = string.Concat(Enumerable.Range(0, Count).Select(i => $$"""<ui:Settings x:Name="o{{i}}" Next="{x:Reference o{{i + 1}}}" Content="{{First}}" />"""));
        var time = new Stopwatch();
        foreach (string steps in (string[])[
            variables + chain + $"""<ui:Login Password="[v{Count}]" />""",
            // A target that names all variables, for as many assignments.
            variables + $"""<ui:Custom><ui:Custom.Other><OutArgument x:TypeArguments="x:String" x:Name="all">[{names}]</OutArgument></ui:Custom.Other></ui:Custom>""" + string.Concat(Enumerable.Repeat("""<Assign To="{x:Reference all}" Value="[v1]" />""", Count)) + $"""<ui:Login Password="[{names}]" />""",
            Holder(objects + $"""<ui:Settings x:Name="o{Count}" Content="{First}" />""") + string.Concat(Enumerable.Repeat("""<ui:Login Password="{x:Reference o0}" />""", Count)),
            // A long text with many variables behind the name of a password.
            Variables(3_000) + $"""<ui:Custom Value="[&quot;Password=&quot; &amp; {text}]" />""",
            Variables(3_000) + $"""<ui:Custom Value="[String.Format(&quot;Password={string.Concat(Enumerable.Repeat("{0}{1}", 10_000))}&quot;, {string.Join(" &amp; ", Enumerable.Range(0, 1_500).Select(i => $"v{i}"))}, {string.Join(" &amp; ", Enumerable.Range(1_500, 1_500).Select(i => $"v{i}"))})]" />""",
            // Expressions that cannot be read to their end, and a long target for many assignments.
            variables + string.Concat(Enumerable.Repeat(Many("""<ui:Login Password="[{nested}x{end}]" />"""), Count)),
            variables + $"""<ui:Custom><ui:Custom.Other><OutArgument x:TypeArguments="x:String" x:Name="all">[password{new string(' ', 1_000_000)}]</OutArgument></ui:Custom.Other></ui:Custom>""" + string.Concat(Enumerable.Repeat($$"""<Assign To="{x:Reference all}" Value="{{First}}" />""", Count)) + $"""<ui:Login Password="[{names}]" />"""])
        {
            var tree = WorkflowTree.Parse(Workflow(Steps(steps)));
            time.Start();
            CredentialFlow.Of(tree);
            time.Stop();
            Assert.DoesNotContain("Tulip", new Digest([], [new("Main.xaml", tree, null)]).Write(int.MaxValue));
        }
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(20), $"{time.Elapsed}");

        static string Variables(int count) =>
            "<Sequence.Variables>" + string.Concat(Enumerable.Range(0, count).Select(i => $"""<Variable x:TypeArguments="x:String" Name="v{i}" Default="{First}{i}" />""")) + "</Sequence.Variables>";
    }

    // content: {0} is the credential.
    private async Task HiddenAsync(string content)
    {
        string a = _folder.Write("a.xaml", content.Replace("{0}", First)), b = _folder.Write("b.xaml", content.Replace("{0}", Second)), none = _folder.Write("none.xaml", Workflow(Steps("")));
        foreach (string report in (string[])[await DiffAsync(1, a, b), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), await DiffAsync(1, none, a), (await JsonAsync(1, a, none)).ToString(), await DigestAsync(0, a)])
        {
            Assert.True(report.Contains("hidden"), $"{content}\n{report}");
            Assert.False(report.Contains("Tulip"), $"{content}\n{report}");
        }
    }

    public void Dispose() => _folder.Dispose();
}
