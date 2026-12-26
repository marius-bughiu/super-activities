using System.Activities;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using Trace = System.Diagnostics.Activity;
using TraceFormat = System.Diagnostics.ActivityIdFormat;

namespace Super.Messaging.Activities.Tests;

public sealed class MessageTests
{
    private static (string Destination, BrokerMessage Message) Publish(Func<object> body, Action<PublishMessage>? configure = null)
    {
        var broker = new FakeBroker();
        var step = new PublishMessage { Destination = "orders", Body = new InArgument<object>(_ => body()) };
        configure?.Invoke(step);
        WorkflowInvoker.Invoke(new FakeConnection(broker, step), Job.Limit);
        return Assert.Single(broker.Published);
    }

    public static TheoryData<object, string, string> Bodies => new()
    {
        { "Bucură-te €", "Bucură-te €", "text/plain; charset=utf-8" },
        { "", "", "text/plain; charset=utf-8" },
        { Encoding.UTF8.GetBytes("raw"), "raw", "application/octet-stream" },
        { new Dictionary<string, object> { ["id"] = 7, ["date"] = "2026-01-02T03:04:05Z" }, """{"id":7,"date":"2026-01-02T03:04:05Z"}""", "application/json" },
        { JObject.Parse("""{"id":"A-1","items":[1,2]}"""), """{"id":"A-1","items":[1,2]}""", "application/json" },
        { 42, "42", "application/json" }
    };

    [Theory]
    [MemberData(nameof(Bodies))]
    public void PublishSendsTextAndBytesAsTheyAreAndAnythingElseAsJson(object body, string text, string contentType)
    {
        var (destination, message) = Publish(() => body);
        Assert.Equal("orders", destination);
        Assert.Equal(text, message.Text);
        Assert.Equal(Encoding.UTF8.GetBytes(text), message.Body.ToArray());
        Assert.Equal(contentType, message.ContentType);
        Assert.True(Guid.TryParse(message.MessageId, out _));
        Assert.Null(message.Key);
        Assert.Null(message.CorrelationId);
        Assert.Empty(message.Headers);
    }

    [Fact]
    public void PublishCopiesTheCallersValues()
    {
        var bytes = new byte[] { 1, 2 };
        var headers = new Dictionary<string, string> { ["tenant"] = "a" };
        var (_, message) = Publish(() => bytes, step =>
        {
            step.Key = "customer-7";
            step.MessageId = "order-9";
            step.CorrelationId = "request-3";
            step.ContentType = "application/x-custom";
            step.Headers = new InArgument<Dictionary<string, string>>(_ => headers);
        });
        bytes[0] = 9;
        headers["tenant"] = "b";
        Assert.Equal([1, 2], message.Body.ToArray());
        Assert.Equal("a", message.Headers["tenant"]);
        Assert.Equal(("customer-7", "order-9", "request-3", "application/x-custom"),
            (message.Key, message.MessageId, message.CorrelationId, message.ContentType));
    }

    private sealed class Unreadable
    {
        public string Value => throw new FormatException("synthetic-payload");
    }

    [Fact]
    public void ABodyThatCannotBeSentIsRejectedWithoutItsContent()
    {
        var missing = Assert.Throws<ArgumentNullException>(() => Publish(() => null!));
        Assert.Contains("Use an empty string", missing.Message);
        // Serializing a received message would send "{}" because its members are hidden from serializers.
        var received = Assert.Throws<ArgumentException>(() => Publish(() => new BrokerMessage([1])));
        Assert.Contains("Pass its Text", received.Message);
        var broken = Assert.Throws<ArgumentException>(() => Publish(() => new Unreadable()));
        Assert.Contains("type Unreadable", broken.Message);
        Assert.DoesNotContain("synthetic", broken.ToString());
        Assert.All(new[] { missing, received, broken }, error => Assert.Equal("Body", error.ParamName));
    }

    [Fact]
    public void JsonOutputIgnoresGlobalSerializerSettings()
    {
        var previous = JsonConvert.DefaultSettings;
        try
        {
            JsonConvert.DefaultSettings = () => new() { TypeNameHandling = TypeNameHandling.All, Formatting = Formatting.Indented };
            Assert.Equal("""{"id":1}""", Publish(() => new { id = 1 }).Message.Text);
        }
        finally { JsonConvert.DefaultSettings = previous; }
    }

