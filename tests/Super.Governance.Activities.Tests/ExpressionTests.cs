using Super.Shared;
using Xunit;

namespace Super.Governance.Activities.Tests;

// The analyzer model passes expressions as source text. These cases fix how the rules read it.
// A dot in an expected text stands for a value that is only known at run time.
public sealed class ExpressionTests
{
    [Theory]
    [InlineData("\"plain\"", "plain")]
    [InlineData("\"He said \"\"hi\"\"\"", "He said \"hi\"")]
    [InlineData("\u201Ccurly\u201D", "curly")]
    [InlineData("\"C:\\Tools\\n\"", "C:\\Tools\\n")]
    [InlineData("\"a\"c & \"b\"", "ab")]
    [InlineData("\"Server=\" & host & \";x\"", "Server=.;x")]
    [InlineData("\"a\" + host.ToString + \"b\"", "a.b")]
    [InlineData("\"a\" & vbCrLf & \"b\"", "a\nb")]
    [InlineData("$\"a{host}b{{c}}\"", "a.b{c}")]
    [InlineData("$\"a{total,10:N2}b\"", "a.b")]
    [InlineData("$\"a{If(host = \"x\", 1, 2)}b\"", "a.b")]
    [InlineData("(\"a\" & \"b\") & \"c\"", "abc")]
    [InlineData("\"a\" & _\n \"b\" ' comment \"c\"", "ab")]
    [InlineData("\"a\" & [host] & \"b\"", "a.b")]
    [InlineData("\"a\" & row!Name & \"b\"", "a.b")]
    [InlineData("\"a\" & host$ & \"b\"", "a.b")]
    [InlineData("\"a\" & rate! & \"b\"", "a.b")]
    [InlineData("\"a\" & Mid$(host, 2) & \"b\"", "a.b")]
    [InlineData("\"a\"&host&$\"b\"", "a.b")]
    [InlineData("\"a\" & row?(\"Name\") & \"b\"", "a.b")]
    [InlineData("\"a\" & row.Field(Of String)(\"Name\") & \"b\"", "a.b")]
    [InlineData("\"a\" _\n & \"b\"", "ab")]
    public void ReadsVisualBasicText(string source, string text) => Assert.Equal(text, Text(source, csharp: false));

    [Theory]
    [InlineData("\"plain\"", "plain")]
    [InlineData("\"tab\\t\\u0041\\x42\\U00000043\\\\\\\"\"", "tab\tABC\\\"")]
    [InlineData("@\"C:\\a\"\"b\"", "C:\\a\"b")]
    [InlineData("$@\"C:\\{host}\\b\"", "C:\\.\\b")]
    [InlineData("@$\"C:\\{host}\"", "C:\\.")]
    [InlineData("\"\"\"a \"quoted\" b\"\"\"", "a \"quoted\" b")]
    [InlineData("$$\"\"\"{\"a\": {{host}}}\"\"\"", "{\"a\": .}")]
    [InlineData("$\"a{host:D2}b{{c}}\"", "a.b{c}")]
    [InlineData("$\"a{names[\"x\"]}b\"", "a.b")]
    [InlineData("$\"a{$\"b{host}\"}c\"", "ab.c")]
    [InlineData("\"a\" + host?.Name + \"b\"", "a.b")]
    [InlineData("\"a\" + row?[\"Name\"] + \"b\"", "a.b")]
    [InlineData("\"a\" + row.Field<string>(\"Name\") + \"b\"", "a.b")]
    [InlineData("\"a\" + '\"' + \"b\"", "a\"b")]
    [InlineData("\"a\" /* \"c\" */ + \"b\" // \"d\"", "ab")]
    [InlineData("\"a\" + @class + \"b\"", "a.b")]
    [InlineData("\"a\" + Environment.NewLine + \"b\"", "a\nb")]
    public void ReadsCSharpText(string source, string text) => Assert.Equal(text, Text(source, csharp: true));

