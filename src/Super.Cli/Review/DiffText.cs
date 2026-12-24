using System.Globalization;
using System.Text;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>Writes a report as Markdown for GitHub or as plain text for a terminal.</summary>
internal sealed class DiffText(bool markdown)
{
    private const int MaxValue = 200, MaxName = 100;
    private readonly string _arrow = markdown ? "\u2192" : "->";

    // limit: The most UTF-8 bytes, or null. The report ends between two entries and says what is missing.
    internal string Write(DiffReport report, int? limit)
    {
        var result = new StringBuilder();
        string nl = "\n";
        int size = 0, shown = 0;
        bool full = false;
        Append((markdown ? "### Workflow changes" + nl + nl : "") + $"{Name(report.Base)} {_arrow} {Name(report.Head)}: "
            + (report.Files.Count == 0 ? "no changes in workflows, project.json or the Object Repository." : $"{Count(report.Files.Count, "file")}, {Count(report.Changes, "change")}.") + nl);
        // The files that could not be compared matter more than the last changes, but they get half of the space.
        if (report.Skipped.Count > 0)
        {
            Append(nl + Strong("Not compared") + nl + (markdown ? nl : ""));
            int listed = 0;
            foreach (var file in report.Skipped)
            {
                string line = $"{Bullet(1)}{Name(file.Path)} ({(file.Before ? "first" : "second")} version): {file.Reason}{nl}";
                if (limit is { } most && size + Encoding.UTF8.GetByteCount(line) > most / 2) break;
                Append(line);
                listed++;
            }
            if (listed < report.Skipped.Count) Append($"{Bullet(1)}{report.Skipped.Count - listed} more{nl}");
        }
        foreach (var file in report.Files)
        {
            string title = Label(file.Path) + (file.OldPath == null ? "" : $" (before: {Label(file.OldPath)})") + (file.Status switch
            {
                FileStatus.Added => $" added, {Contents(file)}", FileStatus.Removed => $" removed, {Contents(file)}", FileStatus.Renamed => " renamed", _ => ""
            });
            // Keep a title together with its first entry.
            string head = nl + (markdown ? "#### " : "") + title + nl + (markdown ? nl : "");
            if (file.Changes.Count == 0)
            {
                Block(head);
                continue;
            }
            foreach (var change in file.Changes)
            {
                Block(head + Entry(change));
                head = "";
            }
        }
        if (report.Files.Count > 0 && shown < report.Changes)
            result.Append(nl + $"{Count(report.Changes - shown, "more change")} not shown, because the report has a size limit. Run super diff on your machine to see all." + nl);
        if (report.Unchanged.Count > 0)
            result.Append(nl + $"{Count(report.Unchanged.Count, "other file")} {(report.Unchanged.Count == 1 ? "differs" : "differ")} only in layout or formatting." + nl);
        return result.ToString();

        void Block(string text)
        {
            // The two sentences at the end need a reserve.
            full = full || limit is { } most && size + Encoding.UTF8.GetByteCount(text) > most - 400;
            if (full) return;
            Append(text);
            shown++;
        }
        void Append(string text)
        {
            result.Append(text);
            size += Encoding.UTF8.GetByteCount(text);
        }
    }

    private static string Contents(FileDiff file) => file.Kind == FileKind.Project ? "project settings" : Count(file.Count ?? 0, file.Kind == FileKind.Workflow ? "activity" : "object");

