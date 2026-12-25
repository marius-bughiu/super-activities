namespace Super.Shared;

// The redaction of a run and the output of the CLI withhold the values of the same names.
internal static class SensitiveNames
{
    internal static readonly string[] Default =
        ["password", "pwd", "secret", "token", "key", "credential", "authorization", "cookie"];

    internal static bool Match(string name) =>
        Default.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase));
}
