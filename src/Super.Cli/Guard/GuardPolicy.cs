using System.Text.Json;

namespace Super.Cli.Guard;

/// <summary>From the mildest to the strictest answer. None leaves the decision to the agent's own permission flow.</summary>
internal enum Decision { Allow, None, Ask, Deny }

/// <summary>
/// Which commands an agent may run. The file format is docs/agent-guard/policy.schema.json. A policy that is
/// unreadable, has an unknown entry or names an unknown command is invalid as a whole.
/// </summary>
internal sealed class GuardPolicy
{
    private const int MaxBytes = 1024 * 1024;

    private readonly Dictionary<CommandClass, Decision> _classes = new()
    {
        [CommandClass.Local] = Decision.Allow,
        [CommandClass.Read] = Decision.Allow,
        [CommandClass.TenantWrite] = Decision.Ask,
        [CommandClass.Publish] = Decision.Ask,
        [CommandClass.Control] = Decision.Ask,
        [CommandClass.CredentialRead] = Decision.Deny,
        [CommandClass.Destructive] = Decision.Deny
    };
    private readonly Dictionary<string, Decision> _commands = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tenants = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The answer for a command that is not in the table or that cannot be read.</summary>
    internal Decision Unknown { get; private set; } = Decision.Deny;
    internal bool Pinned => _tenants.Count + _folders.Count > 0;

