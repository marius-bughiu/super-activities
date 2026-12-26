using System.Text;
using Xunit;
using static Super.Activities.Tests.TemplateRun;

namespace Super.Activities.Tests;

/// <summary>Templates and includes in the folder of a project.</summary>
public sealed class TemplateFileTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly string _project;
    private static readonly Dictionary<string, object> Data = new() { ["Name"] = "<Ada>", ["Rows"] = new[] { 1, 2 } };

    public TemplateFileTests() => _project = _root.CreateSubdirectory("project").FullName;

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void IncludesFilesRelativeToTheirOwnFolder()
    {
        Write("Templates/mail.html", "\uFEFF<p>{{Name}}</p>\r\n  {{> parts/table.html}}\r\nend");
        Write("Templates/parts/table.html", "{{#each Rows}}{{> \"../../Shared/my row.html\"}}{{/each}}\n");
        Write("Shared/my row.html", "{{@number}}:{{this}}/{{../Name}};");
        const string expected = "<p>&lt;Ada&gt;</p>\n1:1/&lt;Ada&gt;;2:2/&lt;Ada&gt;;\nend";
        foreach (var file in new[] { "Templates/mail.html", "Templates\\mail.html", "./Templates/../Templates/mail.html", Path.Combine(_project, "Templates", "mail.html") })
        {
            Assert.Equal(expected, RenderFile(_project, file, Data));
            Assert.Empty(ProblemsOf(_project, file));
        }
        Assert.Contains("<Ada>;", RenderFile(_project, "Templates/mail.html", Data, step => step.EncodeHtml = false));
    }

    [Fact]
    public void ValidatesEveryIncludedFileOnce()
    {
        Write("a.html", "{{> b.html}}\n{{> b.html}}\n{{> missing.html}}");
        Write("b.html", "ok\n  {{#if}}{{/if}}");
        var problems = ProblemsOf(_project, "a.html");
        Assert.Equal(["b.html, line 2, column 3", "a.html, line 3, column 1"], problems.Select(problem => problem.ToString().Split(':')[0]));
        Assert.Equal("The file \"missing.html\" does not exist in the project folder.", problems[1].Message);
        Assert.Equal(2, Assert.Throws<TemplateException>(() => RenderFile(_project, "a.html", Data)).Errors.Count);
    }

    [Fact]
    public void AnErrorInTheDataNamesTheIncludedFile()
    {
        Write("a.html", "\n{{> parts/b.html}}");
        Write("parts/b.html", "\n {{Typo}}");
        Assert.Equal("parts/b.html, line 2, column 2: \"Typo\" is not in the data. Names are case-sensitive.", Failure(() => RenderFile(_project, "a.html", Data)));
    }

    [Theory]
    [InlineData("../secret.txt", "leads out of the project folder.")]
    [InlineData("..\\secret.txt", "leads out of the project folder.")]
    [InlineData("parts/../../secret.txt", "leads out of the project folder.")]
    [InlineData("/etc/passwd", "is not a path below the project folder.")]
    [InlineData("C:\\Windows\\win.ini", "is not a path below the project folder.")]
    [InlineData("\\\\server\\share\\file", "is not a path below the project folder.")]
    [InlineData("a.html:stream", "is not a path below the project folder.")]
    [InlineData(".../secret.txt", "is not a path below the project folder.")]
    [InlineData("parts", "does not exist in the project folder.")]
    [InlineData("", "is not a path below the project folder.")]
    public void AnIncludeStaysInTheProjectFolder(string path, string message)
    {
        File.WriteAllText(Path.Combine(_root.FullName, "secret.txt"), "secret");
        Directory.CreateDirectory(Path.Combine(_project, "parts"));
        Write("a.html", $"{{{{> {path}}}}}");
        Assert.Contains(message, Failure(() => RenderFile(_project, "a.html", Data)));
        Assert.Contains(message, Assert.Single(ProblemsOf(_project, "a.html")).Message);
    }

    [Fact]
    public void TheTemplateItselfStaysInTheProjectFolder()
    {
        var outside = Path.Combine(_root.FullName, "secret.txt");
        File.WriteAllText(outside, "secret");
        Assert.All(["../secret.txt", outside], path => Assert.Contains("leads out of the project folder.", Failure(() => RenderFile(_project, path, Data))));
    }

    [Fact]
    public void NeverFollowsALink()
    {
        var outside = _root.CreateSubdirectory("outside").FullName;
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        // Windows permits links only for some accounts.
        try
        {
            File.CreateSymbolicLink(Path.Combine(_project, "file.txt"), Path.Combine(outside, "secret.txt"));
            Directory.CreateSymbolicLink(Path.Combine(_project, "folder"), outside);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException) { return; }
        Write("a.html", "{{> file.txt}}");
        Write("b.html", "{{> folder/secret.txt}}");
        Assert.Contains("\"file.txt\" in the path \"file.txt\" is a link.", Failure(() => RenderFile(_project, "a.html", Data)));
        Assert.Contains("\"folder\" in the path \"folder/secret.txt\" is a link.", Failure(() => RenderFile(_project, "b.html", Data)));
        Assert.Contains("is a link.", Failure(() => RenderFile(_project, "file.txt", Data)));
    }

    [Fact]
    public void StopsAnEndlessInclude()
    {
        Write("a.html", "{{> b.html}}");
        Write("b.html", "{{> a.html}}");
        Assert.Equal("b.html, line 1, column 1: \"a.html\" includes itself.", Failure(() => RenderFile(_project, "a.html", Data)));
    }

    [Fact]
    public void LimitsTheLevelsOfFiles()
    {
        for (int i = 0; i <= 11; i++) Write($"{i}.html", $"{{{{> {i + 1}.html}}}}");
        Write("12.html", "end");
        Assert.Equal("end", RenderFile(_project, "2.html", Data));
        Assert.Contains("more than 10 levels", Failure(() => RenderFile(_project, "1.html", Data)));
        // The files below 2.html are known before 1.html adds another level.
        Write("start.html", "{{> 3.html}}{{> 1.html}}");
        Assert.Contains("more than 10 levels", Failure(() => RenderFile(_project, "start.html", Data)));
    }

    // Each file includes the next one ten times, which would write 10^9 lines.
    [Fact]
    public void StopsIncludesThatMultiply()
    {
        for (int i = 0; i < 9; i++) Write($"{i}.html", string.Concat(Enumerable.Repeat($"{{{{> {i + 1}.html}}}}", 10)));
        Write("9.html", "");
        Assert.Contains("needs more than 10,000,000 steps.", Failure(() => RenderFile(_project, "0.html", Data)));
    }

    [Fact]
    public void ALimitNamesTheFileWhereItIsReached()
    {
        Write("a.html", "{{> text.html}}\n{{> text.html}}\n{{Name}} {{> name.html}} end");
        Write("text.html", "12345\n");
        Write("name.html", "{{Name}}");
        var nodes = new TemplateParser(new TemplateFiles(_project)).ParseFile("a.html");
        string Run(int steps, int output) => new TemplateRenderer("Test", null, strict: true, encode: false) { MaxSteps = steps, MaxOutput = output }.Render(nodes, Data);
        Assert.Equal("12345\n12345\n<Ada> <Ada> end", Run(9, 27));
        Assert.Equal("text.html, line 1, column 1: The result has more than 5 characters.", Failure(() => Run(9, 5)));
        Assert.Equal("text.html, line 1, column 1: The result has more than 11 characters.", Failure(() => Run(9, 11)));
        Assert.Equal("a.html, line 2, column 1: The template needs more than 2 steps.", Failure(() => Run(2, 27)));
        Assert.Equal("a.html, line 3, column 9: The result has more than 17 characters.", Failure(() => Run(9, 17)));
        Assert.Equal("name.html, line 1, column 1: The template needs more than 7 steps.", Failure(() => Run(7, 27)));
        Assert.Equal("a.html, line 3, column 25: The result has more than 26 characters.", Failure(() => Run(9, 26)));
    }

    [Fact]
    public void ReadsOnlyUtf8TextOfALimitedLength()
    {
        File.WriteAllBytes(Path.Combine(_project, "a.html"), Encoding.Latin1.GetBytes("\u00e4 {{Name}}"));
        Assert.Contains("is not UTF-8 text.", Failure(() => RenderFile(_project, "a.html", Data)));
        Write("b.html", new string('x', TemplateParser.MaxLength + 1));
        Assert.Equal("b.html, line 1, column 1: The template has more than 1,000,000 characters. All included files count too.", Failure(() => RenderFile(_project, "b.html", Data)));
        Write("c.html", new string('x', TemplateParser.MaxLength * 3 + 4));
        Assert.Contains("more than 1,000,000 characters.", Failure(() => RenderFile(_project, "c.html", Data)));
    }

    // Otherwise a short template could load any number of long files.
    [Fact]
    public void AllFilesShareTheLimitOfTheLength()
    {
        const string root = "{{> 1.html}}{{> 1.html}}{{> 2.html}}{{> 3.html}}";
        Write("a.html", root);
        Write("1.html", new string('x', 500_000));
        Write("2.html", new string('x', TemplateParser.MaxLength - 500_000 - root.Length));
        Write("3.html", "");
        // A file that is included twice counts once.
        Assert.Equal(TemplateParser.MaxLength - root.Length + 500_000, RenderFile(_project, "a.html", Data).Length);
        Write("3.html", "x");
        Assert.Equal("3.html, line 1, column 1: The template has more than 1,000,000 characters. All included files count too.", Failure(() => RenderFile(_project, "a.html", Data)));
        // The files after it are not read any more.
        Write("2.html", new string('x', TemplateParser.MaxLength));
        File.Delete(Path.Combine(_project, "3.html"));
        Assert.Equal("2.html", Assert.Single(ProblemsOf(_project, "a.html")).File);
    }

    private void Write(string file, string text)
    {
        var path = Path.Combine(_project, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
