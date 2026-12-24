using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Packaging.Signing;

namespace Super.Cli.Dependencies;

/// <summary>The feeds, credentials and trusted signers of a NuGet configuration, read by NuGet's own library.</summary>
internal sealed partial class NuGetConfiguration
{
    private readonly string? _file;

    internal IReadOnlyList<PackageSource> Sources { get; }
    internal PackageSourceMapping Mapping { get; }
    internal SignatureValidationMode SignatureMode { get; }
    internal IReadOnlyList<TrustedSignerItem> TrustedSigners { get; }

    // file: An explicit configuration, or null for the settings of this user and machine.
    // directory: An empty folder. NuGet also looks for a configuration in its parents.
    internal NuGetConfiguration(string? file, string directory)
    {
        _file = file;
        try
        {
            var settings = file == null ? Settings.LoadDefaultSettings(directory)
                : Settings.LoadSpecificSettings(Path.GetDirectoryName(file)!, Path.GetFileName(file));
            Sources = new PackageSourceProvider(settings).LoadPackageSources().Where(source => source.IsEnabled).ToArray();
            Mapping = PackageSourceMapping.GetPackageSourceMapping(settings);
            SignatureMode = SettingsUtility.GetSignatureValidationMode(settings);
            TrustedSigners = new TrustedSignersProvider(settings).GetTrustedSigners();
        }
        catch (NuGetConfigurationException)
        {
            // The text of this exception contains the path and parts of the file.
            throw new InvalidDataException("Cannot read the NuGet configuration.");
        }
    }

    internal static bool SameFeed(string left, string right) =>
        string.Equals(Normal(left, HasQuery(right)), Normal(right, HasQuery(right)), IsWeb(right) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    // Only the feed can tell whether a question mark starts a query. In a pattern it can also stand for any character.
    internal static bool MatchesFeed(IEnumerable<string> patterns, string feed) => patterns.Any(pattern =>
        FileSystemName.MatchesSimpleExpression(Normal(pattern, HasQuery(feed)), Normal(feed, HasQuery(feed)), ignoreCase: !IsWeb(feed)));

    // One server can have a feed under /Team/ and another one under /team/.
    private static bool IsWeb(string feed) => Uri.TryCreate(feed, UriKind.Absolute, out var uri) && !uri.IsFile;

    private static bool HasQuery(string feed) => IsWeb(feed) && feed.Contains('?');

    // The address that a request uses, because ".." can lead out of an approved place. NuGet has already resolved a relative folder.
    // In a pattern, a backslash changes the meaning of the next character. A Windows path has many of them.
    private static string Normal(string feed, bool query)
    {
        string text = (!Uri.TryCreate(feed, UriKind.Absolute, out var uri) ? feed : uri.IsFile ? uri.LocalPath : uri.AbsoluteUri).Replace('\\', '/');
        // A slash at the end of a path means nothing. In a query it can select another feed.
        int end = query && text.IndexOf('?') is >= 0 and var mark ? mark : text.Length;
        // Uri writes the scheme and the host in lower case, but it takes no pattern with a wildcard in the host.
        return Host().Replace(text[..end].TrimEnd('/'), static host => host.Value.ToLowerInvariant()) + text[end..];
    }

    [GeneratedRegex(@"\A[^/]+://[^/]*", RegexOptions.CultureInvariant)]
    private static partial Regex Host();

    internal PackageSource? Find(string nameOrAddress) => Sources.FirstOrDefault(source =>
        source.Name.Equals(nameOrAddress, StringComparison.OrdinalIgnoreCase) || SameFeed(source.Source, nameOrAddress));

    /// <summary>The folder of a local feed, or null for any other feed.</summary>
    internal string? Folder(string nameOrAddress) => Find(nameOrAddress) is not { IsLocal: true } source ? null
        : source.Source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? source.TrySourceAsUri?.LocalPath : source.Source;

    /// <summary>Names a feed for people. The address stays out, because some feeds put an access key into it.</summary>
    internal string Describe(string feed)
    {
        string place = Uri.TryCreate(feed, UriKind.Absolute, out var address) && !address.IsFile ? address.IdnHost : "local folder";
        return Find(feed) is { } source ? $"{source.Name} ({place})" : place;
    }

    internal FeedCredential? Credential(string feed)
    {
        if (Find(feed) is not { Credentials: { } credentials } source || source.TrySourceAsUri is not { } address) return null;
        try { return new(address, credentials.Username, credentials.Password ?? ""); }
        catch (Exception error) when (error is NuGetConfigurationException or NotSupportedException or FormatException)
        {
            throw new UnavailableException($"The password of the feed {source.Name} cannot be read on this computer.");
        }
    }

    /// <summary>
    /// NuGet stops a restore at the first package without a trusted signature. The audit checks signatures itself
    /// and reports all of them, so it restores with a copy of the configuration that does not require them.
    /// </summary>
    /// <returns>The configuration to pass on, or null for the default one.</returns>
    internal string? ForRestore(string directory)
    {
        if (SignatureMode != SignatureValidationMode.Require && TrustedSigners.Count == 0) return _file;
        if (_file == null)
        {
            // NuGet merges this file with the settings of the user, and the closest file wins.
            new XElement("configuration", AcceptAll(), new XElement("trustedSigners", new XElement("clear")))
                .Save(Path.Combine(directory, "nuget.config"));
            return null;
        }
        XElement root;
        try { root = XElement.Load(_file); }
        catch (System.Xml.XmlException) { throw new InvalidDataException("Cannot read the NuGet configuration."); }
        root.Elements("trustedSigners").Remove();
        var values = root.Elements("config").Elements("add")
            .Where(item => string.Equals((string?)item.Attribute("key"), "signatureValidationMode", StringComparison.OrdinalIgnoreCase));
        values.Remove();
        root.Add(AcceptAll());
        // A relative path counts from the file that names it. NuGet replaces environment variables first.
        var folders = root.Elements().Where(section => section.Name.LocalName is "packageSources" or "fallbackPackageFolders").Elements("add");
        foreach (var path in folders.Attributes("value").Concat(root.Elements("clientCertificates").Elements("fileCert").Attributes("path")))
        {
            string value = Environment.ExpandEnvironmentVariables(path.Value);
            if (!value.Contains("://") && !Path.IsPathFullyQualified(value)) path.Value = Path.GetFullPath(value, Path.GetDirectoryName(_file)!);
        }
        string copy = Path.Combine(directory, "restore.config");
        root.Save(copy);
        return copy;

        static XElement AcceptAll() => new("config",
            new XElement("add", new XAttribute("key", "signatureValidationMode"), new XAttribute("value", "accept")));
    }
}
