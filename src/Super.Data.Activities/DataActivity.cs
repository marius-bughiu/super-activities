using System.Activities;
using System.Globalization;

namespace Super.Data.Activities;

/// <summary>Base of the activities that work on whole files. The work runs outside the workflow thread and stops when the workflow is canceled.</summary>
public abstract class DataActivity : AsyncCodeActivity
{
    private protected DataActivity() { }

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

/// <summary>Checks and descriptions that several activities share.</summary>
internal static class Input
{
    internal const string ColumnsDescription = "Names of the columns to read, in the order of the result. Empty reads all columns. Fewer columns are faster.";
    internal const string TextColumnsDescription = "Names of columns to return as exact text, for example a decimal with more than 28 digits or a time in nanoseconds.";
    internal const string MaxRowsDescription = "Largest number of rows to load. Defaults to 1000000. A larger file fails instead of returning a part. A table is also limited to 100000000 values and 1 GiB of text and binary data. Use For Each Data Batch for more.";
    internal const string ColumnTypesDescription = "Types for some columns, such as decimal(18,2) or timestamp(us), by column name. Other columns get the type that keeps their values.";
    internal const string DelimiterDescription = "Character between the fields. Defaults to a comma. Use \\t for a tab.";

    internal static string Path(InArgument<string> argument, ActivityContext context, string name)
    {
        var path = argument.Get(context);
        return string.IsNullOrWhiteSpace(path) ? throw new ArgumentException($"{name} is empty.", name) : path;
    }

    internal static int Positive(InArgument<int> argument, ActivityContext context, string name, int largest = int.MaxValue)
    {
        int value = argument.Get(context);
        return value > 0 && value <= largest ? value : throw new ArgumentOutOfRangeException(name, $"{name} must be between 1 and {largest}.");
    }

    internal static char Delimiter(InArgument<string> argument, ActivityContext context, string name) => argument.Get(context) switch
    {
        null or "" => ',',
        "\\t" => '\t',
        { Length: 1 } text when text[0] is not ('"' or '\r' or '\n') => text[0],
        _ => throw new ArgumentException($"{name} must be one character other than a quote or a line break.", name)
    };

    internal static T Defined<T>(T value, string name) where T : struct, Enum =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(name);

    internal static CultureInfo? Culture(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try { return CultureInfo.GetCultureInfo(name.Trim(), predefinedOnly: true); }
        catch (CultureNotFoundException) { throw new ArgumentException($"The culture '{name}' is not known. Use a name such as de-DE."); }
    }

    /// <summary>Returns the work that reads the YAML text from one of the two inputs.</summary>
    internal static Func<string> Yaml(InArgument<string> file, InArgument<string> text, ActivityContext context)
    {
        var (path, content) = (file.Get(context), text.Get(context));
        if (string.IsNullOrWhiteSpace(path) == content is null) throw new ArgumentException("Set either FilePath or Text.");
        return () => content ?? YamlText.ReadFile(path!);
    }

    /// <summary>Copies names, so that the workflow can change its list while the file is read.</summary>
    internal static string[] Names(InArgument<IEnumerable<string>> argument, ActivityContext context) => argument.Get(context)?.ToArray() ?? [];
}
