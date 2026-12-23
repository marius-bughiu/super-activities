#:package Corvus.Text.Json@[5.8.15]
#:property PublishAot=false
// dotnet run --file ValidateSarif.cs -- sarif-schema-2.1.0.json output.sarif
using Corvus.Text.Json;
using Corvus.Text.Json.RuntimeEvaluator;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

if (args.Length != 2) throw new ArgumentException("Expected an OASIS schema file and a SARIF report.");

// OASIS SARIF 2.1.0 plus Errata 01. The schema is self-contained.
const string digest = "c3b4bb2d6093897483348925aaa73af03b3e3f4bd4ca38cef26dcb4212a2682e";
var bytes = File.ReadAllBytes(args[0]);
if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
    throw new InvalidDataException("SARIF schema digest mismatch.");

using var schema = JsonSchemaEvaluator.Compile(bytes, new JsonSchemaEvaluatorOptions
{
    DefaultDialect = JsonSchemaDialect.Draft4,
    CodeGeneration = JsonSchemaCodeGeneration.Disabled,
    CompileRegularExpressions = false,
    DocumentResolver = null,
    FallbackDocumentResolver = null,
    AssertFormat = true
});
string json = File.ReadAllText(args[1]);
if (!schema.Evaluate(json)) throw new InvalidDataException("Rejected the SARIF report.");

Reject(report => report["version"] = "2.0.0");
Reject(report => report["runs"]![0]!["tool"]!["driver"]!.AsObject().Remove("name"));
// Check nested constraints even when the analyzer reported no findings.
Reject(report => report["runs"]![0]!["results"] = JsonNode.Parse(
    """[{"message":{"text":"Sample"},"level":"critical"}]"""u8));
Reject(report => report["runs"]![0]!["results"] = JsonNode.Parse(
    """[{"message":{"text":"Sample"},"locations":[{"physicalLocation":{"artifactLocation":{"uri":"Main.xaml"},"region":{"startLine":0}}}]}]"""u8));
Console.WriteLine("Passed SARIF 2.1.0 validation and rejected four mutations.");

void Reject(Action<JsonObject> mutate)
{
    var report = JsonNode.Parse(json)!.AsObject();
    mutate(report);
    if (schema.Evaluate(report.ToJsonString())) throw new InvalidDataException("Accepted invalid SARIF.");
}
