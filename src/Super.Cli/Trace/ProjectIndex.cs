using System.Text;
using System.Xml;

namespace Super.Cli.Trace;

/// <summary>Where an activity is. Basis says how certain that is.</summary>
internal sealed record TraceLocation(string? File, int? Line, string? IdRef, string Basis)
{
    /// <summary>The run recorded the IdRef, and exactly one activity of the project has this IdRef, name and type.</summary>
    internal const string Confirmed = "confirmed";
    /// <summary>The run recorded the IdRef. The file is the one that the run started with, and nothing confirms that the activity is in it.</summary>
    internal const string Recorded = "recorded";
    /// <summary>The run recorded no IdRef. Exactly one activity of the project has this name and type. This is no proof.</summary>
    internal const string Matched = "matched";
    /// <summary>Several activities of the project fit, or none does.</summary>
    internal const string Unknown = "unknown";

    /// <summary>Activities of the project that fit equally well.</summary>
    public IReadOnlyList<string>? Candidates { get; init; }

    /// <summary>The value for --breakpoints of uip rpa debug, if one activity fits and the text is safe inside quotes.</summary>
    internal string? Breakpoint => Basis is Confirmed or Matched && IdRef is { } id && File is { } file &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '`' or '.' or '-') &&
        file.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '-' or ' ' or '/' or '(' or ')')
            ? $"workflowFile={file},activityIdRef={id}" : null;
}

/// <summary>The activities in all XAML files of a project.</summary>
internal sealed class ProjectIndex
{
    private const int MaxFiles = 5_000;
    private const int MaxCandidates = 5;

    private sealed record Entry(string File, int Line, string? IdRef, string Type, string? Name);
    private readonly ILookup<string, Entry> _byType;

    /// <summary>Files that could not be read. The activity can be in one of them, so nothing is confirmed.</summary>
    internal int Unreadable { get; }

    internal ProjectIndex(string project)
    {
        string root = Path.GetFullPath(project);
        if (Path.GetFileName(root).Equals("project.json", StringComparison.OrdinalIgnoreCase)) root = Path.GetDirectoryName(root)!;
        if (!File.Exists(Path.Combine(root, "project.json"))) throw new InvalidDataException("Expected a project folder or project.json for --project.");
        SourceFile.RequireOrdinaryPath(root);
        var entries = new List<Entry>();
        int files = 0;
        foreach (string file in Files(root))
        {
            if (++files > MaxFiles) throw new InvalidDataException($"The project has more than {MaxFiles} workflows.");
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            try
            {
                entries.AddRange(XamlWorkflow.SourceLocations(relative, SourceFile.Read(file).Text)
                    .Select(item => new Entry(relative, item.Location.Line, item.Location.IdRef, ShortName(item.Location.Type), item.DisplayName)).ToArray());
            }
            catch (Exception error) when (error is XmlException or InvalidDataException or DecoderFallbackException or IOException) { Unreadable++; }
        }
        _byType = entries.ToLookup(entry => entry.Type, StringComparer.Ordinal);
    }

    private static IEnumerable<string> Files(string root)
    {
        var folders = new Stack<string>([root]);
        while (folders.TryPop(out string? folder))
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*.xaml")) yield return file;
            foreach (string child in Directory.EnumerateDirectories(folder))
                if (!Path.GetFileName(child).StartsWith('.') && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) folders.Push(child);
        }
    }

    /// <summary>
    /// The definition ID in the telemetry cannot help here. The runtime numbers activities and expressions when it loads
    /// the workflow, so the number is not in the file. A recorded file does not either: it is the file the run started with.
    /// </summary>
    internal TraceLocation Find(string? name, string? type, string? idRef, string? recordedFile)
    {
        string wanted = ShortName(type ?? "");
        var fits = _byType[wanted].Where(entry => HasName(entry, name) && (idRef == null || entry.IdRef == idRef)).Take(MaxCandidates + 1).ToArray();
        if (fits is [var only] && (idRef == null || Unreadable == 0))
            return new(only.File, only.Line, only.IdRef, idRef == null ? TraceLocation.Matched : TraceLocation.Confirmed);
        var candidates = fits.Take(MaxCandidates).Select(entry => $"{entry.File}:{entry.Line} {entry.IdRef}".TrimEnd()).ToArray();
        return new(idRef == null ? null : recordedFile, null, idRef, idRef == null ? TraceLocation.Unknown : TraceLocation.Recorded)
            { Candidates = candidates.Length == 0 ? null : candidates };
    }

    // Without a DisplayName the runtime uses the type name, with the arguments of a generic type.
    private static bool HasName(Entry entry, string? name) =>
        entry.Name != null ? entry.Name == name : name == entry.Type || name?.StartsWith(entry.Type + "<", StringComparison.Ordinal) == true;

    /// <summary>The name without namespace, assembly and generic arguments. The XML namespace of UiPath hides the real one.</summary>
    internal static string ShortName(string type)
    {
        int end = type.IndexOfAny(['[', ',', '`', '<']);
        if (end >= 0) type = type[..end];
        return type[(type.LastIndexOfAny(['.', '+']) + 1)..].Trim();
    }
}
