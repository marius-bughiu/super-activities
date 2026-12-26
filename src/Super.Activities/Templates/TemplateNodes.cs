namespace Super.Activities;

/// <summary>Where a tag or a text starts.</summary>
internal readonly record struct TemplatePlace(string? File, int Line, int Column)
{
    internal TemplateError Error(string message) => new(File, Line, Column, message);
}

/// <summary>A part of a parsed template.</summary>
internal abstract record TemplateNode(TemplatePlace At);

/// <summary>Text between the tags, or the text of a tag such as {{"{{"}}, which is encoded like a value.</summary>
internal sealed record TextNode(TemplatePlace At, string Text, bool Encoded = false) : TemplateNode(At);

internal sealed record ValueNode(TemplatePlace At, TemplatePath Path, string? Format, bool Raw) : TemplateNode(At);

internal sealed record EachNode(TemplatePlace At, TemplatePath Path, IReadOnlyList<TemplateNode> Body, IReadOnlyList<TemplateNode> Otherwise) : TemplateNode(At);

internal sealed record ChoiceNode(TemplatePlace At, IReadOnlyList<TemplateBranch> Branches, IReadOnlyList<TemplateNode> Otherwise) : TemplateNode(At);

internal sealed record TemplateBranch(TemplatePlace At, TemplatePath Path, bool Negated, IReadOnlyList<TemplateNode> Body);

/// <summary>An included file. It uses the data of the place that includes it.</summary>
internal sealed record IncludeNode(TemplatePlace At, IReadOnlyList<TemplateNode> Body) : TemplateNode(At);