    [Theory]
    // The name can be a property, a key, an argument or the target of an assignment.
    [InlineData("New Login With {.Password = \"x\"}", false, "Password")]
    [InlineData("Connect(password:=\"x\")", false, "password")]
    [InlineData("headers(\"Authorization\") = \"x\"", false, "Authorization")]
    [InlineData("Dim token As String = \"x\"", false, "token")]
    [InlineData("Dim password as String = \"x\"", false, "password")]
    [InlineData("Dim password$ = \"x\"", false, "password")]
    [InlineData("Const password$ = \"x\"", false, "password")]
    [InlineData("password$ = \"x\"", false, "password")]
    [InlineData("Dim count% = 5, password$ = \"x\"", false, "password")]
    [InlineData("string _ = \"x\"", true, "_")]
    [InlineData("Dim password As System.String = \"x\"", false, "password")]
    [InlineData("Dim password as Global.System.String = \"x\"", false, "password")]
    [InlineData("Dim user As System.String = login.Name & \"y\"\nlogin.Password = \"x\"", false, "Password")]
    [InlineData("System.String password = \"x\"", true, "password")]
    [InlineData("New NetworkCredential(\"user\", \"x\")", false, "password")]
    [InlineData("New networkcredential(\"user\", \"x\")", false, "password")]
    [InlineData("new networkcredential(\"user\", \"x\")", true, "user")]
    [InlineData("new Login { Password = \"x\" }", true, "Password")]
    [InlineData("Connect(password: \"x\")", true, "password")]
    [InlineData("Connect(\"user\", password: \"x\")", true, "password")]
    [InlineData("headers[\"Authorization\"] = \"x\"", true, "Authorization")]
    [InlineData("headers.Add(\"Authorization\", \"x\")", true, "Authorization")]
    [InlineData("new Dictionary<string, string> { [\"Authorization\"] = \"x\" }", true, "Authorization")]
    [InlineData("new Dictionary<string, string> { { \"Authorization\", \"x\" } }", true, "Authorization")]
    [InlineData("client.Token = (string)\"x\"", true, "Token")]
    [InlineData("Password = If(debug, \"y\", \"x\")", false, "Password")]
    [InlineData("ready ? \"y\" : \"x\"", true, null)]
    [InlineData("Send(\"user\", \"other\", \"x\")", true, null)]
    // Each result of a condition has the name of what receives it.
    [InlineData("var password = ready ? \"x\" : \"y\";", true, "password")]
    [InlineData("var password = ready ? \"y\" : \"x\";", true, "password")]
    [InlineData("string? password = mode == \"z\" ? \"y\" : \"x\";", true, "password")]
    [InlineData("password = first ? second ? \"y\" : \"x\" : \"z\"", true, "password")]
    [InlineData("password = Read() ?? \"x\"", true, "password")]
    [InlineData("password ??= \"x\"", true, "password")]
    [InlineData("password += \"x\"", true, "password")]
    [InlineData("password &= \"x\"", false, "password")]
    [InlineData("Func<string> password = () => \"x\";", true, "password")]
    [InlineData("password = mode switch { \"y\" => \"x\", _ => \"z\" }", true, "password")]
    [InlineData("password = mode switch { \"y\" => \"z\", _ => \"x\" }", true, "password")]
    [InlineData("Connect(password: ready ? \"y\" : \"x\")", true, "password")]
    [InlineData("headers[\"Authorization\"] = ready ? \"y\" : \"x\"", true, "Authorization")]
    [InlineData("headers.Add(\"Authorization\", ready ? \"y\" : \"x\")", true, "Authorization")]
    [InlineData("new NetworkCredential(\"user\", ready ? \"y\" : \"x\")", true, "password")]
    [InlineData("password = If(mode = \"z\", \"x\", \"y\")", false, "password")]
    // The condition itself keeps its own name, or none.
    [InlineData("password = mode == \"x\" ? first : second", true, "mode")]
    [InlineData("password = \"x\" == mode ? first : second", true, null)]
    [InlineData("password = \"x\".Equals(mode) ? first : second", true, null)]
    [InlineData("password = mode is \"x\" ? first : second", true, null)]
    [InlineData("password = ready && mode is \"x\" ? first : second", true, null)]
    [InlineData("password = mode switch { \"x\" => first, _ => second }", true, null)]
    [InlineData("password = If(\"x\" = mode, first, second)", false, null)]
    [InlineData("If password = \"x\" AndAlso user = \"y\" Then Send()", false, "password")]
    [InlineData("if (password == \"x\" && user == \"y\") Send();", true, "password")]
    // The next statement has nothing to do with it.
    [InlineData("password = ready ? first : second; Send(\"x\");", true, null)]
    [InlineData("password = first : Send(\"x\")", false, null)]
    [InlineData("switch (mode) { case \"x\": password = first; break; }", true, null)]
    public void NamesTheValue(string source, bool csharp, string? name)
    {
        var literal = new Expression(source, csharp).Literals.Single(literal => literal.Text == "x");
        Assert.Equal(name, literal.Name);
    }

