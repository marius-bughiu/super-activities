namespace Super.Activities;

/// <summary>A name such as Customer.Name, ../Currency, [Due Date] or @index. It can only read data, never call anything.</summary>
internal sealed record TemplatePath(string Text, int Up, string? Special, IReadOnlyList<string> Names)
{
    internal static readonly string[] Specials = ["index", "number", "first", "last", "key"];
    internal const string Mistake = "is not a name. Use letters, digits, - and _, and write other names as [Due Date].";

    /// <summary>Reads a name at the start of the text and returns the rest, or null if there is no name.</summary>
    internal static (TemplatePath Path, string After)? Read(string text)
    {
        int at = 0, up = 0;
        while (string.CompareOrdinal(text, at, "..", 0, 2) == 0)
        {
            up++;
            at += 2;
            if (at == text.Length || text[at] != '/') return Done(null, []);
            at++;
        }
        if (at < text.Length && text[at] == '@')
        {
            at++;
            var name = Word();
            return Specials.Contains(name) ? Done(name, []) : null;
        }
        var names = new List<string>();
        while (true)
        {
            if (at < text.Length && text[at] == '[')
            {
                var end = text.IndexOf(']', at);
                if (end <= at + 1) return null;
                names.Add(text[(at + 1)..end]);
                at = end + 1;
            }
            else if (Word() is not { Length: > 0 } name) return null;
            // "this" is the current item. A column with that name is [this].
            else if (name != "this" || names.Count > 0) names.Add(name);
            if (at == text.Length || text[at] != '.') return Done(null, names);
            at++;
        }

        string Word()
        {
            var start = at;
            while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '-')) at++;
            return text[start..at];
        }

        (TemplatePath, string)? Done(string? special, List<string> found) => (new(text[..at], up, special, found), text[at..].Trim());
    }
}
