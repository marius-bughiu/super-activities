using System.Reflection;
using System.Text;
using PackageDocs;

if (args.Length != 4)
{
    Console.Error.WriteLine("Usage: PackageDocs <assembly> <package-id> <source> <output>");
    return 2;
}

try
{
    await Generate(args);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Cannot generate {args[1]} reference. {error.GetBaseException().Message}");
    return 1;
}

static async Task Generate(string[] args)
{
    var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
    var package = args[1];
    var source = args[2];
    var output = args[3];

    string Read(string relative)
    {
        var path = Path.Combine(source, relative);
        var text = File.ReadAllText(path).Trim();
        if (text.Length == 0) throw new InvalidDataException($"Empty reference page {path}.");
        return text;
    }

    void Write(string relative, string text)
    {
        var path = Path.Combine(output, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.TrimEnd().ReplaceLineEndings("\n") + "\n");
    }

    var index = new StringBuilder($"# {package}\n\n{Read("overview.md")}\n\n## Reference\n\n");
    foreach (var entry in ActivityCatalog.Read(assembly))
    {
        var path = $"activities/{entry.ShortName}.md";
        var page = await entry.Render(assembly, Read(path));
        Write(path, page);
        index.AppendLine($"- [{entry.DisplayNameKey}]({path})");
    }

    var settings = SettingsCatalog.Read(assembly);
    var reference = new StringBuilder("# Project settings\n\n");
    if (settings.Category == null)
    {
        reference.AppendLine("This package registers no project settings.");
    }
    else
    {
        reference.AppendLine($"Studio shows these options under **Project Settings → {settings.Category}**.");
        foreach (var setting in settings.Settings)
        {
            reference.AppendLine();
            reference.AppendLine($"## {setting.Label}");
            reference.AppendLine();
            reference.AppendLine($"`{setting.Key}` · `{setting.Type}` · Default `{setting.DefaultValue}`");
            reference.AppendLine();
            reference.AppendLine(setting.Description.Replace("`", "\\`"));
        }
    }
    Write("settings.md", reference.ToString());
    index.AppendLine("- [Project settings](settings.md)");

    if (package == "M.Super.AppInsights.Activities")
    {
        foreach (var path in new[] { "telemetry-schema.md", "troubleshooting.md" })
        {
            var page = Read(path);
            if (!page.StartsWith("# ", StringComparison.Ordinal))
                throw new InvalidDataException($"Missing title in {path}.");
            Write(path, page);
            index.AppendLine($"- [{page.Split('\n')[0][2..].Trim()}]({path})");
        }
    }
    Write("overview.md", index.ToString());
    Console.WriteLine($"Generated {package} reference at {output}.");
}
