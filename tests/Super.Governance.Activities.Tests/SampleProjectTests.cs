using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using UiPath.Studio.Analyzer.Models;
using Xunit;

namespace Super.Governance.Activities.Tests;

// Counts what the rules report on a folder of repositories. tools/rule-samples/measure.sh runs
// this on public UiPath projects, and docs/security-rules.md publishes the result.
public sealed class SampleProjectTests
{
    // The rules for feeds and versions are silent until a policy sets their parameters.
    private static readonly string[] Ids = RuleRunner.Rules().Select(rule => rule.Id).Where(id => id.StartsWith("SUPER-SEC-", StringComparison.Ordinal)).ToArray();

    [Fact]
    public void WritesOneRowPerRepositoryAndOneLinePerFinding()
    {
        if (Environment.GetEnvironmentVariable("SUPER_RULE_SAMPLES") is { Length: > 0 } samples)
        {
            Measure(samples);
            return;
        }
        var folder = Directory.CreateTempSubdirectory("super-governance-");
        try
        {
            const string Workflow = """
                <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"><WriteLine DisplayName="Call" Text="http://orders.contoso.com" /></Activity>
                """;
            string project = Path.Combine(folder.FullName, "Owner__Name", "Project");
            Directory.CreateDirectory(Path.Combine(project, "Nested"));
            File.WriteAllText(Path.Combine(project, "project.json"), $$"""{ "expressionLanguage": "CSharp", "token": "{{Synthetic.Get("github")}}" }""");
            File.WriteAllText(Path.Combine(project, "Main.xaml"), Workflow);
            File.WriteAllText(Path.Combine(project, "Nested", "Copy.xaml"), Workflow);
            File.WriteAllText(Path.Combine(project, "Nested", "Designer.xaml"), "<ActivityDesigner />");
            File.WriteAllText(Path.Combine(project, "Nested", "Damaged.xaml"), "<Activity");
            File.WriteAllText(Path.Combine(folder.FullName, "Owner__Name", "Alone.xaml"), Workflow.Replace("Call", "Alone"));
            Measure(folder.FullName);

            Assert.Equal(["| Owner/Name | 1 | 2 | 0 | 1 | 2 | 0 | 0 | 0 | 0 | 0 |"], File.ReadAllLines(Path.Combine(folder.FullName, "summary.md"))[2..]);
            Assert.Equal(["SUPER-SEC-002\tProject", "SUPER-SEC-003\t" + Path.Combine("Project", "Main.xaml"), "SUPER-SEC-003\tAlone.xaml"],
                File.ReadAllLines(Path.Combine(folder.FullName, "findings.tsv")).Select(line => line.Split('\t')).Select(cells => $"{cells[0]}\t{cells[2]}"));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Measure(string folder)
    {
        using var findings = new StreamWriter(Path.Combine(folder, "findings.tsv"));
        using var summary = new StreamWriter(Path.Combine(folder, "summary.md"));
        summary.WriteLine($"| Repository | Projects | Workflows | {string.Join(" | ", Ids.Select(id => id[^3..]))} |");
        summary.WriteLine($"| --- |{string.Concat(Enumerable.Repeat(" ---: |", Ids.Length + 2))}");
        foreach (string repository in Directory.GetDirectories(folder).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(repository).Replace("__", "/"), head = Path.Combine(repository, ".git", "HEAD");
            if (File.Exists(head))
                name = $"[{name}](https://github.com/{name}/tree/{File.ReadAllText(head).Trim()})";
            var (projects, workflows) = Read(repository);
            var hits = Ids.ToDictionary(id => id, _ => 0);
            foreach (var project in projects)
                Count("SUPER-SEC-002", project, project.Directory);
            foreach (var (workflow, file) in workflows)
                foreach (string id in Ids.Where(id => id != "SUPER-SEC-002"))
                    Count(id, workflow, file);
            summary.WriteLine($"| {name} | {projects.Count} | {workflows.Count} | {string.Join(" | ", hits.Values)} |");

            void Count(string id, IInspectionObject model, string path)
            {
                foreach (string message in Messages(id, model))
                {
                    hits[id]++;
                    findings.WriteLine(string.Join('\t', id, name, Path.GetRelativePath(repository, path), message.ReplaceLineEndings(" ")));
                }
            }
        }
    }

    // Every project, and each different workflow once. A repository often repeats a template.
    private static (IReadOnlyCollection<IProjectModel>, List<(IWorkflowModel Model, string File)>) Read(string repository)
    {
        var projects = Directory.GetFiles(repository, "project.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .ToDictionary(file => Path.GetDirectoryName(file)!, file => RuleRunner.Project(Path.GetDirectoryName(file), IsCSharp(file)));
        var workflows = new List<(IWorkflowModel, string)>();
        var seen = new HashSet<string>();
        foreach (string file in Directory.GetFiles(repository, "*.xaml", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .OrderBy(file => Owner(file) is null)) // Test data without a project comes last.
        {
            if (!seen.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))))
                continue;
            try
            {
                // Other roots are WPF designers.
                if (XamlModel.Load(file) is { Name.LocalName: "Activity" } document)
                    workflows.Add((new XamlModel(Owner(file) is { } folder ? projects[folder]
                        : RuleRunner.Project(null, File.ReadAllText(file).Contains("CSharpValue", StringComparison.Ordinal))).Workflow(document, file), file));
            }
            catch (XmlException) { }
        }
        return (projects.Values, workflows);

        string? Owner(string file)
        {
            string? folder = Path.GetDirectoryName(file);
            while (folder is not null && !projects.ContainsKey(folder))
                folder = Path.GetDirectoryName(folder);
            return folder;
        }
    }

    private static IEnumerable<string> Messages(string id, IInspectionObject model)
    {
        var result = RuleRunner.Run(id, model);
        var messages = (result.InspectionMessages ?? []).Select(message => message.Message).Concat(result.Messages ?? []).ToArray();
        Assert.DoesNotContain(messages, message => message.Contains("could not finish", StringComparison.Ordinal));
        return messages;
    }

    private static bool IsCSharp(string manifest)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            return document.RootElement.TryGetProperty("expressionLanguage", out var language) && language.GetString() == "CSharp";
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
