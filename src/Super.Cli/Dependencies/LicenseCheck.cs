using System.Text.RegularExpressions;

namespace Super.Cli.Dependencies;

// The parser of NuGet rejects a whole expression because of one outdated identifier in it. The author of a package
// chooses that identifier, so this reads the grammar of SPDX itself and compares every identifier with the lists.
internal static partial class LicenseCheck
{
    [GeneratedRegex(@"[()]|[^\s()]+")]
    private static partial Regex Token();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9.:-]*\+?\z")]
    private static partial Regex Identifier();

    /// <summary>Whether the lists permit a declared SPDX expression. One permitted side of an OR is enough.</summary>
    internal static bool Permits(LicensePolicy policy, string expression)
    {
        if (policy.Allow.Length == 0 && policy.Deny.Length == 0) return true;
        try { return new Reader(policy, Token().Matches(expression).Select(match => match.Value).ToArray()).Read(); }
        // Nobody can say what a damaged text permits. Only a literal entry can allow it.
        catch (FormatException) { return Listed(policy.Allow, expression); }
    }

    private static bool Listed(string[] list, string license) => list.Contains(license, StringComparer.OrdinalIgnoreCase);

    private sealed class Reader(LicensePolicy policy, string[] tokens)
    {
        private const int MaxDepth = 32;
        private int _next;

        internal bool Read()
        {
            bool permitted = Either(0);
            return _next == tokens.Length ? permitted : throw new FormatException();
        }

        // Both operators read their right side even if the left side already decides.
        private bool Either(int depth)
        {
            bool permitted = Both(depth);
            while (Take("OR")) permitted |= Both(depth);
            return permitted;
        }

        private bool Both(int depth)
        {
            bool permitted = One(depth);
            while (Take("AND")) permitted &= One(depth);
            return permitted;
        }

        private bool One(int depth)
        {
            if (Take("("))
            {
                bool permitted = depth < MaxDepth ? Either(depth + 1) : throw new FormatException();
                return Take(")") ? permitted : throw new FormatException();
            }
            string license = Name();
            if (!Take("WITH")) return Permitted(license);
            // An exception such as Classpath-exception-2.0 changes the terms, so a list can name the pair. That entry
            // is more precise than one for the license, and it decides.
            string pair = $"{license} WITH {Name()}";
            return !Listed(policy.Deny, pair) && (Listed(policy.Allow, pair) || Permitted(license));
        }

        private bool Permitted(string license) => !Denied(license) && (policy.Allow.Length == 0 || Listed(policy.Allow, license));

        // "X+" includes X. GPL-3.0 and GPL-3.0+ are the old names of GPL-3.0-only and GPL-3.0-or-later.
        private bool Denied(string license)
        {
            string plain = license.TrimEnd('+');
            return Listed(policy.Deny, license) || Listed(policy.Deny, plain)
                || Listed(policy.Deny, plain + (plain == license ? "-only" : "-or-later"));
        }

        private bool Take(string token)
        {
            if (_next == tokens.Length || !tokens[_next].Equals(token, StringComparison.OrdinalIgnoreCase)) return false;
            _next++;
            return true;
        }

        private string Name() => _next < tokens.Length && Identifier().IsMatch(tokens[_next])
            && tokens[_next].ToUpperInvariant() is not ("AND" or "OR" or "WITH") ? tokens[_next++] : throw new FormatException();
    }
}
