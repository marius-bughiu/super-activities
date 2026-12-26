namespace Super.Activities;

/// <summary>Where a tag starts.</summary>
internal readonly record struct TemplatePlace(string? File, int Line, int Column)
{
    internal TemplateError Error(string message) => new(File, Line, Column, message);
}

/// <summary>A part of a parsed template.</summary>
internal abstract record TemplateNode;

/// <summary>Text between the tags, or the text of a tag such as {{"{{"}}, which is encoded like a value.</summary>
internal sealed record TextNode(string Text, bool Encoded = false) : TemplateNode;

internal sealed record ValueNode(TemplatePlace At, TemplatePath Path, string? Format, bool Raw) : TemplateNode;

internal sealed record EachNode(TemplatePlace At, TemplatePath Path, IReadOnlyList<TemplateNode> Body, IReadOnlyList<TemplateNode> Otherwise) : TemplateNode;

internal sealed record ChoiceNode(IReadOnlyList<TemplateBranch> Branches, IReadOnlyList<TemplateNode> Otherwise) : TemplateNode;

internal sealed record TemplateBranch(TemplatePlace At, TemplatePath Path, bool Negated, IReadOnlyList<TemplateNode> Body);

/// <summary>An included file. It uses the data of the place that includes it.</summary>
internal sealed record IncludeNode(IReadOnlyList<TemplateNode> Body) : TemplateNode;
