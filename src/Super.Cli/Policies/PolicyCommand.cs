using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Cli.Dependencies;
using Super.Extensions;
using Super.Shared;

namespace Super.Cli.Policies;

internal static class PolicyCommand
{
    internal const string Usage = """
        super policy lint <policy.json|signed policy> [--keys <SHA-256 pins>]
        super policy test <policy.json|signed policy> <settings.json>
        super policy sign <policy.json> --out <new file>
            --key <PEM file> | --key-env <variable name> [--password-env <variable name>]

        For a key that never leaves an HSM or a key service, sign in two steps:
        super policy sign <policy.json> --public-key <PEM file or certificate> --signing-input <new file>
        super policy sign --signing-input <file> --signature <file> --out <new file>

        sign refuses a policy with problems and prints the pin of its key for Super.Policy.Keys.
        lint finds unknown settings, values that a policy cannot have, and contradictions.
        test shows what the policy makes of the settings in a flat JSON file.
        Exit codes: 0 no findings, 1 findings, 2 invalid input or failure, 3 incomplete.
        """;

    internal static int Run(string[] args, TextWriter output, TextWriter error, Func<string, string?> environment, TimeProvider? time = null)
    {
        if (args is ["policy", "--help" or "-h"] or ["policy", _, "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        try
        {
            var (files, options) = Parse(args);
            string? Option(string name) => options.GetValueOrDefault(name);
            switch (args[1])
            {
                case "lint" when files.Count == 1 && Only("--keys"):
                    return Lint(Load(files[0], Option("--keys"), output), output, (time ?? TimeProvider.System).GetUtcNow());
                case "test" when files.Count == 2 && Only(): return Test(Load(files[0], null, output), files[1], output);
                case "sign" when files.Count == 1 && Only("--key", "--key-env", "--password-env", "--out") &&
                    Option("--out") != null && Option("--key") == null != (Option("--key-env") == null):
                {
                    string Secret(string name) => environment(name) is { Length: > 0 } value ? value
                        : throw new InvalidDataException("The environment variable for the key or its password is not set.");
                    var pem = Option("--key") is { } file ? ReadText(file) : Secret(Option("--key-env")!);
                    using var key = PolicySigner.ReadPrivate(pem, Option("--password-env") is { } name ? Secret(name) : null);
                    if (ReadPayload(files[0], output) is not { } payload) return 1;
                    return Save(Option("--out")!, PolicySigner.Sign(payload, key), output);
                }
                case "sign" when files.Count == 1 && Only("--public-key", "--signing-input") && options.Count == 2:
                {
                    using var key = PolicySigner.ReadPublic(ReadText(Option("--public-key")!));
                    if (ReadPayload(files[0], output) is not { } payload) return 1;
                    Write(Option("--signing-input")!, PolicySigner.Prepare(payload, key));
                    output.WriteLine($"Sign the exact bytes of the new file with {(key is ECDsa ? SignedDocument.Ecdsa : SignedDocument.RsaPss)}.");
                    return 0;
                }
                case "sign" when files.Count == 0 && Only("--signing-input", "--signature", "--out") && options.Count == 3:
                    return Save(Option("--out")!, PolicySigner.Complete(ReadText(Option("--signing-input")!), ReadSignature(Option("--signature")!)), output);
                default: throw new ArgumentException();
            }

            bool Only(params string[] names) => options.Keys.All(names.Contains);
        }
        catch (ArgumentException)
        {
            error.WriteLine(Usage);
            return 2;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Only these two types carry text of this tool. Others can contain a path or a part of the input.
            error.WriteLine(ex is InvalidDataException or PolicyException ? Printable.Clean(ex.Message)
                : ex is CryptographicException ? "The key cannot sign. Use a private key."
                : "Cannot read or write a file. Check the paths and use a new output file.");
            return 2;
        }
    }

    private static (List<string> Files, Dictionary<string, string> Options) Parse(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException();
        var files = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(args[i])) throw new ArgumentException();
            if (!args[i].StartsWith('-')) files.Add(args[i]);
            else if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-') || !options.TryAdd(args[i - 1], args[i]))
                throw new ArgumentException();
        }
        return (files, options);
    }

    /// <summary>Read a policy before or after signing. A signature must always match, even if nobody named a key.</summary>
    private static SuperPolicy Load(string path, string? keys, TextWriter output)
    {
        var bytes = ReadFile(path);
        bool signed = bytes.AsSpan().TrimStart(" \t\r\n"u8) is not [(byte)'{', ..];
        if (!signed && keys != null) throw new InvalidDataException("The policy has no signature to check against --keys.");
        SignedDocument? document = null;
        if (signed)
        {
            var text = Encoding.UTF8.GetString(bytes);
            if (keys == null) document = SignedDocument.Open(text);
            else
            {
                var pins = SettingList.Split(keys, typeNames: false).Select(pin => pin.ToLowerInvariant()).ToArray();
                if (pins.Length == 0 || !pins.All(SignedDocument.ValidPin)) throw new InvalidDataException("A pin has 64 hexadecimal digits.");
                document = SignedDocument.Verify(text, pins);
            }
        }
        var policy = SuperPolicy.Parse(document?.Payload ?? bytes);
        Describe(policy, output);
        if (document != null) output.WriteLine($"Signed with {document.Algorithm} by key {document.Pin}{(keys == null ? "" : ", which is pinned")}.");
        return policy;
    }

