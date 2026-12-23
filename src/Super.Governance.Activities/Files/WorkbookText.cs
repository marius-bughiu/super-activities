using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Super.Governance.Activities;

// Lists the text in an Excel workbook without Excel. Load Configuration rejects formulas and
// merged cells. This reader keeps going, because an unusual workbook can still hold a password.
// In a REFramework table the Name column names the text in the Value column.
internal static class WorkbookText
{
    private const int MaxParts = 256;
    private const int MaxExpanded = 8 * 1024 * 1024;
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    internal static List<FileEntry> Read(Stream input)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxParts)
            throw new InvalidDataException();
        int remaining = MaxExpanded;
        XmlReader? Open(string path) => zip.GetEntry(path) is { } entry ? Load(entry, ref remaining) : null;

        var strings = new List<string>();
        using (var reader = Open("xl/sharedStrings.xml"))
            while (reader?.ReadToFollowing("si") == true)
                using (var item = reader.ReadSubtree())
                    strings.Add(Text(item));

        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var reader = Open("xl/_rels/workbook.xml.rels"))
            while (reader?.ReadToFollowing("Relationship") == true)
                targets[reader.GetAttribute("Id") ?? ""] = reader.GetAttribute("Target") ?? "";

        var cells = new List<FileEntry>();
        using var workbook = Open("xl/workbook.xml");
        while (workbook?.ReadToFollowing("sheet") == true)
        {
            string target = targets.GetValueOrDefault(workbook.GetAttribute("id", Office) ?? "", "");
            using var sheet = Open(target.StartsWith('/') ? target[1..] : "xl/" + target);
            if (sheet is not null)
                ReadSheet(sheet, workbook.GetAttribute("name") ?? "", strings, cells);
        }
        return cells;
    }

    private static void ReadSheet(XmlReader reader, string sheet, List<string> strings, List<FileEntry> cells)
    {
        string? nameColumn = null, valueColumn = null;
        while (reader.ReadToFollowing("row"))
        {
            var row = new List<(string Column, string Address, string Value)>();
            using (var content = reader.ReadSubtree())
                while (content.ReadToFollowing("c"))
                {
                    string address = content.GetAttribute("r") ?? "", type = content.GetAttribute("t") ?? "";
                    using var cell = content.ReadSubtree();
                    string text = Text(cell);
                    if (type == "s")
                        text = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index < strings.Count
                            ? strings[index] : "";
                    if (text.Length > 0)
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
