using System.Activities;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluent.Kafka;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Super.Messaging.Kafka.Activities.ViewModels;
using Xunit;
using static Super.Messaging.Activities.Tests.Designer;
using static Super.Messaging.Kafka.Activities.Tests.ConsumerTests;

namespace Super.Messaging.Kafka.Activities.Tests;

public sealed class ConnectionTests(MockCluster cluster) : IClassFixture<MockCluster>
{
    private static InArgument<SecureString> Secret(string value)
    {
        var secret = new NetworkCredential("", value).SecurePassword;
        return new InArgument<SecureString>(_ => secret);
    }

    private static InArgument<Dictionary<string, string>> Settings(string name, string value)
    {
        var settings = new Dictionary<string, string> { [name] = value };
        return new InArgument<Dictionary<string, string>>(_ => settings);
    }

    private static KafkaOptions Options(Action<KafkaConnection> configure)
    {
        KafkaOptions? options = null;
        var scope = new KafkaConnection
        {
            BootstrapServers = "kafka.example:9093", GroupId = "robots",
            Body = new ActivityAction { Handler = new System.Activities.Statements.Sequence() },
            Open = value => new(options = value)
        };
        configure(scope);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        return options!;
    }

    [Fact]
    public void TheDefaultsConfirmEveryMessageAndNeverCommitOnTheirOwn()
    {
        var options = Options(_ => { });
        var producer = options.Producer();
        Assert.Equal(("kafka.example:9093", SecurityProtocol.Ssl), (producer.BootstrapServers, producer.SecurityProtocol));
        Assert.Null(producer.SaslMechanism);
        Assert.True(producer.EnableIdempotence);
        Assert.Null(producer.Acks);
        Assert.Equal((28_000, 10_000), (producer.MessageTimeoutMs, producer.TopicMetadataPropagationMaxMs));
        var consumer = options.Consumer();
        Assert.Equal(("robots", AutoOffsetReset.Earliest), (consumer.GroupId, consumer.AutoOffsetReset));
        Assert.False(consumer.EnableAutoCommit);
        Assert.False(consumer.EnableAutoOffsetStore);
        Assert.Equal(20_000, consumer.SessionTimeoutMs);
        Assert.Equal(TimeSpan.FromMinutes(30), options.ProcessingTime);
    }

    [Theory]
    [InlineData(KafkaAuthentication.Plain, true, SaslMechanism.Plain, SecurityProtocol.SaslSsl)]
    [InlineData(KafkaAuthentication.ScramSha256, true, SaslMechanism.ScramSha256, SecurityProtocol.SaslSsl)]
    [InlineData(KafkaAuthentication.ScramSha512, false, SaslMechanism.ScramSha512, SecurityProtocol.SaslPlaintext)]
    public void AUserSignsInWithTheChosenMethod(KafkaAuthentication method, bool tls, SaslMechanism mechanism, SecurityProtocol protocol)
    {
        var options = Options(scope =>
        {
            scope.Authentication = method;
            scope.Username = "robot";
            scope.Password = Secret("synthetic-password");
            scope.UseTls = tls;
            scope.ClientSettings = Settings("client.id", "orders-robot");
        });
        foreach (var client in new ClientConfig[] { options.Producer(), options.Consumer() })
        {
            Assert.Equal((mechanism, protocol, "robot", "synthetic-password"),
                (client.SaslMechanism, client.SecurityProtocol, client.SaslUsername, client.SaslPassword));
            Assert.Equal("orders-robot", client.ClientId);
        }
    }

    [Theory]
    [InlineData("sasl.mechanism", "GSSAPI", true, SecurityProtocol.SaslSsl)]
    [InlineData("sasl.mechanisms", "OAUTHBEARER", false, SecurityProtocol.SaslPlaintext)]
    public void ASignInThroughClientSettingsFollowsUseTls(string name, string value, bool tls, SecurityProtocol protocol)
    {
        var client = Options(scope =>
        {
            scope.UseTls = tls;
            scope.ClientSettings = Settings(name, value);
        }).Producer();
        Assert.Equal((value, protocol), (client.Get(name), client.SecurityProtocol));
    }

