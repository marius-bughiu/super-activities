namespace Super.Cli.Sbom;

internal enum BomFormat { CycloneDx16, CycloneDx17, Spdx23 }

internal sealed record Inventory(InventoryPackage Root, IReadOnlyList<InventoryPackage> Packages, DateTimeOffset Timestamp);

internal sealed record InventoryPackage(string Name, string Version, string? Sha256,
    string Signature, string? LicenseExpression, string? LicenseFile,
    IReadOnlyList<AssemblyFile> Files, IReadOnlyList<string> Dependencies)
{
    internal string Purl => $"pkg:nuget/{Uri.EscapeDataString(Name)}@{Uri.EscapeDataString(Version)}";
    internal VerificationCode? Verification { get; init; }
}

internal sealed record VerificationCode(string Value, IReadOnlyList<string> ExcludedFiles);

internal sealed record AssemblyFile(string Path, string Name, string? Version, string Sha256, string? Sha1);