    [Theory]
    [InlineData("\"x\"", true)]
    [InlineData("(\"x\")", true)]
    [InlineData("If(ready, \"x\", \"y\")", true)]
    [InlineData("CStr(\"x\")", true)]
    [InlineData("Lookup(\"x\")", false)]
    [InlineData("name = \"x\"", false)]
    [InlineData("name <> \"x\"", false)]
    [InlineData("\"x\" = name", false)]
    [InlineData("ready ? \"x\" : \"y\"", true, true)]
    [InlineData("Read() ?? \"x\"", true, true)]
    [InlineData("name == \"x\" ? \"y\" : \"z\"", false, true)]
    [InlineData("name switch { \"y\" => \"x\", _ => \"z\" }", true, true)]
    [InlineData("name switch { \"x\" => \"y\", _ => \"z\" }", false, true)]
    public void KnowsWhichTextBecomesTheValue(string source, bool isValue, bool csharp = false) =>
        Assert.Equal(isValue, new Expression(source, csharp).Literals.Single(literal => literal.Text == "x").IsValue);

    [Theory]
    [InlineData("name", true)]
    [InlineData("\"a\" & name", true)]
    [InlineData("name.Trim", true)]
    [InlineData("Lookup(\"a\")", true)]
    [InlineData("String.Format(\"{0}\", name)", true)]
    [InlineData("\"a\" & \"b\"", false)]
    [InlineData("Environment.NewLine", false)]
    [InlineData("DateTime.Now.ToString(\"yyyy\")", false)]
    [InlineData("Guid.NewGuid.ToString", false)]
    [InlineData("name.Length.ToString", false)]
    [InlineData("CInt(name).ToString", false)]
    [InlineData("Convert.ToInt32(name).ToString()", false)]
    [InlineData("count.ToString", false)]
    [InlineData("name.Trim.Length", false)]
    [InlineData("table.Rows.Count.ToString", false)]
    [InlineData("Lookup(name).Count.ToString", false)]
    [InlineData("name.Substring(0, name.Length - 1)", true)]
    // A number or a date cannot hold other text.
    [InlineData("Integer.Parse(name).ToString", false)]
    [InlineData("Decimal.Parse(name, CultureInfo.InvariantCulture).ToString", false)]
    [InlineData("DateTime.Parse(name).ToString(\"yyyy-MM-dd\")", false)]
    [InlineData("Date.ParseExact(name, \"dd.MM.yyyy\", Nothing).ToString(\"yyyy-MM-dd\")", false)]
    [InlineData("Guid.Parse(name).ToString()", false)]
    [InlineData("New System.Guid(name).ToString", false)]
    [InlineData("CType(name, Integer).ToString", false)]
    [InlineData("DirectCast(row(\"Id\"), System.Int32).ToString", false)]
    [InlineData("Val(name)", false)]
    // A format or another type can.
    [InlineData("DateTime.Parse(name).ToString(layout)", true)]
    [InlineData("CType(name, String)", true)]
    [InlineData("JObject.Parse(name)(\"id\").ToString", true)]
    [InlineData("Enumerable.Single(name)", true)]
    [InlineData("row?(\"Name\")", true)]
    // A literal argument does not make the content of a file or the environment constant.
    [InlineData("File.ReadAllText(\"command.txt\")", true)]
    [InlineData("System.IO.File.ReadAllLines(\"command.txt\")(0)", true)]
    [InlineData("New FileInfo(\"command.txt\").OpenText.ReadToEnd", true)]
    [InlineData("Environment.GetEnvironmentVariable(\"COMMAND\")", true)]
    [InlineData("String.Format(\"/c {0}\", Environment.ExpandEnvironmentVariables(\"%COMMAND%\"))", true)]
    [InlineData("Directory.GetFiles(\"Input\")(0)", true)]
    [InlineData("Integer.Parse(File.ReadAllText(\"count.txt\")).ToString", false)]
    [InlineData("Directory.GetFiles(\"Input\").Length.ToString", false)]
    [InlineData("File.Exists(\"command.txt\").ToString", false)]
    [InlineData("Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), \"cmd.exe\")", false)]
    public void KnowsWhichTextComesFromOutside(string source, bool dynamic) => Assert.All(Synthetic.Recase(source).Prepend(source), code =>
        Assert.Equal(dynamic, new Expression(code, csharp: false, name => name.Equals("count", StringComparison.OrdinalIgnoreCase) ? false : null).IsDynamic));

