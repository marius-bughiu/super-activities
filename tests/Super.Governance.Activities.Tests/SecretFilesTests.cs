using System.IO.Compression;
using System.Text.RegularExpressions;
using Xunit;

namespace Super.Governance.Activities.Tests;

public sealed class SecretFilesTests : IDisposable
{
    private const string Rule = "SUPER-SEC-002";
    private static readonly string Password = Synthetic.Get("password"), Token = Synthetic.Get("github");
    private readonly string _folder = Directory.CreateTempSubdirectory("super-governance-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void ReportsTheFileAndTheKeyOfEachCredential()
    {
        Write("project.json", $$"""{ "description": "Sign in with {{Token}}" }""");
        Write("appsettings.json", $$"""
            {
              // Comments and trailing commas are common in this file.
              "Orders": { "ConnectionString": "Server=db;User Id=orders;Password={{Password}}", "Keys": ["x", "{{Token}}"], },
              "Settings": [{ "name": "OrderApiToken", "value": "{{Synthetic.Get("random")}}" }],
            }
            """);
        Write("app.config", $"""
            <configuration><appSettings><add key="SmtpPassword" value="{Password}" /></appSettings>
            <userSettings><setting name="ClientSecret"><value>{Password}</value></setting></userSettings></configuration>
            """);
        Write("Data/values.yaml", $"database:\n  password: {Password}\n  - {Token}\n");
        Write(".env.local", $"# Local\nexport DB_PASSWORD='{Password}'\n");
        Write("keys/service.pem", $"-----BEGIN PRIVATE KEY-----\n{Synthetic.Text(64)}\n-----END PRIVATE KEY-----\n");
        // A template that is not valid JSON is read line by line.
        Write("template.json", $$"""
            { "Id": VARIABLE_ID,
              "Password": "{{Password}}",
              "ApiKey": null,
            """);
        Write("Data/Config.xlsx", Workbook($"""
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="s"><v>2</v></c></row>
            <row r="2"><c r="A2" t="inlineStr"><is><t>OrderPassword</t></is></c><c r="B2" t="str"><f>"x"&amp;"{Password}"</f><v>{Password}</v></c></row>
            <row r="3"><c r="A3" t="str"><v>Notes</v></c><c r="C3" t="str"><v>{Token}</v></c></row>
            <row r="4"><c r="A4" t="str"><v>OrderSystemPassword</v></c><c r="B4" t="str"><v>OrderSystemPassword</v></c></row>
            """));

        Assert.Equal(
        [
            ".env.local: hardcoded password in DB_PASSWORD.",
            "Data/Config.xlsx: hardcoded GitHub token in Settings!C3.",
            "Data/Config.xlsx: hardcoded password in Settings!B2.",
            "Data/values.yaml: hardcoded GitHub token in line 3.",
            "Data/values.yaml: hardcoded password in password.",
            "app.config: hardcoded password in SmtpPassword.",
            "app.config: hardcoded secret in ClientSecret.",
            "appsettings.json: hardcoded GitHub token in Orders.Keys[1].",
            "appsettings.json: hardcoded connection string password in Orders.ConnectionString.",
            "appsettings.json: hardcoded token in Settings[0].value.",
            "keys/service.pem: hardcoded private key in line 1.",
            "project.json: hardcoded GitHub token in description.",
            "template.json: hardcoded password in Password.",
        ], Messages());
    }

    // An old credential that somebody commented out still ships with the package.
    [Theory]
    [InlineData("appsettings.json", "{\n  // before May: @@github@@\n  \"Region\": \"west\", /* first\r\n  @@github@@ */\n}\n// @@github@@",
        "GitHub token in line 2", "GitHub token in line 4", "GitHub token in line 6")]
    [InlineData("appsettings.json", "// @@github@@\n{ \"Url\": \"https://contoso.com//orders\" }", "GitHub token in line 1")]
    [InlineData("appsettings.json", "{\n  // \"Password\": \"@@password@@\",\n  // \"Password\": \"<your password>\"\n  \"Region\": \"west\"\n}", "password in line 2")]
    [InlineData("appsettings.json", "{ // The password is set in Orchestrator, see \"Assets\".\n}")]
    [InlineData("app.config", "<configuration>\r\n  <!-- <add key=\"ApiToken\" value=\"@@github@@\" />\r\n  @@github@@ -->\r\n</configuration>\n<!--@@github@@-->",
        "GitHub token in ApiToken", "GitHub token in line 3", "GitHub token in line 5")]
    [InlineData("app.config", "<a>\n<!-- until May\n<add key=\"SmtpPassword\" value=\"@@password@@\" /> -->\n<!-- <add key=\"DbPassword\" value=\"{0}\" /> --></a>", "password in SmtpPassword")]
    [InlineData("app.config", "<a>\n<!-- a < b & c\n@@github@@ -->\n<!-- The password is set in Orchestrator. --></a>", "GitHub token in line 3")]
    public void ReportsACredentialInAComment(string file, string text, params string[] findings)
    {
        Write(file, Synthetic.Fill(text));
        Assert.Equal(findings.Select(finding => $"{file}: hardcoded {finding}."), Messages());
    }

    [Fact]
    public void ReportsAPrivateKeyInAComment()
    {
        Write("app.config", $"<a>\n<!--\n-----BEGIN PRIVATE KEY-----\n{Synthetic.Text(64)}\n-----END PRIVATE KEY-----\n--></a>");
        Assert.Equal(["app.config: hardcoded private key in line 3."], Messages());
    }

    // A property called value gets its name from the property next to it or from the object around it.
    [Theory]
    [InlineData("""{ "parameters": { "adminPassword": { "value": "@@password@@" } } }""", "parameters.adminPassword.value")]
    [InlineData("""{ "adminPassword": [{ "Value": "@@password@@" }] }""", "adminPassword[0].Value")]
    [InlineData("""{ "settings": { "name": "adminPassword", "value": "@@password@@" } }""", "settings.value")]
    [InlineData("""{ "adminPassword": { "name": "Region", "value": "@@password@@" } }""", null)]
    [InlineData("""{ "adminPassword": { "reference": "@@password@@" }, "value": "@@password@@" }""", null)]
    public void NamesNestedJsonValues(string json, string? location)
    {
        Write("parameters.json", Synthetic.Fill(json));
        Assert.Equal(location is null ? [] : [$"parameters.json: hardcoded password in {location}."], Messages());
    }

    // Load Configuration returns a number as text, so a numeric password works without quotes.
    [Theory]
    [InlineData("""{ "Password": 48217596 }""", "Password")]
    [InlineData("""{ "Orders": { "Password": [48217596] } }""", "Orders.Password[0]")]
    [InlineData("""{ "Settings": { "name": "Password", "value": 48217596 } }""", "Settings.value")]
    [InlineData("""{ "Password": 0, "Secret": 123, "PasswordLength": 48217596, "Order": 48217596 }""", null)]
    public void ReadsNumericPasswords(string json, string? location)
    {
        Write("appsettings.json", json);
        Assert.Equal(location is null ? [] : [$"appsettings.json: hardcoded password in {location}."], Messages());
    }

    // Load Configuration accepts these forms. The value is not on the line of its key.
    [Theory]
    [InlineData("password: |\n  @@password@@\nuser: orders", "password")]
    [InlineData("password: >-  # Folded\n\n    @@password@@\n", "password")]
    [InlineData("db:\r\n  \"password\": |2+\r\n    @@password@@\r\n  user: orders\r\n", "password")]
    [InlineData("- password: !!str |\n    @@password@@\n  user: orders", "password")]
    [InlineData("password:\n  \"@@password@@\"\n", "password")]
    [InlineData("password: |\n  Tulip=@@password@@\n", "password")]
    [InlineData("password: |\n  first line\n  @@password@@\n", "password")]
    // The key ends where the indentation does.
    [InlineData("password: |\nuser: @@password@@", null)]
    [InlineData("- password: |\n  user: @@password@@", null)]
    [InlineData("notes: |\n  @@password@@\n", null)]
    // An embedded file and nested keys have names of their own.
    [InlineData("run: |\n  echo start\n  password: @@password@@\n", "password")]
    [InlineData("run: |\n  db_password: @@password@@\n  echo end\n", "db_password")]
    [InlineData("password:\n  region:\n    name: @@password@@\n", null)]
    // A comment is no value, neither below the key nor behind it.
    [InlineData("smtp:\n  password:\n    # Filled at deployment by the release pipeline\n  port: 25\n", null)]
    [InlineData("password: # set in Orchestrator\n# by the release pipeline\nuser: orders\n", null)]
    [InlineData("password: \"\" # set in Orchestrator\n", null)]
    [InlineData("password: null  # set in Orchestrator\n", null)]
    [InlineData("password:\n  '' # set in Orchestrator\n", null)]
    [InlineData("password:\n  # production\n  @@password@@ # until May\n", "password")]
    [InlineData("password:\n# production\n  @@password@@\n", "password")]
    [InlineData("password: |\n  #@@password@@\n", "password")]
    [InlineData("password: |\n  # @@password@@\n", "password")]
    [InlineData("password: \"a #@@password@@\"\n", "password")]
    [InlineData("password: |\n  $orders-@@password@@\n", "password")]
    // Lines of a script that read a password and hold none.
    [InlineData("- powershell: |\n    $server = $env:ORDER_SERVER\n    $password = ConvertTo-SecureString $env:ORDER_LOGIN -AsPlainText -Force\n    Deploy -Server $server\n  displayName: Deploy\n", null)]
    [InlineData("run: |\n  $user = $env:ROBOT_USER\n  $password = Read-Host -AsSecureString\n", null)]
    [InlineData("run: >\n  $database = \"orders\"\n  $pwd = Get-Location\n", null)]
    public void NamesYamlValuesBelowTheirKey(string yaml, string? location)
    {
        Write("settings.yaml", Synthetic.Fill(yaml));
        Write("settings.ini", "password: |\n");
        Assert.Equal(location is null ? [] : [$"settings.yaml: hardcoded password in {location}."], Messages());
    }

    // One line can hold several pairs. The location is the name next to the value.
    [Theory]
    [InlineData("a.yaml", "db: {user: orders, password: @@password@@}", "password")]
    [InlineData("a.yaml", "- { user: orders, password: \"@@password@@\" } # until May", "password")]
    [InlineData("a.yaml", "db: {smtp: {port: 25, 'password': '@@password@@'}, user: orders}", "password")]
    [InlineData("a.yaml", "db: {greeting: it's, password: @@password@@}", "password")]
    [InlineData("a.yaml", "db: {greeting: \"a, {b\", password: @@password@@", "password")]
    [InlineData("a.yaml", "password: [null, @@password@@]", "password")]
    [InlineData("a.yaml", "- password: [[@@password@@]]", "password")]
    [InlineData("a.toml", "db = { user = \"orders\", password = \"@@password@@\" }", "password")]
    [InlineData("a.env", "DB={\"user\":\"orders\",\"password\":\"@@password@@\"}", "password")]
    [InlineData("a.json", "{ \"db\": { \"password\": \"@@password@@\" },\n broken", "password")]
    [InlineData("a.env", "export DB={\"password\":48217596}", "password")]
    [InlineData("a.env", "export PASSWORD=[\"@@password@@\"]", "PASSWORD")]
    [InlineData("a.yaml", "x: {password: @@password@@}", "password")]
    [InlineData("a.yaml", "x: {p: 1, y: {password: @@password@@}}", "password")]
    [InlineData("a.yaml", "db: &default {password: @@password@@}", "password")]
    [InlineData("a.yaml", "password: !!seq [@@password@@]", "password")]
    [InlineData("a.yaml", "\"orders db\": {password: @@password@@}", "password")]
    [InlineData("a.yaml", "password:\n  {password: @@password@@}", "password")]
    [InlineData("a.yaml", "password:\n  {user: orders,\n  pwd: @@password@@}", "pwd")]
    [InlineData("a.yaml", "password:\n  [null,\n  @@password@@] # until May", "password")]
    [InlineData("a.yaml", "password:\n  {region: [@@password@@]}", null)]
    [InlineData("a.yaml", "db: {greeting: 'it''s # fine', password: @@password@@}", "password")]
    [InlineData("a.yaml", "db: {greeting: 'a'', {b', password: @@password@@}", "password")]
    [InlineData("a.yaml", "db: {greeting: '''', password: 'a''@@password@@'}", "password")]
    [InlineData("a.yaml", "password: 'a''s #@@password@@' # until May", "password")]
    [InlineData("a.yaml", "db: [password: @@password@@]", "password")]
    [InlineData("a.yaml", "db: [\"password\":@@password@@]", "password")]
    [InlineData("a.yaml", "db: [password:@@password@@]", null)] // One value with a colon in it.
    [InlineData("a.yaml", "db: {password: \"${PASSWORD}\", user: orders}", null)]
    [InlineData("a.yaml", "db: {password: null, user: @@password@@}", null)]
    [InlineData("a.yaml", "password: {{ orders_password }}", null)]
    [InlineData("a.yaml", "password: {region: [@@password@@]}", null)]
    // Quotation marks around a name, behind an anchor and without an end.
    [InlineData("a.yaml", "- \"db,password\": [@@password@@]", "db,password")]
    [InlineData("a.yaml", "db: {greeting: &label \"a # b\", password: @@password@@}", "password")]
    [InlineData("a.yaml", "db: {greeting: !!str &label 'a, {b', password: @@password@@}", "password")]
    [InlineData("a.yaml", "db: {greeting: 'tis, password: \"@@password@@\"}", "password")]
    [InlineData("a.yaml", "db: {database password: @@password@@}", "database password")]
    [InlineData("a.yaml", "orders db: {password: @@password@@}", "password")]
    // A collection ends at its bracket or where the indentation does, not at the end of the line.
    [InlineData("a.yaml", "db: {password: @@password@@, greeting: \"hello\n  world\"}", "password")]
    [InlineData("a.yaml", "db: {greeting: \"hello\n\n  world # 1\", password: @@password@@}", "password")]
    [InlineData("a.yaml", "db: {password: \"a\r\n  @@password@@\"}\r\n", "password")]
    [InlineData("a.yaml", "db: {password:\n  @@password@@}", "password")]
    [InlineData("a.yaml", "- db: {\n    user: orders, password: @@password@@\n  }\n  user: orders", "password")]
    [InlineData("a.yaml", "db: {user: orders,\n# until May\n  password: @@password@@}", "password")]
    [InlineData("a.yaml", "db:\n  {user: orders,\n  password: @@password@@}", "password")]
    [InlineData("a.yaml", "db: {user: orders\npassword: @@password@@", "password")]
    [InlineData("a.yaml", "db: ['a,\npassword: @@password@@", "password")]
    [InlineData("a.yaml", "run: |\n  db = {\n    user = orders\n    password = @@password@@\n  }\n", "password")]
    [InlineData("a.toml", "password = [\n  \"\", # until May\n  \"@@password@@\",\n]\n[orders]\n", "password")]
    [InlineData("a.env", "DB={\nPASSWORD=@@password@@", "PASSWORD")]
    // Indentation means nothing in TOML. A list without its last bracket ends at the next statement.
    [InlineData("a.toml", "password = [\n\"@@password@@\"\n]", "password")]
    [InlineData("a.toml", "password = [ # until May\n\"a=b\",\n# old\n'@@password@@',\n]\nuser = \"orders\"", "password")]
    [InlineData("a.toml", "db = { password = [\n[\n\"@@password@@\"]] }", "password")]
    [InlineData("a.toml", "password = [\n\"a\",\nuser = \"@@password@@\"", null)]
    [InlineData("a.toml", "password = [\n\"a\",\n\"my user\" . name = \"@@password@@\"", null)]
    [InlineData("a.toml", "password = [\n\"a\",\n[[orders]] # until May\nuser = \"@@password@@\"", null)]
    [InlineData("a.toml", "password = [\n[true],\n[\"@@password@@\"]\n]", "password")]
    [InlineData("a.yaml", "password: [\n\"@@password@@\"\n]", null)] // This is not valid.
    // Text between three quotation marks can have several lines.
    [InlineData("a.toml", "db = { password = \"\"\"@@password@@\"\"\" }", "password")]
    [InlineData("a.toml", "db = { user = '''a, {b''', password = '''@@password@@''' }", "password")]
    [InlineData("a.toml", "password = [\"\"\"\n@@password@@\"\"\", \"\"]", "password")]
    [InlineData("a.toml", "password = \"\"\"@@password@@\"\"\" # until May", "password")]
    [InlineData("a.toml", "  password = \"\"\"\r\n@@password@@\r\n\"\"\"\r\nuser = \"orders\"", "password")]
    [InlineData("a.toml", "password = '''\n@@password@@'''", "password")]
    [InlineData("a.toml", "password = \"\"\"\na \\\"\"\" @@password@@\"\"\"", "password")]
    [InlineData("a.toml", "password = \"\"\"\"@@password@@\"\"\"\"\"\nuser = \"orders\"", "password")]
    [InlineData("a.toml", "password = \"\"\"\"\"\"\nuser = \"@@password@@\"", null)]
    [InlineData("a.toml", "password = \"\"\"\nuser = \"orders\"", null)]
    [InlineData("a.toml", "notes = \"\"\"\npassword = @@password@@\n\"\"\"", "password")]
    // These stand for a value.
    [InlineData("a.yaml", "db: {password: orders${PASSWORD}, user: a}", null)]
    [InlineData("a.yaml", "db: {password: settings[0], user: a}", null)]
    public void NamesEachValueInBraces(string file, string text, string? location)
    {
        Write(file, Synthetic.Fill(text));
        Assert.Equal(location is null ? [] : [$"{file}: hardcoded password in {location}."], Messages());
    }

    // *name stands for the text behind &name. The name itself is no credential.
    [Theory]
    [InlineData("a: &orders \"\"\npassword: [*orders]", null)]
    [InlineData("a: &orders \"\"\npassword: *orders", null)]
    [InlineData("a: &orders \"\"\npassword:\n  *orders", null)]
    [InlineData("a: &orders {b: c}\ndb: {password: *orders}", null)]
    [InlineData("db: {password: *orders, user: a}", null)]
    [InlineData("password: &orders \"\"", null)]
    [InlineData("password: &orders\nuser: a", null)]
    [InlineData("password: [\"*@@password@@\"]", "password")]
    [InlineData("password: '*@@password@@'", "password")]
    [InlineData("password: &orders\n  @@password@@", "password")]
    [InlineData("a: &orders @@password@@ # until May\npassword: *orders", "password")]
    [InlineData("a: &orders !!str \"@@password@@\"\ndb: {password: *orders}", "password")]
    [InlineData("a: [&orders 'a, @@password@@']\npassword:\n  - x\n  - password: *orders", "password")]
    [InlineData("- &orders @@password@@\n- password: *orders", "password")]
    [InlineData("\"a: b\" : &orders @@password@@\npassword: *orders", "password")]
    // Here the anchor belongs to the name.
    [InlineData("db: {&orders user: a, password: *orders}", "password")]
    [InlineData("db:\n  &orders user: \"\"\npassword: *orders", "password")]
    [InlineData("- !!str &orders \"@@password@@\" : a\n- password: *orders", "password")]
    [InlineData("a: &orders @@password@@\n&orders ~: b\npassword: *orders", null)]
    // The last anchor above counts.
    [InlineData("a: &orders @@password@@\npassword: *orders\nb: &orders \"\"", "password")]
    [InlineData("a: &orders @@password@@\nb: &orders\npassword: *orders", null)]
    [InlineData("a: &orders @@password@@\nb: &orders {c: d}\npassword: *orders", null)]
    [InlineData("a: &orders @@password@@\nb: [&orders {c: d}]\npassword: *orders", null)]
    [InlineData("a: &orders @@password@@\n---\npassword: *orders", null)]
    [InlineData("password: *orders\na: &orders @@password@@", null)]
    // In a comment or a text the same characters are no anchor.
    [InlineData("a: &orders @@password@@\n# old: &orders \"\"\npassword: *orders", "password")]
    [InlineData("a: &orders @@password@@ # was &orders \"\"\npassword: *orders", "password")]
    [InlineData("a: &orders @@password@@\nb: \"see\n  c: &orders x\"\npassword: *orders", "password")]
    [InlineData("a: &orders @@password@@\nb: 'see: &orders x'\npassword: *orders", "password")]
    [InlineData("- a: &orders @@password@@\n  run: |\n    a: &orders x\n\n    b\n  password: *orders", "password")]
    [InlineData("- a: &orders @@password@@\n- |\n  &orders x\n- password: *orders", "password")]
    [InlineData("a: b\ndata: |\n  a: &orders @@password@@\n  password: *orders", "password")]
    // An anchor says nothing about the value.
    [InlineData("db: {password: &orders null}", null)]
    [InlineData("db: {password: &orders , user: a}", null)]
    [InlineData("db: {password: &orders}", null)]
    [InlineData("password: &orders null", null)]
    [InlineData("password: !!str &orders ${PASSWORD} # until May", null)]
    [InlineData("password: &orders ~ # until May", null)]
    [InlineData("password: &orders @@password@@", "password")]
    [InlineData("db: {password: &orders @@password@@}", "password")]
    [InlineData("password: &orders \"a #@@password@@\"", "password")]
    [InlineData("password:\n  &orders \"a #@@password@@\"", "password")]
    [InlineData("password: !<tag:yaml.org,2002:str> \"\"", null)]
    [InlineData("db: {user: !<tag:yaml.org,2002:str> \"a, b\", password: !<tag:yaml.org,2002:str> '@@password@@'}", "password")]
    public void FollowsAnAliasInYaml(string yaml, string? location)
    {
        Write("settings.yaml", Synthetic.Fill(yaml));
        Assert.Equal(location is null ? [] : [$"settings.yaml: hardcoded password in {location}."], Messages());
    }

    [Theory]
    [InlineData("a.env", "PASSWORD=*@@password@@", "PASSWORD")]
    [InlineData("a.properties", "password://@@password@@", "password")]
    [InlineData("a.ini", "password: //@@password@@", "password")]
    [InlineData("a.env", "DB={password://@@password@@}", "password")]
    public void KeepsSignsOfAValue(string file, string text, string location)
    {
        Write(file, Synthetic.Fill(text));
        Assert.Equal([$"{file}: hardcoded password in {location}."], Messages());
    }

    [Fact]
    public void ReportsAPrivateKeyInBraces()
    {
        string key = $"-----BEGIN PRIVATE KEY-----\n  {Synthetic.Text(64)}\n  -----END PRIVATE KEY-----";
        Write("a.yaml", $"db: {{user: orders,\n  key: \"{key}\",\n  password: {Password}}}");
        Assert.Equal(["a.yaml: hardcoded password in password.", "a.yaml: hardcoded private key in line 2."], Messages());
    }

    // The part before "://" is not the name of the value, also outside braces.
    [Theory]
    [InlineData("a.yaml", "db: [\"@@url@@\"]", "db")]
    [InlineData("a.yaml", "db: [ @@url@@, b ]", "db")]
    [InlineData("a.yaml", "db: {url: @@url@@}", "url")]
    [InlineData("a.yaml", "db: {@@url@@}", "line 1")]
    [InlineData("a.yaml", "db:\n  - \"@@url@@\"", "line 2")]
    [InlineData("a.yaml", "db:\n  - @@url@@", "line 2")]
    [InlineData("a.toml", "db = [\"@@url@@\"]", "db")]
    [InlineData("a.ini", "@@url@@", "line 1")]
    public void KeepsAnAddressWhole(string file, string text, string location)
    {
        Write(file, text.Replace("@@url@@", $"https://orders:{Synthetic.Fill("@@password@@")}@files.contoso.com/export"));
        Assert.Equal([$"{file}: hardcoded URL password in {location}."], Messages());
    }

    // Each token gives one finding, wherever it is on the line.
    [Theory]
    [InlineData("db: {token: @@github@@}", "token")]
    [InlineData("db: {token: '@@github@@}", "token")]
    [InlineData("db: {token: '@@github@@\n  '}", "token")]
    [InlineData("db: {token: ''} # @@github@@", "line 1")]
    [InlineData("[@@github@@]", "line 1")]
    public void ATokenInBracesGivesOneFinding(string yaml, string location)
    {
        Write("settings.yaml", Synthetic.Fill(yaml));
        Assert.Equal([$"settings.yaml: hardcoded GitHub token in {location}."], Messages());
    }

    // The older formats have no comment behind a value.
    [Theory]
    [InlineData(".env.local", "DB_PASSWORD= # set in Orchestrator", false)]
    [InlineData("settings.toml", "password = \"\" # set in Orchestrator", false)]
    [InlineData("settings.toml", "password = \"@@password@@\" # until May", true)]
    [InlineData("settings.ini", "password=a #@@password@@", true)]
    [InlineData("settings.properties", "password=a #@@password@@", true)]
    public void CommentsBehindAValueDependOnTheFormat(string file, string text, bool found)
    {
        Write(file, Synthetic.Fill(text));
        Assert.Equal(found ? 1 : 0, Messages().Length);
    }

    // An old token in a comment is still in the package.
    [Theory]
    [InlineData("password: # @@github@@\n", "password")]
    [InlineData("password: \"\" # @@github@@\n", "password")]
    [InlineData("password: | # @@github@@\n  ${PASSWORD}\n", "line 1")]
    [InlineData("password:\n  # @@github@@\n  ${PASSWORD}\n", "line 2")]
    [InlineData("password:\n  ${PASSWORD} # @@github@@\n", "line 2")]
    [InlineData("password:\n  ${PASSWORD}\n  # @@github@@\n", "line 3")]
    public void ReadsTokensInYamlComments(string yaml, string location)
    {
        Write("settings.yaml", Synthetic.Fill(yaml));
        Assert.Equal([$"settings.yaml: hardcoded GitHub token in {location}."], Messages());
    }

    // Each level looks at the lines below it, so nesting must not multiply the work.
    [Fact]
    public void DeepOrLongYamlDoesNotStallTheLineReader()
    {
        string nested = string.Concat(Enumerable.Range(0, 1500).Select(depth => $"{new string(' ', depth)}password:\n"));
        string blank = string.Concat(Enumerable.Repeat("password: |\n\n", 100_000)), text = "password:\n" + string.Concat(Enumerable.Repeat(" a\n", 300_000));
        Write("a.yaml", nested);
        Write("b.yaml", blank);
        Write("c.yaml", text);
        Write("d.yaml", $"password:{new string(' ', 250_000)}x\n{new string(' ', 250_000)}\npassword: |\n  {Password}\n");
        Write("e.yaml", string.Concat(Enumerable.Repeat("password:\n# a\n# b\n", 80_000)));
        foreach (var (name, piece) in new[] { ("g", "{"), ("h", "[a: "), ("i", "'"), ("j", "{a: '"), ("k", "\"\","), ("l", " #"), ("m", "&a "), ("n", "!a,"), ("o", "&a \""), ("p", "a a:"), ("q", "\\'"), ("t", "!< "), ("u", "!<a> "), ("v", "'''") })
        {
            string line = string.Concat(Enumerable.Repeat(piece, 200_000 / piece.Length));
            Write(name + ".yaml", $"db: {{{line}\n- a: {line}\n{line}");
            Write(name + ".toml", $"db = [{line}\na = {line}\n{line}");
        }
        foreach (var (name, line) in new[] { ("w", "a = ["), ("x", "a = \"\"\""), ("y", "password = '''"), ("z", "[\"\"\"\\") })
            Write(name + ".toml", string.Concat(Enumerable.Repeat(line + "\n", 100_000)));
        Write("w.yaml", string.Concat(Enumerable.Repeat("- a: |\n    &a b\n", 60_000)));
        Write("x.yaml", string.Concat(Enumerable.Range(0, 1400).Select(depth => $"{new string(' ', depth)}- a: &b {new string('-', 100)}\n")));
        Write("r.yaml", string.Concat(Enumerable.Range(0, 1400).Select(depth => $"{new string(' ', depth)}a: {{'}}\n")));
        Write("s.yaml", string.Concat(Enumerable.Repeat("a: {\n\n", 150_000)));
        Write("f.yaml", $"password: {new string('#', 250_000)}\npassword: '{string.Concat(Enumerable.Repeat("a#", 125_000))}\n");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(["d.yaml: hardcoded password in password."], Messages());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(90), watch.Elapsed.ToString());
    }

    // Excel uses the default namespace. Other programs write a prefix or the strict variant of the format.
    [Theory]
    [InlineData("", "")]
    [InlineData("x:", "")]
    [InlineData("x:", "strict")]
    [InlineData("", "untyped")]
    public void ReadsWorkbooksOfOtherPrograms(string prefix, string variant)
    {
        Write("Config.xlsx", Workbook($"""
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row>
            <row r="2"><c r="A2" t="inlineStr"><is><t>DbPassword</t></is></c><c r="B2" t="str"><v>{Password}</v></c></row>
            """, edit: (_, text) =>
        {
            if (variant == "strict")
                text = text.Replace("http://schemas.openxmlformats.org/spreadsheetml/2006/main", "http://purl.oclc.org/ooxml/spreadsheetml/main")
                    .Replace("http://schemas.openxmlformats.org/officeDocument/2006/", "http://purl.oclc.org/ooxml/officeDocument/");
            else if (variant == "untyped")
                text = Regex.Replace(text, " Type=\"[^\"]*\"", "");
            return prefix.Length == 0 ? text : Regex.Replace(text.Replace("xmlns=", "xmlns:x="), "<(/?)(?=[a-z])", "<$1" + prefix);
        }));
        Assert.Equal(["Config.xlsx: hardcoded password in Settings!B2."], Messages());
    }

    // A silent gap would look like a clean file.
    [Theory]
    [InlineData("xl/workbook.xml", "<sheet ", "<other ")]
    [InlineData("xl/workbook.xml", "r:id", "id")]
    [InlineData("xl/_rels/workbook.xml.rels", "sheet1.xml", "sheet2.xml")]
    [InlineData("xl/_rels/workbook.xml.rels", "sharedStrings.xml", "strings.xml")]
    [InlineData("xl/worksheets/sheet1.xml", "<v>1</v>", "<v>17</v>")]
    [InlineData("xl/worksheets/sheet1.xml", "<v>1</v>", "<v>x</v>")]
    public void NamesAWorkbookWithMissingParts(string part, string text, string replacement)
    {
        const string Rows = """<row r="1"><c r="A1" t="s"><v>1</v></c><c r="B1" t="s"/></row>""";
        Write("Config.xlsx", Workbook(Rows));
        Assert.Empty(Messages());
        Write("Config.xlsx", Workbook(Rows, edit: (name, content) => name == part ? content.Replace(text, replacement) : content));
        Assert.Equal(["Config.xlsx: could not be read and was not checked."], Messages());
    }

    [Fact]
    public void LeavesOtherFilesAndFoldersAlone()
    {
        string text = $"password = \"{Password}\" {Token}";
        foreach (string file in new[]
        {
            "Main.xaml", "Code.cs", "script.ps1", "notes.txt", "data.csv", "Input.xlsx", "~$Config.xlsx",
            ".local/cache.json", ".git/config.json", "node_modules/a.json", "Data/obj/a.json",
        })
            Write(file, text);
        Write("Data/Config.json", """{ "Password": "asset:OrderSystem", "PasswordAsset": "OrderSystem", "MaxRetryNumber": "3" }""");
        Assert.Empty(Messages());
        Assert.False(RuleRunner.Run(Rule, RuleRunner.Project(_folder)).HasErrors);
    }

    [Fact]
    public void NamesFilesThatItCannotRead()
    {
        Write("Config.xlsx", "not a workbook");
        Write("Settings.xlsx", Workbook("<row>"));
        Write("LargeConfig.xlsx", new byte[ProjectFiles.MaxBytes + 1]);
        // A small archive can expand to a large one or hold thousands of parts.
        Write("ExpandingConfig.xlsx", Workbook(new string(' ', 9 * 1024 * 1024)));
        Write("ManyPartsConfig.xlsx", Workbook("", extraParts: 300));
        string locked = Write("locked.json", $$"""{ "password": "{{Password}}" }""");
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(
            [
                "Config.xlsx: could not be read and was not checked.",
                "ExpandingConfig.xlsx: could not be read and was not checked.",
                "LargeConfig.xlsx: could not be read and was not checked.",
                "ManyPartsConfig.xlsx: could not be read and was not checked.",
                "Settings.xlsx: could not be read and was not checked.",
                "locked.json: could not be read and was not checked.",
            ], Messages());
        Assert.Contains("locked.json: hardcoded password in password.", Messages());
    }

    [Fact]
    public void ReadsAWorkbookThatExcelHoldsOpen()
    {
        string path = Write("Config.xlsx", Workbook($"""<row r="1"><c r="A1" t="str"><v>{Token}</v></c></row>"""));
        using var excel = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        Assert.Equal(["Config.xlsx: hardcoded GitHub token in Settings!A1."], Messages());
    }

    [Fact]
    public void StopsAtTheSizeAndCountLimits()
    {
        // Text past the limit is not read. The documentation says so.
        Write("a.json", new string(' ', ProjectFiles.MaxBytes) + Token);
        Assert.Empty(Messages());

        for (int i = 0; i < 17; i++)
            using (var file = File.Create(Path.Combine(_folder, $"b{i:D2}.ini")))
                file.SetLength(ProjectFiles.MaxBytes);
        Assert.Equal(["b15.ini: this project has more files than the rule reads. Check this and later files yourself."], Messages());

        foreach (string file in Directory.GetFiles(_folder))
            File.Delete(file);
        for (int i = 0; i <= ProjectFiles.MaxFiles; i++)
            Write($"c{i:D3}.ini", "");
        Assert.StartsWith("c500.ini: this project has more", Assert.Single(Messages()));

        foreach (string file in Directory.GetFiles(_folder))
            File.Delete(file);
        for (int i = 0; i < ProjectFiles.MaxFolders; i++)
            Directory.CreateDirectory(Path.Combine(_folder, $"d{i:D4}"));
        Assert.StartsWith("d1999: this project has more", Assert.Single(Messages()));
    }

    // Nothing here is a configuration file, but listing a folder also takes time and memory.
    [Fact]
    public void StopsInAFolderWithTooManyEntries()
    {
        Write("a/settings.ini", $"password = {Password}\n");
        Directory.CreateDirectory(Path.Combine(_folder, "b"));
        for (int i = 0; i < ProjectFiles.MaxEntries; i++)
            File.Create(Path.Combine(_folder, "b", $"{i:D5}.csv")).Dispose();
        Write("c/settings.ini", $"password = {Password}\n");
        var messages = Messages();
        Assert.Equal(2, messages.Length);
        Assert.Equal("a/settings.ini: hardcoded password in password.", messages[0]);
        Assert.Matches(@"\Ab/\d{5}\.csv: this project has more files than the rule reads\.", messages[1]);
    }

    [Fact]
    public void LongRunsOfSpacesDoNotStallTheLineReader()
    {
        string gap = new(' ', 250_000);
        Write("padded.ini", $"note = a{gap}b\n{gap}\r\n-{gap}#\n{gap}password{gap}={gap}{Password}   \r\n");
        Assert.Equal(["padded.ini: hardcoded password in password."], Messages());
    }

    // One pattern needs hours for this value. The file keeps its findings and later files are read.
    [Fact]
    public void AFileThatTakesTooLongGetsItsOwnFinding()
    {
        Write("a.ini", $"password = {Password}\nclient_secret = {string.Concat(Enumerable.Repeat("% ", 100_000))}a\n");
        Write("b.ini", $"password = {Password}\n");
        Assert.Equal(
        [
            "a.ini: hardcoded password in password.",
            "a.ini: took too long and was not checked completely.",
            "b.ini: hardcoded password in password.",
        ], Messages());
    }

    [Fact]
    public void DoesNotFollowLinksOutOfTheProject()
    {
        var outside = Directory.CreateTempSubdirectory("super-governance-outside-");
        try
        {
            string secret = Path.Combine(outside.FullName, "secret.json");
            File.WriteAllText(secret, $$"""{ "password": "{{Password}}" }""");
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(_folder, "linked"), outside.FullName);
                File.CreateSymbolicLink(Path.Combine(_folder, "alias.json"), secret);
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException) { return; }
            Assert.Empty(Messages());
        }
        finally { outside.Delete(recursive: true); }
    }

