using System.Globalization;
using System.Text;

namespace Super.Edi.Activities;

/// <summary>Writes every transaction, group or interchange as its own interchange while it reads the input.</summary>
internal sealed class Splitter : EnvelopeHandler, IDisposable
{
    private readonly EdiSplitLevel _by;
    private readonly Func<int, TextWriter> _create;
    private readonly Encoding? _encoding;
    private readonly Action<TextWriter> _finish;
    private Segment? _interchange, _group;
    private Delimiters _delimiters = Delimiters.X12;
    private TextWriter? _target;
    private SegmentWriter? _writer;
    private int _groups, _transactions, _segments;
    private bool _hasGroup;

    internal Splitter(EdiFormat format, Issues issues, EdiSplitLevel by, Func<int, TextWriter> create, Action<TextWriter> finish, Encoding? encoding)
        : base(format, issues) => (_by, _create, _finish, _encoding) = (by, create, finish, encoding);

    internal int Parts { get; private set; }

    protected override void OnOpen(int level, Segment header)
    {
        // Every part repeats the headers, so a long one could turn a small file into a very large folder.
        if (level < Level.Transaction && header.Elements.Sum(one => one.Repetitions.Sum(part => part.Sum(value => value.Length + 1))) > Limits.HeaderCharacters)
            throw EdiError.At(header.Number, header.Id, 0, $"The header is longer than {Limits.HeaderCharacters} characters.");
        if (level == Level.Interchange)
        {
            (_interchange, _group, _delimiters) = (header, null, Delimiters with { EndsWithLineBreak = Delimiters.LineBreak.Length > 0 });
            if (_by == EdiSplitLevel.Interchange) Start();
        }
        else if (level == Level.Group)
        {
            _group = header;
            if (_by == EdiSplitLevel.Interchange) WriteGroup(header);
            // Segments between the ISA and the first group are a part of their own.
            else End();
            if (_by == EdiSplitLevel.Group)
            {
                Start();
                WriteGroup(header);
            }
        }
        else
        {
            // EDIFACT messages without a group stay together when the file is split by groups.
            if (_by == EdiSplitLevel.Transaction || _writer is null)
            {
                Start();
                if (_group is { } group) WriteGroup(group);
            }
            _transactions++;
            _segments = 1;
            _writer!.Write(header);
        }
    }

    protected override void OnBody(Segment segment, bool inTransaction)
    {
        if (_writer is null) Start();
        if (inTransaction) _segments++;
        _writer!.Write(segment);
    }

    protected override void OnClose(int level, Segment? trailer, Scope scope)
    {
        if (level == Level.Transaction)
        {
            _writer!.Write(EdiDocument.Trailer(Level.Of(Format)[2], scope.Header, _segments + 1, trailer));
            if (_by == EdiSplitLevel.Transaction)
            {
                CloseGroup(null);
                End();
            }
        }
        else if (level == Level.Group)
        {
            CloseGroup(trailer);
            _group = null;
            if (_by == EdiSplitLevel.Group) End();
        }
        else End(trailer);
    }

    private void Start()
    {
        if (++Parts > Limits.Parts) throw new InvalidDataException($"The input has more than {Limits.Parts} parts.");
        _target = _create(Parts);
        _writer = new SegmentWriter(_target, Format, _encoding);
        (_groups, _transactions, _hasGroup) = (0, 0, false);
        _writer.Start(_interchange!, _delimiters);
    }

    private void WriteGroup(Segment header)
    {
        _writer!.Write(header);
        _groups++;
        (_transactions, _hasGroup) = (0, true);
    }

    private void CloseGroup(Segment? trailer)
    {
        if (!_hasGroup || _writer is null) return;
        _writer.Write(EdiDocument.Trailer(Level.Of(Format)[1], _group!, _transactions, trailer));
        _hasGroup = false;
    }

    private void End(Segment? trailer = null)
    {
        if (_writer is null) return;
        _writer.Write(EdiDocument.Trailer(Level.Of(Format)[0], _interchange!, _groups > 0 ? _groups : _transactions, trailer), last: true);
        _finish(_target!);
        (_writer, _target) = (null, null);
    }

    public void Dispose() => _target?.Dispose();

    /// <summary>Writes the parts to new files. If the work fails, the files that it wrote are deleted.</summary>
    internal static string[] ToFiles(SegmentReader reader, Issues issues, EdiSplitLevel by, string folder, string name, string extension, Encoding encoding, Action check)
    {
        var files = new List<string>();
        Directory.CreateDirectory(folder);
        try
        {
            using var splitter = new Splitter(reader.Format, issues, by, part =>
            {
                var path = Path.Combine(folder, $"{name}-{part.ToString("D6", CultureInfo.InvariantCulture)}{extension}");
                // An existing file is an error, because it can be a part of another run.
                var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                files.Add(path);
                return new StreamWriter(file, encoding);
            }, target => target.Dispose(), encoding);
            splitter.Read(reader);
            check();
            return files.ToArray();
        }
        catch
        {
            foreach (var file in files) File.Delete(file);
            throw;
        }
    }

    internal static string[] ToTexts(SegmentReader reader, Issues issues, EdiSplitLevel by)
    {
        var parts = new List<string>();
        long total = 0;
        using var splitter = new Splitter(reader.Format, issues, by, _ => new StringWriter(CultureInfo.InvariantCulture), target =>
        {
            var text = target.ToString()!;
            // Every part repeats the headers, so the parts together are larger than the input.
            if ((total += text.Length) > Limits.Characters)
                throw new InvalidDataException($"The parts are larger than {Limits.Characters} characters. Set OutputFolder to write files.");
            parts.Add(text);
        }, null);
        splitter.Read(reader);
        return parts.ToArray();
    }
}
