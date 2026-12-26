using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Cli.Trail;

internal static class TrailCommand
{
    private const string Usage = """
        super audit verify <file or folder> --key <PEM file> [options]

        Checks audit chains that the Super audit trail wrote. The folder is a download of the storage
        container or bucket, or the local folder of a robot. The command reads every .jsonl file below it and
        compares each attached evidence file with its record.

          --key <PEM file>             Public key or certificate that may sign checkpoints. Repeat it for each key.
          --timestamp-ca <PEM file>    Require a timestamp on each checkpoint from an authority below this CA.
          --jobs <JSON file>           Report jobs without a chain. The file holds the output of super jobs.
          --from-job <ID>              Skip listed jobs with a lower ID, such as those before the trail was turned on.
          --to-job <ID>                Skip listed jobs with a higher ID, such as those after the downloaded files.
          --orchestrator <options>     The same with a live list. Put the options of super jobs after it, last.
          --skip-evidence              Do not look for attached evidence files, such as when only the records were downloaded.
          --json                       Write the result as JSON.

        The exit code is 0 for complete chains, 1 for a problem and 2 if the check could not run.
        """;

    private sealed record Options(string Path, List<string> Keys, string? TimestampCa, string? Jobs, long FromJob, long ToJob, string[]? Orchestrator, bool Json, bool SkipEvidence);

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token,
        Func<string[], CancellationToken, Task<JobList>>? list = null)
    {
        if (args is ["audit", "--help" or "-h"] or ["audit", "verify", "--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        if (Parse(args) is not { } options)
        {
            error.WriteLine(Usage);
            return 2;
        }
        try
        {
            var verifier = new ChainVerifier([.. options.Keys.Select(file => new TrustedKey(File.ReadAllText(file)))], Roots(options.TimestampCa));
            verifier.Verify(ChainFiles.Find(options.Path).SelectMany(file => ChainFiles.Read(file, token)), token);
            // Checked before the jobs, whose list can take a request.
            if (!options.SkipEvidence) verifier.CheckAttached(ChainFiles.Attached(options.Path), token);
            var listed = options.Jobs != null ? ReadJobs(File.ReadAllBytes(options.Jobs))
                : options.Orchestrator != null ? await (list ?? JobsCommand.ListAsync)(["jobs", .. options.Orchestrator], token) : null;
            // A job that a partial list leaves out would never be missed. A repeated one can hide that in the count.
            if (listed != null && (listed.Count != listed.Jobs.Count || listed.Jobs.DistinctBy(job => job.Key).Count() != listed.Jobs.Count))
                throw new InvalidDataException("The job list is incomplete or repeats a job. List the jobs again.");
            var jobs = listed?.Jobs.Where(job => job.Id >= options.FromJob && job.Id <= options.ToJob).ToDictionary(job => job.Key, job => job.State);
            if (jobs?.Count == 0 && listed!.Count > 0) throw new InvalidDataException("None of the listed jobs is in the range of --from-job and --to-job.");
            if (jobs != null) verifier.Reconcile(jobs);
            return Report(verifier, jobs?.Count, options, output);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            error.WriteLine(ex switch
            {
                InvalidDataException or OrchestratorException => ex.Message,
                FileNotFoundException missing => $"File not found: {missing.FileName}",
                DirectoryNotFoundException => "Folder not found.",
                OperationCanceledException when token.IsCancellationRequested => "Verification cancelled.",
                IOException or UnauthorizedAccessException => "Cannot read one of the files. Check its location and permissions.",
                // Transport and configuration errors may contain secrets.
                _ => "Cannot list jobs. Check the options, credentials, folder access and outbound HTTP settings."
            });
            return 2;
        }
    }

    private static Options? Parse(string[] args)
    {
        if (args is not ["audit", "verify", { Length: > 0 } path, ..] || path.StartsWith('-')) return null;
        var keys = new List<string>();
        string? ca = null, jobs = null;
        long? from = null, to = null;
        string[]? orchestrator = null;
        bool json = false, skip = false;
        for (int i = 3; i < args.Length; i++)
        {
            string? value = i + 1 < args.Length && !args[i + 1].StartsWith('-') && args[i + 1].Length > 0 ? args[i + 1] : null;
            switch (args[i])
            {
                case "--json" when !json: json = true; continue;
                case "--skip-evidence" when !skip: skip = true; continue;
                case "--key" when value != null: keys.Add(value); break;
                case "--timestamp-ca" when value != null && ca == null: ca = value; break;
                case "--jobs" when value != null && jobs == null: jobs = value; break;
                case "--from-job" when from == null && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long id): from = id; break;
                case "--to-job" when to == null && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long id): to = id; break;
                case "--orchestrator":
                    orchestrator = args[(i + 1)..];
                    i = args.Length;
                    break;
                default: return null;
            }
            i++;
        }
        return keys.Count == 0 || from > to || jobs != null && orchestrator != null || orchestrator is { Length: 0 } ||
            (from ?? to) != null && jobs == null && orchestrator == null ? null : new(path, keys, ca, jobs, from ?? 0, to ?? long.MaxValue, orchestrator, json, skip);
    }

    private static X509Certificate2Collection Roots(string? file)
    {
        var roots = new X509Certificate2Collection();
        if (file == null) return roots;
        try { roots.ImportFromPem(File.ReadAllText(file)); }
        catch (CryptographicException) { }
        return roots.Count > 0 ? roots : throw new InvalidDataException("The timestamp CA file has no PEM certificate.");
    }

    private static JobList ReadJobs(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return new(document.RootElement.GetProperty("count").GetInt64(), [.. document.RootElement.GetProperty("jobs").EnumerateArray()
                .Select(job => new OrchestratorJob(job.GetProperty("id").GetInt64(), job.GetProperty("key").GetGuid(), job.GetProperty("state").GetString() ?? "Unknown"))]);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("The job list must be the JSON output of super jobs.");
        }
    }

    private static int Report(ChainVerifier verifier, int? jobs, Options options, TextWriter output)
    {
        var problems = verifier.Findings.Where(finding => !finding.Note).ToArray();
        long records = verifier.Chains.Sum(chain => chain.Records);
        // Nothing to check is never a success. A wrong folder would look like a clean trail.
        bool empty = verifier.Chains.Count == 0 && problems.Length == 0;
        int files = verifier.Attached.Count;
        if (options.Json)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                Valid = problems.Length == 0 && !empty, Chains = verifier.Chains.Select(chain => new
                {
                    chain.Id, chain.Job, chain.Workflow, chain.Part, chain.Records, chain.End
                }), Jobs = jobs, Attached = files, AttachedChecked = !options.SkipEvidence, Findings = verifier.Findings
            }, JsonSerializerOptions.Web));
        }
        else
        {
            foreach (var finding in verifier.Findings)
            {
                string place = finding.File == null ? "" : finding.Line == null ? finding.File + " " : $"{finding.File}({finding.Line}) ";
                string chain = finding.Chain == null ? "" : $"chain {finding.Chain:D}{(finding.Sequence == null ? "" : $" record {finding.Sequence}")}: ";
                output.WriteLine($"{place}{(finding.Note ? "note" : "problem")} {finding.Kind} {chain}{finding.Message}");
            }
            output.WriteLine(empty ? "No audit chain was found."
                : $"Checked {records} records in {verifier.Chains.Count} chains{(jobs == null ? "" : $" and {jobs} jobs")}. " +
                  $"{(files == 0 ? "" : options.SkipEvidence ? $"{files} attached files were not checked. " : $"Compared {files} attached files. ")}{problems.Length} problems.");
        }
        return problems.Length == 0 && !empty ? 0 : 1;
    }
}
