using ReleaseTools;

try
{
    switch (args)
    {
        case ["pin", var prefix, var release]:
            // Bash captures stdout verbatim, including a Windows carriage return from WriteLine.
            Console.Write(DependencyPin.Select(Environment.CurrentDirectory, prefix, release));
            return 0;
        case ["verify", var package, var dependency, var version]:
            DependencyPin.Verify(package, dependency, version);
            return 0;
        case ["verify-activities", _] or ["verify-activities", _, "--publish"]:
            ActivitiesPackage.Verify(args[1], publish: args.Length == 3);
            return 0;
        case ["verify-symbols", var archive, var commit]:
            Symbols.Verify(archive, commit);
            return 0;
        default:
            Console.Error.WriteLine("Usage: ReleaseTools pin <tag-prefix> <release-version> | verify <nupkg> <dependency-id> <version> | verify-activities <nupkg> [--publish] | verify-symbols <nupkg> <commit>");
            return 2;
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