    [Theory]
    [InlineData("int.Parse(name)", false)]
    [InlineData("(int)row[\"Id\"]", false)]
    [InlineData("new Guid(name).ToString()", false)]
    [InlineData("rows.Count()", false)]
    [InlineData("(string)row[\"Id\"]", true)]
    [InlineData("(int)row[\"Id\"] + name", true)]
    [InlineData("row?[\"Id\"]", true)]
    [InlineData("new Order(name).ToString()", true)]
    [InlineData("File.ReadAllText(\"command.txt\")", true)]
    [InlineData("Environment.GetEnvironmentVariable(\"COMMAND\") + \".exe\"", true)]
    [InlineData("double.Parse(File.ReadAllText(\"count.txt\"))", false)]
    // C# distinguishes case, so these are other names.
    [InlineData("Int.Parse(name)", true)]
    [InlineData("int.parse(name)", true)]
    [InlineData("cint(name)", true)]
    public void KnowsWhichCSharpTextComesFromOutside(string source, bool dynamic) =>
        Assert.Equal(dynamic, new Expression(source, csharp: true).IsDynamic);

    [Fact]
    public void TellsTypeArgumentsFromComparisons()
    {
        static IEnumerable<string> Words(string source) =>
            new Expression(source, csharp: true).Tokens.Where(token => token.Kind == TokenKind.Word).Select(token => token.Value);
        Assert.Equal(["row", "Field"], Words("row.Field<Dictionary<string, int[]>>(\"Id\")"));
        Assert.Equal(["count", "limit", "size", "other"], Words("count<limit && size>(other)"));
    }

    [Fact]
    public void DeclaredNamesWinOverKeywords()
    {
        Assert.False(new Expression("Text", csharp: false).IsDynamic);
        Assert.True(new Expression("Text", csharp: false, _ => true).IsDynamic);
        Assert.Equal("Text", new Expression("Text", csharp: false, _ => true).Variable);
        Assert.Null(new Expression("Text.Trim", csharp: false, _ => true).Variable);
        // C# distinguishes case, VB does not.
        Assert.True(new Expression("TEXT", csharp: true).IsDynamic);
        Assert.False(new Expression("TEXT", csharp: false).IsDynamic);
    }

    [Fact]
    public void KeepsCommentsApartFromCode()
    {
        var code = new Expression("total = 1 // first\n/* second */ total = 2;", csharp: true);
        Assert.Equal([" first", " second "], code.Comments);
        Assert.DoesNotContain(code.Tokens, token => token.Kind == TokenKind.Comment);
        Assert.Equal([" note"], new Expression("total = 1 ' note", csharp: false).Comments);
    }

