using System.Globalization;
using System.Text.RegularExpressions;

namespace Super.Banking.Activities;

/// <summary>Exact amounts with the decimal places of their currency.</summary>
internal static class Money
{
    // Active currencies and some that still appear in old statements, with their number of decimal places.
    // Compare them with the ISO 4217 list of the SIX Group for each release.
    private static readonly Dictionary<string, int> Places = new[]
    {
        (0, "BIF CLP DJF GNF ISK JPY KMF KRW PYG RWF UGX UYI VND VUV XAF XOF XPF"),
        (2, "AED AFN ALL AMD ANG AOA ARS AUD AWG AZN BAM BBD BDT BGN BMD BND BOB BOV BRL BSD BTN BWP BYN BZD CAD CDF CHE CHF CHW CNY COP COU CRC CUP CVE CZK DKK " +
            "DOP DZD EGP ERN ETB EUR FJD FKP GBP GEL GHS GIP GMD GTQ GYD HKD HNL HRK HTG HUF IDR ILS INR IRR JMD KES KGS KHR KPW KYD KZT LAK " +
            "LBP LKR LRD LSL MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN MXV MYR MZN NAD NGN NIO NOK NPR NZD PAB PEN PGK PHP PKR PLN QAR " +
            "RON RSD RUB SAR SBD SCR SDG SEK SGD SHP SLE SOS SRD SSP STN SVC SYP SZL THB TJS TMT TOP TRY TTD TWD TZS UAH USD USN UYU UZS VED VES " +
            "WST XAD XCD XCG YER ZAR ZMW ZWG"),
        (3, "BHD IQD JOD KWD LYD OMR TND"),
        (4, "CLF UYW")
    }.SelectMany(group => group.Item2.Split(' ').Select(code => (Code: code, Places: group.Item1))).ToDictionary(pair => pair.Code, pair => pair.Places);

    internal static int? DecimalPlaces(string currency) => Places.TryGetValue(currency, out int places) ? places : null;

    /// <summary>Null for an unknown currency, a sign, a thousands separator or more decimal places than the currency has.</summary>
    internal static decimal? Parse(string? text, char separator, string currency)
    {
        if (text is null || text.Length > 24 || DecimalPlaces(currency) is not { } places) return null;
        if (!Regex.IsMatch(text, $@"\A[0-9]+({Regex.Escape(separator.ToString())}[0-9]*)?\z")) return null;
        var value = decimal.Parse(text.Replace(separator, '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        return Scale(value, places);
    }

    /// <summary>A number without a currency, such as the sum of a file. Null if it is not a plain decimal number.</summary>
    internal static decimal? Number(string text) => text.Length <= 28 && Regex.IsMatch(text, @"\A[0-9]+(\.[0-9]+)?\z")
        ? decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) : null;

    /// <summary>An amount in whole cents or the smallest unit of the currency, with an optional sign. Null if it is something else.</summary>
    internal static decimal? Units(string text) =>
        Regex.IsMatch(text, @"\A[+-]?[0-9]{1,20}\z") ? decimal.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : null;

    internal static decimal FromUnits(decimal units, int places)
    {
        for (int i = 0; i < places; i++) units /= 10;
        return Scale(units, places)!.Value;
    }

    /// <summary>The same value with exactly these decimal places, or null if it has more.</summary>
    internal static decimal? Scale(decimal value, int places)
    {
        if (decimal.Round(value, places) != value) return null;
        // An addition keeps the larger number of decimal places.
        return decimal.Round(value, places) + new decimal(0, 0, 0, false, (byte)places);
    }
}

/// <summary>Dates of the formats. All of them are independent of the culture of the robot.</summary>
internal static class Dates
{
    /// <summary>The day of a date or of a date with a time, as XML writes them.</summary>
    internal static DateTime? Iso(string text) =>
        Regex.IsMatch(text, @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}(T(([01][0-9]|2[0-3])(:[0-5][0-9]){2}(\.[0-9]+)?|24:00:00(\.0+)?))?(Z|[+-](0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z") &&
        DateTime.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>YYMMDD. SWIFT reads years from 80 as 19xx.</summary>
    internal static DateTime? Short(string text) =>
        Regex.IsMatch(text, @"\A[0-9]{6}\z") && DateTime.TryParseExact((string.CompareOrdinal(text, "80") < 0 ? "20" : "19") + text, "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>MMDD in the year that brings it closest to another date.</summary>
    internal static DateTime? Nearest(string monthAndDay, DateTime to)
    {
        DateTime? best = null;
        for (int year = to.Year - 1; year <= to.Year + 1; year++)
            if (DateTime.TryParseExact($"{year:0000}{monthAndDay}", "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
                (best is null || (date - to).Duration() < (best.Value - to).Duration())) best = date;
        return best;
    }
}