    private static void Describe(SuperPolicy policy, TextWriter output) =>
        output.WriteLine($"Policy {policy.Stamp.Id} version {policy.Stamp.Version}, SHA-256 {policy.Stamp.Sha256}");

    private static int Lint(SuperPolicy policy, TextWriter output, DateTimeOffset? now)
    {
        foreach (var problem in policy.Problems) output.WriteLine($"{Printable.Clean(problem.Name)}: {problem.Text}");
        bool expired = now is { } time && policy.Expired(time);
        if (expired) output.WriteLine("notAfter: The last valid time is over.");
        int count = policy.Problems.Count + (expired ? 1 : 0);
        if (count == 0) output.WriteLine($"No problems in {policy.Keys.Count} settings.");
        return count == 0 ? 0 : 1;
    }

    // An author wants to see a mistake before the signature, not in the log of every Robot.
    private static byte[]? ReadPayload(string path, TextWriter output)
    {
        var bytes = ReadFile(path);
        var policy = SuperPolicy.Parse(bytes);
        Describe(policy, output);
        return Lint(policy, output, null) == 0 ? bytes : null;
    }

    private static int Test(SuperPolicy policy, string path, TextWriter output)
    {
        var settings = ReadSettings(path);
        bool findings = policy.Problems.Count > 0, incomplete = false;
        if (findings) Lint(policy, output, null);
        // The policy can change these two without naming them.
        var keys = policy.Keys.ToList();
        void Add(string key, bool affected) { if (affected && settings.ContainsKey(key) && !keys.Contains(key)) keys.Add(key); }
        Add(PolicySetting.AllowedTypes, policy.Required().Count > 0 || policy.Find(PolicySetting.ForbiddenTypes) != null);
        Add(PolicySetting.Rules, policy.Find(PolicySetting.LevelLimit) != null);
        foreach (var key in keys)
        {
            settings.TryGetValue(key, out var current);
            string result;
            if (IsAsset(current))
            {
                incomplete = true;
                result = "applies to the value of the asset, which this tool does not read";
            }
            else if (key == PolicySetting.Rules)
            {
                result = DescribeRules(policy, settings, current, out bool lowered, out bool unknown);
                findings |= lowered;
                incomplete |= unknown;
            }
            else
            {
                var (text, overrides) = policy.Apply(key, current);
                // The policy adds what it requires and takes away what it forbids. Without a list every type may run.
                if (key == PolicySetting.AllowedTypes && !string.IsNullOrWhiteSpace(current))
                {
                    var listed = SettingList.Split(text!, typeNames: true);
                    var types = listed.Union(policy.Required()).Except(policy.List(PolicySetting.ForbiddenTypes)).ToArray();
                    if (!types.ToHashSet().SetEquals(listed)) (text, overrides) = (PolicySetting.Write(types), true);
                }
                findings |= overrides;
                result = string.IsNullOrWhiteSpace(text) ? "has no value, and the policy adds none"
                    : text == current ? $"stays {text}" : current == null ? $"becomes {text}" : $"{(overrides ? "is overridden" : "is extended")} from {current} to {text}";
                if (key == "Super.Extensions.RedactionPolicy" && TooManyPatterns(text))
                {
                    findings = true;
                    result += ". More than eight patterns make it invalid, and Super then withholds everything";
                }
            }
            output.WriteLine($"{key} {Printable.Clean(result, 2000)}");
        }
        if (Limit(policy, settings) is { } limit && settings.TryGetValue(CaptureLevel, out var level) && !string.IsNullOrWhiteSpace(level))
        {
            bool above = PolicySetting.LevelIndex(level.Trim()) > PolicySetting.LevelIndex(limit);
            findings |= above;
            incomplete |= IsAsset(level);
            output.WriteLine($"{CaptureLevel} " + Printable.Clean(IsAsset(level) ? $"is an asset, which this tool does not read. The limit is {limit}"
                : above ? $"is overridden from {level} to {limit}" : $"stays {level}", 2000));
        }
        // A project has a budget of its own below the limit.
        if (policy.Find(PolicySetting.BudgetLimit) is { } budgets && settings.TryGetValue(AiBudget, out var budget) && !string.IsNullOrWhiteSpace(budget))
        {
            var (text, lowered) = AiBudgets.Lower(budgets, budget);
            findings |= lowered;
            incomplete |= IsAsset(budget);
            output.WriteLine($"{AiBudget} " + Printable.Clean(IsAsset(budget) ? "is an asset, which this tool does not read"
                : lowered ? $"is overridden from {budget} to {text}" : $"stays {budget}", 2000));
        }
        return findings ? 1 : incomplete ? 3 : 0;
    }

