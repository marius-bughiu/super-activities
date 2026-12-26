using System.Text.RegularExpressions;

namespace Super.Config.Activities.Flags;

/// <summary>The sem_ver operator. A prerelease sorts before its release, and build metadata does not count.</summary>
internal static class VersionRule
{
    private const string Part = "(0|[1-9][0-9]{0,17})";
    private static readonly Regex Pattern = new(
        $@"\A[vV]?{Part}(?:\.{Part}(?:\.{Part}(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z.-]+)?)?)?\z",
        RegexOptions.CultureInvariant);

    /// <summary>Null if a version or the comparison is not valid.</summary>
    internal static object? Compare(object? actual, string? comparison, object? target)
    {
        if (Read(actual) is not { } left || Read(target) is not { } right) return null;
        int order = Order(left, right);
        return comparison switch
        {
            "=" => order == 0,
            "!=" => order != 0,
            "<" => order < 0,
            "<=" => order <= 0,
            ">" => order > 0,
            ">=" => order >= 0,
            "^" => left.Numbers[0] == right.Numbers[0],
            "~" => left.Numbers[0] == right.Numbers[0] && left.Numbers[1] == right.Numbers[1],
            _ => null
        };
    }

    private static (long[] Numbers, string[] Prerelease)? Read(object? value)
    {
        string text = FlagRules.Text(value);
        if (text.Length > 200 || Pattern.Match(text) is not { Success: true } match) return null;
        long Number(int group) => match.Groups[group].Success ? long.Parse(match.Groups[group].Value) : 0;
        return ([Number(1), Number(2), Number(3)], match.Groups[4].Success ? match.Groups[4].Value.Split('.') : []);
    }

    private static int Order((long[] Numbers, string[] Prerelease) left, (long[] Numbers, string[] Prerelease) right)
    {
        for (int i = 0; i < 3; i++)
            if (left.Numbers[i] != right.Numbers[i]) return left.Numbers[i].CompareTo(right.Numbers[i]);
        if (left.Prerelease.Length == 0 || right.Prerelease.Length == 0)
            return right.Prerelease.Length.CompareTo(left.Prerelease.Length);
        for (int i = 0; i < Math.Min(left.Prerelease.Length, right.Prerelease.Length); i++)
        {
            string a = left.Prerelease[i], b = right.Prerelease[i];
            bool first = a.All(IsDigit), second = b.All(IsDigit);
            // A number sorts before a word. Without leading zeros the longer number is the larger one.
            int order = first != second ? (first ? -1 : 1) :
                first && a.TrimStart('0').Length != b.TrimStart('0').Length
                    ? a.TrimStart('0').Length.CompareTo(b.TrimStart('0').Length)
                    : string.CompareOrdinal(first ? a.TrimStart('0') : a, first ? b.TrimStart('0') : b);
            if (order != 0) return order;
        }
        return left.Prerelease.Length.CompareTo(right.Prerelease.Length);

        static bool IsDigit(char value) => value is >= '0' and <= '9';
    }
}
