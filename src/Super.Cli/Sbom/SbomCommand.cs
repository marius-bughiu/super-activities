using System.Globalization;
using System.Text;
using Super.Extensions;

namespace Super.Cli.Sbom;

internal sealed record SbomCommand(string Target, BomFormat Format, string? Output, DateTimeOffset Timestamp,
    string? ConfigFile, string? Offline, string? Cache, string? Runtime, bool VerifySignatures)
{
    internal const string Usage = """
        super sbom <folder|project.json|.nupkg>
            [--format cyclonedx-1.6|cyclonedx-1.7|spdx-2.3] [--output <new file>]
            [--timestamp <YYYY-MM-DDTHH:mm:ssZ>] [--rid <runtime identifier>]
            [--configfile <nuget.config> | --offline <local feed folder>]
            [--cache <folder>] [--verify-signatures]

        Restore package references with the .NET SDK and inventory all DLLs without executing the workflow.
        Output defaults to CycloneDX 1.6 JSON on stdout. Supply a trusted NuGet configuration.
        Offline mode uses only the local feed and requires an empty cache.
        """;

    internal static SbomCommand Parse(string[] args)
    {
        if (args.Length < 2 || args[0] != "sbom" || !Value(args[1])) throw new ArgumentException();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            string key = args[i];
            string value = key switch
            {
                "--verify-signatures" => "true",
                "--format" or "--timestamp" or "--rid" or "--output" or "--configfile" or "--offline" or "--cache"
                    when ++i < args.Length && Value(args[i]) => args[i],
                _ => throw new ArgumentException()
            };
            if (!values.TryAdd(key, value)) throw new ArgumentException();
        }
        if (values.ContainsKey("--configfile") && values.ContainsKey("--offline")) throw new ArgumentException();
        var format = values.GetValueOrDefault("--format") switch
        {
            null or "cyclonedx-1.6" => BomFormat.CycloneDx16,
            "cyclonedx-1.7" => BomFormat.CycloneDx17,
            "spdx-2.3" => BomFormat.Spdx23,
            _ => throw new ArgumentException()
        };
        var timestamp = DateTimeOffset.UtcNow;
        if (values.TryGetValue("--timestamp", out var time) &&
            !DateTimeOffset.TryParseExact(time, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp))
            throw new ArgumentException();
        return new(Path.GetFullPath(args[1]), format, FileOption("--output"), timestamp,
            FileOption("--configfile"), FileOption("--offline"), FileOption("--cache"),
            values.GetValueOrDefault("--rid"), values.ContainsKey("--verify-signatures"));

        static bool Value(string value) => !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-');
        string? FileOption(string key) => values.TryGetValue(key, out string? value) ? Path.GetFullPath(value) : null;
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (args is ["sbom", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }

        SbomCommand options;
        try { options = Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            var automation = Automation.Load(options.Target, options.Runtime);
            var workspace = Directory.CreateTempSubdirectory("super-sbom-");
            Inventory inventory;
            try
            {
                var restore = new NuGetRestore(workspace.FullName, options);
                inventory = await restore.ResolveAsync(automation, token);
            }
            finally { workspace.Delete(recursive: true); }

            token.ThrowIfCancellationRequested();
            var json = SbomWriter.Write(inventory, options.Format);
            if (options.Output == null)
                output.Write(Encoding.UTF8.GetString(json));
            else
                await SaveAsync(options.Output, json, token);

            if (inventory.Packages.Prepend(inventory.Root).Any(p => p.Signature == "verification-failed"))
            {
                error.WriteLine("NuGet could not verify one or more package signatures. See the inventory.");
                return 1;
            }
            return 0;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Diagnostics from the SDK, I/O and parsers may contain credentials.
            error.WriteLine(ex switch
            {
                OperationCanceledException => "Inventory cancelled.",
                InvalidDataException => "Invalid project, package or restore. Check package sources, versions and cache.",
                System.Text.Json.JsonException => "Cannot read the project or restored dependency graph.",
                System.ComponentModel.Win32Exception => "The dotnet command and a .NET SDK are required.",
                _ => "Cannot generate inventory. Check the input, package cache and output path. Use a new output file."
            });
            return 2;
        }
    }

    private static async Task SaveAsync(string path, byte[] contents, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".super-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, contents, token);
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }
}
