using System.Globalization;
using System.Text;

namespace Super.Cli;

internal static class Printable
{
    /// <summary>
    /// Text from a package, a server or an export for a terminal, a file or a web page. Escape sequences, line breaks
    /// and marks that reverse the reading direction could hide or fake a line of the report.
    /// </summary>
    internal static string Clean(string text, int limit = 300)
    {
        var result = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (result.Length >= limit) return result.Append("...").ToString();
            bool hidden = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
            result.Append(hidden ? "?" : rune.ToString());
        }
        return result.ToString();
    }
}
