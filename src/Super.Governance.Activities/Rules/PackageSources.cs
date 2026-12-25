using System.Globalization;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Super.Shared;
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
            MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0
        // On Linux several spellings can exist. NuGet prefers nuget.config over NuGet.Config.
        }).OrderByDescending(file => file.Name, StringComparer.Ordinal).FirstOrDefault();
        if (file is null)
            yield break;
        // NuGet follows a link. This rule does not, so it says that it knows nothing.
        if (DiskPaths.IsLink(file) || Read(file) is not { } feeds)
        {
            yield return new("the file could not be read. Check its feeds yourself.", file.Name, "");
            yield break;
        }
        foreach (var (name, address) in feeds.Where(feed => !IsApproved(feed.Address, settings, folder)))
        {
            // Some feeds have an access key in their address, so only the host is shown.
            string place = Uri.TryCreate(address, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.IdnHost : "a local folder";
            yield return new($"the feed {name} on {place} is not approved.", file.Name, name);
        }
    }

    private static bool IsApproved(string feed, RuleSettings settings, string folder)
    {
        // One server can have a feed under /Team/ and another one under /team/. A folder on Windows has one name.
        bool ignoreCase = !Uri.TryCreate(feed, UriKind.Absolute, out var uri) || uri.IsFile;
        // Only the feed can tell whether a question mark starts a query. In a pattern it can also stand for any character.
        bool query = !ignoreCase && feed.Contains('?');
        string address = Resolve(feed, folder, query);
        // A pattern that starts with a wildcard is no path of its own.
        return settings.ApprovedFeeds.Any(approved => Matches(Normal(approved, query)) || Matches(Resolve(approved, folder, query)));

        bool Matches(string pattern) => FileSystemName.MatchesSimpleExpression(pattern, address, ignoreCase);
    }

    // The address that NuGet uses. A relative path starts at the folder of the file, and ".." can lead out of an approved place.
    private static string Resolve(string feed, string folder, bool query) => Normal(!Uri.TryCreate(feed, UriKind.Absolute, out var uri)
        ? Path.GetFullPath(feed.Replace('\\', '/'), folder) : uri.IsFile ? uri.LocalPath : uri.AbsoluteUri, query);

    // In a pattern, a backslash changes the meaning of the next character. A Windows path has many of them.
    // Uri writes the scheme and the host in lower case, but it takes no pattern with a wildcard in the host.
    private static string Normal(string feed, bool query)
    {
        string text = feed.Replace('\\', '/');
        // A slash at the end of a path means nothing. In a query it can select another feed.
        int end = query && text.IndexOf('?') is >= 0 and var mark ? mark : text.Length;
        return Regex.Replace(text[..end].TrimEnd('/'), @"\A[^/]+://[^/]*", static host => host.Value.ToLowerInvariant(), RegexOptions.CultureInvariant) + text[end..];
    }

    private static List<(string Name, string Address)>? Read(FileInfo file)
    {
        try
        {
            using var stream = file.OpenRead();
            using var reader = XmlReader.Create(stream, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxCharacters });
            var root = XDocument.Load(reader).Root!;
            // Of two names that differ only in case, NuGet reads the first one, and it disables a feed with exactly this name.
            var disabled = Entries(root, "disabledPackageSources").DistinctBy(Name, StringComparer.OrdinalIgnoreCase)
                // For NuGet the name is enough, whatever the value is. A reader of "false" expects an enabled feed, so it is reported.
                .Where(entry => "true".Equals(Text(entry, "value"), StringComparison.OrdinalIgnoreCase))
                .Select(Name).ToHashSet(StringComparer.Ordinal);
            // NuGet uses one entry for each name: the first one with the highest protocol version up to 3.
            return Entries(root, "packageSources")
                .Select(entry => (Name: Name(entry), Address: Text(entry, "value") ?? "", Protocol: Protocol(entry)))
                .GroupBy(feed => feed.Name, StringComparer.OrdinalIgnoreCase)
                .Select(feeds => feeds.Aggregate((used, next) => next.Protocol > used.Protocol && next.Protocol <= 3 ? next : used))
                .Where(feed => !disabled.Contains(feed.Name))
                .Select(feed => (feed.Name, feed.Address)).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    private static string Name(XElement entry) => (string?)entry.Attribute("key") ?? "";

    private static string? Text(XElement entry, string attribute) =>
        entry.Attributes().FirstOrDefault(item => Is(item.Name, attribute)) is { } found ? Environment.ExpandEnvironmentVariables(found.Value) : null;

    // NuGet reads an entry without a number as version 2.
    private static int Protocol(XElement entry) =>
        int.TryParse(Text(entry, "protocolVersion"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) ? version : 2;

    // Follows NuGet 7.6. Only the first section of a name counts. An element that repeats an earlier one is ignored, so a
    // second <clear /> changes nothing. The names of these elements and of protocolVersion can have any case.
    private static IEnumerable<XElement> Entries(XElement root, string section)
    {
        var elements = root.Elements().FirstOrDefault(element => element.Name.LocalName == section)?.Elements()
            .DistinctBy(element => string.Join('\n', element.Attributes().Select(item => item.Value).Prepend(element.Name.LocalName.ToLowerInvariant())))
            .ToList() ?? [];
        return elements.Skip(elements.FindLastIndex(element => Is(element.Name, "clear")) + 1).Where(element => Is(element.Name, "add"));
    }

    private static bool Is(XName found, string name) => found.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);
}
