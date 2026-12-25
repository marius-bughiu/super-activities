namespace Super.Shared;

// Which files of a project can hold a configuration, and what they say. SUPER-SEC-002 and super scan read the same ones.
internal static class ConfigurationFiles
{
    internal const int MaxBytes = 2 * 1024 * 1024;

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".json", ".config", ".settings", ".xml", ".yaml", ".yml", ".ini", ".env", ".properties", ".toml", ".pem", ".key" };

    // Generated or private to a machine. Studio leaves these folders out of the package.
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { ".local", ".git", ".objects", ".screenshots", ".tmh", ".nuget", ".vs", "node_modules", "bin", "obj" };

    internal static bool IsSkipped(string folder) => Skipped.Contains(folder);

    // Input and output data is often a large workbook. Only a configuration workbook counts.
    internal static bool IsConfiguration(string name) => Extensions.Contains(Path.GetExtension(name))
        || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)
        || IsWorkbook(name) && (name.Contains("config", StringComparison.OrdinalIgnoreCase) || name.Contains("settings", StringComparison.OrdinalIgnoreCase))
            && !name.StartsWith("~$", StringComparison.Ordinal);

    // The values, or null for a workbook over the limit, because half of one is useless. A longer text file is
    // read up to the limit.
    internal static List<FileEntry>? Read(string name, Stream stream, SecretScanner names)
    {
        if (IsWorkbook(name))
            return stream.Length > MaxBytes ? null : WorkbookText.Read(stream);
        using var reader = new StreamReader(stream);
        var text = new char[Math.Min(stream.Length, MaxBytes)];
        return ConfigurationText.Read(name, new(text, 0, reader.ReadBlock(text)), names);
    }

    private static bool IsWorkbook(string name) => Path.GetExtension(name).ToLowerInvariant() is ".xlsx" or ".xlsm";
}
