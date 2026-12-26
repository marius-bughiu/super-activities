using System.Text.RegularExpressions;

namespace Super.Banking.Activities;

/// <summary>Checks for the fields of a SEPA payment. Each returns what is wrong, or null. No result contains the value.</summary>
internal static class SepaText
{
    // Length of the IBAN in the countries of the EPC list of SEPA scheme countries, version 8.0 of December 2025.
    // The territories of a country use its code. Compare the list for each release.
    private const string Eea = "AT20 BE16 BG22 CY28 CZ24 DE22 DK18 EE20 ES24 FI18 FR27 GR27 HR21 HU28 IE22 IS26 IT27 LI21 LT20 LU20 LV21 MT31 NL18 NO15 PL28 PT25 RO24 SE24 SI19 SK24";
    private const string Others = "AD24 AL28 CH21 GB22 GI23 MC27 MD24 ME22 MK19 RS22 SM27 VA22";
    private static readonly Dictionary<string, int> Lengths = $"{Eea} {Others}".Split(' ').ToDictionary(entry => entry[..2], entry => int.Parse(entry[2..]));

    internal static bool IsOutsideEea(string iban) => Others.Contains(iban[..2]);

    internal static string? Iban(string text)
    {
        if (text.Length < 4 || !Lengths.TryGetValue(text[..2], out int length)) return "must be an IBAN of a SEPA country in capital letters";
        if (text.Length != length) return text.Contains(' ') ? "must be an IBAN without spaces" : "does not have the length of an IBAN in its country";
        if (!Regex.IsMatch(text, @"\A[A-Z]{2}[0-9]{2}[A-Z0-9]+\z")) return "has a character that an IBAN cannot have";
        return HasCheckDigits(text) ? null : "has wrong IBAN check digits";
    }

    // The calculation gives 02 to 98. The other three numbers have the same remainder as one of them.
    private static bool HasCheckDigits(string text) => Remainder(text) == 1 && text[2..4] is not ("00" or "01" or "99");

    // The country and the check digits move to the end. A letter counts as two digits from 10 to 35.
    private static int Remainder(string text)
    {
        int remainder = 0;
        foreach (char character in text[4..] + text[..4])
            remainder = (character <= '9' ? remainder * 10 + character - '0' : remainder * 100 + character - 'A' + 10) % 97;
        return remainder;
    }

    // The old message allows fewer characters than the new one.
    internal static string? Bic(string text, PainVersion version) =>
        !Regex.IsMatch(text, @"\A[A-Z0-9]{4}[A-Z]{2}[A-Z0-9]{2}([A-Z0-9]{3})?\z") ? "must be a BIC with 8 or 11 capital letters and digits"
        : version == PainVersion.V03 && !Regex.IsMatch(text, @"\A[A-Z]{6}[A-Z2-9][A-NP-Z0-9]") ? "must be a BIC without a digit in the first 6 characters, 0 or 1 as the 7th or the letter O as the 8th, because pain.001.001.03 does not allow them"
        : null;

    internal static string? Country(string text) => Regex.IsMatch(text, @"\A[A-Z]{2}\z") ? null : "must be a country code with two capital letters";

    internal static string? CreditorReference(string text) =>
        Regex.IsMatch(text, @"\ARF[0-9]{2}[A-Z0-9]{1,21}\z") && HasCheckDigits(text) ? null : "must be a creditor reference that starts with RF and has right check digits";

    /// <summary>The Latin characters that every bank in SEPA must accept.</summary>
    internal static string? Text(string text, int longest)
    {
        if (text.Trim().Length == 0) return "is empty";
        if (text.Length > longest) return $"has {text.Length} characters. The limit is {longest}";
        if (text[0] == ' ' || text[^1] == ' ') return "starts or ends with a space";
        for (int i = 0; i < text.Length; i++)
            if (text[i] is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '/' or '-' or '?' or ':' or '(' or ')' or '.' or ',' or '\'' or '+' or ' '))
                return $"has a character at position {i + 1} that SEPA does not allow";
        return null;
    }

    internal static string? Id(string text) => Text(text, 35) ??
        (text[0] == '/' || text[^1] == '/' || text.Contains("//") ? "must not start or end with a slash or contain two in a row" : null);
}
