using System.Globalization;

namespace Super.Activities;

// Writes a workflow value on one short line of an error message. Only simple values are read.
// Any other type is named, so a credential, collection or custom ToString cannot leak its contents.
internal static class ValueText
{
    internal const int MaxLength = 200;

    internal static string Describe(object? value) => value switch
    {
        null => "null",
        string text => Quote(text),
        char character => Quote(character.ToString()),
        bool or Enum or Guid => value.ToString()!,
        DateTime or DateTimeOffset or DateOnly or TimeOnly => ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture),
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or TimeSpan =>
            ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        _ => $"[{value.GetType()}]"
    };

    private static string Quote(string text)
    {
        var length = Math.Min(text.Length, MaxLength);
        // Keep both halves of a surrogate pair together.
        if (length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
        var line = new string(Array.ConvertAll(text.ToCharArray(0, length), static character => Flat(character) ? character : ' '));
        return length == text.Length ? $"\"{line}\"" : $"\"{line}\"...[truncated, {text.Length} chars]";
    }

    // A value must not add lines or control sequences to the log entry that holds the message.
    private static bool Flat(char character) => char.GetUnicodeCategory(character)
        is not (UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
}
