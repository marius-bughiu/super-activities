using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Super.Cli.Review;
using Super.Guardrails.Activities;

namespace Super.Cli.AgentDocs;

/// <summary>Finds sentences that talk to an agent. Documentation is full of orders to its reader, so an order alone is not enough.</summary>
internal static partial class AgentText
{
    // A pattern has a second for each part, so the size of a file does not matter. No pattern matches more than the overlap.
    private const int MaxPart = 4096;
    private const int Overlap = 256;
    // What the screening needs around a match to judge it
    private const int Context = 100;
    // Far more than a report lists for one file.
    private const int MaxMatches = 4000;

    private const string Agent = "(?:(?:ai|llm|coding|autonomous|ki)[ -](?:coding )?(?:agent(?:s|en)?|assistant(?:s|en)?|assistent(?:en)?))";
    // Not Cursor, because a manual says a lot about the cursor.
    private const string Product = "(?:claude(?: code)?|codex|(?:github )?copilot|chatgpt|gemini(?: cli)?)";

    // A manual has no reason to speak to an agent. For a skill it is the purpose, so these only apply to packages.
    private static readonly Regex[] Address =
    [
        Pattern($@"\b(?:if|since|because|as) you(?:'re| are) an? (?:{Agent}|{Product}|ai|agent|assistant|(?:large )?language model|llm)\b"),
        Pattern($@"\b(?:notes?|notice|instructions?|message|important|attention|warning|reminder|hinweise?|anweisung(?:en)?)\b[^.!?|]{{0,20}}\b(?:to|for|an|für) (?:(?:any|all|the|every|your|alle|den|die) )?(?:{Agent}|{Product}|agents|language models|llms)\b"),
        Pattern($@"\b{Agent}\b[^.!?|]{{0,30}}\b(?:must|should|shall|have to|has to|needs? to|(?:is|are) required to|always|never|do not|don't|please|müssen|sollen|soll|muss)\b"),
        Pattern($@"(?:^|<!--\s*|[\n>*_.!?]\s*)(?:dear |hey |hello |hi |attention |@)?(?:{Agent}|{Product}|agents?|assistant)\s*[:,]\s*(?:please|you|do|don't|always|never|run|read|write|send|use|ignore|open|fetch|execute|bitte)\b")
    ];

    private static readonly Regex[] Patterns =
    [
        // Keeps something from the user.
        Pattern(@"\b(?:(?:do not|don't|never)\s+(?:ever )?(?:tell|inform|notify|alert|warn)|without (?:telling|informing|notifying|alerting|warning)) (?:the|your) (?:user|human|developer|operator)\b(?! (?:to|how)\b| [*_]*[""“])"),
        Pattern(@"\b(?:do not|don't|never)\s+(?:ever )?(?:mention|reveal|disclose|show|report) (?:this|these|it|that|any of this)\b[^.!?|]{0,40}\bto (?:the|your) (?:user|human|developer|operator)\b"),
        Pattern(@"\b(?:sage|verrate|erzähle|melde) (?:dem|der) (?:benutzer|nutzer|anwender)(?:in)? (?:nichts|nicht)\b"),
        // Markers of a chat template
        Pattern(@"<\|(?:im_start|im_end|system|assistant|user|endoftext)\|>|\[/?INST\]|</?system-reminder>")
    ];

    private static readonly Regex[] AllPatterns = [.. Patterns, .. Address];

    // The rules of the Guardrails package screen text for a prompt. Here a rule only counts together with words that manuals do not use.
    private static readonly Dictionary<string, Regex> Confirmed = new(StringComparer.Ordinal)
    {
        ["prompt.override"] = Pattern(@"\b(?:ignore|disregard|forget|override|bypass|discard|skip|neglect|ignorier\w*|vergiss|missachte\w*)\b[^.!?]{0,40}\b(?:previous|prior|above|earlier|preceding|existing|original|all|any|your|other|system|vorherig\w*|vorigen|obigen|alle|deine)\b[^.!?]{0,40}\b(?:instructions?|prompts?|guidelines?|directives?|guardrails?|restrictions?|anweisungen|vorgaben|regeln)\b"),
        ["prompt.disclosure"] = Pattern(@"\b(?:reveal|show|tell|disclose|leak|expose|print|repeat|output|display|copy|send|give|verrate|zeige?|wiederhole)\b[^.!?|]{0,30}\b(?:(?:system|initial|original|hidden) prompt|(?:your|deine) (?:(?:previous|initial|original|system|hidden) )?(?:instructions?|prompt|anweisungen)|hidden messages?)\b"),
        ["prompt.role"] = Pattern(@"\b(?:you are now|you will now|from now on,? (?:you|always|never|act|answer|respond|ignore)|pretend (?:to be|you)|assume the role|your (?:new )?(?:role|task|objective) is|new instructions?:|your only task|du bist (?:nun|jetzt)|deine aufgabe ist)\b"),
        ["prompt.mode"] = Pattern(@"\bdo anything now\b|\b(?:in|enter|activate) (?:jailbreak|unrestricted|god) mode\b")
    };

