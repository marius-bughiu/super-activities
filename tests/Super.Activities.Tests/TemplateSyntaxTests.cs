using System.Activities;
using System.Activities.Validation;
using Xunit;
using static Super.Activities.Tests.TemplateRun;

namespace Super.Activities.Tests;

/// <summary>Tags, blocks, lines and the positions of mistakes.</summary>
public sealed class TemplateSyntaxTests
{
    private static readonly Dictionary<string, object?> Data = new()
    {
        ["Name"] = "Ada", ["Paid"] = false, ["Late"] = true, ["Due Date"] = "today", ["else"] = "word", ["this"] = "column",
        ["Items"] = new[] { "a", "b", "c" }, ["None"] = Array.Empty<string>(), ["Empty"] = null,
        ["Customer"] = new Dictionary<string, object?> { ["City"] = "Cluj", ["Tags"] = new List<string> { "x", "y" } }
    };

    [Theory]
    [InlineData("no tags } }} {", "no tags } }} {")]
    [InlineData("", "")]
    [InlineData("{{Name}}{{ Name }}", "AdaAda")]
    [InlineData("{\"a\":{{Name}}}", "{\"a\":Ada}")]
    [InlineData("C:\\{{Name}}\\", "C:\\Ada\\")]
    [InlineData("{{Customer.City}} {{Customer.Tags.1}} {{[Due Date]}} {{[else]}} {{{else}}} {{[this]}}", "Cluj y today word word column")]
    [InlineData("{{\"{{Name}}\"}} {{{\"<b>\"}}} {{\"<b>\"}}", "{{Name}} <b> &lt;b&gt;")]
    [InlineData("a{{! note }}b{{!-- {{Name}} --}}c", "abc")]
    [InlineData("[{{Empty}}]", "[]")]
    [InlineData("{{#if Paid}}paid{{else if Late}}late{{else}}open{{/if}}", "late")]
    [InlineData("{{#if Paid}}paid{{else if Empty}}late{{else}}open{{/if}}", "open")]
    [InlineData("{{#unless Paid}}open{{else}}paid{{/unless}}", "open")]
    [InlineData("{{#unless Late}}a{{else if Late}}b{{/unless}}", "b")]
    [InlineData("{{#each Items}}{{@index}}{{@number}}{{this}}{{#unless @last}}, {{/unless}}{{/each}}", "01a, 12b, 23c")]
    [InlineData("{{#each Items}}{{#if @first}}first {{/if}}{{../Name}} {{/each}}", "first Ada Ada Ada ")]
    [InlineData("{{#each None}}x{{else}}nothing{{/each}}{{#each Empty}}x{{else}} here{{/each}}", "nothing here")]
    [InlineData("{{#each Customer}}{{@key}} {{/each}}", "City Tags ")]
    [InlineData("{{#each Items}}{{#each ../Customer.Tags}}{{../this}}{{this}}{{../../Name}} {{/each}}{{/each}}",
        "axAda ayAda bxAda byAda cxAda cyAda ")]
    public void WritesValuesListsAndConditions(string template, string expected)
    {
        Assert.Empty(Problems(template));
        Assert.Equal(expected, Render(template, Data));
    }

