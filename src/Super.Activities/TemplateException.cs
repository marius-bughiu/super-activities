using System.Runtime.Serialization;

namespace Super.Activities;

/// <summary>A template that is not valid or does not fit the data. The message lists the problems with their line and column.</summary>
[Serializable]
public sealed class TemplateException : Exception
{
    internal TemplateException(string activity, IReadOnlyList<TemplateError> errors) : base(Report(activity, errors)) => Errors = errors;

    /// <summary>The problems in the template.</summary>
    public IReadOnlyList<TemplateError> Errors { get; }

    // CoreWF saves the exception with the workflow if a Catch waits for a bookmark.
    private TemplateException(SerializationInfo info, StreamingContext context) : base(info, context) =>
        Errors = (TemplateError[])info.GetValue(nameof(Errors), typeof(TemplateError[]))!;

    /// <summary>Keeps the problems when a host persists a Catch handler.</summary>
    public override void GetObjectData(SerializationInfo info, StreamingContext context)
    {
        base.GetObjectData(info, context);
        info.AddValue(nameof(Errors), Errors.ToArray());
    }

    private static string Report(string activity, IReadOnlyList<TemplateError> errors) => string.Join(Environment.NewLine,
        errors.Select(error => error.ToString()).Prepend($"{activity} found {errors.Count} {(errors.Count == 1 ? "problem" : "problems")} in the template."));
}