    // VB also has the keyword REM and accepts typographic quotes, which people paste from a document.
    [Fact]
    public void ReadsEveryKindOfVisualBasicComment()
    {
        var code = new Expression("total = 1 Rem first\nREM Process.Start(command)\nremark = [Rem] \u2019 third\n\u2018 fourth\nrem", csharp: false);
        Assert.Equal([" first", " Process.Start(command)", " third", " fourth"], code.Comments);
        Assert.Equal(["a", "b"], new Expression("\uFF02a\uFF02 + \"b\uFF02", csharp: false).Tokens.Where(token => token.Kind == TokenKind.Text).Select(token => token.Value));
        Assert.Equal(["total", "remark", "Rem"], code.Tokens.Where(token => token.Kind == TokenKind.Word).Select(token => token.Value));
        code = new Expression("rem = total;", csharp: true);
        Assert.Empty(code.Comments);
        Assert.True(code.IsReference(0) is false && code.IsReference(2));
    }

    [Fact]
    public void StatementsDoNotShareNames()
    {
        var code = new Expression("Dim password = user\nDim host = \"db\"\nCall(\"a\",\n  \"b\")", csharp: false);
        Assert.Equal([("db", "host"), ("a", null), ("b", "a")], code.Literals.Select(literal => (literal.Text, literal.Name)));
        code = new Expression("password = user; host = \"db\"; Call(\"a\", \"b\");", csharp: true);
        Assert.Equal([("db", "host"), ("a", null), ("b", "a")], code.Literals.Select(literal => (literal.Text, literal.Name)));
    }

    // Longer source is generated code or an embedded document.
    [Fact]
    public void ReadsOnlyTheStartOfLongSource()
    {
        string blanks = new(' ', SecretScanner.MaxText - 3);
        Assert.Equal("a", Assert.Single(new Expression(blanks + "a + b", csharp: true).Tokens, token => token.Kind == TokenKind.Word).Value);
    }

    [Fact]
    public void ReadsALongSourceUpToANumberOfParts()
    {
        string text = new('x', 2 * SecretScanner.MaxText);
        var code = Expression.Whole($"\"{text}\" & a", csharp: false);
        Assert.True(code.IsComplete && code.IsReference(2) && code.Tokens.Count == 3);
        foreach (string many in (string[])[string.Concat(Enumerable.Repeat("1+", 40_000)) + "a", $"$\"{string.Concat(Enumerable.Repeat("{a}", 40_000))}\""])
        {
            code = Expression.Whole(many, csharp: true);
            Assert.False(code.IsComplete);
            Assert.InRange(code.Tokens.Count, 40_000, 60_000);
        }
    }

