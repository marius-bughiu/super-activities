using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Super.Banking.Activities;

/// <summary>Opens a file from a bank. Errors name the format and the position, but never a value of the file.</summary>
internal static class BankFile
{
    /// <summary>Largest file. A larger one would need several gigabytes as tables.</summary>
    internal const int MaxBytes = 128 << 20;
    /// <summary>Rows of all tables of one file.</summary>
    internal const int MaxRows = 1_000_000;

    internal static FileStream Open(string path)
    {
        var file = File.OpenRead(path);
        if (file.Length <= MaxBytes) return file;
        file.Dispose();
        throw new InvalidDataException($"The file is larger than {MaxBytes >> 20} MiB.");
    }

    internal static InvalidDataException Fail(string format, int line, string problem) => new($"{format}, line {line}: {problem}");

    /// <summary>True if the first character after spaces starts an XML document. Also works for UTF-16.</summary>
    internal static bool IsXml(Stream file)
    {
        var start = new byte[64];
        int count = file.Read(start);
        file.Position = 0;
        foreach (var one in start.AsSpan(0, count))
            if (one is not (0xEF or 0xBB or 0xBF or 0xFE or 0xFF or 0 or (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')) return one == '<';
        return false;
    }

    /// <summary>Reads all lines. Bytes that do not match the encoding are an error.</summary>
    internal static List<string> Lines(Stream file, string? encoding, CancellationToken cancellation)
    {
        Encoding chosen;
        if (string.IsNullOrWhiteSpace(encoding)) chosen = new UTF8Encoding(false, throwOnInvalidBytes: true);
        else
        {
            try
            {
                chosen = CodePagesEncodingProvider.Instance.GetEncoding(encoding.Trim(), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) ??
                    Encoding.GetEncoding(encoding.Trim(), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            }
            catch (ArgumentException) { throw new ArgumentException("The encoding is not known. Use a name such as iso-8859-1 or windows-1252.", nameof(encoding)); }
        }
        var bytes = new byte[file.Length];
        int size = 0;
        for (int count; size < bytes.Length && (count = file.Read(bytes, size, bytes.Length - size)) > 0;) size += count;
        int start = chosen is UTF8Encoding && bytes.AsSpan(0, size).StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
        string text;
        try { text = chosen.GetString(bytes, start, size - start); }
        catch (DecoderFallbackException) { throw new InvalidDataException("The file does not match its encoding. Set Encoding, for example to iso-8859-1."); }
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if ((lines.Count & 0xFFF) == 0) cancellation.ThrowIfCancellationRequested();
            lines.Add(line);
        }
        return lines;
    }
}

/// <summary>Reads an ISO 20022 message part by part. It loads no DTD, no entity and nothing from another place.</summary>
internal sealed class IsoReader : IDisposable
{
    private const int MaxDepth = 100;
    private readonly XmlReader _reader;

    /// <summary>Checks the root element and its namespace. The versions are the ones whose fields this package knows.</summary>
    internal IsoReader(Stream file, string messages, int firstVersion, int lastVersion)
    {
        _reader = XmlReader.Create(file, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = BankFile.MaxBytes,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true
        });
        Guard(_reader.MoveToContent);
        var match = Regex.Match(_reader.NamespaceURI, @"\Aurn:iso:std:iso:20022:tech:xsd:(([a-z]{4}\.[0-9]{3})\.001\.([0-9]{2}))\z");
        if (_reader.LocalName != "Document" || !match.Success)
            throw BankFile.Fail("XML", Line, "The root element must be the Document of an ISO 20022 message.");
        Name = match.Groups[2].Value;
        Format = match.Groups[1].Value;
        Version = int.Parse(match.Groups[3].Value);
        if (!messages.Split(' ').Contains(Name)) throw BankFile.Fail("XML", Line, $"The file is a {Name} message. This activity reads {messages.Replace(" ", ", ")}.");
        if (Version < firstVersion || Version > lastVersion)
            throw BankFile.Fail("XML", Line, $"The version {Format} is not supported. Use {firstVersion:00} to {lastVersion:00}.");
        Namespace = _reader.NamespaceURI;
        Enter();
    }

    internal string Name { get; }
    internal string Format { get; }
    internal int Version { get; }
    internal XNamespace Namespace { get; }
    internal int Line => ((IXmlLineInfo)_reader).LineNumber;

    /// <summary>Name of the element at the current position, or null at the end of its parent.</summary>
    internal string? Element
    {
        get
        {
            if (_reader.NodeType == XmlNodeType.EndElement || _reader.EOF) return null;
            if (_reader.NodeType != XmlNodeType.Element) throw BankFile.Fail(Format, Line, "There is text where an element must be.");
            if (_reader.NamespaceURI != Namespace.NamespaceName) throw BankFile.Fail(Format, Line, "An element has another namespace than the message.");
            return _reader.LocalName;
        }
    }

    /// <summary>Moves to the first child of the current element.</summary>
    internal void Enter()
    {
        if (_reader.IsEmptyElement) throw BankFile.Fail(Format, Line, $"The element {_reader.LocalName} is empty.");
        Guard(_reader.Read);
    }

    /// <summary>Moves behind the end of the current parent.</summary>
    internal void Leave() => Guard(_reader.Read);

    /// <summary>Checks that nothing but the end of the document follows.</summary>
    internal void End()
    {
        if (Element is not null) throw BankFile.Fail(Format, Line, "The document has a second message.");
        Leave();
        while (!Guard(() => _reader.EOF)) Guard(_reader.Read);
    }

    /// <summary>Reads the current element with everything in it and moves behind it.</summary>
    internal IsoNode Take()
    {
        _ = Element;
        int line = Line;
        var root = Guard(Build);
        Guard(_reader.Read);
        return new(root, line, Format);
    }

    // XNode.ReadFrom needs minutes for an element that is nested 200000 times. A message needs about 15 levels.
    private XElement Build()
    {
        var root = Start();
        for (XElement? current = _reader.IsEmptyElement ? null : root; current is not null && _reader.Read();)
        {
            switch (_reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (_reader.Depth > MaxDepth) throw BankFile.Fail(Format, Line, $"The elements are nested more than {MaxDepth} times.");
                    var child = Start();
                    current.Add(child);
                    if (!_reader.IsEmptyElement) current = child;
                    break;
                case XmlNodeType.EndElement:
                    current = current == root ? null : current.Parent;
                    break;
                default:
                    current.Add(new XText(_reader.Value));
                    break;
            }
        }
        return root;
    }

    // The currency is the only attribute that matters.
    private XElement Start() => new(XName.Get(_reader.LocalName, _reader.NamespaceURI), _reader.GetAttribute("Ccy") is { } currency ? new XAttribute("Ccy", currency) : null);

    // The message of an XmlException can contain text of the file.
    private T Guard<T>(Func<T> read)
    {
        try { return read(); }
        catch (XmlException error)
        {
            throw BankFile.Fail(Format ?? "XML", error.LineNumber, $"The XML is not valid at position {error.LinePosition}, or it has a document type definition.");
        }
    }

    public void Dispose() => _reader.Dispose();
}

/// <summary>One part of a message. A field that appears twice where one is expected is an error.</summary>
internal readonly record struct IsoNode(XElement Element, int Line, string Format)
{
    internal IEnumerable<IsoNode> All(string name)
    {
        var (line, format) = (Line, Format);
        return Element.Elements(Element.Name.Namespace + name).Select(one => new IsoNode(one, line, format));
    }

    /// <summary>The only element at a path such as Acct/Id/IBAN, or null.</summary>
    internal IsoNode? Get(string path)
    {
        var current = this;
        foreach (var name in path.Split('/'))
        {
            XElement? found = null;
            foreach (var one in current.Element.Elements(Element.Name.Namespace + name))
                found = found is null ? one : throw Fail($"{path} appears twice.");
            if (found is null) return null;
            current = current with { Element = found };
        }
        return current;
    }

    internal string? Text(string path) => Get(path)?.Value;

    /// <summary>The text of an element without children, or null if it is empty.</summary>
    internal string? Value
    {
        get
        {
            if (Element.HasElements) throw Fail($"{Element.Name.LocalName} has elements where a text must be.");
            return Element.Value.Trim() is { Length: > 0 } text ? text : null;
        }
    }

    internal string Required(string path) => Text(path) ?? throw Fail($"{path} is missing.");

    /// <summary>The first path that has a value. Versions of a message use different names for the same field.</summary>
    internal string? First(params string[] paths)
    {
        foreach (var path in paths)
            if (Text(path) is { } text) return text;
        return null;
    }

    internal (decimal Value, string Currency) Amount(string path)
    {
        var node = Get(path) ?? throw Fail($"{path} is missing.");
        var currency = (string?)node.Element.Attribute("Ccy") ?? throw Fail($"{path} has no currency.");
        return (Money.Parse(node.Value, '.', currency) ?? throw Fail($"{path} is not an amount of its currency."), currency);
    }

    /// <summary>1 for a credit and -1 for a debit.</summary>
    internal int Sign(string path) => Required(path) switch
    {
        "CRDT" => 1,
        "DBIT" => -1,
        _ => throw Fail($"{path} must be CRDT or DBIT.")
    };

    /// <summary>Date of an element that has a date or a date with a time. The day is the one that the bank wrote.</summary>
    internal DateTime? Date(string path)
    {
        if (Get(path) is not { } node) return null;
        var text = node.Element.HasElements ? node.First("Dt", "DtTm") : node.Value;
        return text is null ? null : Dates.Iso(text) ?? throw Fail($"{path} is not a date.");
    }

    internal bool Flag(string path) => Text(path) switch
    {
        null or "false" or "0" => false,
        "true" or "1" => true,
        _ => throw Fail($"{path} must be true or false.")
    };

    internal InvalidDataException Fail(string problem) => BankFile.Fail(Format, Line, $"In the element that starts here: {problem}");
}
