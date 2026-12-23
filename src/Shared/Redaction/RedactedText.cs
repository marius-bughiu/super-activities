using System.Text;
using Super.Extensions;

namespace Super.Shared;

#pragma warning disable SUPEREXP001 // The detectors are an experimental Abstractions contract.
// The redaction stage and Redact Text compile this file, so both write the same replacements.
internal static class RedactedText
{
    internal static string Replace(string text, IReadOnlyList<RedactionMatch> matches,
        Func<RedactionMatch, string>? replacement = null)
    {
        if (matches.Count == 0) return text;
        // The whole input is withheld. A hash of it would identify nothing.
        if (matches[0].Detector == "limit") return matches[0].Mask(text);

        var result = new StringBuilder(text.Length);
        int start = 0;
        for (int i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            result.Append(text, start, match.Index - start).Append(replacement?.Invoke(match) ?? match.Mask(text));
            start = match.Index + match.Length;
        }
        return result.Append(text, start, text.Length - start).ToString();
    }
}
#pragma warning restore SUPEREXP001
