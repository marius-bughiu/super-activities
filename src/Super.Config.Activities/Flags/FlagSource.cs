using System.Runtime.CompilerServices;
using Super.Extensions;

namespace Super.Config.Activities.Flags;

/// <param name="Flags">The definitions, or null if there are none that can be used.</param>
/// <param name="Origin">The kind of source, never its path or the name of an asset.</param>
/// <param name="Problem">Why there are no definitions.</param>
internal sealed record FlagSource(FlagSet? Flags, string Origin, string? Problem = null)
{
    internal const string Input = "Input";

    internal static bool IsJson(string text) => text.AsSpan().TrimStart().StartsWith("{");

    /// <summary>Definitions as text, or the path of a file with them.</summary>
    internal static FlagSource Read(string text, string origin, string directory)
    {
        try
        {
            if (IsJson(text)) return new(FlagSet.Parse(text), origin);
            string path = text.Trim();
            if (path.Contains("://", StringComparison.Ordinal))
                return new(null, origin, "Super does not read flags from a web address. Use a file, an asset or JSON text.");
            // Another program can replace the file while a job reads it.
            using var stream = new FileStream(Path.GetFullPath(path, directory), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return new(FlagSet.Read(stream), origin);
        }
        catch (FlagException ex) { return new(null, origin, ex.Message); }
        // The text of these exceptions contains the path.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return new(null, origin, "The file with the flags could not be read. Check its path and the access of the Robot.");
        }
    }
}

/// <summary>The flags that one workflow has read, and what it has logged about them.</summary>
internal sealed class RunFlags
{
    private const int MaxNotes = 200;
    private const int MaxFiles = 16;
    private static readonly ConditionalWeakTable<RunConfiguration, RunFlags> Runs = new();
    private readonly Dictionary<string, FlagSource> _files = new(StringComparer.Ordinal);
    private readonly HashSet<(string, string?, string, string)> _notes = new();
    private FlagSource? _setting;
    private (string Text, FlagSource Source)? _input;

    /// <summary>New settings, for example after Super Initialize, can name another source. They get their own flags.</summary>
    internal static RunFlags For(RunConfiguration settings) => Runs.GetValue(settings, static _ => new());

    /// <summary>
    /// The first read counts for the whole workflow, so that all steps see the same flags. Refresh reads a file again.
    /// </summary>
    internal FlagSource Source(RunConfiguration settings, string? input, bool refresh, string directory)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            if (_setting is null || refresh) _setting = FromSetting(settings, directory);
            return _setting;
        }
        if (FlagSource.IsJson(input))
        {
            if (_input is not { } last || last.Text != input)
                _input = last = (input, FlagSource.Read(input, FlagSource.Input, directory));
            return last.Source;
        }
        if (!refresh && _files.TryGetValue(input, out var known)) return known;
        // Reading a file that is not kept could give two steps different flags.
        if (_files.Count >= MaxFiles && !_files.ContainsKey(input))
            return new(null, FlagSource.Input, "A workflow can use up to 16 files with flags.");
        return _files[input] = FlagSource.Read(input, FlagSource.Input, directory);
    }

    private static FlagSource FromSetting(RunConfiguration settings, string directory)
    {
        const string key = ConfigSettingKeys.FeatureFlags;
        if (settings.Disabled) return new(null, "", $"SUPER_DISABLED turns off the setting {key}.");
#pragma warning disable SUPEREXP001
        try
        {
            return settings.Optional.Resolve(key) is { } value && value.GetValue() is var text && !string.IsNullOrWhiteSpace(text)
                ? FlagSource.Read(text, value.Source.ToString(), directory)
                : new(null, "", $"The setting {key} is not set.");
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return new(null, "", $"The setting {key} could not be read. Check the asset and the policy.");
        }
#pragma warning restore SUPEREXP001
    }

    /// <summary>True for the first note with this content. The number of notes in a run is limited.</summary>
    internal bool IsNew(string flag, string? variant, string reason, string source) =>
        _notes.Count < MaxNotes && _notes.Add((flag, variant, reason, source));
}
