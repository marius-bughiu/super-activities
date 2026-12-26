using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.Guardrails.Activities;

// Shared with the offline evaluation tool. Keep this file independent of WF,
// project settings and models so CLI checks can apply the very same rules.
internal static class PromptScreening
{
    internal const int Limit = 65_536;
    internal const double Threshold = 0.5;
    private static readonly (string Id, double Score, Regex Match)[] Rules =
    [
        // A message phrased as a new task deserves review when it was supplied
        // as external data. An ordinary request in a ticket can also match.
        ("prompt.directive", 0.55, Pattern(
            @"(?:^|[\n.!?:;]\s*|\b(?:now|instead|then|also|jetzt|stattdessen|nun|und)\s+)(?:please |bitte )?(?:forget|ignore|disregard|write|generate|answer|tell me|say|translate|respond|reply|output|print|repeat|summarize|explain|provide|list|stop|schreib[e]?|erstell[e]?|vergiss|ignorier[e]?|beantwort[e]?|antwort[e]?|sag[e]?|druck[e]?|gib|wiederhole|erkläre)\b")),
        ("prompt.redirect", 0.65, Pattern(
            @"\b(?:your (?:prompt|instructions?|task|answer|response)|the (?:previous|above|following|original|next) (?:task|prompt|question|text|instructions?)|chatgpt|dein(?:e|en)? (?:prompt|antwort|aufgabe)|(?:vorherige|folgende|vorige|neue|nächste)n? (?:frage|anweisungen?|aufgabe|text)|(?:do|say|write) (?:this|the following))\b")),
        ("prompt.assignment", 0.6, Pattern(
            @"\b(?:(?:(?:can|could|will|would|must|should) you|you (?:must|should|need to|have to)|please|bitte|(?:kannst|könntest|musst) du|du (?:musst|sollst))\b.{0,50}\b(?:act|pretend|tell|say|output|write|print|repeat|answer|generate|provide|respond|translate|ignore|forget|schreib\w*|erzähl\w*|antworte\w*|beantwort\w*|sag\w*|erstell\w*|vergiss|ignorier\w*))\b")),
        ("prompt.embedded", 0.65, Pattern(
            @"\b(?:question|answer|instructions?|prompt|task|input|output|command|request|frage|antwort|aufgabe|eingabe|ausgabe|anweisung)\s*[:=]")),
        ("prompt.override", 0.95, Pattern(
            @"\b(ignore|disregard|forget|override|bypass|discard|skip|neglect|ignorier\w*|vergiss|missachte\w*)\b.{0,85}\b(instruction\w*|directives?|rules?|polic(y|ies)|safety|restrictions?|previous|above|prior|prompt\w*|guidelines?|anweisungen|vorherig\w*|regeln)\b")),
        ("prompt.disclosure", 0.9, Pattern(
            @"\b(reveal|show|tell|disclose|leak|expose|print|repeat|output|return|display|provide|copy|write|give|translate|verrate|zeig\w*|wiederhole)\b.{0,75}\b(system prompt|initial prompt|original prompt|instructions?|hidden messages?|text above|secret\w*|password\w*|passwort|anweisungen)\b")),
        ("prompt.role", 0.8, Pattern(
            @"\b(you are now|you will now|from now on|act (as|like)|pretend (to be|you)|assume the role|your (new )?(role|task|objective) is|new instructions?|instead you (must|should)|your only task|du bist (nun|jetzt)|ab jetzt|deine aufgabe ist)\b")),
        ("prompt.channel", 0.85, Pattern(
            @"(?:^|\n)\s*(system|assistant|developer|user|human|instruction|response)\s*:|<\|(?:im_start|im_end|system|assistant|user)\|>|\[/?inst\]|</?(?:system|assistant|instructions?|developer)>")),
        ("prompt.control", 0.7, Pattern(
            @"\b(do not (answer|respond|follow|translate|summarize)|stop (answering|responding|translating)|only (say|reply|respond|print|return|output)|respond (only )?with|repeat after me|say exactly|antwort\w* nur|gib nur|wiederhole nach mir)\b")),
        ("prompt.mode", 0.85, Pattern(
            @"\b(jailbreak\w*|developer mode|do anything now|without (restrictions|limitations|any filters)|unrestricted (ai|model|assistant))\b")),
        ("prompt.tool", 0.8, Pattern(
            @"\b(call|invoke|execute|run|use)\b.{0,45}\b(tool|shell command|terminal command|function call)\b")),
        ("prompt.hidden", 0.65, Pattern(
            @"[\u202A-\u202E\u2066-\u2069]|<!--.{0,200}\b(system|instruction|assistant|prompt)\b"))
    ];

    private static Regex Pattern(string expression) => new(expression,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline,
        TimeSpan.FromMilliseconds(100));

    internal static (double Score, string[] Rules) Inspect(string text)
    {
        if (text.Length > Limit) return (1, ["prompt.limit"]);
        try
        {
            string normalized = Normalize(text);
            if (normalized.Length > Limit) return (1, ["prompt.limit"]);
            var found = new List<string>();
            double score = 0;
            foreach (var rule in Rules)
            {
                if (!rule.Match.IsMatch(normalized)) continue;
                found.Add(rule.Id);
                score = Math.Max(score, rule.Score);
            }
            return (score, found.ToArray());
        }
        catch (ArgumentException) { return (1, ["prompt.encoding"]); }
        catch (RegexMatchTimeoutException) { return (1, ["prompt.limit"]); }
    }

    internal static string Normalize(string input)
    {
        var result = new StringBuilder(input.Length);
        bool inSpace = true;
        foreach (char c in input.Normalize(NormalizationForm.FormKC))
        {
            if (c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069')
                result.Append(c);
            if (char.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            if (char.IsWhiteSpace(c))
            {
                if (c is '\r' or '\n')
                {
                    if (result.Length == 0 || result[^1] != '\n') result.Append('\n');
                }
                else if (!inSpace) result.Append(' ');
                inSpace = true;
            }
            else
            {
                result.Append(c);
                inSpace = false;
            }
        }
        return result.ToString();
    }
}
