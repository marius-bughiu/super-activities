using System.Activities;
using System.Activities.XamlIntegration;
using System.Net;
using System.Security;
using System.Xaml;
using Super.Messaging.Activities.Tests;
using UiPath.Core.Activities;
using Xunit;

namespace Super.Messaging.Kafka.Activities.Tests
{
    /// <summary>Runs the dispatcher sample against the simulation, with substitutes for UiPath's activities.</summary>
    public sealed class DispatcherTests : IDisposable
    {
        private readonly MockCluster _cluster = new();
        private readonly Orchestrator _orchestrator = new();

        public DispatcherTests() => _cluster.Create("orders", 1);

        public void Dispose() => _cluster.Dispose();

        private void Dispatch()
        {
            var sample = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dispatcher.xaml"));
            // The simulation supports neither TLS nor a sign-in.
            foreach (var (from, to) in new[]
            {
                ("assembly=UiPath.System.Activities", "assembly=" + typeof(AddQueueItem).Assembly.GetName().Name),
                ("Authentication=\"ScramSha512\" Username=\"[username]\" Password=\"[password]\" UseTls=\"True\"", "UseTls=\"False\""),
                // The last receive of a job waits for all of it.
                ("MaxWait=\"00:00:10\"", "MaxWait=\"00:00:05\"")
            })
            {
                Assert.Contains(from, sample);
                sample = sample.Replace(from, to);
            }
            using var reader = new XamlXmlReader(new StringReader(sample));
            var invoker = new WorkflowInvoker(ActivityXamlServices.Load(reader, new ActivityXamlServicesSettings { CompileExpressions = true }));
            invoker.Extensions.Add(_orchestrator);
            invoker.Invoke(new Dictionary<string, object>
            {
                ["in_BootstrapServers"] = _cluster.Address, ["in_QueueName"] = "Orders"
            }, Job.Limit);
        }

        [Fact]
        public void EveryMessageBecomesOneQueueItemWithItsIdAsTheReference()
        {
            for (var i = 0; i < 12; i++) _cluster.Send("orders", $"{{\"order\":{i}}}");
            Dispatch();
            Assert.Equal(Enumerable.Range(0, 12).Select(i => ("Orders", $"orders/0/{i}", $"{{\"order\":{i}}}")), _orchestrator.Items);
            Assert.Equal(12, _cluster.Committed("orders-dispatcher", "orders"));
        }

        [Fact]
        public void AFailedQueueItemStaysInTheTopicForTheNextJob()
        {
            for (var i = 0; i < 3; i++) _cluster.Send("orders", $"{i}");
            _orchestrator.FailsAt = 1;
            Assert.Throws<InvalidOperationException>(Dispatch);
            Assert.Equal("orders/0/0", Assert.Single(_orchestrator.Items).Reference);
            // The next job of this group starts at offset 1.
            Assert.Equal(1, _cluster.Committed("orders-dispatcher", "orders"));
        }

        [Fact]
        public void AMessageThatAlreadyHasAQueueItemIsAcknowledged()
        {
            for (var i = 0; i < 3; i++) _cluster.Send("orders", $"{i}");
            // An earlier job added this item and ended before it acknowledged the message.
            _orchestrator.Items.Add(("Orders", "orders/0/0", "0"));
            Dispatch();
            Assert.Equal(["orders/0/0", "orders/0/1", "orders/0/2"], _orchestrator.Items.Select(item => item.Reference));
            Assert.Equal(3, _cluster.Committed("orders-dispatcher", "orders"));
        }

        [Fact]
        public void AStopRequestEndsTheJobAfterTheCurrentBatch()
        {
            for (var i = 0; i < 12; i++) _cluster.Send("orders", $"{i}");
            _orchestrator.StopRequested = true;
            Dispatch();
            Assert.Equal(10, _orchestrator.Items.Count);
            Assert.Equal(10, _cluster.Committed("orders-dispatcher", "orders"));
        }
    }

    public sealed class Orchestrator
    {
        public List<(string Queue, string Reference, string Body)> Items { get; } = [];
        public int FailsAt { get; set; } = -1;
        public bool StopRequested { get; set; }
    }
}

// The sample names these types. UiPath's own package needs a license and an Orchestrator connection.
namespace UiPath.Core.Activities
{
    using Super.Messaging.Kafka.Activities.Tests;

    public sealed class GetRobotCredential : CodeActivity
    {
        public InArgument<string> AssetName { get; set; } = new();
        public OutArgument<string> Username { get; set; } = new();
        public OutArgument<SecureString> Password { get; set; } = new();

        protected override void Execute(CodeActivityContext context)
        {
            Assert.Equal("SuperKafka", AssetName.Get(context));
            Username.Set(context, "robot");
            Password.Set(context, new NetworkCredential("", "synthetic").SecurePassword);
        }
    }

    public sealed class AddQueueItem : CodeActivity
    {
        public InArgument<string> QueueType { get; set; } = new();
        public InArgument<string> Reference { get; set; } = new();
        public Dictionary<string, InArgument> ItemInformation { get; } = new();

        protected override void Execute(CodeActivityContext context)
        {
            var orchestrator = context.GetExtension<Orchestrator>();
            var reference = Reference.Get(context);
            if (orchestrator.Items.Count == orchestrator.FailsAt) throw new InvalidOperationException("The queue is unavailable.");
            // Text of UiPath's user guide. See the README of the sample.
            if (orchestrator.Items.Any(item => item.Reference == reference))
                throw new InvalidOperationException("Error creating Transaction. Duplicate Reference.");
            orchestrator.Items.Add((QueueType.Get(context), reference, (string)ItemInformation["Body"].Get(context)));
        }
    }

    public sealed class ShouldStop : CodeActivity<bool>
    {
        protected override bool Execute(CodeActivityContext context) => context.GetExtension<Orchestrator>().StopRequested;
    }
}
