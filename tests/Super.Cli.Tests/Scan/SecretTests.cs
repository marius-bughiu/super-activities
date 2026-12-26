using System.Net;
using System.Text;
using System.Text.Json;
using Super.Governance.Activities.Tests;
using Xunit;

namespace Super.Cli.Tests.Scan;

/// <summary>All values are made up when a test runs.</summary>
public sealed class SecretTests : IDisposable
{
    private readonly ScanFixture _fixture = new();
    private static readonly string Password = Synthetic.Get("password"), Token = Synthetic.Get("github");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task NamesTheSheetAndTheCellOfASecretInAWorkbook()
    {
        _fixture.Project("P");
        _fixture.Write("P/Data/Config.xlsx", ScanFixture.Workbook(["Name", "Value", "Description"], ["Retries", "3", ""], ["ErpPassword", Password, "Old login"], ["Note", "none", "Use " + Token]));
        var scan = await _fixture.ScanAsync(1, _fixture.Estate);
        Assert.Equal(["SUPER-SEC-002 Data/Config.xlsx Settings!B3: password", "SUPER-SEC-002 Data/Config.xlsx Settings!C4: GitHub token"], scan.Secrets("estate/P", "configuration"));
        AssertHidden(scan, Password, Token);
        Assert.Contains("SUPER-SEC-002 estate/P/Data/Config.xlsx Settings!B3: password", scan.Output, StringComparison.Ordinal);
        Assert.Contains("\"uri\": \"estate/P/Data/Config.xlsx\"", scan.Sarif, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindsASecretInEveryPlaceAndNeverPrintsIt()
    {
        string code = Synthetic.Get("aws"), named = Synthetic.Get("random");
        _fixture.Write("P/project.json", ScanFixture.Manifest(main: "Main.xaml", more: $"\"projectDescription\": \"Login with {Token}\","));
        _fixture.Write("P/Main.xaml", ScanFixture.Workflow(
            $"""
            <Sequence sap2010:Annotation.AnnotationText="Use {Token}">
              <Sequence.Variables>
                <Variable x:TypeArguments="x:String" Name="erpPassword" Default="{Password}" />
              </Sequence.Variables>
            </Sequence>
            <Assign>
              <Assign.To><OutArgument x:TypeArguments="x:String">[databasePassword]</OutArgument></Assign.To>
              <Assign.Value><InArgument x:TypeArguments="x:String">{Password}</InArgument></Assign.Value>
            </Assign>
            <ui:HttpClient Password="{Password}" IsPassword="True" EndPoint="[&quot;https://jane:{Password}@contoso.com/&quot;]" />
            <ui:HttpClient.Headers>
              <InArgument x:TypeArguments="x:String" x:Key="ApiToken">{named}</InArgument>
            </ui:HttpClient.Headers>
            <ui:InvokeCode Language="CSharp" Code="var key = &quot;{code}&quot;; // was {Token}" />
            <ui:CommentOut><Sequence><WriteLine Text="{Token}" /></Sequence></ui:CommentOut>
            """.Replace("<ui:HttpClient.Headers>", "<ui:Request><ui:Request.Headers><scg:Dictionary x:TypeArguments=\"x:String, InArgument\">", StringComparison.Ordinal)
               .Replace("</ui:HttpClient.Headers>", "</scg:Dictionary></ui:Request.Headers></ui:Request>", StringComparison.Ordinal),
            attributes: $"local:Main.in_Password=\"{Password}\"", members: "<x:Members><x:Property Name=\"in_Password\" Type=\"InArgument(x:String)\" /></x:Members>"));
        _fixture.Write("P/Login.cs", $$"""
            public class Login
            {
                // Before: {{Token}}
                private const string Password = "{{Password}}";
                private readonly string _text = $"id={{code}} for {Environment.UserName}";
            }
            """);
        _fixture.Write("P/Data/settings.json", $$"""{ "Erp": { "Password": "{{Password}}" } }""");
        _fixture.Write("P/Data/app.config", $"""<configuration><appSettings><add key="Password" value="{Password}" /></appSettings></configuration>""");
        _fixture.Write("P/Data/Program.settings", $"""<SettingsFile><Settings><Setting Name="Password"><Value>{Password}</Value></Setting></Settings><!-- {Token} --></SettingsFile>""");
        _fixture.Write("P/.settings/Release/settings-0123456789abcdef.json", $$"""{ "Super.AppInsights.ClientSecret": "{{Password}}", "Super.Extensions.Note": "{{Token}}" }""");
        _fixture.Write("P/Data/Config.xlsx", ScanFixture.Workbook(["Name", "Value"], ["ErpPassword", Password]));
        _fixture.Write($"P/Data/{Token}.json", $$"""{ "{{Token}}": "{{Token}}" }""");
        _fixture.Write($"P/{Token}.xaml", $"<Activity {Token}");
        _fixture.Write("P/Data/broken.json", $$"""{ "Password": "{{Password}}", """);

        var scan = await _fixture.ScanAsync(1, _fixture.Estate);
        var workflows = scan.Secrets("estate/P", "workflows");
        string[] expected = ["AWS access key ID", "GitHub token", "password", "token", "URL password"];
        Assert.Equal(expected, workflows.Where(item => item.Contains(" Main.xaml ", StringComparison.Ordinal)).Select(item => item.Split(": ")[1]).Distinct().Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(["SUPER-SEC-001 Login.cs line 3: GitHub token", "SUPER-SEC-001 Login.cs line 4: password", "SUPER-SEC-001 Login.cs line 5: AWS access key ID"],
            workflows.Where(item => item.Contains(" Login.cs ", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        var configuration = scan.Secrets("estate/P", "configuration");
        foreach (string place in new[]
        {
            "project.json projectDescription: GitHub token", "Data/settings.json Erp.Password: password", "Data/app.config Password: password", "Data/Program.settings",
            ".settings/Release/settings-0123456789abcdef.json Super.AppInsights.ClientSecret: ", ".settings/Release/settings-0123456789abcdef.json Super.Extensions.Note: GitHub token",
            "Data/Config.xlsx Settings!B2: password", "Data/(hidden: GitHub token) (hidden: GitHub token): GitHub token", "Data/broken.json"
        }) Assert.Contains(configuration, item => item.StartsWith("SUPER-SEC-002 " + place, StringComparison.Ordinal));
        Assert.Contains("(hidden: GitHub token): The file cannot be read.", Scan.Texts(scan.Process("estate/P")));
        AssertHidden(scan, Password, Token, code, named);
    }

    // The same workflows go through SUPER-SEC-001 in the UiPath CLI. Their display names say which activities the rule reports.
    [Theory]
    [InlineData("VisualBasic")]
    [InlineData("CSharp")]
    public async Task FindsWhatTheAnalyzerRuleFinds(string language)
    {
        string text = Synthetic.Fill(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "tools", "robot-checks", "rules", language, "Main.xaml")));
        _fixture.Write("P/project.json", ScanFixture.Manifest(language: language));
        _fixture.Write("P/Main.xaml", text);
        var scan = await _fixture.ScanAsync(1, _fixture.Estate);
        string[] lines = text.Split('\n');
        // The activity that a line belongs to is the last one with a display name above it.
        string Activity(string location) => lines.Take(int.Parse(location["line ".Length..])).Last(line => line.Contains("DisplayName=", StringComparison.Ordinal)).Split("DisplayName=\"")[1].Split('"')[0];
        Assert.Equal(lines.Where(line => line.Contains("DisplayName=\"SUPER-SEC-001", StringComparison.Ordinal)).Select(line => line.Split("DisplayName=\"")[1].Split('"')[0]),
            scan.Items("estate/P", "secrets/workflows").Select(item => Activity(item.GetProperty("location").GetString()!)).Distinct());
        AssertHidden(scan, Password, Token);
    }

    [Fact]
    public async Task FindsEveryKnownFormatInCodeAndConfiguration()
    {
        foreach (var (example, i) in Synthetic.Formats.Select((example, i) => (example, i)))
        {
            string literal = JsonSerializer.Serialize(example.Text.Replace("\n", "\\n", StringComparison.Ordinal), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            _fixture.Write($"P/Code{i}.cs", $"class C {{ string text = {literal.Replace("\\\\n", "\\n", StringComparison.Ordinal)}; }}");
            _fixture.Write($"P/Data/file{i}.json", $$"""{ "text": {{JsonSerializer.Serialize(example.Text)}} }""");
        }
        _fixture.Project("P");
        var scan = await _fixture.ScanAsync(1, _fixture.Estate);
        string workflows = string.Join('\n', scan.Secrets("estate/P", "workflows")), configuration = string.Join('\n', scan.Secrets("estate/P", "configuration"));
        foreach (var (example, i) in Synthetic.Formats.Select((example, i) => (example, i)))
        {
            Assert.Contains($"Code{i}.cs line 1: {example.Kind}", workflows, StringComparison.Ordinal);
            Assert.Contains($"Data/file{i}.json text: {example.Kind}", configuration, StringComparison.Ordinal);
        }
        Assert.False(Synthetic.Reveals(scan.Json + scan.Csv + scan.Sarif + scan.Output));
    }

    [Fact]
    public async Task ErrorsNeverQuoteASecret()
    {
        string missing = Path.Combine(_fixture.Root, Token);
        foreach (string[] args in new[] { [missing], ["--repos", missing], ["--feed", missing], [_fixture.Estate, "--analysis", missing], new[] { _fixture.Estate, "--" + Token } })
        {
            var (code, output, error) = await _fixture.RunAsync(args);
            Assert.Equal(2, code);
            Assert.DoesNotContain(Token, output + error, StringComparison.Ordinal);
        }
        _fixture.Project("P");
        string list = Path.Combine(_fixture.Root, "list.txt");
        File.WriteAllText(list, $"https://jane:{Password}@contoso.invalid/orders\nhttps://{Token}@contoso.invalid/invoices.git\n{missing}\n");
        var scan = await _fixture.ScanAsync(3, "--repos", list);
        const string reason = "Use an https or ssh address without a password or token. Git asks its own credential helper.";
        Assert.Equal(["line 1 of the list: " + reason, "line 2 of the list: " + reason, "line 3 of the list: The folder does not exist."], scan.Problems);
        AssertHidden(scan, Password, Token);
    }

    // A short password has no known format, so only its place in the address tells that it must not appear.
    [Fact]
    public async Task ARefusedAddressIsNeverQuoted()
    {
        const string value = "Tulip7302";
        string[] addresses =
        [
            "https://oauth2:{0}@contoso.invalid", "https://{0}@contoso.invalid", "https://jane:12/{0}@contoso.invalid", "ssh://jane:{0}@contoso.invalid", "ssh://jane%3A{0}@contoso.invalid",
            "https://contoso.invalid/orders.git?access_token={0}", "https://contoso.invalid/orders.git#{0}", "https://contoso.invalid/orders.git&token={0}",
            "https://contoso.invalid/orders.git%3Ftoken={0}", "git@contoso.invalid:orders.git?token={0}", "git@contoso.invalid:orders.git#{0}",
            "jane:{0}@contoso.invalid", "https:/contoso.invalid/orders.git?token={0}", "http://contoso.invalid/{0}", "ext::sh -c {0}"
        ];
        string list = Path.Combine(_fixture.Root, "list.txt");
        foreach (string secret in new[] { value, Token })
        {
            File.WriteAllLines(list, ["# Tokens in every place", .. addresses.Select(address => string.Format(System.Globalization.CultureInfo.InvariantCulture, address, secret))]);
            var scan = await _fixture.ScanAsync(3, "--repos", list);
            Assert.Equal(Enumerable.Range(2, addresses.Length).Select(line => $"line {line} of the list"), scan.Problems.Select(problem => problem.Split(':')[0]));
            foreach (string text in new[] { scan.Json, scan.Csv, scan.Sarif, scan.Output }) Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertHidden(Scan scan, params string[] values)
    {
        foreach (string text in new[] { scan.Json, scan.Csv, scan.Sarif, scan.Output })
            foreach (string value in values)
                foreach (string form in new[]
                {
                    value, Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('='), Convert.ToHexString(Encoding.UTF8.GetBytes(value)), WebUtility.UrlEncode(value),
                    WebUtility.HtmlEncode(value), new string([.. value.Reverse()]), value[..10], value[^10..]
                }) Assert.DoesNotContain(form, text, StringComparison.OrdinalIgnoreCase);
    }
}
