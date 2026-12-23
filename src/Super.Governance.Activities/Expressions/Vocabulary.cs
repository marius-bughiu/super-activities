namespace Super.Governance.Activities;

// Words that read no workflow data: keywords, conversions, constants and common .NET types.
// A name that the workflow declares always wins over this list.
internal static class Vocabulary
{
    private const string Words = """
        True False Nothing null true false Me this New new Not And AndAlso Or OrElse Xor Mod Is IsNot Like As is as
        If IIf CType DirectCast TryCast CStr CInt CShort CDbl CSng CLng CBool CDec CDate CObj CChar CByte CSByte CUInt CULng CUShort
        GetType TypeOf typeof nameof default
        Of With From In Let Where Select Order By Group Into Aggregate Distinct Skip Take Function Sub End Dim Const
        Return Then Else ElseIf For Each Next To Step While Do Loop Until Try Catch Finally Throw Using Exit Continue
        Private Public Friend Shared Static ReadOnly ByVal ByRef Await Imports
        var string int bool object char double decimal long short float byte sbyte uint ulong ushort
        return if else for foreach in while do switch case
        break continue try catch finally throw using await async out ref base const static private public internal void
        Chr ChrW Asc AscW Len Trim LTrim RTrim UCase LCase Left Right Mid Replace Split Join Format InStr IsNothing IsNumeric
        IsDBNull Now Today Val Str Fix Int Math Rnd MsgBox
        vbCrLf vbNewLine vbLf vbCr vbTab vbNullString vbNullChar ControlChars Constants Strings
        String Char Integer Int16 Int32 Int64 Long Short Single Double Decimal Boolean Byte SByte UInteger UInt16 UInt32 UInt64
        ULong UShort Object Date DateTime DateTimeOffset DateOnly TimeOnly TimeSpan Guid Convert Environment Path Directory File
        FileInfo DirectoryInfo IO System Regex RegexOptions Text Encoding CultureInfo Globalization StringComparison StringBuilder
        Microsoft VisualBasic Newtonsoft Json Linq JsonConvert JObject JToken JArray Enumerable Uri Array List Dictionary Tuple
        KeyValuePair Net NetworkCredential Security SecureString
        Marshal Runtime InteropServices Diagnostics Process ProcessStartInfo ProcessWindowStyle AppWinStyle Exception
        """;
    // A bracket after one of these holds an operand and no arguments.
    private const string Operators = """
        And AndAlso Or OrElse Xor Not Is IsNot Like Mod In To Step Return Then Else ElseIf While Until Case Throw Await
        return await throw case in is as else when
        """;

    private static readonly HashSet<string> CSharp = Split(Words), CSharpOperators = Split(Operators);
    private static readonly HashSet<string> VisualBasic = new(CSharp, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> VisualBasicOperators = new(CSharpOperators, StringComparer.OrdinalIgnoreCase);

    internal static bool IsKnown(string word, bool csharp) => (csharp ? CSharp : VisualBasic).Contains(word);
    internal static bool IsOperator(string word, bool csharp) => (csharp ? CSharpOperators : VisualBasicOperators).Contains(word);

    private static HashSet<string> Split(string words) => new(words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