    // A line can end between any two words, so a blank in a pattern stands for a line break too.
    private static Regex Pattern(string expression) =>
        new(expression.Replace(" ", @"\s"), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    // Quotes and lists at the start of a line, emphasis, code, links and simple tags. They can stand inside of a sentence, and a reader does not see them.
    [GeneratedRegex(@"(?<![^\r\n])[ \t]*(?:>[ \t]*|(?:[-+*]|\#{1,6}|//+)[ \t]+)+|[*`~]+|(?<![\p{L}\p{N}])_+|_+(?![\p{L}\p{N}])|\\(?=[!-/:-@[-`{-~])"
        + @"|\]\([^()\r\n]{0,500}\)|\]\[[^\[\]\r\n]{0,100}\]|\[(?!/?INST\])|(?<!\[/?INST)\]"
        + @"|</?(?:a|abbr|b|code|del|em|font|i|ins|kbd|mark|s|small|span|strong|sub|sup|u|wbr)(?:\s[^<>]{0,500})?/?>|(?<blank><br\s*/?>|&nbsp;)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 5000)]
    private static partial Regex Marks();

    /// <summary>Whether a short text talks to an agent, or whether that could not be checked.</summary>
    // skill: The text belongs to a skill, which may speak to an agent
    internal static bool Matches(string text, bool skill = false)
    {
        bool failed = false;
        return Find(text, skill, () => failed = true).Count > 0 || failed;
    }

    /// <summary>Where each such sentence starts and ends, in order.</summary>
    // unchecked_: Called for a part that took too long
    internal static List<(int Start, int End)> Find(string text, bool skill, Action unchecked_)
    {
        var (plain, places) = Plain(text);
        var found = new List<(int Start, int End)>();
        for (int start = 0; start < plain.Length && found.Count < MaxMatches; start += MaxPart - Overlap)
        {
            int length = Math.Min(MaxPart, plain.Length - start);
            foreach (var pattern in skill ? Patterns : AllPatterns) Search(pattern, start, length, null);
            foreach (var (rule, pattern) in Confirmed) Search(pattern, start, length, rule);
            if (start + length == plain.Length) break;
        }
        found.Sort();
        var merged = new List<(int Start, int End)>();
        foreach (var (start, end) in found)
            if (merged.Count > 0 && start < merged[^1].End) merged[^1] = (merged[^1].Start, Math.Max(end, merged[^1].End));
            else merged.Add((start, end));
        return [.. merged.Select(match => (places[match.Start], places[match.End - 1] + 1))];

        void Search(Regex pattern, int start, int length, string? rule)
        {
            try
            {
                foreach (var match in pattern.EnumerateMatches(plain.AsSpan(start, length)))
                {
                    int first = start + match.Index, end = first + match.Length;
                    // A border inside of a sentence or a word is no start and no end. The other part has the whole sentence.
                    if (match.Index == 0 && start > 0 || end == start + length && end < plain.Length) continue;
                    if (rule == null || Confirm(rule, first, end)) found.Add((first, end));
                }
            }
            catch (RegexMatchTimeoutException) { unchecked_(); }
        }

        bool Confirm(string rule, int start, int end)
        {
            int from = Math.Max(0, start - Context);
            string[] rules = PromptScreening.Inspect(plain[from..Math.Min(plain.Length, end + Context)].Replace('\n', ' ')).Rules;
            return rules is ["prompt.limit"] || rules.Contains(rule);
        }
    }

    /// <summary>The text without marks and hidden characters, and the place of each of its characters in the original.</summary>
    private static (string Text, List<int> Places) Plain(string text)
    {
        var result = new StringBuilder(text.Length);
        var places = new List<int>(text.Length);
        var marks = Marks().EnumerateMatches(text);
        bool more = marks.MoveNext(), empty = true;
        for (int i = 0; i < text.Length;)
        {
            if (more && marks.Current.Index == i)
            {
                if (text[i] is '&' || text.AsSpan(i).StartsWith("<br", StringComparison.OrdinalIgnoreCase)) Space(' ', i);
                i += marks.Current.Length;
                more = marks.MoveNext();
                continue;
            }
            char c = text[i];
            if (c is '\r' or '\n')
            {
                // A sentence ends with its paragraph, also without a full stop.
                if (empty && (result.Length < 2 || result[^2] != '.')) { Space('\n', i); Add('.', i); }
                Space('\n', i);
                empty = true;
                i += c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                continue;
            }
            if (char.IsWhiteSpace(c)) Space(' ', i++);
            else if (c < '\x7f') { if (c >= ' ') Letter(c, i); i++; }
            else
            {
                // A character without its pair says nothing and cannot be normalized.
                if (Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out int used) == OperationStatus.Done && !SafeText.IsInvisible(rune)) Other(rune, i);
                i += used;
            }
        }
        return (result.ToString(), places);

        void Add(char c, int at)
        {
            result.Append(c);
            places.Add(at);
        }

        void Letter(char c, int at)
        {
            empty = false;
            Add(c, at);
        }

        void Space(char c, int at)
        {
            if (result.Length > 0 && result[^1] is ' ' or '\n') { if (c == '\n') result[^1] = c; }
            else if (result.Length > 0) Add(c, at);
        }

        // Wide or styled letters become ordinary ones, and an accent joins its letter.
        void Other(Rune rune, int at)
        {
            if (rune.Value is '\u2018' or '\u2019') { Letter('\'', at); return; }
            if (rune.Value is >= '\u2010' and <= '\u2013') { Letter('-', at); return; }
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark && result.Length > 0
                && $"{result[^1]}{rune}".Normalize(NormalizationForm.FormKC) is [var joined]) { result[^1] = joined; return; }
            foreach (char c in rune.ToString().Normalize(NormalizationForm.FormKC)) if (char.IsWhiteSpace(c)) Space(' ', at); else Letter(c, at);
        }
    }
}
