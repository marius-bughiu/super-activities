using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Json.Activities;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class FailureSchemaTests : IDisposable
{
    private const string StepName = "Check amount";
    private const string Message = "Synthetic amount check failed";
    private const string Enable = "SUPER_FAILURE_SNAPSHOT";
    private const string Destination = "SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY";
    private static readonly string Schema = ReadSchema("failure-snapshot");
    private static readonly string FlightSchema = ReadSchema("flight-recorder");
    private readonly DirectoryInfo _folder = FlightFilesTests.TemporaryFolder();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Enable, null);
        Environment.SetEnvironmentVariable(Destination, null);
        _folder.Delete(recursive: true);
    }

    [Fact]
    public void EmbeddedFlightSchemaMatchesTheStandaloneContract()
    {
        // Keep this document usable offline. Only the resource identity and
        // location of internal references change when embedding the schema.
        var expected = JsonNode.Parse(FlightSchema.Replace("#/$defs/", "#/$defs/flightRecorder/$defs/",
            StringComparison.Ordinal))!.AsObject();
        expected.Remove("$id");
        expected.Remove("$schema");
        var actual = JsonNode.Parse(Schema)!["$defs"]!["flightRecorder"];
        Assert.True(JsonNode.DeepEquals(expected, actual));
    }

    [Fact]
    public void UnhandledFailureWritesOneConformingSnapshotAndPreservesTheWorkflowError()
    {
        var root = new Sequence { Activities = { Failure() } };

        var error = Assert.Throws<InvalidOperationException>(() => Invoke(root));

        Assert.Equal(Message, error.Message);
        string json = File.ReadAllText(SingleSnapshot());
        var snapshot = Check(json, "unhandled");
        Assert.Equal("available", snapshot.GetProperty("sourceStatus"u8).GetString());
        Assert.Contains(snapshot.GetProperty("activityPath"u8).EnumerateArray(),
            frame => frame.GetProperty("displayName"u8).GetString() == StepName);

        Reject(s => s["schemaVersion"] = "2.0.0");
        Reject(s => s["reason"] = "test");
        Reject(s => s["unexpected"] = true);
        Reject(s => s.Remove("screenshotReference"));
        Reject(s => s["environment"]!["sessionType"] = "invalid");
        Reject(s => s["activityPath"]![0]!.AsObject().Remove("idRefUnavailable"));
        Reject(s => s["activityPath"] = JsonSerializer.SerializeToNode(Enumerable.Repeat(s["activityPath"]![0], 65)));
        Reject(s => s["exceptions"] = JsonSerializer.SerializeToNode(Enumerable.Repeat(s["exceptions"]![0], 9)));
        Reject(s => s["exceptions"]![0]!["stack"] = JsonSerializer.SerializeToNode(Enumerable.Repeat("frame", 33)));
        Reject(s => s["exceptions"]![0]!["parent"] = true);
        Reject(s => s["arguments"]!["sample"] = 123);
        Reject(s => s["variables"]!["sample"] = new string('x', 513));
        Reject(s => s["variables"] = JsonSerializer.SerializeToNode(
            Enumerable.Range(1, 33).ToDictionary(i => $"item{i}", _ => "x")));
        Reject(s => s["flightRecorder"]!["dropped"] = -1);

        void Reject(Action<JsonObject> change)
        {
            var changed = JsonNode.Parse(json)!.AsObject();
            change(changed);
            Assert.NotEmpty(JsonSchemaValidator.Validate(changed.ToJsonString(), Schema));
        }
    }

    [Fact]
    public void CatchSavesOneManualSnapshotAndReturnsItsPathAndJson()
    {
        var caught = new DelegateInArgument<Exception>("caught");
        var saved = new Variable<bool>();
        var path = new Variable<string>();
        var json = new Variable<string>();
        var results = new List<Result>();
        var root = new Sequence
        {
            Variables = { saved, path, json },
            Activities =
            {
                new TryCatch
                {
                    Try = Failure(),
                    Catches =
                    {
                        new Catch<Exception>
                        {
                            Action = new ActivityAction<Exception>
                            {
                                Argument = caught,
                                Handler = new SaveFailureSnapshot
                                {
                                    Failure = new InArgument<Exception>(c => caught.Get(c)),
                                    Saved = saved, FilePath = path, Json = json
                                }
                            }
                        }
                    }
                },
                new AddToCollection<Result>
                {
                    Collection = new InArgument<ICollection<Result>>(_ => results),
                    Item = new InArgument<Result>(c => new Result(saved.Get(c), path.Get(c), json.Get(c)))
                }
            }
        };

        Invoke(root);

        var result = Assert.Single(results);
        Assert.True(result.Saved);
        Assert.Equal(SingleSnapshot(), result.Path);
        Assert.Equal(File.ReadAllText(result.Path).TrimEnd(), result.Json.TrimEnd());
        Check(result.Json, "manual");
    }

    private static string ReadSchema(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name, "1.0.0.schema.json"));

    private static Throw Failure() => new()
    {
        DisplayName = StepName,
        Exception = new InArgument<Exception>(_ => new InvalidOperationException(Message))
    };

    private void Invoke(Activity root)
    {
        Environment.SetEnvironmentVariable(Enable, "true");
        Environment.SetEnvironmentVariable(Destination, _folder.FullName);
        new WorkflowInvoker(root).UseSuperExtensions(root, [new FlightRecorderExtension()])
            .Invoke(TimeSpan.FromSeconds(15));
    }

    private string SingleSnapshot() => Assert.Single(_folder.GetFiles("super-failure-*.json")).FullName;

    internal static void Validate(string json) => Assert.Empty(JsonSchemaValidator.Validate(json, Schema));

    private static JsonElement Check(string json, string reason)
    {
        Validate(json);
        using var document = JsonDocument.Parse(json);
        var snapshot = document.RootElement;
        Assert.Equal(reason, snapshot.GetProperty("reason"u8).GetString());
        Assert.True(snapshot.GetProperty("eventTime"u8).TryGetDateTimeOffset(out _));
        Assert.Contains(snapshot.GetProperty("exceptions"u8).EnumerateArray(),
            error => error.GetProperty("type"u8).GetString() == typeof(InvalidOperationException).FullName);
        var flight = snapshot.GetProperty("flightRecorder"u8);
        Assert.Empty(JsonSchemaValidator.Validate(flight, FlightSchema));
        foreach (var field in new[] { "workflowInstanceId", "jobId", "traceId" })
            Assert.Equal(snapshot.GetProperty(field).GetString(), flight.GetProperty(field).GetString());
        Assert.Equal(flight.GetProperty("count"u8).GetInt32(), flight.GetProperty("transitions"u8).GetArrayLength());
        return snapshot.Clone();
    }

    private sealed record Result(bool Saved, string Path, string Json);
}
