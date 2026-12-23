using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Super.Extensions;

namespace Super.Config.Activities;

// Reads only the data columns of a REFramework workbook. No Excel host, formulas,
// style-based conversions, external lookups or filesystem extraction.
internal static class WorkbookLayer
{
    private const int ArchiveLimit = 2 * 1024 * 1024;
    private const int ExpandedLimit = 8 * 1024 * 1024;
    private const int CellLimit = 32767;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    internal static Dictionary<string, string> Read(Stream input)
    {
        try
        {
            // ZipArchive otherwise copies a non-seekable input without a size bound.
            using var copy = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (copy.Length + read > ArchiveLimit) throw new InvalidDataException();
                copy.Write(buffer, 0, read);
            }
            copy.Position = 0;
            using var zip = new ZipArchive(copy, ZipArchiveMode.Read);
            return new Workbook().Import(zip);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // XML, ZIP and stream errors can contain literal settings or private paths.
            throw new FormatException("Invalid or unsupported configuration workbook.");
        }
    }

    private sealed class Workbook
    {
        private readonly Dictionary<string, ZipArchiveEntry> _parts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
        private string[] _strings = [];
        private int _textBudget = 1024 * 1024;
        private int _cellBudget = ExpandedLimit;
        private int _xmlBudget = 250_000;

        internal Dictionary<string, string> Import(ZipArchive zip)
        {
            if (zip.Entries.Count > 256) throw new InvalidDataException();
            long remaining = ExpandedLimit;
            foreach (var part in zip.Entries)
            {
                string path = part.FullName;
                if (part.Length > remaining || path.Length > 512 || path.Contains('\\') || path.Contains(':') ||
                    path.TrimEnd('/').Split('/').Any(s => s is "" or "." or "..")) throw new InvalidDataException();
                remaining -= part.Length;
                _parts.Add(path, part);
            }

            var worksheets = Relationships(out string? strings);
            if (strings != null) _strings = Xml(strings, Sheet + "sst").Elements(Sheet + "si").Select(Text).ToArray();
            var workbook = Xml("xl/workbook.xml", Sheet + "workbook");
            if (workbook.Element(Sheet + "externalReferences") != null) throw new InvalidDataException();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sheet in workbook.Elements(Sheet + "sheets").Single().Elements(Sheet + "sheet"))
            {
                string name = Required(sheet, "name").Trim();
                if (!names.Add(name)) throw new InvalidDataException();
                bool assets = name.Equals("Assets", StringComparison.OrdinalIgnoreCase);
                if (!assets && !name.Equals("Settings", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("Constants", StringComparison.OrdinalIgnoreCase)) continue;
                string path = worksheets[Required(sheet, Office + "id")];
                if (!used.Add(path)) throw new InvalidDataException();
                ReadSheet(Xml(path, Sheet + "worksheet"), assets);
            }
            if (used.Count == 0) throw new InvalidDataException();
            return _values;
        }

        private Dictionary<string, string> Relationships(out string? strings)
        {
            strings = null;
            var sheets = new Dictionary<string, string>(StringComparer.Ordinal);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in _parts.Keys.Where(p => p.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var link in Xml(path, Package + "Relationships").Elements())
                {
                    string target = Required(link, "Target");
                    if (link.Name != Package + "Relationship" || (string?)link.Attribute("TargetMode") is not (null or "Internal") ||
                        target.Contains(':') || target.Contains('\\') || target.StartsWith("//", StringComparison.Ordinal))
                        throw new InvalidDataException();
                    if (!path.Equals("xl/_rels/workbook.xml.rels", StringComparison.OrdinalIgnoreCase)) continue;
                    string id = Required(link, "Id");
                    if (!ids.Add(id)) throw new InvalidDataException();
                    string type = Required(link, "Type");
                    string part = target.StartsWith('/') ? target[1..] : "xl/" + target;
                    if (type == Office.NamespaceName + "/worksheet") sheets.Add(id, part);
                    else if (type == Office.NamespaceName + "/sharedStrings")
                    {
                        if (strings != null) throw new InvalidDataException();
                        strings = part;
                    }
                }
            }
            return sheets;
        }

        private XElement Xml(string path, XName expected)
        {
            var entry = _parts[path];
            var bytes = new byte[(int)entry.Length];
            using var stream = entry.Open();
            for (int offset = 0; offset < bytes.Length;)
            {
                int n = stream.Read(bytes, offset, bytes.Length - offset);
                if (n == 0) throw new InvalidDataException();
                offset += n;
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException();

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = ExpandedLimit
            };
            // Reject pathological structure before allocating a tree from these same bytes.
            using var input = new MemoryStream(bytes);
            using (var check = XmlReader.Create(input, settings))
                while (check.Read())
                    if (check.Depth > 32 || (_xmlBudget -= 1 + check.AttributeCount) < 0)
                        throw new InvalidDataException();
            input.Position = 0;
            using var reader = XmlReader.Create(input, settings);
            var root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            return root.Name == expected ? root : throw new InvalidDataException();
        }

        private void ReadSheet(XElement worksheet, bool assets)
        {
            // A cached result may be stale. Merges obscure which cell owns a value.
            if (worksheet.Descendants(Sheet + "f").Any() || worksheet.Descendants(Sheet + "mergeCell").Any())
                throw new InvalidDataException();
            int previous = 0, rows = 0, name = 0, value = 0;
            foreach (var row in worksheet.Elements(Sheet + "sheetData").Single().Elements())
            {
                int number = row.Attribute("r") is { } r ? Index(r.Value) : previous + 1;
                if (row.Name != Sheet + "row" || ++rows > 16384 || number <= previous || number > 1048576)
                    throw new InvalidDataException();
                previous = number;
                var cells = new Dictionary<int, string>();
                int column = 0;
                foreach (var cell in row.Elements())
                {
                    int next = cell.Attribute("r") is { } address ? Column(address.Value, number) : column + 1;
                    if (cell.Name != Sheet + "c" || next <= column || next > 16384) throw new InvalidDataException();
                    column = next;
                    string text = Cell(cell);
                    // A tiny index can reuse a large shared string many times.
                    if ((_cellBudget -= text.Length) < 0) throw new InvalidDataException();
                    if (text.Length != 0) cells.Add(column, text);
                }
                // Excel can emit thousands of formatted, empty rows in Config.xlsx.
                if (cells.Values.All(string.IsNullOrWhiteSpace)) continue;
                if (name == 0)
                {
                    var header = cells.ToDictionary(c => c.Value.Trim(), c => c.Key, StringComparer.OrdinalIgnoreCase);
                    name = header["Name"];
                    value = header.GetValueOrDefault("Value");
                    if (header.TryGetValue("Asset", out int asset))
                    {
                        if (!assets || value != 0) throw new InvalidDataException();
                        value = asset;
                    }
                    if (value == 0) throw new InvalidDataException();
                    continue;
                }
                string key = cells[name].Trim();
                string textValue = cells.GetValueOrDefault(value, "");
                if (!MachineConfiguration.ValidKey(key) || !_keys.Add(key) || _keys.Count > 4096)
                    throw new InvalidDataException();
                if (assets)
                {
                    string asset = textValue.Trim();
                    if (asset.Length == 0 || asset.Any(char.IsControl) ||
                        asset.StartsWith("asset:", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                    textValue = "asset:" + asset;
                }
                if ((_textBudget -= key.Length + textValue.Length) < 0) throw new InvalidDataException();
                _values.Add(key, textValue);
            }
            if (name == 0) throw new InvalidDataException();
        }

        private string Cell(XElement cell)
        {
            string? type = (string?)cell.Attribute("t");
            var raw = cell.Elements(Sheet + "v").SingleOrDefault();
            var inline = cell.Elements(Sheet + "is").SingleOrDefault();
            if (inline != null) return type == "inlineStr" && raw == null ? Text(inline) : throw new InvalidDataException();
            if (raw == null && type is null or "n" or "s" or "inlineStr" or "str") return "";
            if (raw == null || raw.HasElements || raw.Value.Length > CellLimit) throw new InvalidDataException();
            string value = raw.Value;
            return type switch
            {
                "s" => _strings[Index(value)],
                "str" => Decode(value),
                "b" when value is "1" or "true" => "true",
                "b" when value is "0" or "false" => "false",
                null or "n" when value.Length == 0 || (double.TryParse(value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) => value,
                _ => throw new InvalidDataException()
            };
        }
    }

    private static string Text(XElement item)
    {
        // Rich text uses runs. Phonetic annotations are not part of the cell text.
        var plain = item.Elements(Sheet + "t").SingleOrDefault();
        var runs = item.Elements(Sheet + "r");
        if (plain?.HasElements == true || (plain != null && runs.Any())) throw new InvalidDataException();
        if (plain != null) return plain.Value.Length <= CellLimit ? Decode(plain.Value) : throw new InvalidDataException();

        // Each run has its own ST_Xstring. Concatenation must not create new escapes.
        var result = new StringBuilder();
        int remaining = CellLimit;
        foreach (var run in runs)
        {
            var text = run.Elements(Sheet + "t").Single();
            if (text.HasElements || (remaining -= text.Value.Length) < 0) throw new InvalidDataException();
            result.Append(Decode(text.Value));
        }
        return result.ToString();
    }

    private static string Decode(string text)
    {
        // Scan only the original XML text. Excel writes a literal _x0041_ as
        // _x005F_x0041_, so the decoded underscore must never start another escape.
        StringBuilder? result = null;
        int start = 0;
        for (int i = 0; i <= text.Length - 7; i++)
        {
            if (text[i] != '_' || text[i + 1] != 'x' || text[i + 6] != '_' ||
                !ushort.TryParse(text.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out var code)) continue;
            if (code == 0) throw new InvalidDataException();
            result ??= new StringBuilder(text.Length);
            result.Append(text, start, i - start).Append((char)code);
            i += 6;
            start = i + 1;
        }
        if (result == null) return text;
        string value = result.Append(text, start, text.Length - start).ToString();
        Utf8.GetByteCount(value); // Reject unmatched UTF-16 surrogate escapes.
        return value;
    }

    private static int Column(string address, int row)
    {
        int i = 0, column = 0;
        while (i < address.Length && address[i] is >= 'A' and <= 'Z')
        {
            if (i == 3) throw new InvalidDataException();
            column = column * 26 + address[i++] - 'A' + 1;
        }
        return Index(address[i..]) == row ? column : throw new InvalidDataException();
    }

    private static int Index(string value) => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static string Required(XElement item, XName name) =>
        (string?)item.Attribute(name) is { Length: > 0 } text ? text : throw new InvalidDataException();
}
