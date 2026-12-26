using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Net;
using System.Security;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities.Tests;

public sealed class RedactionPipelineTests
{
    private const string Card = "4111 1111 1111 1111";
    private const string MaskedCard = "411111******1111";
    private const string EmailArray = """["buyer@example.org"]""";
    private const string EscapedContact = """{"contact":"buyer\u0040example.org"}""";
    private const string DroppedContact = """{"contact":null}""";

    // The beginning of the card, plain or masked. The version in a log line ends with a commit ID, which can contain the
    // digits alone, but never with a space or an asterisk.
    private static bool NamesCard(string text) => text.Contains("4111 1") || text.Contains("411111*");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoIndependentSinksReceiveTheSameAlreadyMaskedArgument(bool versioned)
    {
        using var first = new RecordingSink();
        using var second = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings
        {
            CaptureArguments = true,
            UseVersionedDimensions = versioned,
            EventName = "Step " + Card
        }, first);
        var step = new WriteMessage { Message = "Paid with " + Card, DisplayName = "Submit " + Card };
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """
                [{"displayName":"Submit *","arguments":["Message"],"milestone":"Customer buyer@example.org"}]
                """
        });
        new WorkflowInvoker(step).UseSuperExtensions(step, [client, new OtherExtension(second)],
            captureArguments: true, projectSettings: settings).Invoke();

        var exported = Assert.Single(first.Sent);
        Assert.Equal("Step " + MaskedCard, exported.Name);
        var fields = exported.Properties;
        var value = fields[(versioned ? TelemetryConventions.ArgumentPrefix : "Arg.") + "Message"];
        Assert.Equal("Paid with " + MaskedCard, value);
        Assert.Equal("Submit " + MaskedCard, fields[versioned ? TelemetryConventions.ActivityDisplayName : "ActivityName"]);
        Assert.Equal("Customer [redacted]", fields[versioned ? TelemetryConventions.Milestone : "Milestone"]);
        var other = Assert.Single(second.Sent);
        Assert.Equal(value, other.Properties["Message"]);
        Assert.Equal("Submit " + MaskedCard, other.Name);
    }

    // This consumer deliberately performs no filtering, formatting or queueing of its own.
    private sealed class OtherExtension(IAppInsightsEventSink sink) : IActivityExtension
    {
        public string Name => "Other observer";
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnActivityClosed(ExtensionExecutionContext context) => sink.TrackEvent(context.Activity.Name,
            context.Arguments.ToDictionary(pair => pair.Key, pair => (string)pair.Value!));
    }

    [Fact]
    public void AllowListOnlyWithholdsUnlistedArgumentsFromBothSinks()
    {
        using var first = new RecordingSink();
        using var second = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { CaptureArguments = true }, first);
        var root = new Sequence
        {
            Activities =
            {
                new WriteMessage { DisplayName = "Public", Message = "approved" },
                new WriteMessage { DisplayName = "Internal", Message = "not-for-export" }
            }
        };
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"orders","allowListOnly":true}""",
            [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"Public","arguments":["Message"]}]"""
        });
        new WorkflowInvoker(root).UseSuperExtensions(root, [client, new OtherExtension(second)],
            captureArguments: true, projectSettings: settings).Invoke();

        var allowed = Assert.Single(first.Sent, e => e.Properties["ActivityName"] == "Public");
        var withheld = Assert.Single(first.Sent, e => e.Properties["ActivityName"] == "Internal");
        Assert.Equal("approved", allowed.Properties["Arg.Message"]);
        Assert.DoesNotContain("Arg.Message", withheld.Properties.Keys);
        Assert.Equal("approved", Assert.Single(second.Sent, e => e.Name == "Public").Properties["Message"]);
        Assert.Empty(Assert.Single(second.Sent, e => e.Name == "Internal").Properties);
    }

    [Fact]
    public void AutomaticCaptureSkipsTrackEventRowsAndNestedExpressionsEvenWhenOutputsAreEnabled()
    {
        var subtotal = new Add<int, int, int> { DisplayName = "Subtotal", Left = 314000, Right = 150 };
        var total = new Add<int, int, int>
        {
            DisplayName = "Total", Left = new InArgument<int>(subtotal), Right = 9
        };
        var track = new TrackEvent
        {
            EventName = "OrderPlaced",
            EventProperties =
            {
                ["Name"] = new InArgument<string>("ClientSecret"),
                ["Value"] = new InArgument<int>(total),
                ["Region"] = new InArgument<string>("EU")
            }
        };
        var root = new Sequence
        {
            Activities = { track, new WriteMessage { DisplayName = "Control", Message = "ordinary input" } }
        };
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.CaptureOutputArguments] = true,
            [SuperExtensionsSettingKeys.ActivityRules] = """
                [{"displayName":"*","arguments":["EventName","EventProperties[Name]","EventProperties[Value]",
                  "EventProperties[Region]","Left","Right","Result","Message"]}]
                """
        });
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { CaptureArguments = true }, sink);
        var observer = new CaptureObserver();
        new WorkflowInvoker(root).UseSuperExtensions(root, [client, observer], captureArguments: true,
            projectSettings: settings).Invoke();

        Assert.Contains(observer.Records, record =>
            record.Arguments.TryGetValue("Message", out var value) && value is "ordinary input");
        foreach (var id in new[] { track.Id, total.Id, subtotal.Id })
        {
            var records = observer.Records.Where(record => record.Activity.Id == id).ToArray();
            Assert.NotEmpty(records);
            Assert.All(records, record => Assert.Empty(record.Arguments));
        }
        var sent = Assert.Single(sink.Sent, item => item.Name == "OrderPlaced");
        Assert.Equal("[redacted]", sent.Properties["Value"]);
        Assert.Equal("EU", sent.Properties["Region"]);
        Assert.DoesNotContain(sink.Sent, item => item.Properties.Values.Contains("314159"));
    }

    private sealed class CaptureObserver : IActivityExtension
    {
        public string Name => "Argument recorder";
        public bool AppliesTo(Activity activity) => true;
        public List<ExtensionExecutionContext> Records { get; } = new();
        public void OnActivityStarted(ExtensionExecutionContext context) => Records.Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Records.Add(context);
    }

    [Theory]
    [InlineData("Payment " + Card, "Attempt " + Card)]
    [InlineData(EmailArray, EscapedContact)]
    [InlineData(EscapedContact, EmailArray)]
    public void DroppedNamesSkipAutomaticAndExplicitEventsWithoutLosingTheRootFlush(
        string automaticName, string explicitName)
    {
        using var host = new TelemetryHost(new AppInsightsSettings { EventName = automaticName });
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"billing","mode":"drop"}"""
        });
        host.Run(new Sequence
        {
            Activities =
            {
                new TrackEvent { EventName = explicitName },
                new TrackEvent
                {
                    EventName = "Approved",
                    EventProperties =
                    {
                        ["Details"] = new InArgument<string>("Paid with " + Card),
                        ["Payload"] = new InArgument<string>(EscapedContact),
                        ["Region"] = new InArgument<string>("EU")
                    }
                }
            }
        }, projectSettings: settings);
        var item = Assert.Single(host.Sink.Sent);
        Assert.Equal("Approved", item.Name);
        Assert.Equal(DroppedContact, item.Properties["Payload"]);
        Assert.Equal("EU", item.Properties["Region"]);
        Assert.DoesNotContain("Details", item.Properties.Keys);
    }

    [Fact]
    public void DirectEventsHonorTheConfiguredDetectorsAndExplicitPropertyList()
    {
        var policy = ValueRedaction.FromSettings(new Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """
                {"id":"orders","mode":"mask","patterns":["REF-[0-9]+"],
                 "allowListOnly":true,"properties":["Value","Message","Password"]}
                """
        }));
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        client.TrackCustomEvent("Order REF-123", new Dictionary<string, object>
        {
            ["Name"] = "ClientSecret",
            ["Value"] = "not-for-export",
            ["Message"] = "Send REF-456 to buyer@example.org",
            ["Password"] = "not-for-export",
            ["Other"] = "not-for-export"
        }, policy);
        client.Flush();
        var item = Assert.Single(sink.Sent);
        Assert.Equal("Order [redacted]", item.Name);
        Assert.Equal("Send [redacted] to [redacted]", item.Properties["Message"]);
        Assert.Equal("[redacted]", item.Properties["Value"]);
        Assert.Equal(2, item.Properties.Count);
    }

    [Fact]
    public void DirectCallsOutsideAWorkflowUseTheFactorysProjectPolicy()
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.CreateFromProjectSettings(new Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] =
                """{"id":"orders","mode":"drop","patterns":["REF-[0-9]+"]}"""
        }), sink);
        client.TrackCustomEvent("Order REF-123", null);
        client.TrackCustomEvent("Delivered", new Dictionary<string, object>
        {
            ["Details"] = "Order REF-123",
            ["Region"] = "EU"
        });
        client.Flush();
        var item = Assert.Single(sink.Sent);
        Assert.Equal("Delivered", item.Name);
        Assert.Equal("EU", item.Properties["Region"]);
        Assert.DoesNotContain("Details", item.Properties.Keys);
    }

    [Fact]
    public void DirectEventsDropDetectedJsonNamesButKeepNullLeavesInProperties()
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.CreateFromProjectSettings(new Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"orders","mode":"drop"}"""
        }), sink);
        client.TrackCustomEvent(EmailArray, null);
        client.TrackCustomEvent(EscapedContact, null);
        // A literal null in a safe name must not be mistaken for a detector hit.
        client.TrackCustomEvent("[null]", new Dictionary<string, object> { ["Payload"] = EscapedContact });
        client.Flush();

        var item = Assert.Single(sink.Sent);
        Assert.Equal("[null]", item.Name);
        Assert.Equal(DroppedContact, item.Properties["Payload"]);
    }

    [Fact]
    public void HmacCredentialsApplyToTrackEventNamesAndPropertiesAcrossRuns()
    {
        static string Send(byte seed)
        {
            using var credential = new NetworkCredential("", Convert.ToBase64String(Enumerable.Repeat(seed, 32).ToArray()))
                .SecurePassword;
            var settings = new Dictionary<string, string>
            {
                [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"billing","mode":"hmac"}""",
                [SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:BillingKey"
            };
            var credentials = new Dictionary<string, SecureString> { ["BillingKey"] = credential };
            var root = new Sequence
            {
                Activities =
                {
                    new SuperInitialize
                    {
                        Configuration = new InArgument<Dictionary<string, string>>(_ => settings),
                        Credentials = new InArgument<Dictionary<string, SecureString>>(_ => credentials)
                    },
                    new TrackEvent
                    {
                        EventName = "buyer@example.org",
                        EventProperties = { ["Address"] = new InArgument<string>("buyer@example.org") }
                    }
                }
            };
            using var host = new TelemetryHost();
            host.Run(root);
            var item = Assert.Single(host.Sink.Sent, e => e.Properties.ContainsKey("Address"));
            Assert.Matches(@"^\[hmac:[0-9a-f]{64}\]$", item.Name);
            Assert.Equal(item.Name, item.Properties["Address"]);
            return item.Name;
        }

        var first = Send(1);
        Assert.Equal(first, Send(1));
        Assert.NotEqual(first, Send(2));
    }

    [Fact]
    public void StandaloneRunReportsOnlyThePolicyIdAndDetectorCountsForDroppedNames()
    {
        var robot = TestRobot.Create(settings: new Settings(new()
        {
            // Both names must be dropped before a sender is initialized.
            [AppInsightsSettingKeys.InstrumentationKey] = "invalid",
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"billing","mode":"drop"}"""
        }));
        var invoker = new WorkflowInvoker(new Sequence
        {
            Activities =
            {
                new TrackEvent { EventName = "Attempt " + Card },
                new TrackEvent { EventName = "Refund " + Card }
            }
        });
        invoker.Extensions.Add(robot);
        invoker.Invoke();
        var log = ((TestRobot)robot).Log;
        Assert.All(log, entry =>
        {
            Assert.Equal(TraceEventType.Verbose, entry.EventType);
            Assert.False(NamesCard(entry.Message), entry.Message);
        });
        var summary = Assert.Single(log, entry => entry.Message.Contains("redaction policy="));
        Assert.Contains("redaction policy=billing counts=card=2", summary.Message);
    }

    [Fact]
    public async Task LateInitializationKeepsBothStandaloneAndRegisteredPolicySummaries()
    {
        var replacement = new Dictionary<string, string>
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] =
                """{"id":"orders","mode":"mask","patterns":["REF-[0-9]+"]}"""
        };
        var root = new Sequence
        {
            Activities =
            {
                new TrackEvent { EventName = "Payment " + Card },
                new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => replacement) },
                new TrackEvent { EventName = "Order REF-123" }
            }
        };
        var messages = new List<string>();
        var events = await StandaloneTrackEventTests.InvokeWithResponse(root, false, [],
            policy: """{"id":"billing","mode":"mask"}""",
            inspectJob: robot => messages.AddRange(robot.Log.Select(entry => entry.Message)));

        var first = Assert.Single(events, item => item.GetProperty("name").GetString() == "Payment " + MaskedCard);
        var last = Assert.Single(events, item => item.GetProperty("name").GetString() == "Order [redacted]");
        Assert.False(first.GetProperty("properties").TryGetProperty("OperationId", out _));
        Assert.True(last.GetProperty("properties").TryGetProperty("OperationId", out _));
        Assert.DoesNotContain(messages, line => NamesCard(line) || line.Contains("REF-123"));
        var summaries = messages.Where(line => line.Contains("redaction policy=")).ToList();
        Assert.Equal(2, summaries.Count);
        Assert.Single(summaries, line => line.Contains("policy=billing ") && line.Contains("card=1"));
        Assert.Single(summaries, line => line.Contains("policy=orders ") && line.Contains("regex-1=1"));
    }

    [Fact]
    public async Task StandaloneNamesAndValuesAreMaskedEvenWithoutAnExplicitPolicy()
    {
        var item = Assert.Single(await StandaloneTrackEventTests.InvokeWithResponse(new TrackEvent
        {
            EventName = "Payment " + Card,
            EventProperties =
            {
                ["Details"] = new InArgument<string>("Paid with " + Card),
                ["buyer@example.org"] = new InArgument<string>("not-for-export")
            }
        }, false, []));
        Assert.Equal("Payment " + MaskedCard, item.GetProperty("name").GetString());
        var dimensions = item.GetProperty("properties");
        Assert.Equal("Paid with " + MaskedCard, dimensions.GetProperty("Details").GetString());
        Assert.DoesNotContain("buyer@example.org", item.GetRawText());
        Assert.DoesNotContain("not-for-export", item.GetRawText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StandalonePolicyDropsMatchingNamesAndPropertiesBeforeExport(bool versioned)
    {
        const string policy = """
            {"id":"orders","mode":"drop","allowListOnly":true,"properties":["Region","Details","Payload"],
             "patterns":["REF-[0-9]+"]}
            """;
        var item = Assert.Single(await StandaloneTrackEventTests.InvokeWithResponse(new Sequence
        {
            Activities =
            {
                new TrackEvent { EventName = "Order REF-123" },
                new TrackEvent { EventName = EmailArray },
                new TrackEvent { EventName = EscapedContact },
                new TrackEvent
                {
                    EventName = "Delivered",
                    EventProperties =
                    {
                        ["Details"] = new InArgument<string>("Order REF-456"),
                        ["Payload"] = new InArgument<string>(EscapedContact),
                        ["Other"] = new InArgument<string>("not-for-export"),
                        ["Region"] = new InArgument<string>("EU")
                    }
                }
            }
        }, true, [], versioned, policy: policy));
        Assert.Equal("Delivered", item.GetProperty("name").GetString());
        var dimensions = item.GetProperty("properties");
        var prefix = versioned ? TelemetryConventions.PropertyPrefix : "";
        Assert.Equal("EU", dimensions.GetProperty(prefix + "Region").GetString());
        Assert.Equal(DroppedContact, dimensions.GetProperty(prefix + "Payload").GetString());
        Assert.False(dimensions.TryGetProperty(prefix + "Details", out _));
        Assert.False(dimensions.TryGetProperty(prefix + "Other", out _));
    }

    [Theory]
    [InlineData("Payment " + Card)]
    [InlineData(EmailArray)]
    [InlineData(EscapedContact)]
    public void FinalQueueRejectionReturnsASafeExplanationToTheCaller(string name)
    {
        using var scope = new RuntimeScope(null, new Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"billing","mode":"drop"}"""
        }));
        using var sink = new RecordingSink();
        using var delivery = new TelemetryDelivery(new(), sink, shared: true);
        var warning = delivery.TrackAndFlush(name, new Dictionary<string, string>());
        Assert.Contains("redaction policy", warning);
        Assert.False(NamesCard(warning!), warning);
        Assert.DoesNotContain("buyer", warning);
        Assert.Equal(1, delivery.DroppedCount);
        Assert.Empty(sink.Sent);
    }

    [Fact]
    public void PipelineReplacementRetainsTheStandaloneCallersRejectionReceipt()
    {
        using var sink = new RecordingSink { OnFlush = () => throw new IngestionException(403) };
        using var delivery = new TelemetryDelivery(new(), sink, shared: true);
        var warning = delivery.TrackAndFlush("Payment", new Dictionary<string, string> { ["Details"] = Card });
        Assert.Contains("HTTP 403", warning);
        Assert.Equal(MaskedCard, Assert.Single(sink.Sent).Properties["Details"]);
    }
}