    [Fact]
    public void AFileInTheCloudIsNotLeftOut()
    {
        if (!OperatingSystem.IsWindows()) return;
        Write("a.json", $$"""{ "password": "{{Password}}" }""");
        CloudFile.Mark(Path.Combine(_folder, "a.json"));
        Assert.Equal(["a.json: could not be read and was not checked."], Messages());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative/folder")]
    public void NeedsAnAbsoluteProjectFolder(string? folder) =>
        Assert.False(RuleRunner.Run(Rule, RuleRunner.Project(folder)).HasErrors);

    [Fact]
    public void IgnoresAFolderThatNoLongerExists() =>
        Assert.False(RuleRunner.Run(Rule, RuleRunner.Project(Path.Combine(_folder, "missing"))).HasErrors);

    [Fact]
    public void SuppressesOneFileOrOneKey()
    {
        Write("Tests/data.json", $$"""{ "password": "{{Password}}", "token": "{{Token}}" }""");
        Assert.Equal(2, Messages().Length);
        Assert.Empty(Messages(("Suppressions", "tests/*")));
        Assert.Equal(["Tests/data.json: hardcoded GitHub token in token."], Messages(("Suppressions", "Tests\\data.json|pass*")));
    }

    [Fact]
    public void HidesACredentialInAFileName()
    {
        Write($"{Token}.json", $$"""{ "password": "{{Password}}" }""");
        Assert.Equal("A file with a credential in its name: hardcoded password in password.", Assert.Single(Messages()));
    }

    private string[] Messages(params (string, string?)[] parameters)
    {
        var messages = RuleRunner.Run(Rule, RuleRunner.Project(_folder), parameters).Messages;
        Assert.DoesNotContain(messages, Synthetic.Reveals);
        return messages.Order(StringComparer.Ordinal).ToArray();
    }

    private string Write(string path, string text) => Write(path, System.Text.Encoding.UTF8.GetBytes(text));

    private string Write(string path, byte[] content)
    {
        string file = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
        return file;
    }

    private static byte[] Workbook(string rows, int extraParts = 0, Func<string, string, string>? edit = null)
    {
        const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in new (string, string)[]
            {
                ("xl/workbook.xml", $"""<workbook xmlns="{Sheet}" xmlns:r="{Office}"><sheets><sheet name="Settings" r:id="r1"/></sheets></workbook>"""),
                ("xl/_rels/workbook.xml.rels", $"""
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                    <Relationship Id="r1" Type="{Office}/worksheet" Target="worksheets/sheet1.xml"/>
                    <Relationship Id="r2" Type="{Office}/sharedStrings" Target="/xl/sharedStrings.xml"/></Relationships>
                    """),
                ("xl/sharedStrings.xml", $"""<sst xmlns="{Sheet}"><si><t>Name</t></si><si><t>Value</t></si><si><t>Description</t></si></sst>"""),
                ("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{Sheet}"><sheetData>{rows}</sheetData></worksheet>"""),
            }.Concat(Enumerable.Range(0, extraParts).Select(i => ($"extra{i}", ""))))
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(edit?.Invoke(name, text) ?? text);
            }
        return memory.ToArray();
    }
}
