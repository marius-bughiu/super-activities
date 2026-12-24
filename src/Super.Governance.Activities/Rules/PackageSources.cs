using System.Xml;
using System.Xml.Linq;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-SUP-001. The analyzer model has the name of a dependency but not its feed, so this rule reads
// the nuget.config of the project. super deps audit knows the feed that each package came from.
internal static class PackageSources
{
    private const int MaxCharacters = 1024 * 1024;

    internal static IEnumerable<FileFinding> Inspect(IProjectModel project, RuleSettings settings)
    {
        if (settings.ApprovedFeeds.Count == 0 || ProjectFiles.Folder(project) is not { } folder)
            yield break;
        var file = new DirectoryInfo(folder).EnumerateFiles("nuget.config", new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = FileAttributes.ReparsePoint
        }).OrderBy(file => file.Name, StringComparer.Ordinal).FirstOrDefault();
        if (file is null)
            yield break;
        if (Read(file) is not { } feeds)
        {
            yield return new("the file could not be read. Check its feeds yourself.", file.Name, "");
            yield break;
        }
        foreach (var (name, address) in feeds.Where(feed =>
                     !settings.ApprovedFeeds.Any(approved => RuleSettings.Matches(Normal(approved), Normal(feed.Address)))))
        {
            // Some feeds have an access key in their address, so only the host is shown.
            string place = Uri.TryCreate(address, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.IdnHost : "a local folder";
            yield return new($"the feed {name} on {place} is not approved.", file.Name, name);
        }
    }

    // In a pattern, a backslash changes the meaning of the next character. A Windows path has many of them.
    private static string Normal(string feed) => feed.Replace('\\', '/').TrimEnd('/');

    private static List<(string Name, string Address)>? Read(FileInfo file)
    {
        try
        {
            using var stream = file.OpenRead();
            using var reader = XmlReader.Create(stream, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxCharacters });
            var root = XDocument.Load(reader).Root!;
            var disabled = root.Elements("disabledPackageSources").Elements("add")
                .Where(entry => string.Equals((string?)entry.Attribute("value"), "true", StringComparison.OrdinalIgnoreCase))
                .Select(entry => (string?)entry.Attribute("key")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var feeds = new List<(string, string)>();
            foreach (var entry in root.Elements("packageSources").Elements())
                if (entry.Name.LocalName == "clear")
                    feeds.Clear();
                else if (entry.Name.LocalName == "add" && (string?)entry.Attribute("key") is { } name && !disabled.Contains(name))
                    feeds.Add((name, (string?)entry.Attribute("value") ?? ""));
            return feeds;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }
}