    [Fact]
    public void MissingAndInvalidSettingsFailBeforeConnecting()
    {
        void Check<T>(string parameter, string message, Action<KafkaConnection> configure) where T : ArgumentException
        {
            var opened = false;
            var error = Assert.Throws<T>(() => Options(scope =>
            {
                scope.Open = _ => { opened = true; throw new InvalidOperationException(); };
                configure(scope);
            }));
            Assert.Equal(parameter, error.ParamName);
            Assert.StartsWith(message, error.Message);
            Assert.False(opened);
        }
        Check<ArgumentException>("BootstrapServers", "Set BootstrapServers.", scope => scope.BootstrapServers = " ");
        Check<ArgumentException>("Username", "Set Username.", scope => scope.Authentication = KafkaAuthentication.Plain);
        Check<ArgumentNullException>("Password", "Set Password.", scope =>
        {
            scope.Authentication = KafkaAuthentication.Plain;
            scope.Username = "robot";
        });
        Check<ArgumentException>("Authentication", "Set Authentication to use Username and Password.", scope => scope.Username = "robot");
        foreach (var time in new[] { TimeSpan.Zero, TimeSpan.FromDays(2) })
            Check<ArgumentOutOfRangeException>("MaxProcessingTime", "Set MaxProcessingTime above zero and up to one day.",
                scope => scope.MaxProcessingTime = time);
        foreach (var name in new[]
        {
            "enable.auto.commit", "sasl.password", "group.id", "acks",
            // Use TLS would no longer say how the password travels.
            "security.protocol",
            // Without delivery reports, a publish succeeds before the broker has the message.
            "dotnet.producer.enable.delivery.reports", "dotnet.producer.enable.background.poll"
        })
            Check<ArgumentException>("ClientSettings", $"Remove {name} from ClientSettings. Kafka Connection controls it.",
                scope => scope.ClientSettings = Settings(name, "synthetic"));
        foreach (var name in new[] { "sasl.mechanism", "sasl.mechanisms" })
            Check<ArgumentException>("ClientSettings", $"Remove {name} from ClientSettings. Kafka Connection controls it.", scope =>
            {
                scope.Authentication = KafkaAuthentication.ScramSha512;
                scope.Username = "robot";
                scope.Password = Secret("synthetic");
                scope.ClientSettings = Settings(name, "PLAIN");
            });
    }