    internal static GuardPolicy Load(string? path, UipCommands commands)
    {
        var policy = new GuardPolicy();
        if (path == null) return policy;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) throw new InvalidDataException("The file does not exist.");
            if (file.Length > MaxBytes) throw new InvalidDataException("The file is larger than 1 MiB.");
            using var json = JsonDocument.Parse(File.ReadAllBytes(path), new() { AllowDuplicateProperties = false });
            policy.Read(json.RootElement, commands);
            return policy;
        }
        catch (JsonException ex) { throw new InvalidDataException($"The JSON is invalid near line {ex.LineNumber + 1}."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException("The file cannot be read.");
        }
    }

    private void Read(JsonElement root, UipCommands commands)
    {
        bool versioned = false;
        foreach (var item in Entries(root, "The policy"))
        {
            switch (item.Name)
            {
                case "$schema" when item.Value.ValueKind == JsonValueKind.String: break;
                case "version":
                    versioned = item.Value.ValueKind == JsonValueKind.Number && item.Value.TryGetInt32(out int version) && version == 1;
                    break;
                case "classes":
                    foreach (var entry in Entries(item.Value, "classes"))
                        _classes[UipCommands.Class(entry.Name) ?? throw Invalid($"classes has no class {Show(entry.Name)}.")] = Answer(entry);
                    break;
                case "commands":
                    foreach (var entry in Entries(item.Value, "commands"))
                        _commands[commands.Contains(entry.Name) ? entry.Name
                            : throw Invalid($"commands names {Show(entry.Name)}, which is not in the command table.")] = Answer(entry);
                    break;
                case "unknown":
                    Unknown = Answer(item) is var answer && answer != Decision.Allow ? answer : throw Invalid("unknown must be ask or deny.");
                    break;
                case "tenants": Names(item, _tenants); break;
                case "folders": Names(item, _folders); break;
                default: throw Invalid($"{Show(item.Name)} is not a policy entry.");
            }
        }
        if (!versioned) throw Invalid("version must be 1.");

        static JsonElement.ObjectEnumerator Entries(JsonElement value, string name) =>
            value.ValueKind == JsonValueKind.Object ? value.EnumerateObject() : throw Invalid($"{name} must be an object.");
        static Decision Answer(JsonProperty entry) => (entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null) switch
        {
            "allow" => Decision.Allow,
            "ask" => Decision.Ask,
            "deny" => Decision.Deny,
            _ => throw Invalid($"{Show(entry.Name)} must be allow, ask or deny.")
        };
        static void Names(JsonProperty entry, HashSet<string> names)
        {
            if (entry.Value.ValueKind != JsonValueKind.Array) throw Invalid($"{entry.Name} must be a list of names.");
            foreach (var name in entry.Value.EnumerateArray())
                if (name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()) || !names.Add(name.GetString()!))
                    throw Invalid($"{entry.Name} must be a list of different names.");
        }
        static string Show(string name) => name.Length is > 0 and <= 64 && GuardRecord.IsHarmless(name) ? $"\"{name}\"" : "an entry";
        static InvalidDataException Invalid(string message) => new(message);
    }

    /// <summary>The answer for one call, the rule that gave it and the reason to show.</summary>
    internal (Decision Decision, string Rule, string Reason) Evaluate(UipCall call, ResolvedCommand command)
    {
        if (command.Class is not { } kind)
            return (Unknown, "unknown", $"\"{GuardRecord.Describe(command)}\" is not a known command. {command.Problem}");
        if (command.IsHelp) return (Decision.Allow, "help", "It only prints help or the version.");
        if (kind is not (CommandClass.Local or CommandClass.Control) && Pin(call, kind) is { } pin)
            return (Decision.Deny, pin.Rule, $"\"{Name(command)}\" leaves the tenants or folders that the policy names. {pin.Problem}");

        // The longest entry wins, so a rule for one command can narrow or widen the rule for its group.
        for (string path = command.Path; ; path = path[..path.LastIndexOf(' ')])
        {
            if (_commands.TryGetValue(path, out var answer)) return (answer, "command: " + path, $"The policy has a rule for \"{path}\".");
            if (!path.Contains(' ')) break;
        }
        return (_classes[kind], "class: " + UipCommands.Name(kind), $"\"{Name(command)}\" {Effect(kind)}");

        static string Name(ResolvedCommand command) => command.Path.Length == 0 ? "uip" : "uip " + command.Path;
    }

    private static string Effect(CommandClass kind) => kind switch
    {
        CommandClass.Local => "works on local files.",
        CommandClass.Read => "reads from the tenant.",
        CommandClass.CredentialRead => "can print a credential.",
        CommandClass.TenantWrite => "changes or starts something in the tenant.",
        CommandClass.Publish => "publishes or deploys.",
        CommandClass.Destructive => "deletes or revokes something.",
        _ => "changes the sign-in or the CLI, or runs code of its own."
    };

    private (string Rule, string Problem)? Pin(UipCall call, CommandClass kind)
    {
        if (!Pinned) return null;
        string rule = _tenants.Count > 0 ? "tenants" : "folders";
        var words = call.Arguments;
        if (words.Any(word => word.Contains(ShellScript.Hole))) return (rule, "Write every argument out, without variables or patterns.");
        if (call.Assignments.Count > 0) return (rule, "Do not set environment variables for the call.");

        bool tenant = false, folder = false;
        for (int i = 0; i < words.Length; i++)
        {
            string word = words[i];
            if (word.Length < 2 || word[0] != '-') continue;
            if (word == "--") break;
            if (word[1] != '-')
            {
                if (word.AsSpan().IndexOfAny('t', 'f') > 0) return (rule, "Use --tenant and --folder-path instead of a short option.");
                continue;
            }
            int equals = word.IndexOf('=');
            string name = equals < 0 ? word : word[..equals];
            bool known = name is "--profile" or "--authority";
            if (known || name.Contains("organization", StringComparison.Ordinal))
                return (rule, $"{(known ? name : "--organization")} can select another tenant.");
            bool isTenant = name.Contains("tenant", StringComparison.Ordinal);
            bool isFolder = name.Contains("folder", StringComparison.Ordinal) && name != "--solution-folder";
            if (!(isTenant && _tenants.Count > 0 || isFolder && _folders.Count > 0)) continue;
            // An option such as --all-folders has no value, and the next word says nothing about it.
            if (!GuardRecord.Places.Contains(name))
                return (isTenant ? "tenants" : "folders", $"Use {(isTenant ? "--tenant" : "--folder-path")}. Other options can reach every {(isTenant ? "tenant" : "folder")}.");
            // The word could be the value of an option in front of it.
            if (i > 0 && words[i - 1].StartsWith('-') && !words[i - 1].Contains('='))
                return (rule, $"Write {name} directly after the command.");
            string? value = equals >= 0 ? word[(equals + 1)..] : i + 1 < words.Length ? words[i + 1] : null;
            if (value == null || !(isTenant ? _tenants : _folders).Contains(value))
                return (isTenant ? "tenants" : "folders", $"{name} does not name an allowed {(isTenant ? "tenant" : "folder")}.");
            tenant |= name == "--tenant";
            folder |= isFolder;
        }
        if (_tenants.Count > 0 && !tenant) return ("tenants", "Add --tenant with an allowed name.");
        // A read without a folder can span folders. It still ends at the rights of the signed-in identity.
        if (_folders.Count > 0 && !folder && kind != CommandClass.Read) return ("folders", "Add --folder-path with an allowed folder.");
        return null;
    }
}
