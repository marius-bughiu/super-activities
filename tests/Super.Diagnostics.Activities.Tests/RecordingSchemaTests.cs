using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Json.Activities;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class RecordingSchemaTests : IDisposable
{
    private const string FailureName = "Check amount";
    private const string PrivateMessage = "synthetic-exception-canary";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private static readonly string Schema = File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "flight-recorder", "1.0.0.schema.json"));
    private readonly DirectoryInfo _folder = FlightFilesTests.TemporaryFolder();

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void CatchCanReadTheCurrentRecordingWithoutAnAutomaticWrite()
    {
        var enabled = new Variable<bool>();
        var json = new Variable<string>();
        var count = new Variable<int>();
        var dropped = new Variable<long>();
        var readings = new List<Reading>();
        var root = new Sequence
        {
            Variables = { enabled, json, count, dropped },
            Activities =
            {
                new TryCatch
                {
                    Try = Failure(),
                    Catches =
                    {
                        new Catch<InvalidOperationException>
                        {
                            Action = new ActivityAction<InvalidOperationException>
                            {
                                Handler = new GetFlightRecorder
                                {
                                    Enabled = enabled, Json = json, Count = count, Dropped = dropped
                                }
                            }
                        }
                    }
                },
                new AddToCollection<Reading>
                {
                    Collection = new InArgument<ICollection<Reading>>(_ => readings),
                    Item = new InArgument<Reading>(c =>
                        new Reading(enabled.Get(c), json.Get(c), count.Get(c), dropped.Get(c)))
                }
            }
        };

        Recorder(root).Invoke(Limit);

        var reading = Assert.Single(readings);
        Assert.True(reading.Enabled);
        var snapshot = Check(reading.Json, "read");
        Assert.Equal(reading.Count, snapshot.GetProperty("count"u8).GetInt32());
        Assert.Equal(reading.Dropped, snapshot.GetProperty("dropped"u8).GetInt64());
        Assert.Contains(snapshot.GetProperty("transitions"u8).EnumerateArray(),
            t => t.GetProperty("displayName"u8).GetString() == FailureName);
        Assert.Empty(_folder.GetFileSystemInfos());
    }

    [Fact]
    public void AnUnhandledFailurePublishesExactlyOneSnapshotEndingAtTheFaultSource()
    {
        var root = new Sequence { Activities = { Failure() } };

        var error = Assert.Throws<InvalidOperationException>(() => Recorder(root).Invoke(Limit));

        Assert.Equal(PrivateMessage, error.Message);
        var snapshot = Check(ReadFile(), "unhandled");
        var last = snapshot.GetProperty("transitions"u8).EnumerateArray().Last();
        Assert.Equal(FailureName, last.GetProperty("displayName"u8).GetString());
        Assert.Equal("Faulted", last.GetProperty("state"u8).GetString());
        Assert.Empty(last.GetProperty("arguments"u8).EnumerateObject());
    }

    [Fact]
    public void ManualFlushWritesOneSnapshotOnAnOtherwiseSuccessfulRun()
    {
        var root = new Sequence { Activities = { new Sequence(), new FlushFlightRecorder() } };

        Recorder(root).Invoke(Limit);

        var snapshot = Check(ReadFile(), "manual");
        Assert.NotEmpty(snapshot.GetProperty("transitions"u8).EnumerateArray());
    }

    [Fact]
    public void BoundedTestProfileConformsAndSchemaRejectsMutations()
    {
        var results = new List<string>();
        var profile = FlightRecorderExtension.CreateTestProfile(results.Add, maxTransitions: 1, maxBytes: 4096);
        var root = new Sequence { Activities = { new Sequence() } };

        new WorkflowInvoker(root).UseSuperExtensions(root, [profile]).Invoke(Limit);

        string json = Assert.Single(results);
        var snapshot = Check(json, "test");
        Assert.Single(snapshot.GetProperty("transitions"u8).EnumerateArray());
        Assert.True(snapshot.GetProperty("dropped"u8).GetInt64() > 0);
        Reject(s => s["schemaVersion"] = "2.0.0");
        Reject(s => s["reason"] = "unknown");
        Reject(s => s["traceId"] = "invalid");
        Reject(s => s["count"] = -1);
        Reject(s => s["complete"] = "yes");
        Reject(s => s.Remove("complete"));
        Reject(s => s["unexpected"] = true);
        Reject(s => s["transitions"]![0]!.AsObject().Remove("reduced"));
        Reject(s => s["transitions"]![0]!["state"] = "Unknown");
        Reject(s => s["transitions"]![0]!["durationMs"] = -1);
        Reject(s => s["transitions"]![0]!["arguments"]!["sample"] = 1);
        Reject(s => s["transitions"]![0]!["arguments"]!["sample"] = new string('a', 513));

        void Reject(Action<JsonObject> change)
        {
            var changed = JsonNode.Parse(json)!.AsObject();
            change(changed);
            Assert.NotEmpty(JsonSchemaValidator.Validate(changed.ToJsonString(), Schema));
        }
    }

    private static Throw Failure() => new()
    {
        DisplayName = FailureName,
        Exception = new InArgument<Exception>(_ => new InvalidOperationException(PrivateMessage))
    };

    private WorkflowInvoker Recorder(Activity root)
    {
        var recorder = new FlightRecorderExtension(new RecorderSettings
        {
            Enabled = true, Targets = FlightTarget.File, Directory = _folder.FullName
        });
        return new WorkflowInvoker(root).UseSuperExtensions(root, [recorder]);
    }

    private string ReadFile()
    {
        var file = Assert.Single(_folder.GetFiles());
        return Assert.Single(File.ReadLines(file.FullName));
    }

    private static JsonElement Check(string json, string reason)
    {
        Assert.DoesNotContain(PrivateMessage, json);
        Assert.Empty(JsonSchemaValidator.Validate(json, Schema));
        using var document = JsonDocument.Parse(json);
        var snapshot = document.RootElement;
        Assert.Equal(reason, snapshot.GetProperty("reason"u8).GetString());
        Assert.Equal(snapshot.GetProperty("count"u8).GetInt32(), snapshot.GetProperty("transitions"u8).GetArrayLength());
        return snapshot.Clone();
    }

    private sealed record Reading(bool Enabled, string Json, int Count, long Dropped);
}
