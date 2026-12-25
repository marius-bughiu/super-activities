using System.Globalization;
using Super.Orchestrator;
using Super.Shared;

namespace Super.Extensions;

internal enum PolicySource { Asset, Bucket, File }

/// <summary>Where the operator keeps the signed policy, whom to trust and what to do without a valid one.</summary>
internal sealed record PolicyOptions(PolicySource Source, string Location, string Path, OrchestratorFolder? Folder,
    IReadOnlyList<string> Pins, string? Id, TimeSpan MaxAge, TimeSpan Grace, string? CacheDirectory, string Scope)
{
    internal const string Prefix = "Super.Policy.";

    /// <summary>What distinguishes one store from another. Never log it.</summary>
    internal string Store => $"{Source}\n{Folder?.Header}\n{Folder?.Value}\n{Location}\n{Path}";

    // The scope that UiPath documents for the Robot's access provider.
    private const string DefaultScope = "Orchestrator";

    /// <param name="read">Reads a setting of the operator by its name after the prefix.</param>
    /// <param name="closed">Whether a run without a valid policy must stop. A mode that nobody can read is the strict one.</param>
    /// <param name="invalid">True if the settings name no usable source or key.</param>
    /// <returns>Null without a usable source.</returns>
    internal static PolicyOptions? Read(Func<string, string?> read, out bool closed, out bool invalid)
    {
        closed = invalid = false;
        string? source = read("Source"), keys = read("Keys"), mode = read("FailMode");
        if (source == null && keys == null && mode == null) return null;
        closed = mode != null && !mode.Trim().Equals("Open", StringComparison.OrdinalIgnoreCase);
        try
        {
            var pins = SettingList.Split(keys ?? "", typeNames: false).Select(static pin => pin.ToLowerInvariant()).ToArray();
            if (pins.Length is 0 or > 16 || !pins.All(SignedDocument.ValidPin)) throw new FormatException();
            string? id = read("Id");
            if (id != null && !SuperPolicy.ValidId(id)) throw new FormatException();
            var (kind, location, path) = Parse(source ?? "");
            return new(kind, location, path, kind == PolicySource.File ? null : ReadFolder(read("Folder")), pins, id,
                TimeSpan.FromMinutes(Number(read("MaxAgeMinutes"), 15, 7 * 24 * 60)), TimeSpan.FromHours(Number(read("GraceHours"), 72, 365 * 24)),
                read("CacheDirectory"), read("Scope") ?? DefaultScope);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            invalid = true;
            return null;
        }
    }

    private static (PolicySource, string Location, string Path) Parse(string source)
    {
        int colon = source.IndexOf(':');
        string scheme = colon < 0 ? "" : source[..colon].Trim().ToLowerInvariant(), rest = source[(colon + 1)..].Trim();
        if (rest.Length == 0) throw new FormatException();
        switch (scheme)
        {
            case "asset": return (PolicySource.Asset, rest, "");
            case "bucket" when rest.IndexOf('/') is > 0 and var slash && slash < rest.Length - 1:
                return (PolicySource.Bucket, rest[..slash], rest[(slash + 1)..]);
            case "file" when System.IO.Path.IsPathFullyQualified(rest): return (PolicySource.File, "", rest);
            default: throw new FormatException();
        }
    }

    // The policy usually lies in one folder for all processes, so the folder of the job is no useful default.
    private static OrchestratorFolder ReadFolder(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException();
        text = text.Trim();
        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id)) return OrchestratorFolder.ById(id);
        return Guid.TryParse(text, out var key) ? OrchestratorFolder.ByKey(key) : OrchestratorFolder.ByPath(text, encoded: text.Any(static c => c > 126));
    }

    private static int Number(string? text, int fallback, int maximum) => text == null ? fallback
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value <= maximum ? value : throw new FormatException();
}
