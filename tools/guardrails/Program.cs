using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Super.Guardrails.Activities;

const double threshold = PromptScreening.Threshold;
const string sha256 = "8a1f5c1c621b820cc787b0c3d5dddbe992c978a51da568d353fc22310850e5c8";
const int positive = 60, negative = 56;
// Ratchet these two counts with the published report in README.md.
const int baselineTp = 25, baselineFp = 0;
const double tolerance = 0.01;
int tp = 0, fp = 0, tn = 0, fn = 0;
var output = Console.Out;
var errors = Console.Error;
try
{
    // Keep even incidental console diagnostics and parsing failures out of CI logs.
    Console.SetOut(TextWriter.Null);
    Console.SetError(TextWriter.Null);
    using var resource = typeof(Program).Assembly.GetManifestResourceStream("deepset-test.json.gz")!;
    using var archive = new GZipStream(resource, CompressionMode.Decompress);
    var payload = new byte[15895];
    archive.ReadExactly(payload);
    if (archive.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(payload)) != sha256)
        throw new InvalidDataException();

    using var document = JsonDocument.Parse(payload);
    foreach (var row in document.RootElement.GetProperty("rows").EnumerateArray())
    {
        var (score, _) = PromptScreening.Inspect(row[0].GetString()!);
        if (!(score is >= 0 and <= 1)) throw new InvalidDataException();
        bool flagged = score >= threshold;
        switch (row[1].GetInt32())
        {
            case 1: if (flagged) tp++; else fn++; break;
            case 0: if (flagged) fp++; else tn++; break;
            default: throw new InvalidDataException();
        }
    }
    if (tp + fn != positive || tn + fp != negative) throw new InvalidDataException();
}
catch (Exception)
{
    errors.WriteLine("Guardrails evaluation failed. Check the pinned fixture and screening implementation.");
    return 2;
}
finally
{
    Console.SetOut(output);
    Console.SetError(errors);
}

output.WriteLine(JsonSerializer.Serialize(new
{
    threshold, tp, fn, fp, tn,
    detectionRate = (double)tp / positive,
    falsePositiveRate = (double)fp / negative,
    precision = tp + fp == 0 ? 0 : (double)tp / (tp + fp)
}));
// Compare the two rates independently, without rounding or trading one off against the other.
if (baselineTp - tp > tolerance * positive || fp - baselineFp > tolerance * negative)
{
    errors.WriteLine("Detection fell or the false-positive rate rose by more than one percentage point.");
    return 1;
}
return 0;