    internal static string Count(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? noun : noun.EndsWith('y') ? noun[..^1] + "ies" : noun + "s")}");

    private string Entry(ItemChange change)
    {
        var text = new StringBuilder(Bullet(1)).Append(Strong(change.Kind.ToString())).Append(' ');
        if (change.Item == ItemKind.Workflow) text.Append("workflow settings");
        else
        {
            text.Append(change.Item switch
            {
                ItemKind.Activity => Word(change.Type!), ItemKind.Object => Word(change.Type ?? "object"), ItemKind.Import => "namespace import",
                ItemKind.Reference => "assembly reference", var item => item.ToString().ToLowerInvariant()
            }).Append(' ');
            if (change.OldName != null) text.Append(Name(change.OldName)).Append(' ').Append(_arrow).Append(' ');
            text.Append(Name(change.Name ?? ""));
        }
        var details = new List<string>();
        if (change.Item is ItemKind.Argument or ItemKind.Variable && change.Type is { Length: > 0 } type) details.Add(Word(type));
        if (change.Line is { } line) details.Add($"line {line}");
        else if (change.OldLine is { } old) details.Add($"line {old} before");
        if (change.IdRef is { } id && change.Item == ItemKind.Activity) details.Add((change.OldIdRef is { } other ? $"{Name(other)} {_arrow} " : "") + Name(id));
        if (details.Count > 0) text.Append(" (").AppendJoin(", ", details).Append(')');
        if (change.Kind == ChangeKind.Moved)
        {
            text.Append(change.Container.SequenceEqual(change.OldContainer) ? " to another place in " : $" from {Container(change.OldContainer)} to ").Append(Container(change.Container));
        }
        else if (change.Container.Count > 0) text.Append(" in ").Append(Container(change.Container));
        text.Append('\n');
        foreach (var property in change.Properties) text.Append(Bullet(2)).Append(Property(change.Kind, property)).Append('\n');
        return text.ToString();
    }

    private string Property(ChangeKind kind, PropertyChange property)
    {
        var (before, after) = (Value(property, property.Before), Value(property, property.After));
        string rest = "";
        if (before.Text != null && before.Text == after.Text) (before, after) = (Distinct(property.Before, before), Distinct(property.After, after));
        if (before.Text is { } old && after.Text is { } now && old != now)
        {
            var (left, right, more) = SafeText.Excerpt(old, now, MaxValue);
            if (more) rest = " (more differences behind this part, use --format json)";
            (before, after) = (before with { Text = left }, after with { Text = right });
        }
        string name = Label(property.Name) + ": ";
        if (kind == ChangeKind.Added && property.Before == null) return name + Show(after);
        if (kind == ChangeKind.Removed) return name + Show(before);
        return $"{name}{Show(before)} {_arrow} {Show(after)}{rest}";

        string Show((string? Text, string? Note) value) => value.Text == null ? value.Note! : Code(SafeText.Cut(value.Text, 0, MaxValue + 6)) + value.Note;
    }

    private static (string? Text, string? Note) Value(PropertyChange property, XamlValue? value)
    {
        if (value == null) return (null, "(not set)");
        if (SafeText.Secret(property, value) is { } secret) return (null, $"(hidden: {secret})");
        return value switch
        {
            XamlText { Kind: TextKind.Null } => (null, "(null)"),
            XamlText { Source: "" } => (null, "(empty)"),
            XamlText { Kind: TextKind.Type, Canonical: "list" or "object" } json => (null, $"({json.Canonical})"),
            XamlText text => (text.Source, null),
            XamlReference reference => (reference.Label, null),
            _ => (null, "(object)")
        };
    }

    // The same characters can be a literal in one version and an expression or another type in the other one.
    private static (string? Text, string? Note) Distinct(XamlValue? value, (string? Text, string? Note) shown) => value switch
    {
        XamlText { Kind: TextKind.Type } type => (SafeText.Whole(type.Canonical), null),
        XamlText text => (SafeText.Whole(text.Canonical), text.Kind switch
        {
            TextKind.CSharp => " (C# expression)", TextKind.VisualBasic => " (Visual Basic expression)", TextKind.Markup => " (markup)", _ => " (text)"
        }),
        XamlReference { Target: { } target } => (shown.Text, string.Create(CultureInfo.InvariantCulture, $" (line {target.Line})")),
        XamlReference => (shown.Text, " (not in the file)"),
        _ => shown
    };

    private string Container(IReadOnlyList<string> path) => path.Count == 0 ? "the workflow" : string.Join(" > ", path.Select(name => name == "..." ? name : Name(name)));
    private string Name(string text) => SafeText.Secret(text) is { } secret ? $"(hidden: {secret})" : text.Length == 0 ? "(no name)" : Code(SafeText.Cut(text, 0, MaxName));
    // A name that this tool or the file format gives. The terminal shows it without quotes.
    private string Label(string text) => markdown || SafeText.Secret(text) != null ? Name(text) : SafeText.Visible(SafeText.Cut(text, 0, MaxName));
    private string Code(string text) => markdown ? SafeText.CodeSpan(text) : $"'{SafeText.Visible(text)}'";
    private string Strong(string text) => markdown ? $"**{text}**" : text;
    private string Bullet(int level) => new string(' ', (level - 1) * 2) + "- ";
    // A type name needs no quotes. But any file can name a type, and an identifier can be a secret too.
    private string Word(string text) => text.Length < 40 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ') && SafeText.Secret(text) == null ? text : Label(text);
}
