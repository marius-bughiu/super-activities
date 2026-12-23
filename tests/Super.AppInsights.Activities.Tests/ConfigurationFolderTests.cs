using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Collections.Concurrent;
using System.Text.Json;
using Super.Config.Activities;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ConfigurationFolderTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private const string Scope = "OR.Assets.Read OR.Queues.Read";
    private const string AssetRoute = "/probe/odata/Assets/UiPath.Server.Configuration.OData.GetRobotAssetByRobotId(robotId=193,assetName=";
    private const string Prefix = "private-config-";
    private const string QueueName = "private-orders";
    private const string FromFile = "private-region";
    private const string FromOverride = "private-switch";
    private const string FromPrefix = Prefix + "FolderProbe.Delay";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GlobalDisableStopsLoadBeforeSourceReadsOrPublication(bool disabled)
    {
        var replies = new OutboundTestServer.Replies(
            (200, """{"@odata.count":1,"value":[{"Id":2,"Name":"private-orders"}]}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var robot = Robot(server);
        var assets = new HostAssets();
        var reads = new LoadReads();
        var directory = Directory.CreateTempSubdirectory();
        var previous = Environment.GetEnvironmentVariable("SUPER_DISABLED");
        try
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED", disabled ? "true" : "false");
            string path = Path.Combine(directory.FullName, "config.json");
            File.WriteAllText(path, """{"FolderProbe":{"Region":"east","Secret":"asset:private-login"}}""");
            var handle = new Variable<LoadedConfiguration>();
            var sources = new Variable<Dictionary<string, string>>();
            var failure = new Variable<InvalidOperationException>();
            var caught = new DelegateInArgument<InvalidOperationException>();
            var results = new List<LoadResult>();
            var root = new Sequence
            {
                Variables = { handle, sources, failure },
                Activities =
                {
                    new TryCatch
                    {
                        Try = new LoadConfiguration
                        {
                            File = path, FolderId = 71L, Scope = Scope, RequiredQueues = Queues(),
                            Configuration = handle, Provenance = sources
                        },
                        Catches =
                        {
                            new Catch<InvalidOperationException>
                            {
                                Action = new ActivityAction<InvalidOperationException>
                                {
                                    Argument = caught,
                                    Handler = new Assign<InvalidOperationException>
                                    {
                                        To = failure, Value = new InArgument<InvalidOperationException>(c => caught.Get(c))
                                    }
                                }
                            }
                        }
                    },
                    new AddToCollection<LoadResult>
                    {
                        Collection = new InArgument<ICollection<LoadResult>>(_ => results),
                        Item = new InArgument<LoadResult>(c => new LoadResult(failure.Get(c), handle.Get(c), sources.Get(c)))
                    }
                }
            };
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add((IExecutorRuntime)robot);
            invoker.Extensions.Add(assets);
            invoker.Extensions.Add(reads);
            invoker.Invoke(Limit);

            var result = Assert.Single(results);
            if (disabled)
            {
                Assert.IsType<ConfigurationFailure>(result.Error);
                Assert.Null(result.Handle);
                Assert.Null(result.Sources);
                Assert.False(reads.Started);
                Assert.Equal(0, assets.Reads);
                Assert.False(robot.GetterRead);
                Assert.Empty(robot.Provider.Tokens);
                Assert.Empty(replies.Requests);
            }
            else
            {
                Assert.Null(result.Error);
                Assert.NotNull(result.Handle);
                Assert.NotNull(result.Sources);
                Assert.Equal("BaseFile", result.Sources["FolderProbe.Region"]);
                Assert.Equal("Asset", result.Sources["FolderProbe.Secret"]);
                Assert.True(reads.Started);
                Assert.Equal(1, assets.Reads);
                Assert.Single(robot.Provider.Tokens);
                Assert.StartsWith("GET /probe/odata/QueueDefinitions?", Assert.Single(replies.Requests).Headers[0]);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED", previous);
            directory.Delete(recursive: true);
        }
    }

    private sealed record LoadResult(InvalidOperationException? Error, LoadedConfiguration? Handle,
        Dictionary<string, string>? Sources);

    // Observe the actual file and resource steps even when Super tracking is disabled.
    // Filesystem access timestamps are optional on both Windows and Linux.
    private sealed class LoadReads : TrackingParticipant
    {
        internal bool Started { get; private set; }

        internal LoadReads() => TrackingProfile = new TrackingProfile
        {
            ImplementationVisibility = ImplementationVisibility.All,
            Queries = { new ActivityStateQuery { ActivityName = "*", States = { ActivityStates.Executing } } }
        };

        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is ActivityStateRecord state && state.Activity.TypeName == typeof(LoadConfiguration).FullName + "+ReadStep")
                Started = true;
        }
    }

    [Fact]
    public async Task OneWorkflowResolvesEachFoldersAssetsAndValidatesItsQueue()
    {
        var requests = new ConcurrentQueue<string[]>();
        await using var server = new OutboundTestServer
        {
            Reply = (stream, headers, token) =>
            {
                requests.Enqueue(headers);
                bool second = InFolder(headers, 82);
                string path = Uri.UnescapeDataString(headers[0].Split(' ')[1]);
                string? response = path switch
                {
                    AssetRoute + "'" + FromPrefix + "')" => JsonSerializer.Serialize(new
                        { Name = FromPrefix, ValueType = "Integer", IntValue = second ? 9 : 3 }),
                    AssetRoute + "'" + FromFile + "')" => JsonSerializer.Serialize(new
                        { Name = FromFile, ValueType = "Text", StringValue = second ? "west" : "east" }),
                    AssetRoute + "'" + FromOverride + "')" => JsonSerializer.Serialize(new
                        { Name = FromOverride, ValueType = "Bool", BoolValue = second }),
                    _ when path.StartsWith("/probe/odata/Assets?", StringComparison.Ordinal) &&
                        path.Contains("$filter=startswith(Name,'private-config-')") =>
                        """{"@odata.count":1,"value":[{"Id":1,"Name":"private-config-FolderProbe.Delay"}]}""",
                    _ when path.StartsWith("/probe/odata/QueueDefinitions?", StringComparison.Ordinal) &&
                        path.Contains("$filter=Name eq 'private-orders'") =>
                        """{"@odata.count":1,"value":[{"Id":2,"Name":"private-orders"}]}""",
                    _ => null
                };
                return new OutboundTestServer.Replies((response == null ? 400 : 200, response ?? "{}"))
                    .Send(stream, headers, token);
            }
        };
        var robot = Robot(server);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "config.json");
            File.WriteAllText(path, """
                {"FolderProbe":{"Delay":1,"Region":"asset:private-region","Enabled":"asset:private-shadowed"}}
                """);
            long folder = 71;
            var snapshots = new List<Snapshot>();
            var sources = new Variable<Dictionary<string, string>>();
            var delay = new Variable<int>();
            var region = new Variable<string>();
            var enabled = new Variable<bool>();
            var root = new Sequence
            {
                Variables = { sources, delay, region, enabled },
                Activities =
                {
                    new LoadConfiguration
                    {
                        FolderId = new InArgument<long>(_ => folder), RobotId = 193L, Scope = Scope, File = path,
                        AssetPrefix = Prefix, RequiredQueues = Queues(), Provenance = sources,
                        Overrides = Override("FolderProbe.Enabled", FromOverride),
                        Rules = """{"FolderProbe.Delay":{"type":"Integer"},"FolderProbe.Enabled":{"type":"Boolean"}}"""
                    },
                    new GetConfigValue { Key = "FolderProbe.Delay", Required = true, IntegerValue = delay },
                    new GetConfigValue { Key = "FolderProbe.Region", Required = true, StringValue = region },
                    new GetConfigValue { Key = "FolderProbe.Enabled", Required = true, BooleanValue = enabled },
                    new ValidateConfiguration { RequiredQueues = Queues(), ThrowOnInvalid = true },
                    new AddToCollection<Snapshot>
                    {
                        Collection = new InArgument<ICollection<Snapshot>>(_ => snapshots),
                        Item = new InArgument<Snapshot>(c => new Snapshot(delay.Get(c), region.Get(c), enabled.Get(c), sources.Get(c)))
                    }
                }
            };
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add((IExecutorRuntime)robot);
            invoker.Invoke(Limit);
            folder = 82;
            invoker.Invoke(Limit);

            Assert.Collection(snapshots,
                first => Assert.Equal((3, "east", false), (first.Delay, first.Region, first.Enabled)),
                second => Assert.Equal((9, "west", true), (second.Delay, second.Region, second.Enabled)));
            Assert.All(snapshots, snapshot =>
            {
                Assert.Equal(["FolderProbe.Delay", "FolderProbe.Enabled", "FolderProbe.Region"],
                    snapshot.Sources.Keys.Order(StringComparer.Ordinal));
                Assert.All(snapshot.Sources.Values, source => Assert.Equal("Asset", source));
            });
            Assert.Equal(10, requests.Count);
            Assert.Equal(5, requests.Count(h => InFolder(h, 71)));
            Assert.Equal(5, requests.Count(h => InFolder(h, 82)));
            Assert.All(requests, headers =>
            {
                Assert.StartsWith("GET /probe/odata/", headers[0]);
                Assert.Contains("Authorization: Bearer first", headers);
                Assert.DoesNotContain("private-shadowed", headers[0]);
            });
            Assert.Equal(Scope, robot.Provider.ResourceScope);
            Assert.Equal(requests.Count, robot.Provider.Tokens.Count);
            Assert.All(robot.Provider.Tokens, call => Assert.Equal(Scope, call.Scope));
            Assert.DoesNotContain("private-", string.Join(" ", robot.Messages));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("west", "west", "Environment")]
    [InlineData("asset:New", "east", "Asset")]
    public async Task OnlyTheWinningRegionBindingCanRequireRobotAccess(string setting, string expected, string source)
    {
        const string variable = "SUPER_FOLDER_PROBE_REGION";
        const string regionKey = "FolderProbe.Region";
        var replies = new OutboundTestServer.Replies(
            (200, """{"Name":"New","ValueType":"Text","StringValue":"east"}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var robot = Robot(server);
        var previous = Environment.GetEnvironmentVariable(variable);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Environment.SetEnvironmentVariable(variable, setting);
            var path = Path.Combine(directory.FullName, "config.json");
            File.WriteAllText(path, """{"FolderProbe":{"Region":"asset:private-region"}}""");
            var sources = new Variable<Dictionary<string, string>>();
            var region = new Variable<string>();
            var results = new List<(string, string)>();
            var load = new LoadConfiguration { FolderId = 71L, Scope = Scope, File = path, Provenance = sources };
            if (source == "Asset") load.RobotId = 193L;
            var root = new Sequence
            {
                Variables = { sources, region },
                Activities =
                {
                    load,
                    new GetConfigValue { Key = regionKey, Required = true, StringValue = region },
                    new AddToCollection<(string, string)>
                    {
                        Collection = new InArgument<ICollection<(string, string)>>(_ => results),
                        Item = new InArgument<(string, string)>(c =>
                            ValueTuple.Create(region.Get(c), sources.Get(c)[regionKey]))
                    }
                }
            };
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add((IExecutorRuntime)robot);
            invoker.Invoke(Limit);

            Assert.Equal((expected, source), Assert.Single(results));
            if (source == "Asset")
            {
                var request = Assert.Single(replies.Requests);
                Assert.StartsWith($"GET {AssetRoute}'New')", request.Headers[0]);
                Assert.True(InFolder(request.Headers, 71));
            }
            else
            {
                Assert.Empty(replies.Requests);
                Assert.Empty(robot.Provider.Tokens);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task ExplicitFolderFailureNeverFallsBackToTheHostsAssetProvider(int status)
    {
        var replies = new OutboundTestServer.Replies((status, """{"message":"private-server-message"}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var robot = Robot(server);
        var host = new HostAssets();
        var invoker = new WorkflowInvoker(new LoadConfiguration
        {
            FolderId = 71L, RobotId = 193L, Scope = Scope, Overrides = Override("FolderProbe.Region", FromFile)
        });
        invoker.Extensions.Add((IExecutorRuntime)robot);
        invoker.Extensions.Add(host);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke(Limit));

        var request = Assert.Single(replies.Requests);
        Assert.StartsWith($"GET {AssetRoute}'{FromFile}')", request.Headers[0]);
        Assert.True(InFolder(request.Headers, 71));
        Assert.Equal(0, host.Reads);
        Assert.Contains("FolderProbe.Region", error.Message);
        Assert.DoesNotContain("private-", error + string.Join(" ", robot.Messages));
    }

#pragma warning disable SUPEREXP001
    private sealed class HostAssets : IConfigurationAssetProvider
    {
        internal int Reads { get; private set; }
        public string GetValue(string name)
        {
            Reads++;
            return "private-unscoped-region";
        }
    }
#pragma warning restore SUPEREXP001

    [Theory]
    [InlineData(404, 200)]
    [InlineData(403, 403)]
    public async Task MissingOrDeniedAssetAndQueueProduceOneSanitizedReport(int assetStatus, int queueStatus)
    {
        const string failure = """{"message":"private-server-message"}""";
        var replies = new OutboundTestServer.Replies((assetStatus, failure),
            (queueStatus, queueStatus == 200 ? """{"@odata.count":0,"value":[]}""" : failure));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var robot = Robot(server);
        var invoker = new WorkflowInvoker(new LoadConfiguration
        {
            FolderId = 71L, RobotId = 193L, Scope = Scope, RequiredQueues = Queues(),
            Overrides = Override("FolderProbe.Region", FromFile)
        });
        invoker.Extensions.Add((IExecutorRuntime)robot);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke(Limit));
        Assert.Null(error.InnerException);
        Assert.Contains("FolderProbe.Region", error.Message);
        Assert.Contains("Required queue 1", error.Message);
        Assert.DoesNotContain("private-", error + string.Join(" ", robot.Messages));
        Assert.Collection(replies.Requests,
            asset => Assert.StartsWith($"GET {AssetRoute}'{FromFile}')", asset.Headers[0]),
            queue => Assert.StartsWith("GET /probe/odata/QueueDefinitions?", queue.Headers[0]));
        Assert.All(replies.Requests, request => Assert.True(InFolder(request.Headers, 71)));
    }

    [Fact]
    public async Task DeclaredSecretsNeverUseTheTextAssetEndpoint()
    {
        await using var server = new OutboundTestServer();
        var robot = Robot(server);
        var invoker = new WorkflowInvoker(new LoadConfiguration
        {
            FolderId = 71L, RobotId = 193L, Scope = Scope,
            Overrides = Override("FolderProbe.Code", "private-credential"),
            Rules = """{"FolderProbe.Code":{"type":"Secret","required":true}}"""
        });
        invoker.Extensions.Add((IExecutorRuntime)robot);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => invoker.Invoke(Limit));
        Assert.Contains("FolderProbe.Code", error.Message);
        Assert.DoesNotContain("private-", error + string.Join(" ", robot.Messages));
        Assert.Empty(robot.Provider.Tokens);
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task WorkflowCancellationStopsAnOutstandingFolderRequest()
    {
        var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new OutboundTestServer
        {
            Reply = async (_, headers, token) =>
            {
                received.TrySetResult(headers);
                await Task.Delay(TimeSpan.FromSeconds(30), token);
            }
        };
        var robot = Robot(server);
        var completion = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(new LoadConfiguration
        {
            FolderId = 71L, RobotId = 193L, Scope = Scope, AssetPrefix = Prefix, RequiredQueues = Queues()
        })
        {
            Completed = e => completion.TrySetResult(e.CompletionState),
            Aborted = e => completion.TrySetException(e.Reason),
            OnUnhandledException = _ => UnhandledExceptionAction.Terminate
        };
        app.Extensions.Add((IExecutorRuntime)robot);
        app.Run(Limit);
        var headers = await received.Task.WaitAsync(Limit);
        Assert.StartsWith("GET /probe/odata/Assets?", headers[0]);
        Assert.True(InFolder(headers, 71));
        app.Cancel(Limit);
        Assert.Equal(ActivityInstanceState.Canceled, await completion.Task.WaitAsync(Limit));
        Assert.True(robot.Provider.ResourceToken?.IsCancellationRequested);
        Assert.Single(robot.Provider.Tokens);
    }

    private sealed record Snapshot(int Delay, string Region, bool Enabled, Dictionary<string, string> Sources);

    private static bool InFolder(string[] headers, long id) =>
        headers.Contains($"X-UIPATH-OrganizationUnitId: {id}", StringComparer.OrdinalIgnoreCase);

    private static InArgument<string[]> Queues() => new(_ => new[] { QueueName });

    private static InArgument<Dictionary<string, string>> Override(string key, string name) =>
        new(_ => new Dictionary<string, string> { { key, "asset:" + name } });

    private static OrchestratorRobot Robot(OutboundTestServer server)
    {
        var robot = OrchestratorRobot.Create(ExecutorFeatureKeys.AccessProvider, ExecutorFeatureKeys.AccessProviderV3);
        robot.Provider.Resource = () => Task.FromResult(server.Endpoint.AbsoluteUri);
        robot.Settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(new
            {
                caBundle = server.Bundle, proxyMode = "none", requestTimeoutMs = 25000
            })
        });
        return robot;
    }
}