    [Fact]
    public void PublishCarriesTheCurrentTraceUnlessTheCallerSetsOne()
    {
        using var trace = new Trace("dispatch").SetIdFormat(TraceFormat.W3C);
        trace.TraceStateString = "vendor=1";
        trace.Start();
        var (_, message) = Publish(() => "a");
        Assert.Equal(trace.Id, message.Headers["traceparent"]);
        Assert.Equal("vendor=1", message.Headers["tracestate"]);

        trace.TraceStateString = null;
        Assert.Equal(["traceparent"], Publish(() => "a").Message.Headers.Keys);

        const string forwarded = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";
        var headers = new Dictionary<string, string> { ["TraceParent"] = forwarded };
        (_, message) = Publish(() => "a", step => step.Headers = new InArgument<Dictionary<string, string>>(_ => headers));
        Assert.Equal([("TraceParent", forwarded)], message.Headers.Select(pair => (pair.Key, pair.Value)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("vendor=1")]
    public void AStateWithoutItsTraceIsNotMixedWithTheCurrentOne(string? state)
    {
        using var trace = new Trace("dispatch").SetIdFormat(TraceFormat.W3C);
        trace.TraceStateString = state;
        trace.Start();
        var headers = new Dictionary<string, string> { ["TraceState"] = "other=1", ["tracestate"] = "other=2", ["id"] = "7" };
        var sent = Publish(() => "a", step => step.Headers = new InArgument<Dictionary<string, string>>(_ => headers)).Message.Headers;
        Assert.Equal(state, sent.GetValueOrDefault("tracestate"));
        Assert.Equal(state == null ? ["id", "traceparent"] : ["id", "traceparent", "tracestate"], sent.Keys.Order());
        Assert.Equal(3, headers.Count);
    }

    [Fact]
    public void ATraceInTheOlderFormatIsNotSentAsW3C()
    {
        using var trace = new Trace("dispatch").SetIdFormat(TraceFormat.Hierarchical).Start();
        Assert.Empty(Publish(() => "a").Message.Headers);
    }

    [Fact]
    public void JsonBodiesKeepDatesAsTextAndErrorsHideThePayload()
    {
        static BrokerMessage Message(string text) => new(Encoding.UTF8.GetBytes(text));
        var order = Message("""{"id":"A-1","due":"2026-01-02T03:04:05Z"}""").ReadJson();
        Assert.Equal("A-1", order.Value<string>("id"));
        Assert.Equal(JTokenType.String, order["due"]!.Type);
        Assert.Equal(JTokenType.Null, Message("null").ReadJson().Type);
        foreach (var text in new[] { "", "synthetic-payload", """{"synthetic-name": x}""", """{"id":1} synthetic""", """{"id":1}{"id":2}""" })
        {
            var error = Assert.Throws<FormatException>(() => Message(text).ReadJson());
            Assert.Equal("The message body is not valid JSON.", error.Message);
            Assert.DoesNotContain("synthetic", error.ToString());
        }
    }

    [Fact]
    public void LoggingAMessageObjectDoesNotWriteItsContent()
    {
        var message = new BrokerMessage(Encoding.UTF8.GetBytes("synthetic-payload"))
        {
            Source = "synthetic-source", MessageId = "synthetic-id", CorrelationId = "synthetic-correlation",
            Key = "synthetic-key", ContentType = "synthetic-type", Headers = new() { ["synthetic-name"] = "synthetic-value" },
            DeliveryCount = 7, Redelivered = true
        };
        Assert.Equal("Super.Messaging.Activities.BrokerMessage", message.ToString());
        Assert.Equal("{}", JsonConvert.SerializeObject(message));
        Assert.Equal("{}", System.Text.Json.JsonSerializer.Serialize(message));
        Assert.Equal("[{}]", JsonConvert.SerializeObject(new[] { message }));
        Assert.Throws<ArgumentNullException>(() => new BrokerMessage(null!));
        Assert.Throws<ArgumentNullException>(() => new BrokerDelivery(null!));
    }
}
