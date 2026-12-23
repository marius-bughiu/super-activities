using System.Text;
using System.Text.RegularExpressions;

namespace Super.Activities;

/// <summary>Checks for well-known formats. Each returns what is wrong, or null.</summary>
internal static class TextFormats
{
    // One plain address. Letters of any script are valid. A dot only separates two parts of the name or the domain.
    // The last part of a domain has a letter. Without one the text ends in a number or is an IP address.
    private const string NamePart = @"[^\s\p{C}@()<>\[\]:;,.\\""]+";
    private const string DomainPart = @"[\p{L}\p{M}\p{N}](?:[\p{L}\p{M}\p{N}-]{0,61}[\p{L}\p{M}\p{N}])?";
    private static readonly Regex Address = new(
        $@"\A{NamePart}(?:\.{NamePart})*@(?:{DomainPart}\.)+(?!\P{{L}}+\z){DomainPart}\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // RFC 5321 limits the name to 64 bytes and the address to 254. A letter outside ASCII takes two or more.
    // The length also keeps the match short.
    internal static string? Email(string text) => text.Length <= 254 && Address.IsMatch(text) &&
        Encoding.UTF8.GetByteCount(text) <= 254 && Encoding.UTF8.GetByteCount(text[..text.IndexOf('@')]) <= 64
        ? null : "The value must be one email address such as name@example.com.";

    internal static string? Luhn(string text)
    {
        int sum = 0, digits = 0;
        for (var index = text.Length - 1; index >= 0; index--)
        {
            if (text[index] is ' ' or '-') continue;
            if (text[index] is < '0' or > '9') return "The value must contain only digits, spaces and hyphens.";
            var digit = text[index] - '0';
            if (digits++ % 2 == 1 && (digit *= 2) > 9) digit -= 9;
            sum += digit;
        }
        // Zeros alone satisfy the formula, but they are a placeholder.
        return digits > 1 && sum > 0 && sum % 10 == 0 ? null : "The Luhn check digit does not match.";
    }

    internal static string? Iban(string text)
    {
        var iban = text.Replace(" ", "").ToUpperInvariant();
        if (iban.Length < 4 || !IbanLengths.TryGetValue(iban[..2], out var length))
            return "The value must be an IBAN that starts with a registered country code.";
        if (iban.Length != length) return "The IBAN does not have the length used by its country.";
        var remainder = 0;
        for (var index = 0; index < length; index++)
        {
            // The country and check digits move to the end. A letter counts as two digits from 10 to 35.
            var position = (index + 4) % length;
            var character = iban[position];
            if (character is >= '0' and <= '9') remainder = (remainder * 10 + character - '0') % 97;
            else if (character is >= 'A' and <= 'Z' && position is not (2 or 3)) remainder = (remainder * 100 + character - 'A' + 10) % 97;
            else return "The IBAN contains a character that is not allowed there.";
        }
        // Valid check digits run from 02 to 98. The others can leave the same remainder.
        return remainder == 1 && iban[2..4] is not ("00" or "01" or "99") ? null : "The IBAN check digits do not match.";
    }

    // Total lengths in the SWIFT IBAN registry, release 103 of September 2026 with 89 countries.
    // National account formats change more often and are not checked.
    internal static readonly IReadOnlyDictionary<string, int> IbanLengths = (
        "AD24 AE23 AL28 AT20 AZ28 BA20 BE16 BG22 BH22 BI27 BR29 BY28 CH21 CR22 CY28 CZ24 DE22 DJ27 DK18 DO28 " +
        "EE20 EG29 ES24 FI18 FK18 FO18 FR27 GB22 GE22 GI23 GL18 GR27 GT28 HN28 HR21 HU28 IE22 IL23 IQ23 IS26 " +
        "IT27 JO30 KW30 KZ20 LB28 LC32 LI21 LT20 LU20 LV21 LY25 MC27 MD24 ME22 MK19 MN20 MR27 MT31 MU30 NI28 " +
        "NL18 NO15 OM23 PK24 PL28 PS29 PT25 QA29 RO24 RS22 RU33 SA24 SC31 SD18 SE24 SI19 SK24 SM27 SO23 ST25 " +
        "SV28 TL23 TN24 TR26 UA29 VA22 VG24 XK20 YE30").Split(' ').ToDictionary(entry => entry[..2], entry => int.Parse(entry[2..]));
}
