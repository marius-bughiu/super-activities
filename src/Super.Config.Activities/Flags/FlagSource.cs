using System.Runtime.CompilerServices;
using Super.Extensions;

namespace Super.Config.Activities.Flags;

/// <param name="Flags">The definitions, or null if there are none that can be used.</param>
/// <param name="Origin">The kind of source, never its path or the name of an asset.</param>
/// <param name="Problem">Why there are no definitions.</param>
/// <param name="File">A file with the definitions that is not read yet, as the setting names it.</param>
internal sealed record FlagSource(FlagSet? Flags, string Origin, string? Problem = null, string? File = null)
{
    internal const string Input = "Input";
    internal const string Unreadable = "The file with the flags could not be read. Check its path and the access of the Robot.";

    internal static bool IsJson(string text) => text.AsSpan().TrimStart().StartsWith("{");

    /// <summary>Definitions as text, or the full path of a file with them.</summary>
    internal static FlagSource Read(string text, string origin)
    {
        try
        {
            if (IsJson(text)) return new(FlagSet.Parse(text), origin);
            // Another program can replace the file while a job reads it.
            using var stream = new FileStream(text, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new(FlagSet.Read(stream), origin);
        }
        catch (FlagException ex) { return new(null, origin, ex.Message); }
        // The text of these exceptions contains the path.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return new(null, origin, Unreadable); }
    }
}

/// <summary>The flags that one workflow has read, and what it has logged about them.</summary>
/// <param name="directory">Where relative paths start, also after a step has changed the current directory.</param>
internal sealed class RunFlags(string directory)
{
    private const int MaxNotes = 200;
    private const int MaxFiles = 16;
    private static readonly ConditionalWeakTable<RunConfiguration, RunFlags> Runs = new();
    // The keys are full paths, because a step can name a file in several ways. .NET has the same rule for upper and lower case.
    private readonly Dictionary<string, FlagSource> _files = new(
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly HashSet<(string, string?, string, string)> _notes = new();
    private FlagSource? _setting;
    private (string Text, FlagSource Source)? _input;

    /// <summary>New settings, for example after Super Initialize, can name another source. They get their own flags.</summary>
    internal static RunFlags For(RunConfiguration settings, string directory) => Runs.GetValue(settings, _ => new(directory));

    /// <summary>
    /// The first read counts for the whole workflow, so that all steps see the same flags. Refresh reads a file again.
    /// </summary>
    internal FlagSource Source(RunConfiguration settings, string? input, bool refresh)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            if (_setting is null || refresh) _setting = FromSetting(settings);
            return _setting.File is null ? _setting : FromFile(_setting.File, _setting.Origin, refresh);
        }
        if (FlagSource.IsJson(input))
        {
            if (_input is not { } last || last.Text != input)
                _input = last = (input, FlagSource.Read(input, FlagSource.Input));
            return last.Source;
        }
        return FromFile(input, FlagSource.Input, refresh);
    }

    /// <summary>The setting and the steps can name the same file, so they share what was read.</summary>
    private FlagSource FromFile(string name, string origin, bool refresh)
    {
        if (name.Contains("://", StringComparison.Ordinal))
            return new(null, origin, "Super does not read flags from a web address. Use a file, an asset or JSON text.");
        string path;
        // Links are not followed. A new target would otherwise change the flags without Refresh.
        try { path = Path.GetFullPath(name.Trim(), directory); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return new(null, origin, FlagSource.Unreadable); }
        if (refresh || !_files.TryGetValue(path, out var file))
        {
            // Reading a file that is not kept could give two steps different flags.
            if (_files.Count >= MaxFiles && !_files.ContainsKey(path))
                return new(null, origin, "A workflow can use up to 16 files with flags.");
            _files[path] = file = FlagSource.Read(path, origin);
        }
        return file with { Origin = origin };
    }

    private static FlagSource FromSetting(RunConfiguration settings)
    {
        const string key = ConfigSettingKeys.FeatureFlags;
        if (settings.Disabled) return new(null, "", $"SUPER_DISABLED turns off the setting {key}.");
#pragma warning disable SUPEREXP001
        try
        {
            if (settings.Optional.Resolve(key) is not { } value || string.IsNullOrWhiteSpace(value.GetValue()))
                return new(null, "", $"The setting {key} is not set.");
            string text = value.GetValue(), origin = value.Source.ToString();
            return FlagSource.IsJson(text) ? FlagSource.Read(text, origin) : new(null, origin, File: text);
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
