namespace Super.SecOps.Activities;

/// <summary>Tests that ignore letters and digits of other scripts.</summary>
internal static class Ascii
{
    internal static bool IsDigit(char c) => c is >= '0' and <= '9';
    internal static bool IsLetter(char c) => (char)(c | 0x20) is >= 'a' and <= 'z';
    internal static bool IsLetterOrDigit(char c) => IsDigit(c) || IsLetter(c);
    internal static bool IsHex(char c) => IsDigit(c) || (char)(c | 0x20) is >= 'a' and <= 'f';
}
