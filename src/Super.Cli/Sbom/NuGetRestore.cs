using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Versioning;

namespace Super.Cli.Sbom;

// Restore only a generated dependency list. Never build, evaluate the workflow
// project, load its assemblies, or run build targets from a previous restore.
internal sealed partial class NuGetRestore(string directory, SbomCommand options, Func<Stream, string> sha1)
{
    private readonly string _cache = options.Cache ?? Path.Combine(directory, "packages");
    private readonly string? _config = options.Offline == null ? options.ConfigFile : Path.Combine(directory, "offline.config");

    // The only part of NuGet's output that is safe to repeat. The rest can contain a path, an address or a credential.
    [GeneratedRegex(@"\berror (NU30[0-9]{2}): .*?'([A-Za-z0-9_][A-Za-z0-9_.-]{0,99}) ([0-9][A-Za-z0-9.-]{0,99})'", RegexOptions.CultureInvariant)]
    private static partial Regex SignatureError();

    /// <summary>A message if this line says that NuGet refused a package because of its signature, or null.</summary>
    internal static string? SignatureProblem(string line) => SignatureError().Match(line) is { Success: true } error
        ? $"NuGet refused {error.Groups[2]} {error.Groups[3]} because of its signature ({error.Groups[1]}). "
            + "Do not install this file. Download the package again from its original feed."
        : null;

