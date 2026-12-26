using System.Activities;
using System.Text;
using Super.Shared;

namespace Super.Edi.Activities;

/// <summary>Base of the activities that read or write EDI. The work runs outside the workflow thread and stops when the workflow is canceled.</summary>
public abstract class EdiActivity : AsyncCodeActivity
{
    private protected EdiActivity() { }

    /// <summary>
    /// Reads the inputs on the workflow thread and returns the work. The work returns an action that sets the outputs.
    /// </summary>
    private protected abstract Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context);

    /// <inheritdoc />
    protected sealed override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var work = Prepare(context);
        var cancel = new CancellationTokenSource();
        context.UserState = cancel;
        var done = new TaskCompletionSource<Action<AsyncCodeActivityContext>>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(() =>
        {
            try { done.SetResult(work(cancel.Token)); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { done.SetCanceled(cancel.Token); }
            catch (Exception error) { done.SetException(error); }
            callback(done.Task);
        });
        return done.Task;
    }

    /// <inheritdoc />
    protected sealed override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        var done = (Task<Action<AsyncCodeActivityContext>>)result;
        if (done.IsCanceled) context.MarkCanceled();
        else done.GetAwaiter().GetResult()(context);
    }

    /// <inheritdoc />
    protected sealed override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();
}

/// <summary>Descriptions, checks and files that several activities share.</summary>
internal static class Input
{
    internal const string FilePathDescription = "EDI file to read. Set either FilePath or Text.";
    internal const string TextDescription = "EDI text to read. Set either FilePath or Text.";
    internal const string EncodingDescription = "Encoding of the file, for example iso-8859-1. Defaults to utf-8. A byte or character that does not fit is an error.";
    internal const string MapDescription = "Your JSON map, or an array of maps, that names the fields and loops of a transaction type. The package has no maps of the standards.";
    internal const string FailOnIssuesDescription = "Stop with an error if a count, a control number or a segment is wrong. Turn it off to continue and read the problems from Issues.";
    internal const string IssuesDescription = "Problems with the columns Segment, SegmentId, Element, Reference and Message. Reference names the transaction. Values of the input never appear.";
    internal const string OutputPathDescription = "File to write, without a byte order mark. An existing file is replaced after the last byte. Leave it empty to use the text only.";
    internal const string ControlNumberDescription = "Control number of the new interchange and its group. X12 needs a number of up to nine digits. Never use a number twice for one partner.";
    internal const string TimestampDescription = "Date and time in the new header. Defaults to the local time of the robot.";
    private const string FilePrefix = "super-edi";

    /// <summary>Returns the work that opens the file or the text.</summary>
    internal static Func<long, CharSource> Source(InArgument<string> file, InArgument<string> text, InArgument<string> encoding, ActivityContext context)
    {
        var (path, content, used) = (file.Get(context), text.Get(context), Encoding(encoding, context));
        if (string.IsNullOrWhiteSpace(path) == content is null) throw new ArgumentException("Set either FilePath or Text.");
        return limit => content is not null ? new CharSource(content, limit) : new CharSource(path!, used, limit);
    }

    internal static Encoding Encoding(InArgument<string> argument, ActivityContext context)
    {
        var name = argument.Get(context)?.Trim();
        if (string.IsNullOrEmpty(name) || name.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) return new UTF8Encoding(false, throwOnInvalidBytes: true);
        try
        {
            // The provider knows Windows code pages. It returns null for the encodings that .NET has itself.
            var found = CodePagesEncodingProvider.Instance.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                ?? System.Text.Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            // The Unicode encodings of .NET write a byte order mark by default.
            return found.CodePage switch
            {
                65001 => new UTF8Encoding(false, throwOnInvalidBytes: true),
                1200 or 1201 => new UnicodeEncoding(found.CodePage == 1201, byteOrderMark: false, throwOnInvalidBytes: true),
                12000 or 12001 => new UTF32Encoding(found.CodePage == 12001, byteOrderMark: false, throwOnInvalidCharacters: true),
                _ => found
            };
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            throw new ArgumentException($"The encoding '{name}' is not known. Use a name such as iso-8859-1 or windows-1252.", "Encoding");
        }
    }

    /// <summary>A value of 0001-01-01 is an unset variable.</summary>
    internal static DateTime Time(InArgument<DateTime> argument, ActivityContext context) =>
        argument.Get(context) is var time && time == default ? DateTime.Now : time;

    internal static string? Optional(InArgument<string> argument, ActivityContext context) =>
        argument.Get(context) is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    internal static T Defined<T>(T value, string name) where T : struct, Enum =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(name);

    /// <summary>Writes the document as text and to the file, if there is one.</summary>
    internal static string Write(EdiDocument document, string? path, Encoding encoding, CancellationToken cancellation)
    {
        var text = document.ToText(path is null ? null : encoding, cancellation);
        if (path is not null)
            ReplacedFile.Write(path, FilePrefix, file =>
            {
                using var writer = new StreamWriter(file, encoding, leaveOpen: true);
                writer.Write(text);
                return true;
            }, cancellation);
        return text;
    }
}
