#:package Corvus.Text.Json@[5.8.15]
#:property PublishAot=false
// dotnet run --file ValidateSbom.cs -- schema-directory output-directory
using Corvus.Text.Json;
using Corvus.Text.Json.RuntimeEvaluator;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

if (args.Length != 2) throw new ArgumentException("Expected schema directory and CLI output directory.");
var checksums = new Dictionary<string, string>
{
    ["1.6/bom-1.6.schema.json"] = "3e92dddbc30cf7f6a02b80f0942b1a4cfd4fb1c26f1dfc4310afa9d613cafb93",
    ["1.6/jsf-0.82.schema.json"] = "8bae002c25e723db7ee1f26afde680ae1a2b1a8f6b4b4b0fd65dc3becb090aae",
    ["1.6/spdx.schema.json"] = "baa9d3bd1ed57b6751b0887edead6b5063ff53ff7429cf85d476c6c94af0166e",
    ["1.7/bom-1.7.schema.json"] = "df472ef4aaf593904c479293723a1a5c191d6672715c93b3c0b5c318f3914221",
    ["1.7/jsf-0.82.schema.json"] = "8bae002c25e723db7ee1f26afde680ae1a2b1a8f6b4b4b0fd65dc3becb090aae",
    ["1.7/spdx.schema.json"] = "54a6288292bc6c90b0d3952f5f939f17436fa76704ffe68a46e5b78539c7cc1b",
    ["1.7/cryptography-defs.schema.json"] = "018ea7f78b5208ec647cfd10f669cc9c26aba6aceb79c4da7f9c0ef4c99b60de",
    ["spdx/spdx-schema.json"] = "239208b7ac287b3cf5d9a9af23f9d69863971102a5e1587a27a398b43490b89b"
};
foreach (var folder in new[] { "1.6", "1.7", "spdx" })
{
    // CycloneDX versions reference different SPDX enumerations at the same URI.
    var documents = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    foreach (var (path, expected) in checksums.Where(p => p.Key.StartsWith(folder + "/", StringComparison.Ordinal)))
    {
        var bytes = File.ReadAllBytes(Path.Combine(args[0], path));
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != expected)
            throw new InvalidDataException($"Schema digest mismatch for {path}.");
        documents.Add(JsonNode.Parse(bytes)!["$id"]!.GetValue<string>(), bytes);
    }
    var options = new JsonSchemaEvaluatorOptions
    {
        DefaultDialect = JsonSchemaDialect.Draft7,
        CodeGeneration = JsonSchemaCodeGeneration.Disabled,
        CompileRegularExpressions = false,
        DocumentResolver = documents.TryGetValue,
        FallbackDocumentResolver = null,
        AssertFormat = true
    };
    bool spdx = folder == "spdx";
    string id = spdx ? "http://spdx.org/rdf/terms/2.3" : $"http://cyclonedx.org/schema/bom-{folder}.schema.json";
    using var schema = JsonSchemaEvaluator.CompileFromUri(id, options);
    string prefix = spdx ? "spdx-2.3" : $"cyclonedx-{folder}";
    var files = Directory.GetFiles(args[1], prefix + "*.json");
    if (files.Length == 0) throw new InvalidDataException($"No {prefix} outputs.");
    foreach (var file in files.Order(StringComparer.Ordinal))
    {
        string json = File.ReadAllText(file);
        if (!schema.Evaluate(json)) throw new InvalidDataException($"Rejected {Path.GetFileName(file)}.");
        var doc = JsonNode.Parse(json)!.AsObject();
        doc.Remove(spdx ? "creationInfo" : "bomFormat");
        if (schema.Evaluate(doc.ToJsonString())) throw new InvalidDataException("Accepted missing required field.");
        doc = JsonNode.Parse(json)!.AsObject();
        if (spdx) doc["packages"]![0]!["primaryPackagePurpose"] = "OTHER-INVALID";
        else doc["metadata"]!["component"]!["type"] = "invalid";
        if (schema.Evaluate(doc.ToJsonString())) throw new InvalidDataException("Accepted invalid nested enum.");
        doc = JsonNode.Parse(json)!.AsObject();
        if (spdx) doc["packages"]![0]!["undefined"] = true;
        else doc["metadata"]!["component"]!["licenses"] = JsonNode.Parse("""[{"license":{"id":"not-an-spdx-license"}}]"""u8);
        if (schema.Evaluate(doc.ToJsonString())) throw new InvalidDataException("Accepted unsupported field or license.");
        Console.WriteLine($"Passed {Path.GetFileName(file)} and rejected three mutations.");
    }
}