    // NuGet, MSBuild and the SDK also read settings from every parent folder. The workspace is in the temporary
    // folder, which other users can share. Only administrators can add files to the root of the system drive.
    internal static readonly string Root = OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory)! : "/";

    private string? _refused;

    internal async Task<Inventory> ResolveAsync(Automation project, CancellationToken token)
    {
        if (options.Offline != null)
        {
            if (!Directory.Exists(options.Offline) || new Uri(options.Offline).IsUnc ||
                Directory.Exists(_cache) && Directory.EnumerateFileSystemEntries(_cache).Any())
                throw new InvalidDataException("Offline restore requires a local feed folder and an empty package cache.");
            new XElement("configuration", new XElement("packageSources", new XElement("clear"),
                new XElement("add", new XAttribute("key", "offline"), new XAttribute("value", options.Offline))))
                .Save(_config!);
        }
        var input = new XElement("Project",
            new XElement("PropertyGroup",
                // A fixed project ID can turn a real package of the same name into a restore cycle.
                new XElement("PackageId", $"Super.Restore.{Guid.NewGuid():N}"),
                new XElement("ImportDirectoryBuildProps", false), new XElement("ImportDirectoryBuildTargets", false),
                new XElement("ImportDirectoryPackagesProps", false), new XElement("ImportProjectExtensionProps", false),
                new XElement("ImportProjectExtensionTargets", false), new XElement("EnableDefaultItems", false),
                new XElement("DisableImplicitFrameworkReferences", true), new XElement("EnableWindowsTargeting", true),
                new XElement("AutomaticallyUseReferenceAssemblyPackages", false), new XElement("UseRidGraph", false),
                new XElement("RestoreEnablePackagePruning", false), new XElement("NuGetAudit", false),
                new XElement("RestoreRootConfigDirectory", Root),
                new XElement("TargetFramework", project.Framework), new XElement("RuntimeIdentifier", project.Runtime)),
            Import("Sdk.props"),
            new XElement("ItemGroup", project.Packages.Select(pair => new XElement("PackageReference",
                new XAttribute("Include", pair.Key), new XAttribute("Version", pair.Value), new XAttribute("IncludeAssets", "runtime")))),
            Import("Sdk.targets"));
        var file = Path.Combine(directory, "Inventory.csproj");
        input.Save(file);
        // The SDK uses the first global.json that it finds on the way up.
        await File.WriteAllTextAsync(Path.Combine(directory, "global.json"), "{}", token);
        if (!await RunAsync(["restore", file, "--packages", _cache, "--no-http-cache", "-v:q", "-noAutoResponse"], token))
            throw new InvalidDataException(_refused ?? "NuGet restore failed. Check the .NET SDK, runtime, version ranges, package sources and access.");

        using var assets = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "obj", "project.assets.json"), token));
        return await InventoryAsync(project, assets.RootElement, token);

        static XElement Import(string file) => new("Import", new XAttribute("Project", file), new XAttribute("Sdk", "Microsoft.NET.Sdk"));
    }

    private async Task<Inventory> InventoryAsync(Automation project, JsonElement assets, CancellationToken token)
    {
        var resolved = new Dictionary<string, (InventoryPackage Package, string Key)>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in assets.GetProperty("libraries").EnumerateObject())
        {
            token.ThrowIfCancellationRequested();
            var parts = library.Name.Split('/');
            if (parts.Length != 2 || !Automation.PackageId(parts[0]) || !VersionText(parts[1]) ||
                library.Value.GetProperty("type").GetString() != "package")
                throw new InvalidDataException("Unexpected NuGet library.");
            var id = parts[0].ToLowerInvariant();
            var version = parts[1].ToLowerInvariant();
            var file = LocatePackage(assets, id, version);
            InventoryPackage package;
            try { package = await InspectAsync(file, token); }
            catch (InvalidDataException) when (options.ForAudit)
            {
                package = new(parts[0], parts[1], null, "unreadable", null, null, [], []) { Unreadable = true, ArchiveFile = file };
            }
            if (!package.Name.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                !Normalize(package.Version).Equals(version, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Package identity does not match the restore graph.");
            resolved.Add(id, (package with { Version = parts[1] }, library.Name));
        }

        // Include dependencies visible to either the framework or its runtime
        // target. Use actual selected versions, never a requested range as an ID.
        string Reference(string name) => resolved.TryGetValue(name, out var item) ? item.Package.Purl :
            throw new InvalidDataException("Missing package in the restored dependency graph.");
        var edges = resolved.Values.ToDictionary(x => x.Key, _ => new SortedSet<string>(StringComparer.Ordinal));
        foreach (var target in assets.GetProperty("targets").EnumerateObject())
        foreach (var library in target.Value.EnumerateObject())
        {
            if (!library.Value.TryGetProperty("dependencies", out var dependencies)) continue;
            foreach (var dep in dependencies.EnumerateObject())
                edges[library.Name].Add(Reference(dep.Name));
        }

        var direct = project.Packages.Keys.Select(Reference).Order(StringComparer.Ordinal).ToArray();
        var root = project.Archive == null
            ? new InventoryPackage(project.Name, project.Version, null, "not-applicable", null, null, [], direct)
            : (await InspectAsync(project.Archive, token)) with { Dependencies = direct };
        var packages = resolved.Values.Select(x => x.Package with { Dependencies = edges[x.Key].ToArray() }).ToArray();
        return new(root, packages, options.Timestamp);
    }

    // NuGet writes the source of a package into this file, and takes its presence as proof of a complete installation.
    private const string Marker = ".nupkg.metadata";
    private const string CopiedMarker = ".source.json";

    /// <summary>The files that can name the feed of a package archive in a package folder.</summary>
    internal static string[] SourceFiles(string archive) => [Path.Combine(Path.GetDirectoryName(archive)!, Marker), archive + CopiedMarker];

    private string LocatePackage(JsonElement assets, string id, string version)
    {
        string relative = Path.Combine(id, version, $"{id}.{version}.nupkg");
        string destination = Path.Combine(_cache, relative);
        if (File.Exists(destination)) return destination;
        // A trusted NuGet configuration can satisfy a reference from a fallback
        // folder without populating the primary cache. Preserve such archives
        // for an offline replay if the caller requested a persistent cache.
        if (options.Offline == null)
        {
            foreach (var folder in assets.GetProperty("packageFolders").EnumerateObject())
            {
                string candidate = Path.Combine(folder.Name, relative);
                if (!File.Exists(candidate)) continue;
                if (options.Cache == null) return candidate;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                // A hierarchical local feed needs the manifest and hash next
                // to the archive. Leave the SDK's extraction marker untouched,
                // but keep the source that it names under another name.
                string spec = Path.Combine(id, version, id + ".nuspec");
                File.Copy(Path.Combine(folder.Name, spec), Path.Combine(_cache, spec));
                File.Copy(candidate + ".sha512", destination + ".sha512");
                string marker = Path.Combine(folder.Name, id, version, Marker);
                if (File.Exists(marker)) File.Copy(marker, destination + CopiedMarker, overwrite: true);
                File.Copy(candidate, destination);
                return destination;
            }
        }
        throw new InvalidDataException("A restored package archive is missing.");
    }

    private async Task<InventoryPackage> InspectAsync(string file, CancellationToken token)
    {
        var package = PackageArchive.Read(file, [], options.Format == BomFormat.Spdx23 ? sha1 : null);
        if (!Automation.PackageId(package.Name))
            throw new InvalidDataException("Invalid package identity.");
        package = package with { Version = Normalize(package.Version) };
        if (options.VerifySignatures && package.Signature == "signed-unverified")
        {
            bool verified = await RunAsync(["nuget", "verify", file, "--all"], token);
            return package with { Signature = verified ? "verified" : "verification-failed" };
        }
        return package;
    }

    private static bool VersionText(string value) => value.Length > 0 && char.IsAsciiDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '+');

    // NuGet removes metadata, expands short versions and strips a zero revision.
    internal static string Normalize(string version)
    {
        if (!VersionText(version) || !NuGetVersion.TryParse(version, out var number))
            throw new InvalidDataException("Invalid package version.");
        return number.ToNormalizedString();
    }

    private async Task<bool> RunAsync(string[] args, CancellationToken token)
    {
        var start = new ProcessStartInfo(ProgramPath.Find("dotnet"))
        {
            WorkingDirectory = Root, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        if (_config != null)
        {
            start.ArgumentList.Add("--configfile");
            start.ArgumentList.Add(_config);
        }
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        start.Environment["NUGET_PACKAGES"] = _cache;
        // MSBuild treats environment variables as case-insensitive properties.
        // A machine-wide override can otherwise replace even a cleared config.
        foreach (string key in start.Environment.Keys.ToArray())
            if (key.TrimStart('_').StartsWith("Restore", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("NUGET_FALLBACK_PACKAGES", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        if (options.Offline != null)
            start.Environment["NUGET_CERT_REVOCATION_MODE"] = "offline";
        // NuGet stops at the first changed package, but the audit checks and reports all of them itself.
        // Windows ignores this setting.
        if (options.ForAudit) start.Environment["DOTNET_NUGET_SIGNATURE_VERIFICATION"] = "false";

        using var process = Process.Start(start) ?? throw new InvalidDataException("Cannot start the .NET SDK.");
        process.StandardInput.Close();
        // Suppress both streams. Even a restore error can echo a feed credential.
        var stdout = ReadAsync(process.StandardOutput);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        finally { await Task.WhenAll(stdout, stderr); }
        return process.ExitCode == 0;

        async Task ReadAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync(CancellationToken.None) is { } line) _refused ??= SignatureProblem(line);
        }
    }
}