    [Theory]
    [InlineData("fetch.wait.maxx", "synthetic", "fetch.wait.maxx")]
    [InlineData("fetch.wait.max.ms", "synthetic", "fetch.wait.max.ms")]
    [InlineData("max.poll.interval.ms", "10", "InvalidConfiguration")]
    // The newer protocol takes the session timeout and the assignment from the broker.
    [InlineData("group.protocol", "consumer", "InvalidConfiguration")]
    public void ARejectedClientSettingIsNamedWithoutItsValue(string name, string value, string code)
    {
        var scope = Scope(cluster.Address, "robots", new ReceiveMessages { Source = cluster.Topic() });
        scope.ClientSettings = Settings(name, value);
        var error = Assert.Throws<BrokerException>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
        Assert.Equal($"Kafka rejected a client setting. Check the names and values in Client settings. Code: {code}.", error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
    }

    [Fact]
    public void OperationsThatKafkaLacksFailBeforeAnyRequest()
    {
        void Check(string message, string? group, Activity step)
        {
            // Nothing listens at this address.
            var error = Assert.Throws<NotSupportedException>(() =>
                WorkflowInvoker.Invoke(Scope("127.0.0.1:1", group, step), Job.Limit));
            Assert.Equal(message, error.Message);
        }
        var message = new BrokerMessage([]);
        Check("Kafka does not support Peek Messages. Receive the messages through a connection with another Group ID.",
            "robots", new PeekMessages { Source = "orders" });
        Check("Kafka does not support Abandon Message. Leave the message unsettled to receive it again in a later connection scope, or use Dead-letter Message.",
            "robots", new AbandonMessage { Message = new(_ => message) });
        foreach (var group in new[] { null, " " })
            Check("Kafka does not support Receive Messages. Set Group ID on Kafka Connection.", group, new ReceiveMessages { Source = "orders" });
    }

    [Theory]
    [InlineData("127.0.0.1:1", KafkaAuthentication.None, "Local_Transport")]
    // Every system refuses this name without a question to a DNS server, which can take longer than the timeout.
    [InlineData("synthetic-name-with-more-characters-than-a-part-of-a-dns-name-can-have.invalid:9092", KafkaAuthentication.None, "Local_Resolve")]
    // The simulation has no sign-in, so it refuses every user.
    [InlineData(null, KafkaAuthentication.Plain, "Local_Authentication")]
    public Task ConnectionErrorsNameTheCauseWithinTheTimeout(string? address, KafkaAuthentication method, string cause) =>
        Fails(address ?? cluster.Address, [cause], scope =>
        {
            if (method == KafkaAuthentication.None) return;
            scope.Authentication = method;
            scope.Username = "synthetic-user";
            scope.Password = Secret("synthetic-password");
        });

    private static Task Fails(string address, string[] causes, Action<KafkaConnection> configure)
    {
        async Task Check(Activity step, string text)
        {
            var scope = Scope(address, "robots", step);
            scope.Timeout = TimeSpan.FromSeconds(5);
            configure(scope);
            var error = await Assert.ThrowsAsync<BrokerException>(() => Task.Run(() => WorkflowInvoker.Invoke(scope, Job.Limit)));
            Assert.StartsWith(text, error.Message);
            Assert.Contains(error.Code, causes);
            Assert.DoesNotContain("synthetic", error.ToString());
            Assert.DoesNotContain("127.0.0.1", error.ToString());
        }
        return Task.WhenAll(
            Check(new PublishMessage { Destination = "orders", Body = new InArgument<object>(_ => "synthetic-body") },
                "Kafka could not publish the message in time. "),
            Check(new ReceiveMessages { Source = "orders", MaxWait = TimeSpan.FromSeconds(1) },
                "Kafka did not add this consumer to its group in time. "));
    }

    [Fact]
    public void AConnectionWithoutAnAnswerIsATimeout()
    {
        // Accepts the connection and stays silent.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        BrokerException Fail(string setting, string value)
        {
            var scope = Scope($"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", null,
                new PublishMessage { Destination = "orders", Body = new InArgument<object>(_ => "a") });
            scope.Timeout = TimeSpan.FromSeconds(5);
            scope.ClientSettings = Settings(setting, value);
            return Assert.Throws<BrokerException>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
        }
        Assert.Equal("Kafka could not publish the message in time. Code: Local_MsgTimedOut.", Fail("client.id", "robot").Message);
        // The client gives up on the connection before the message expires.
        Assert.Equal("Local_Transport", Fail("api.version.request.timeout.ms", "500").Code);
        listener.Stop();
    }

    [Fact]
    public async Task TlsRejectsAnUntrustedCertificateAndAPeerWithoutTls()
    {
        using var key = RSA.Create(2048);
        using var signed = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows cannot serve TLS with a key that exists in memory only.
        var pfx = signed.Export(X509ContentType.Pkcs12);
#if NET9_0_OR_GREATER
        using var certificate = X509CertificateLoader.LoadPkcs12(pfx, null);
#else
        using var certificate = new X509Certificate2(pfx);
#endif
        using var stop = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                await using var stream = new SslStream(client.GetStream());
                try { await stream.AuthenticateAsServerAsync(certificate); }
                catch (Exception ex) when (ex is IOException or AuthenticationException) { }
            }
        });
        var address = $"localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
        // Windows also tries ::1 and needs two of the three seconds until that attempt fails.
        void Configure(KafkaConnection scope, bool tls) => (scope.UseTls, scope.ClientSettings) = (tls, Settings("broker.address.family", "v4"));
        await Task.WhenAll(
            Fails(address, ["Local_Ssl"], scope => Configure(scope, true)),
            Fails(address, ["Local_Transport"], scope => Configure(scope, false)),
            // A broker without TLS can reset the connection. On Windows librdkafka does not recognize the number of that error.
            Fails(cluster.Address, OperatingSystem.IsWindows() ? ["Local_Transport", "Local_Ssl"] : ["Local_Transport"], scope => scope.UseTls = true));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
        listener.Stop();
    }

    [Fact]
    public Task StudioBindsEverySetting()
    {
        var settings = new Variable<Dictionary<string, string>>("settings");
        return Verify<KafkaConnectionViewModel>(new KafkaConnection(), "Kafka Connection",
            new("BootstrapServers", "Bootstrap servers", Input<string>("servers"), Principal: true, Required: true),
            new("GroupId", "Group ID", Input<string>("group"), Principal: true),
            new("Authentication", "Authentication", KafkaAuthentication.ScramSha512, Principal: true),
            new("Username", "Username", Input<string>("user"), Principal: true),
            new("Password", "Password", Input<SecureString>("password"), Principal: true),
            new("UseTls", "Use TLS", Input<bool>("tls")),
            new("StartPosition", "Start position", KafkaStartPosition.Latest),
            new("DeadLetterTopic", "Dead-letter topic", Input<string>("dead")),
            new("MaxProcessingTime", "Maximum processing time", Input<TimeSpan>("processing")),
            new("ClientSettings", "Client settings", new InArgument<Dictionary<string, string>>(settings)),
            new("Timeout", "Timeout", Input<TimeSpan>("timeout")),
            new("Body", "Body", new ActivityAction(), Principal: true, Required: true));
    }
}
