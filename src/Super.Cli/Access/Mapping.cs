using System.Text.Json;

namespace Super.Cli.Access;

/// <summary>Names of columns in an export and names of accounts that differ from the ones in Orchestrator.</summary>
internal sealed class Mapping
{
    private const int MaxBytes = 16 * 1024 * 1024;

    internal Dictionary<string, string> Columns { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> Accounts { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<Mapping> LoadAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw Invalid();
        try
        {
            using var json = await JsonDocument.ParseAsync(stream, default, token);
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
            var mapping = new Mapping();
            foreach (var part in json.RootElement.EnumerateObject())
            {
                var names = part.Name switch { "columns" => mapping.Columns, "accounts" => mapping.Accounts, _ => throw Invalid() };
                if (part.Value.ValueKind != JsonValueKind.Object) throw Invalid();
                foreach (var entry in part.Value.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.Value.GetString())) throw Invalid();
                    string value = entry.Value.GetString()!;
                    if (names == mapping.Columns) value = EventRecord.Resolve(value) ?? throw new InvalidDataException("The mapping names a field that the report does not use.");
                    if (!names.TryAdd(entry.Name, value)) throw Invalid();
                }
            }
            return mapping;
        }
        // The message of the parser can repeat a part of the text.
        catch (JsonException) { throw Invalid(); }

        static InvalidDataException Invalid() => new("The mapping file needs a JSON object with columns, accounts or both. Each holds pairs of names.");
    }

    /// <summary>
    /// The account behind an event. The name that a workflow gave to its robot comes first if it is known. The user of the
    /// operating system is always there, but often has another name than the account.
    /// </summary>
    internal Func<string?, string?, string?> AccountOf(Grants? grants)
    {
        var known = grants?.Folders.SelectMany(folder => folder.Accounts).Select(account => account.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (robot, user) =>
        {
            string? Name(string? name)
            {
                if (string.IsNullOrWhiteSpace(name)) return null;
                // A mapping can say who a token of the redaction policy is. Without it, the event names nobody.
                string account = Accounts.GetValueOrDefault(name.Trim(), name.Trim());
                return SafeText.IsHidden(account) ? null : account;
            }
            string? first = Name(robot), second = Name(user);
            return first == null || second != null && known != null && !known.Contains(first) && known.Contains(second) ? second : first;
        };
    }
}
