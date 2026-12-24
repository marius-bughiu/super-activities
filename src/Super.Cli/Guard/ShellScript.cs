using System.Text;

namespace Super.Cli.Guard;

/// <summary>A command line that this tool cannot read with certainty.</summary>
internal sealed class UnreadableCommandException(string reason) : Exception(reason);

/// <summary>
/// One simple command. A word holds <see cref="ShellScript.Hole"/> where the shell inserts text at run time.
/// </summary>
internal sealed class ShellCommand
{
    private StringBuilder? _input;
    private string? _text;

    internal List<string> Words { get; } = [];
    internal List<string> Assignments { get; } = [];
    /// <summary>Text of a here-document or here-string.</summary>
    internal string? Input => _text ??= _input?.ToString();
    /// <summary>Reads or writes a file or a stream.</summary>
    internal bool Redirected { get; set; }
    /// <summary>A PowerShell value, such as $items or 'text'. It starts no program.</summary>
    internal bool Expression { get; set; }
    /// <summary>An if or while of PowerShell. It checks the value in its brackets and does nothing else with it.</summary>
    internal bool Condition { get; set; }
    /// <summary>A value in PowerShell calls a method, which can do anything with its arguments.</summary>
    internal bool Invokes { get; set; }
    /// <summary>The output becomes the value of a variable, on its own or as part of a group.</summary>
    internal bool Assigned
    {
        get
        {
            var stage = Stage;
            while (stage is { Pipeline.Assigned: false }) stage = stage.Outer;
            return stage != null;
        }
    }
    /// <summary>Where the command stands in its pipeline and in the pipelines of the groups around it.</summary>
    internal PipeStage Stage { get; set; } = null!;
    /// <summary>
    /// The variables whose value the shell inserts, for Bash only. "@" stands for the arguments of the shell and "!" for any
    /// variable, as in ${!NAME}.
    /// </summary>
    internal HashSet<string> Variables { get; } = new(StringComparer.Ordinal);
    /// <summary>The command that receives the output through a substitution.</summary>
    internal ShellCommand? User { get; set; }
    /// <summary>Set by <see cref="UipCalls"/>: the command only reads its input as data.</summary>
    internal bool Reads { get; set; }
    /// <summary>Set by <see cref="UipCalls"/>: the output can repeat an argument.</summary>
    internal bool Repeats { get; set; }
    /// <summary>Set by <see cref="UipCalls"/>: the variables that get the input or the arguments, such as the names behind read.</summary>
    internal IReadOnlyList<string> Fills { get; set; } = [];
    /// <summary>Set by <see cref="UipCalls"/>: the command can print text that names uip.</summary>
    internal bool Prints { get; set; }

    internal bool IsEmpty => Words.Count == 0 && Assignments.Count == 0 && _input == null && !Redirected;

    internal void AddInput(string text)
    {
        (_input ??= new()).Append(text);
        _text = null;
    }
}

/// <summary>The commands that pipes connect. UipCalls notes the last one that can do anything with its input.</summary>
internal sealed class Pipeline
{
    internal int LastUnknown { get; set; } = -1;
    /// <summary>The commands that keep their input in a variable, with their position.</summary>
    internal List<(int Index, ShellCommand Command)> Keepers { get; } = [];
    /// <summary>A variable keeps the output.</summary>
    internal bool Assigned { get; set; }
}

/// <summary>A position in a pipeline. Outer is the position of the group that holds it.</summary>
internal sealed record PipeStage(PipeStage? Outer, Pipeline Pipeline, int Index);

/// <summary>
/// Reads the commands of one shell line, also those inside substitutions. Every construct that a reader
/// does not know ends in <see cref="UnreadableCommandException"/>, because a guess could hide a command.
/// </summary>
internal abstract class ShellScript(string text, int depth)
{
    internal const char Hole = '\0';
    private const int MaxDepth = 16;

    // Groups that a word opened in the current list.
    private int _groups;

    protected string Source { get; } = text;
    protected int Position { get; set; }
    protected List<ShellCommand> Commands { get; private init; } = [];
    protected PipeStage Stage { get; set; } = new(null, new(), 0);
    /// <summary>The command that the reader works on.</summary>
    protected ShellCommand Reading { get; set; } = new();
    /// <summary>Error messages go to a file. It can be /dev/stdout, also under another name.</summary>
    protected bool Errors { get; set; }

    // errors: Whether error messages go to a file.
    internal static List<ShellCommand> Read(string text, bool powerShell, out bool errors, int depth = 0)
    {
        if (depth > MaxDepth) throw new UnreadableCommandException("it nests too many commands");
        ShellScript script = powerShell ? new PowerShellScript(text, depth) : new BashScript(text, depth);
        script.ReadList(null);
        errors = script.Errors;
        return script.Commands;
    }

    /// <summary>Read commands up to the closing character, or to the end of the text.</summary>
    protected abstract void ReadList(char? close);

    protected char Current => Peek(0);
    protected char Peek(int offset) => Position + offset < Source.Length ? Source[Position + offset] : '\uffff';
    protected bool AtEnd => Position >= Source.Length;
    protected bool At(string value) => string.CompareOrdinal(Source, Position, value, 0, value.Length) == 0;

    /// <summary>Read a substitution in place. Its commands join this script and the current command gets their output.</summary>
    protected void ReadNested(char close)
    {
        int first = Commands.Count;
        ReadList(close, null);
        SetUser(first);
    }

    /// <summary>Read a group in place. Its commands share the input and output of the group.</summary>
    protected void ReadGroup(char close) => ReadList(close, Stage);

    private void ReadList(char close, PipeStage? outer)
    {
        var (stage, reading, level, groups) = (Stage, Reading, depth, _groups);
        Enter();
        Stage = new(outer, new(), 0);
        _groups = 0;
        ReadList(close);
        (Stage, Reading, depth, _groups) = (stage, reading, level, groups);
    }

    private void SetUser(int first)
    {
        for (int i = first; i < Commands.Count; i++) Commands[i].User ??= Reading;
    }

    protected void Add(ShellCommand command)
    {
        command.Stage = Stage;
        Commands.Add(command);
    }

    protected void NextPipeline() => Stage = new(Stage.Outer, new(), 0);
    protected void NextStage() => Stage = Stage with { Index = Stage.Index + 1 };

    /// <summary>Start a group that a word opens, such as { or while.</summary>
    protected void OpenGroup()
    {
        Enter();
        _groups++;
        Stage = new(Stage, new(), 0);
    }

    protected void CloseGroup()
    {
        // It cannot end the bracket around it. The line would nest deeper than the count says.
        if (_groups == 0) return;
        _groups--;
        Stage = Stage.Outer!;
        Leave();
    }

    /// <summary>Count each nested construct. A stack overflow would end the process without an answer.</summary>
    protected void Enter()
    {
        if (++depth > MaxDepth) throw new UnreadableCommandException("it nests too many commands");
    }

    protected void Leave() => depth--;

    protected void ReadText(string nested, bool powerShell)
    {
        int first = Commands.Count;
        Commands.AddRange(Read(nested, powerShell, out bool errors, depth + 1));
        Errors |= errors;
        SetUser(first);
    }

    protected int Find(char value)
    {
        int end = Source.IndexOf(value, Position);
        return end >= 0 ? end : throw new UnreadableCommandException("a quote or bracket is not closed");
    }

    protected void SkipLine()
    {
        while (!AtEnd && Current != '\n') Position++;
    }

    protected static bool IsName(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
