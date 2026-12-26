using System.Activities;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Security.Authentication;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Super.Messaging.RabbitMQ.Activities.ViewModels;
using Xunit;
using static Super.Messaging.Activities.Tests.Designer;

namespace Super.Messaging.RabbitMQ.Activities.Tests;

public sealed class ConnectionTests
{
    internal static RabbitMqConnection Scope(FakeRabbit broker, params Activity[] steps)
    {
        var body = new System.Activities.Statements.Sequence();
        foreach (var step in steps) body.Activities.Add(step);
        return new()
        {
            Host = "broker.example", Username = "robot", Password = Secret("synthetic-password"),
            Body = new ActivityAction { Handler = body },
            Connect = (_, _) => Task.FromResult(broker.Connect())
        };
    }

    internal static InArgument<SecureString> Secret(string value)
    {
        var secret = new NetworkCredential("", value).SecurePassword;
        return new InArgument<SecureString>(_ => secret);
    }

    private static ConnectionFactory Settings(Action<RabbitMqConnection> configure)
    {
        ConnectionFactory? used = null;
        var scope = Scope(new FakeRabbit());
        scope.Connect = (factory, _) =>
        {
            used = factory;
            return Task.FromResult(new FakeRabbit().Connect());
        };
        configure(scope);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        return used!;
    }

    [Fact]
    public void TheDefaultsUseTlsAndTheRootVirtualHost()
    {
        var factory = Settings(_ => { });
        Assert.Equal(("broker.example", "robot", "synthetic-password", "/"),
            (factory.HostName, factory.UserName, factory.Password, factory.VirtualHost));
        Assert.True(factory.Ssl.Enabled);
        Assert.Equal("broker.example", factory.Ssl.ServerName);
        Assert.Equal(SslPolicyErrorsNone, factory.Ssl.AcceptablePolicyErrors);
        Assert.Equal(5671, factory.Endpoint.Port);
        // Recovery would hide lost acknowledgements.
        Assert.False(factory.AutomaticRecoveryEnabled);
        Assert.False(factory.TopologyRecoveryEnabled);
        Assert.Equal(TimeSpan.FromSeconds(30), factory.RequestedConnectionTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), factory.ContinuationTimeout);
    }

    private const System.Net.Security.SslPolicyErrors SslPolicyErrorsNone = System.Net.Security.SslPolicyErrors.None;

    [Fact]
    public void ALocalTestBrokerCanUsePlainConnections()
    {
        var factory = Settings(scope =>
        {
            scope.UseTls = false;
            scope.VirtualHost = "tests";
            scope.Timeout = TimeSpan.FromSeconds(7);
        });
        Assert.False(factory.Ssl.Enabled);
        Assert.Equal((5672, "tests", TimeSpan.FromSeconds(7)), (factory.Endpoint.Port, factory.VirtualHost, factory.ContinuationTimeout));
        Assert.Equal(15672, Settings(scope => scope.Port = 15672).Endpoint.Port);
    }

    [Fact]
    public void MissingAndInvalidSettingsFailBeforeConnecting()
    {
        void Check<T>(string parameter, string message, Action<RabbitMqConnection> configure) where T : ArgumentException
        {
            var connected = false;
            var scope = Scope(new FakeRabbit());
            scope.Connect = (_, _) => { connected = true; return Task.FromResult(new FakeRabbit().Connect()); };
            configure(scope);
            var error = Assert.Throws<T>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
            Assert.Equal(parameter, error.ParamName);
            Assert.StartsWith(message, error.Message);
            Assert.False(connected);
        }
        Check<ArgumentException>("Host", "Set Host.", scope => scope.Host = " ");
        Check<ArgumentOutOfRangeException>("Port", "Set Port between 0 and 65535.", scope => scope.Port = 65536);
        Check<ArgumentOutOfRangeException>("Port", "Set Port between 0 and 65535.", scope => scope.Port = -1);
        Check<ArgumentNullException>("Username", "Set Username.", scope => scope.Username = new InArgument<string>(_ => null!));
        Check<ArgumentNullException>("Password", "Set Password.", scope => scope.Password = new InArgument<SecureString>(_ => null!));
        var missing = Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new RabbitMqConnection
        {
            Body = new ActivityAction { Handler = new System.Activities.Statements.Sequence() }
        }));
        foreach (var name in new[] { "Host", "Username", "Password" })
            Assert.Contains($"required activity argument '{name}'", missing.Message);
    }

    public static TheoryData<Exception, string> Failures => new()
    {
        { new BrokerUnreachableException(new AggregateException(new IOException("synthetic-host", new SocketException((int)SocketError.ConnectionRefused)))), "ConnectionRefused" },
        { new BrokerUnreachableException(new AuthenticationException("synthetic-host")), "TLS" },
        { new BrokerUnreachableException(new AuthenticationFailureException("synthetic-user")), "ACCESS_REFUSED" },
        { new OperationInterruptedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 530, "NOT_ALLOWED - vhost synthetic not found")), "530 NOT_ALLOWED" },
        { new OperationInterruptedException(new ShutdownEventArgs(ShutdownInitiator.Library, 541, "synthetic text")), "541" },
        { new BrokerUnreachableException(null!), "BrokerUnreachableException" },
        { new IOException("synthetic-host"), "IOException" }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void ConnectionErrorsNameTheCauseButNoValues(Exception failure, string code)
    {
        var scope = Scope(new FakeRabbit());
        scope.Connect = (_, _) => Task.FromException<IConnection>(failure);
        var error = Assert.Throws<BrokerException>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
        Assert.Equal(code, error.Code);
        Assert.Equal($"RabbitMQ could not connect. Code: {code}.", error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
    }

    [Fact]
    public void TheRealClientReportsAnUnreachableBrokerWithinTheTimeout()
    {
        // Reserve a port that nothing listens on.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var scope = Scope(new FakeRabbit());
        scope.Connect = null;
        scope.Host = "127.0.0.1";
        scope.Port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        scope.UseTls = false;
        var error = Assert.Throws<BrokerException>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
        Assert.StartsWith("RabbitMQ could not connect. Code: ", error.Message);
        Assert.DoesNotContain("127.0.0.1", error.ToString());
        Assert.DoesNotContain("synthetic", error.ToString());
    }

    [Fact]
    public void ClosingLetsTheBrokerFinishBeforeTheConnectionIsReleased()
    {
        var broker = new FakeRabbit();
        WorkflowInvoker.Invoke(Scope(broker), Job.Limit);
        Assert.Equal(["connection.close 200 abort=True", "connection.dispose"], broker.Calls);
    }

    [Fact]
    public Task StudioBindsEverySetting() => Verify<RabbitMqConnectionViewModel>(new RabbitMqConnection(), "RabbitMQ Connection",
        new("Host", "Host", Input<string>("host"), Principal: true, Required: true),
        new("Port", "Port", Input<int>("port")),
        new("VirtualHost", "Virtual host", Input<string>("vhost"), Principal: true),
        new("Username", "Username", Input<string>("user"), Principal: true, Required: true),
        new("Password", "Password", Input<SecureString>("password"), Principal: true, Required: true),
        new("UseTls", "Use TLS", Input<bool>("tls")),
        new("Exchange", "Exchange", Input<string>("exchange")),
        new("DeadLetterExchange", "Dead-letter exchange", Input<string>("dead")),
        new("Timeout", "Timeout", Input<TimeSpan>("timeout")),
        new("Body", "Body", new ActivityAction(), Principal: true, Required: true));
}