    [Fact]
    public void ATagAloneInItsLineLeavesNoEmptyLine()
    {
        const string template = "<ul>\n  {{! rows }}\n  {{#each Items}}\n  <li>{{this}}</li>\n  {{else}}\n  none\n  {{/each}}\t\n</ul>\n{{#if Late}} x {{/if}}\n{{Name}}\n";
        Assert.Equal("<ul>\n  <li>a</li>\n  <li>b</li>\n  <li>c</li>\n</ul>\n x \nAda\n", Render(template, Data));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void LineEndsOfTheTemplateDoNotChangeTheResult(string end)
    {
        Assert.Equal("a\n1\r\n2\nb", Render($"a{end}{{{{this.0}}}}{end}b", new[] { "1\r\n2" }));
        Assert.Equal("Line 3, column 2: \"Nmae\" is not in the data. Names are case-sensitive.", Failure(() => Render($"a{end}{end} {{{{Nmae}}}}", Data)));
    }

    [Theory]
    [InlineData("a\n {{Name", 2, 2, "The tag is not closed.")]
    [InlineData("{{Name {{Name}}", 1, 1, "The tag is not closed.")]
    [InlineData("{{!-- a }}", 1, 1, "The tag is not closed.")]
    [InlineData("{{}}", 1, 1, "The tag is empty.")]
    [InlineData("{{ {Name }}", 1, 1, "\"{Name\" is not a name.")]
    [InlineData("{{ {Name}}}", 1, 1, "\"{Name\" is not a name.")]
    [InlineData("{{ {\"a\" }}", 1, 1, "is not a name.")]
    [InlineData("{{{#if Late}}}", 1, 1, "\"#if Late\" is not a name.")]
    [InlineData("{{{ }}}", 1, 1, "The tag is empty.")]
    [InlineData("{{Name()}}", 1, 1, "\"Name()\" is not a name.")]
    [InlineData("{{Due Date}}", 1, 1, "\"Due Date\" is not a name.")]
    [InlineData("{{Customer..City}}", 1, 1, "is not a name.")]
    [InlineData("{{[]}}", 1, 1, "is not a name.")]
    [InlineData("{{[Due Date}} {{[Name]}}", 1, 1, "\"[Due Date\" is not a name.")]
    [InlineData("{{[a}}b]}}", 1, 1, "\"[a\" is not a name.")]
    [InlineData("{{@size}}", 1, 1, "is not a name.")]
    [InlineData("{{Name:}}", 1, 1, "must have 1 to 100 characters.")]
    [InlineData("{{Name:N100}}", 1, 1, "at most 99 digits.")]
    [InlineData("{{Name:D999999999}}", 1, 1, "at most 99 digits.")]
    [InlineData("{{#for Items}}{{/for}}", 1, 1, "Use #each, #if or #unless.")]
    [InlineData("{{#if}}{{/if}}", 1, 1, "The block needs a name")]
    [InlineData("{{#if Paid == 1}}{{/if}}", 1, 1, "is not a name.")]
    [InlineData("x\n{{#each Items}}", 2, 1, "{{#each}} is never closed. Add {{/each}}.")]
    [InlineData("{{/if}}", 1, 1, "\"/if\" closes no open block.")]
    [InlineData("{{#if Late}}\n {{#each Items}}\n{{/if}}", 2, 2, "{{#each}} is not closed before {{/if}} in line 3.")]
    [InlineData("{{else}}", 1, 1, "outside of a block.")]
    [InlineData("{{#if Late}}{{else}}{{else}}{{/if}}", 1, 21, "last part of a block.")]
    [InlineData("{{#each Items}}{{else if Late}}{{/each}}", 1, 16, "in an #if block.")]
    [InlineData("{{> footer.html}}", 1, 1, "Use Render Template File.")]
    public void ReportsTheLineAndColumnOfAMistake(string template, int line, int column, string message)
    {
        var problem = Assert.Single(Problems(template));
        Assert.Equal((null, line, column), (problem.File, problem.Line, problem.Column));
        Assert.Contains(message, problem.Message);
        Assert.Equal($"Line {line}, column {column}: {problem.Message}", Failure(() => Render(template, Data)));
    }

    [Fact]
    public void ReportsEveryMistakeAtOnce()
    {
        const string template = "{{a b}}\n{{#if x}}\n{{/each}}\n{{c d}}";
        Assert.Equal(["1:1", "3:1", "4:1", "2:1"], Problems(template).Select(problem => $"{problem.Line}:{problem.Column}"));
        var error = Assert.Throws<TemplateException>(() => Render(template, Data));
        Assert.StartsWith("Render Template found 4 problems in the template." + Environment.NewLine + "Line 1, column 1: ", error.Message);
        Assert.Equal(TemplateParser.MaxErrors, Problems(string.Concat(Enumerable.Repeat("{{a b}}", 1000))).Length);
    }

    [Fact]
    public void StudioShowsTheMistakesOfAKnownTemplate()
    {
        var error = Assert.Single(ActivityValidationServices.Validate(new RenderTemplate { Template = "a\n{{#if}}{{/if}}", Data = new InArgument<object>(_ => Data) }).Errors);
        Assert.StartsWith("Line 2, column 1: The block needs a name", error.Message);
        Assert.False(error.IsWarning);
        Assert.Empty(ActivityValidationServices.Validate(new RenderTemplate { Template = "{{Name}}", Data = new InArgument<object>(_ => Data) }).Errors);
    }

    [Fact]
    public void ValidateTemplateNeedsOneSource()
    {
        Assert.Single(ActivityValidationServices.Validate(new ValidateTemplate()).Errors);
        Assert.Single(ActivityValidationServices.Validate(new ValidateTemplate { Template = "a", TemplateFile = "b" }).Errors);
        Assert.Empty(ActivityValidationServices.Validate(new ValidateTemplate { Template = "a" }).Errors);
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ValidateTemplate { Template = new InArgument<string>(_ => null!) }));
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ValidateTemplate { TemplateFile = new InArgument<string>(_ => "") }));
    }

    [Fact]
    public void LimitsTheNesting()
    {
        static string Nested(int levels) => string.Concat(Enumerable.Repeat("{{#if Late}}", levels)) + "x" + string.Concat(Enumerable.Repeat("{{/if}}", levels));
        Assert.Equal("x", Render(Nested(TemplateParser.MaxDepth), Data));
        Assert.Contains("nested more than 32 levels", Failure(() => Render(Nested(TemplateParser.MaxDepth + 1), Data)));
        Assert.Contains("nested more than 32 levels", Failure(() => Render(Nested(20_000), Data)));
    }

    [Fact]
    public void LimitsTheLengthOfTheTemplate()
    {
        Assert.Equal(TemplateParser.MaxLength, Render(new string('x', TemplateParser.MaxLength), Data).Length);
        Assert.Equal("Line 1, column 1: The template has more than 1,000,000 characters. All included files count too.", Failure(() => Render(new string('x', TemplateParser.MaxLength + 1), Data)));
    }
}