    // The limit can fall on any token, also in the middle of a construct that gives several.
    [Theory]
    [InlineData(false, """
        If(a!Name?.Trim() Is Nothing, row!Id & $"x{b,5:N2}y{{z}}{c!Id}" & "q"c, [Rem](1.5, count%) & Read(Of String)(path$) & row?("Id")) ' end
        Dim list = New List(Of String) From {"a", first!Name} : REM more
        total = list!Item _
            & "b"
        """)]
    [InlineData(true, """"
        a?.B(x: @"c\d", y: $@"e{f ?? "g"}h", z: $$"""i{{j,5:N2}}k""") + 'l' + row?["m"] + global::Read<string>(n)[1] // end
        /* more */ @o ??= p\u0061 => new[] { "\u0041", $"q{r}" };
        """")]
    public void ALimitCanFallOnAnyToken(bool csharp, string source)
    {
        var all = TokenReader.Read(source, csharp);
        for (int limit = 0; limit <= all.Count; limit++)
        {
            var tokens = TokenReader.Read(source, csharp, limit, out bool complete);
            Assert.Equal(all.Take(limit), tokens);
            Assert.Equal(limit == all.Count, complete);
            Assert.Equal(limit == all.Count, Expression.Whole(source, csharp, limit).IsComplete);
        }
    }

    // The limit keeps the stack small. The code inside is a text then.
    [Theory]
    [InlineData(16, true)]
    [InlineData(17, false)]
    [InlineData(100_000, false)]
    public void ReadsInterpolatedTextsInsideOfEachOther(int depth, bool complete)
    {
        string source = string.Concat(Enumerable.Repeat("$\"{", depth)) + "a" + string.Concat(Enumerable.Repeat("}\"", depth));
        foreach (bool csharp in new[] { false, true })
        {
            Assert.NotEmpty(TokenReader.Read(source, csharp, int.MaxValue, out bool all));
            Assert.Equal(complete, all);
        }
    }

    // Both compilers allow more than letters and digits in a name. C# ignores invisible signs and reads \u0063 as c.
    [Theory]
    [InlineData("\u0E23\u0E2B\u0E31\u0E2A\u0E1C\u0E48\u0E32\u0E19", null, null)]
    [InlineData("\u092A\u093E\u0938", null, null)]
    [InlineData("\u2167\u203Fx", null, null)]
    [InlineData("a\u200Cb", "ab", "ab")]
    [InlineData("\\u0063ode", "\\ u0063ode", "code")]
    [InlineData("c\\u006f\\U00000064e.\\u0061", "c \\ u006f \\ U00000064e . \\ u0061", "code . a")]
    [InlineData("c\\u002Bd", "c \\ u002Bd", "c \\ u002Bd")]
    [InlineData("c\\u00", "c \\ u00", "c \\ u00")]
    [InlineData("c\\", "c \\", "c \\")]
    [InlineData("a\u3000b\u2192c", "a b \u2192 c", "a b \u2192 c")]
    public void ReadsEveryKindOfName(string source, string? basic, string? csharp)
    {
        Assert.Equal(basic ?? source, string.Join(' ', TokenReader.Read(source, csharp: false).Select(token => token.Value)));
        Assert.Equal(csharp ?? source, string.Join(' ', TokenReader.Read(source, csharp: true).Select(token => token.Value)));
    }

    // A file from somebody else can hold any text. The time has to grow with its length only.
    [Theory]
    [InlineData("$", "$")]
    [InlineData("\"", "x")]
    [InlineData("@", "x")]
    [InlineData("\\u0061", "x")]
    [InlineData("a\u200C", "x")]
    public async Task ReadsALongRunOfSignsQuickly(string sign, string end)
    {
        string run = string.Concat(Enumerable.Repeat(sign, 500_000)), source = run + end + run[1..] + end;
        foreach (bool csharp in new[] { false, true })
            Assert.NotEmpty(await Task.Run(() => TokenReader.Read(source, csharp)).WaitAsync(TimeSpan.FromSeconds(20)));
    }

    // Studio analyzes while people type, so any fragment has to be readable.
    [Fact]
    public void ReadsUnfinishedAndRandomSource()
    {
        const string Sample = "$\"a{b + \"c\"}\" & f(x, \"\"\"d\"\"\")[1] ' e\n/* g */ @\"h\" $$\"\"\"{{i}}\"\"\" \\u12 '\\'' [j] #1/1/2026#";
        var random = new Random(68);
        for (int length = 0; length <= Sample.Length; length++)
        {
            Check(Sample[..length]);
            Check(Sample[length..]);
            Check(new string(Enumerable.Range(0, 40).Select(_ => Sample[random.Next(Sample.Length)]).ToArray()));
        }
        Check(string.Concat(Enumerable.Repeat("$\"{", 100_000)));
        Check(new string('(', 100_000));
        Check(new string(']', 100_000));

        static void Check(string source)
        {
            foreach (bool csharp in new[] { false, true })
                _ = new Expression(source, csharp).IsDynamic;
        }
    }

    // Text inside brackets comes first, the text around them last.
    private static string Text(string source, bool csharp) => new Expression(source, csharp).Literals[^1].Text.Replace('\0', '.');
}
