using System.Globalization;
using System.Text;
using Newtonsoft.Json;

namespace Super.Data.Activities;

/// <summary>JSON text of one nested value, with a limit for its length and its number of parts.</summary>
internal sealed class JsonText : IDisposable
{
    private readonly StringBuilder _text = new();
    private readonly JsonTextWriter _json;
    private int _items;

    internal JsonText() => _json = new(new StringWriter(_text, CultureInfo.InvariantCulture));

    internal void StartList() { Count(); _json.WriteStartArray(); }
    internal void EndList() => _json.WriteEndArray();
    internal void StartObject() { Count(); _json.WriteStartObject(); }
    internal void EndObject() => _json.WriteEndObject();
    internal void Name(string name) { Count(); _json.WritePropertyName(name); }
    internal void Null() { Count(); _json.WriteNull(); }

    /// <summary>Writes the exact text of a value. Numbers keep all digits. NaN and infinity have no JSON number, so they are strings.</summary>
    internal void Value(string text, ColumnKind kind)
    {
        Count(text.Length);
        bool raw = kind is ColumnKind.Boolean or ColumnKind.Decimal or (>= ColumnKind.Int8 and <= ColumnKind.UInt64) ||
            kind is ColumnKind.Float or ColumnKind.Double && text[^1] is >= '0' and <= '9';
        if (raw) _json.WriteRawValue(text);
        else _json.WriteValue(text);
    }

    internal string Finish()
    {
        // An escaped character takes up to six, so the last text can still be too long here.
        Limits.Check(_text.Length, Limits.Value, "a nested value");
        return _text.ToString();
    }

    private void Count(int length = 0)
    {
        if (++_items > Limits.Items) throw new InvalidDataException($"has a nested value with more than {Limits.Items} parts");
        Limits.Check((long)_text.Length + length, Limits.Value, "a nested value");
    }

    public void Dispose() => _json.Close();
}
