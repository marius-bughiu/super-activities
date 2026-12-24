namespace Super.Governance.Activities;

// Names with a fixed meaning. VB ignores the case of a name and C# does not, so every lookup
// needs the language. A set for both holds the C# spelling next to the VB one.
internal sealed class WordSet
{
    private readonly HashSet<string> _csharp, _visualBasic;

    internal WordSet(string words)
    {
        _csharp = new(words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        _visualBasic = new(_csharp, StringComparer.OrdinalIgnoreCase);
    }

    internal bool Contains(string word, bool csharp) => (csharp ? _csharp : _visualBasic).Contains(word);
}

internal static class Vocabulary
{
    // Words that read no workflow data: keywords, conversions, constants and common .NET types.
    // A name that the workflow declares always wins over this list.
    internal static readonly WordSet Known = new("""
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
        """);

    // C# words that can stand in front of a name without being its type, or that cannot be a name.
    internal static readonly WordSet NoTypes = new("""
        return await throw case in is as else when new goto out ref do yield not and or params this base select where orderby on equals
        by ascending descending from join group let into lock checked unchecked stackalloc typeof sizeof nameof default null true false
        using global static readonly async const if while for foreach switch try catch finally break continue
        """);

    // The types that tell a protected password from plain text. Code usually imports their namespaces.
    internal static string? TypeName(string word, bool csharp) =>
        Text.Contains(word, csharp) ? "System.String" : Protected.Contains(word, csharp) ? "System.Security.SecureString" : null;
    private static readonly WordSet Text = new("String string"), Protected = new("SecureString");

    // A bracket after one of these holds an operand and no arguments.
    internal static readonly WordSet Operators = new("""
        And AndAlso Or OrElse Xor Not Is IsNot Like Mod In To Step Return Then Else ElseIf While Until Case Throw Await
        return await throw case in is as else when
        """);

    // Functions that build text from their arguments, and functions that return one unchanged.
    internal static readonly WordSet Builders = new("Format Concat Join Replace Insert Append AppendFormat AppendLine");
    internal static readonly WordSet PassThrough = new("If IIf CStr CObj CType DirectCast Trim");

    // The result is a number, a date or a Boolean, whatever text goes in.
    internal static readonly WordSet Conversions = new("""
        CInt CLng CShort CDbl CSng CDec CBool CDate CByte CSByte CUInt CULng CUShort
        ToInt16 ToInt32 ToInt64 ToUInt16 ToUInt32 ToUInt64 ToByte ToSByte ToSingle ToDouble
        ToDecimal ToBoolean ToDateTime Fix Int Len Val InStr Asc AscW IsNumeric IsNothing IsDBNull
        """);

    // Types that hold no text. Integer.Parse(x), New Guid(x), CType(x, Integer) and (int)x convert to them.
    internal static readonly WordSet Numbers = new("""
        Integer Int16 Int32 Int64 Short Long Byte SByte UInteger UInt16 UInt32 UInt64 UShort ULong
        Single Double Decimal Boolean Date DateTime DateTimeOffset DateOnly TimeOnly TimeSpan Guid
        int short long byte sbyte uint ushort ulong float double decimal bool
        """);

    // Members of common types that return text from outside of the workflow, whatever goes in.
    internal static readonly WordSet External = new("""
        ReadAllText ReadAllTextAsync ReadAllLines ReadAllLinesAsync ReadAllBytes ReadAllBytesAsync ReadLines ReadLine ReadToEnd OpenText
        GetFiles GetDirectories GetFileSystemEntries EnumerateFiles EnumerateDirectories EnumerateFileSystemEntries
        GetEnvironmentVariable GetEnvironmentVariables ExpandEnvironmentVariables Environ GetCommandLineArgs CommandLine
        InputBox GetText DownloadString AppSettings
        """);
}
