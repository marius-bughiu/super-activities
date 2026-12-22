using ReleaseTools;

try
{
    switch (args)
    {
        case ["pin", _, _] or ["pin", _, _, "--check-source"]:
            // Bash captures stdout verbatim, including a Windows carriage return from WriteLine.
            Console.Write(DependencyPin.Select(Environment.CurrentDirectory, args[1], args[2], checkSource: args.Length == 4));
            return 0;
        case ["verify", var package, var dependency, var version]:
            DependencyPin.Verify(package, dependency, version);
            return 0;
        case ["verify-pins", var file, .. var pins]:
            DependencyPin.VerifyPins(file, pins);
            return 0;
        case ["verify-activities", _] or ["verify-activities", _, "--publish"]:
            ActivitiesPackage.Verify(args[1], publish: args.Length == 3);
            return 0;
        case ["verify-symbols", var archive, var commit]:
            Symbols.Verify(archive, commit);
            return 0;
        case ["sbom", _, _, _] or ["sbom", _, _, _, "--siblings", _]:
            Sbom.Generate(args[1], args[2], args[3], args.Length == 6 ? args[5] : null);
            return 0;
        default:
            Console.Error.WriteLine("Usage: ReleaseTools pin <tag-prefix> <release-version> [--check-source] | verify <nupkg> <dependency-id> <version> | verify-pins <nupkg> [<dependency-id> <version>]... | verify-activities <nupkg> [--publish] | verify-symbols <nupkg> <commit> | sbom <nupkg> <project.assets.json> <output.cdx.json> [--siblings <directory>]");
            return 2;
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
