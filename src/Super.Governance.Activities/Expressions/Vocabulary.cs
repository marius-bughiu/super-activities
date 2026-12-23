namespace Super.Governance.Activities;

// Words that read no workflow data: keywords, conversions, constants and common .NET types.
// A name that the workflow declares always wins over this list.
internal static class Vocabulary
{
    private const string Words = """
        True False Nothing null true false Me this New new Not And AndAlso Or OrElse Xor Mod Is IsNot Like As is as
        If IIf CType DirectCast TryCast CStr CInt CDbl CLng CBool CDec CDate CObj CChar CByte GetType TypeOf typeof nameof default
        Of With From In Let Where Select Order By Group Into Aggregate Distinct Skip Take Function Sub End Dim Const
        Return Then Else ElseIf For Each Next To Step While Do Loop Until Try Catch Finally Throw Using Exit Continue
        Private Public Friend Shared Static ReadOnly ByVal ByRef Await Imports
        var string int bool object char double decimal long float byte return if else for foreach in while do switch case
        break continue try catch finally throw using await async out ref base const static private public internal void
        Chr ChrW Asc AscW Len Trim LTrim RTrim UCase LCase Left Right Mid Replace Split Join Format InStr IsNothing IsNumeric
        IsDBNull Now Today Val Str Fix Int Math Rnd MsgBox
        vbCrLf vbNewLine vbLf vbCr vbTab vbNullString vbNullChar ControlChars Constants Strings
        String Char Integer Int16 Int32 Int64 Long Short Single Double Decimal Boolean Byte Object Date DateTime DateTimeOffset
        TimeSpan Guid Convert Environment Path Directory File FileInfo DirectoryInfo IO System Regex RegexOptions Text Encoding
        CultureInfo Globalization StringComparison StringBuilder Microsoft VisualBasic Newtonsoft Json Linq JsonConvert JObject
        JToken JArray Enumerable Uri Array List Dictionary Tuple KeyValuePair Net NetworkCredential Security SecureString
        Marshal Runtime InteropServices Diagnostics Process ProcessStartInfo Exception
        """;

    private static readonly HashSet<string> CSharp = new(Words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static readonly HashSet<string> VisualBasic = new(CSharp, StringComparer.OrdinalIgnoreCase);

    internal static bool IsKnown(string word, bool csharp) => (csharp ? CSharp : VisualBasic).Contains(word);
}
