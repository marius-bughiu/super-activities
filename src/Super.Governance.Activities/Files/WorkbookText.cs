using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Super.Governance.Activities;

// Lists the text in an Excel workbook without Excel. Load Configuration rejects formulas and
// merged cells. This reader keeps going, because an unusual workbook can still hold a password.
// In a REFramework table the Name column names the text in the Value column. Programs choose
// their own prefixes and Excel has a second set of namespaces, so elements match by local name.
internal static class WorkbookText
{
    private const int MaxParts = 256;
    private const int MaxExpanded = 8 * 1024 * 1024;
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string StrictOffice = "http://purl.oclc.org/ooxml/officeDocument/relationships";

    internal static List<FileEntry> Read(Stream input)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxParts)
            throw new InvalidDataException();
        int remaining = MaxExpanded;
        // A workbook with a missing part counts as unreadable. Without that part it would look clean.
        XmlReader Open(string path) => Load(zip.Entries.FirstOrDefault(entry =>
            entry.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException(), ref remaining);

        string? sharedStrings = zip.GetEntry("xl/sharedStrings.xml")?.FullName;
        var parts = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var reader = Open("xl/_rels/workbook.xml.rels"))
            while (MoveTo(reader, "Relationship"))
            {
                string target = reader.GetAttribute("Target") ?? "";
                target = target.StartsWith('/') ? target[1..] : "xl/" + target;
                parts[reader.GetAttribute("Id") ?? ""] = target;
                if (reader.GetAttribute("Type")?.EndsWith("/sharedStrings", StringComparison.Ordinal) == true)
                    sharedStrings = target;
            }

        var strings = new List<string>();
        if (sharedStrings is not null)
            using (var reader = Open(sharedStrings))
                while (MoveTo(reader, "si"))
                    using (var item = reader.ReadSubtree())
                        strings.Add(Text(item));

        var cells = new List<FileEntry>();
        int sheets = 0;
        using var workbook = Open("xl/workbook.xml");
        for (; MoveTo(workbook, "sheet"); sheets++)
        {
            string id = workbook.GetAttribute("id", Office) ?? workbook.GetAttribute("id", StrictOffice) ?? "";
            using var sheet = Open(parts.GetValueOrDefault(id, ""));
            ReadSheet(sheet, workbook.GetAttribute("name") ?? "", strings, cells);
        }
        return sheets > 0 ? cells : throw new InvalidDataException();
    }

    // ReadToFollowing compares the prefix as well.
    private static bool MoveTo(XmlReader reader, string name)
    {
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == name)
                return true;
        return false;
    }

    private static void ReadSheet(XmlReader reader, string sheet, List<string> strings, List<FileEntry> cells)
    {
        string? nameColumn = null, valueColumn = null;
        while (MoveTo(reader, "row"))
        {
            var row = new List<(string Column, string Address, string Value)>();
            using (var content = reader.ReadSubtree())
                while (MoveTo(content, "c"))
                {
                    string address = content.GetAttribute("r") ?? "", type = content.GetAttribute("t") ?? "";
                    using var cell = content.ReadSubtree();
                    string text = Text(cell);
                    if (text.Length == 0)
                        continue;
                    if (type == "s")
                        text = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index < strings.Count
                            ? strings[index] : throw new InvalidDataException();
                    row.Add((address.TrimEnd("0123456789".ToCharArray()), address, text));
                }
            string? Column(params string[] headers) => row.FirstOrDefault(cell =>
                headers.Contains(cell.Value.Trim(), StringComparer.OrdinalIgnoreCase)).Column;
            if (nameColumn is null && Column("Name", "Key") is { } header && Column("Value") is { } value)
                (nameColumn, valueColumn) = (header, value);
            string? name = row.FirstOrDefault(cell => cell.Column == nameColumn).Value;
            cells.AddRange(row.Select(cell => new FileEntry($"{sheet}!{cell.Address}", cell.Column == valueColumn ? name : null, cell.Value)));
        }
    }

    // The visible text of a string or cell. A formula is not part of it, but its last result is.
    private static string Text(XmlReader reader)
    {
        var text = new StringBuilder();
        bool formula = false;
        while (reader.Read())
            if (reader.NodeType is XmlNodeType.Element or XmlNodeType.EndElement && reader.LocalName == "f")
                formula = reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement;
            else if (!formula && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                text.Append(reader.Value);
        return text.ToString();
    }

    // The size in a ZIP header can be false. Count the bytes that really come out.
    private static XmlReader Load(ZipArchiveEntry entry, ref int remaining)
    {
        var content = new MemoryStream();
        var buffer = new byte[16384];
        using var stream = entry.Open();
        for (int read; (read = stream.Read(buffer, 0, buffer.Length)) > 0; content.Write(buffer, 0, read))
            if ((remaining -= read) < 0)
                throw new InvalidDataException();
        content.Position = 0;
        return XmlReader.Create(content, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });
    }
}