    private const string CaptureLevel = "Super.Extensions.CaptureLevel", AiBudget = "Super.Governance.AiBudget";

    private static bool IsAsset(string? value) => value?.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The limit that applies to the project, or null if the policy sets none.</summary>
    private static string? Limit(SuperPolicy policy, Dictionary<string, string> settings) => policy.Find(PolicySetting.LevelLimit) == null ? null
        : policy.Apply(PolicySetting.LevelLimit, settings.GetValueOrDefault(PolicySetting.LevelLimit)).Text?.Trim() is { } text &&
            PolicySetting.LevelIndex(text) >= 0 ? text : null;

    private static string DescribeRules(SuperPolicy policy, Dictionary<string, string> settings, string? current, out bool lowered, out bool unknown)
    {
        lowered = unknown = false;
        if (string.IsNullOrWhiteSpace(current)) return "limits each activity that one of its rules names";
        try
        {
            // A rule without a level takes the default of the volume policy.
            string? defaultLevel = null;
            if (settings.TryGetValue("Super.Extensions.VolumePolicy", out var volume) && !string.IsNullOrWhiteSpace(volume))
            {
                if (IsAsset(volume)) unknown = true;
                else
                {
                    using var document = JsonDocument.Parse(volume);
                    if (document.RootElement.TryGetProperty("defaultLevel", out var level)) defaultLevel = level.GetString();
                }
            }
            var (rules, possible) = ActivityRuleCheck.Compare(policy.Find(PolicySetting.Rules), current, Limit(policy, settings), defaultLevel);
            lowered = rules.Count > 0;
            unknown |= possible.Count > 0;
            var parts = new List<string>();
            if (rules.Count > 0) parts.Add($"overrides {Rules(rules)} of the project");
            if (possible.Count > 0) parts.Add($"can override {Rules(possible)} of the project. That depends on the activities, which this tool does not read");
            return parts.Count == 0 ? "overrides no rule of the project" : string.Join(" and ", parts);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            lowered = true;
            return "applies, but Super cannot read the rules or the volume policy of the project and then records no activity";
        }

        static string Rules(List<int> numbers) => (numbers.Count == 1 ? "rule " : "rules ") + string.Join(", ", numbers);
    }

    private static bool TooManyPatterns(string? redaction)
    {
        try
        {
            using var document = JsonDocument.Parse(redaction ?? "{}");
            return document.RootElement.TryGetProperty("patterns", out var patterns) && patterns.GetArrayLength() > 8;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    /// <summary>The form of the machine file. A list or an object can also stand there as JSON.</summary>
    private static Dictionary<string, string> ReadSettings(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(ReadFile(path));
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in document.RootElement.EnumerateObject())
                result.Add(item.Name, item.Value.ValueKind == JsonValueKind.String ? item.Value.GetString()! : item.Value.GetRawText());
            return result;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("The settings must be one JSON object with a value for each setting key.");
        }
    }

    private static byte[] ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > SignedDocument.MaxLength) throw new InvalidDataException("An input file is larger than 256 KiB.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static string ReadText(string path) => Encoding.UTF8.GetString(ReadFile(path));

    // Some key services print the signature as Base64. No binary signature consists of these characters only.
    private static byte[] ReadSignature(string path)
    {
        var bytes = ReadFile(path);
        if (!bytes.All(static item => char.IsAsciiLetterOrDigit((char)item) || item is (byte)'+' or (byte)'/' or (byte)'-' or (byte)'_' or (byte)'='
            or (byte)'\r' or (byte)'\n')) return bytes;
        var text = Encoding.ASCII.GetString(bytes).Replace("\r", "").Replace("\n", "").TrimEnd('=').Replace('-', '+').Replace('_', '/');
        try { return Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '=')); }
        catch (FormatException) { throw new InvalidDataException("The signature is neither binary nor Base64."); }
    }

    private static int Save(string path, string document, TextWriter output)
    {
        var signed = SignedDocument.Open(document);
        // The signing input is a file that anybody can change between the two steps.
        var policy = SuperPolicy.Parse(signed.Payload);
        if (policy.Problems.Count > 0) return Lint(policy, output, null);
        Write(path, document);
        output.WriteLine($"Signed policy {policy.Stamp.Id} version {policy.Stamp.Version} with {signed.Algorithm}. Key pin {signed.Pin}");
        return 0;
    }

    // Never replaces a file, because the names of a key and its output are easy to swap.
    private static void Write(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        stream.Write(Encoding.ASCII.GetBytes(text));
    }
}
