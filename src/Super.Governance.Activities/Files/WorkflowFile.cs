using System.Xml;
using System.Xml.Linq;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Text of the saved workflow that the analyzer model leaves out. In our checks with the UiPath CLI the condition of a loop
// was only the name of an activity, such as ": CSharpValue<Boolean>", and a cross-platform project on Linux had no annotations.
internal sealed class WorkflowFile
{
    internal const int MaxBytes = 32 * 1024 * 1024;
    private static readonly XNamespace View = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
    private static readonly XName Id = View + "WorkflowViewState.IdRef", Note = View + "Annotation.AnnotationText";
    private readonly ILookup<string, XElement> _activities;

    private WorkflowFile(XElement document) => _activities = document.DescendantsAndSelf().Where(element => Text(element, Id) is not null)
        .ToLookup(element => Text(element, Id)!, StringComparer.Ordinal);

    // Null if the workflow has no file yet or the file is damaged.
    internal static WorkflowFile? Open(IWorkflowModel workflow)
    {
        if (ProjectFiles.Folder(workflow.Project) is not { } folder || string.IsNullOrEmpty(workflow.RelativePath))
            return null;
        try
        {
            string path = Path.Combine(folder, workflow.RelativePath.Replace('\\', Path.DirectorySeparatorChar));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes)
                return null;
            using var reader = XmlReader.Create(stream, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return new(XElement.Load(reader));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal string? Annotation(IActivityModel activity) => Find(activity) is { } element ? Text(element, Note) : null;

    // The expression as the model shows other expressions, or null if it cannot be read.
    internal string? Condition(IActivityModel activity)
    {
        if (Find(activity) is not { } element)
            return null;
        if ((string?)element.Attribute("Condition") is { } text)
            return text is ['[', .., ']'] ? text[1..^1] : text;
        var value = element.Elements().FirstOrDefault(child => child.Name.LocalName == element.Name.LocalName + ".Condition")?.Elements().FirstOrDefault();
        return value?.Name.LocalName switch
        {
            "VisualBasicValue" => (string?)value.Attribute("ExpressionText"),
            "CSharpValue" => value.Value,
            "Literal" => (string?)value.Attribute("Value") ?? value.Value,
            _ => null
        };
    }

    // Studio gives each activity its own ID. With two of them we cannot know which one is meant.
    private XElement? Find(IActivityModel activity) => _activities[activity.Id ?? ""].Take(2).ToArray() is [var element] ? element : null;

    private static string? Text(XElement element, XName name) => (string?)element.Attribute(name) ?? (string?)element.Element(name);
}
