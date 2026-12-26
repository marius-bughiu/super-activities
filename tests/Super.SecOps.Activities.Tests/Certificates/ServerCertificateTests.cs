using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;

namespace Super.SecOps.Activities.Tests;

/// <summary>Get Server Certificate against real TLS servers on this machine.</summary>
public sealed class ServerCertificateTests : IDisposable
{
    private static readonly TimeSpan Guard = TimeSpan.FromMinutes(1);
    private readonly X509Certificate2 _root = TestCertificates.Authority("Root");

    public void Dispose() => _root.Dispose();

    [Fact]
    public async Task AValidCertificateIsReadWithoutSendingData()
    {
        using var issuer = TestCertificates.Authority("Issuer", _root);
        using var certificate = TestCertificates.Server(issuer);
        await using var server = new TlsServer(certificate) { Issuers = [issuer] };

        var outputs = Make.Run(Step(server));

        var info = Assert.IsType<CertificateInfo>(outputs["Certificate"]);
        Assert.Equal((CertificateProblems.None, true, "NoError"), (info.Problems, info.IsValid, info.ChainStatus));
        Assert.Equal((true, CertificateProblems.None), (outputs["IsValid"], outputs["Problems"]));
        Assert.Equal((server.Source, "CN=shop.example", issuer.Subject), (info.Source, info.Subject, info.Issuer));
        Assert.Equal(["shop.example", "127.0.0.1"], info.Names);
        Assert.Equal(["CN=shop.example", issuer.Subject, _root.Subject], info.Chain);
        Assert.Equal((certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime()), (info.NotBefore, info.NotAfter));
        Assert.Equal((DateTimeKind.Utc, DateTimeKind.Utc), (info.NotBefore.Kind, info.NotAfter.Kind));
        Assert.Equal(("RSA", 2048, "sha256RSA"), (info.KeyAlgorithm, info.KeySize, info.SignatureAlgorithm));
        Assert.Equal((certificate.Thumbprint, 64, certificate.SerialNumber), (info.Sha1Thumbprint, info.Sha256Thumbprint.Length, info.SerialNumber));
        Assert.StartsWith("Tls1", info.Protocol);
        Assert.StartsWith("TLS_", info.CipherSuite);
        Assert.False(info.HasPrivateKey);
        Assert.Equal(("shop.example", 0), Assert.Single(await server.ClosedAsync()));
    }

    [Theory]
    [InlineData(-90, -1, CertificateProblems.Expired)]
    [InlineData(1, 90, CertificateProblems.NotYetValid)]
    public async Task ACertificateOutsideItsDatesIsReported(int start, int end, CertificateProblems expected)
    {
        using var certificate = TestCertificates.Server(_root, start, end);
        await using var server = new TlsServer(certificate);
        Check(expected, Make.Run(Step(server)));
    }

    [Fact]
    public async Task AWrongNameIsReported()
    {
        using var certificate = TestCertificates.Server(_root);
        await using var server = new TlsServer(certificate);
        var step = Step(server);
        step.ServerName = "other.example";
        var info = Check(CertificateProblems.WrongName, Make.Run(step));
        // The chain is fine. Only the name is wrong.
        Assert.Equal("NoError", info.ChainStatus);
        Assert.Equal("other.example", Assert.Single(await server.ClosedAsync()).Name);
    }

    /// <summary>RFC 6066 has no dot at the end of a server name. On macOS, .NET would send it.</summary>
    [Fact]
    public async Task TheServerNameHasNoDotAtTheEnd()
    {
        using var certificate = TestCertificates.Server(_root);
        await using var server = new TlsServer(certificate);
        var step = Step(server);
        step.ServerName = "Shop.Example.";
        Assert.Equal(true, Make.Run(step)["IsValid"]);
        Assert.Equal("shop.example", Assert.Single(await server.ClosedAsync()).Name);
    }

    [Fact]
    public async Task TheAddressIsComparedWhenThereIsNoServerName()
    {
        using var certificate = TestCertificates.Server(_root);
        await using var server = new TlsServer(certificate);
        var step = Step(server);
        step.ServerName = new InArgument<string>();
        Assert.Equal(true, Make.Run(step)["IsValid"]);
    }

    [Fact]
    public async Task EveryProblemOfOneCertificateIsReported()
    {
        using var certificate = TestCertificates.Server(null, -90, -1, name: "other.example");
        await using var server = new TlsServer(certificate);
        Check(CertificateProblems.Expired | CertificateProblems.WrongName | CertificateProblems.SelfSigned, Make.Run(Step(server)));
    }

    /// <summary>Servers leave out the root, so the robot cannot tell an unknown root from a missing issuer.</summary>
    [Fact]
    public async Task AnUnknownRootIsReported()
    {
        using var stranger = TestCertificates.Authority("Stranger");
        using var certificate = TestCertificates.Server(stranger);
        await using var server = new TlsServer(certificate) { Issuers = [stranger] };
        var info = Check(CertificateProblems.None, Make.Run(Step(server)));
        Assert.True(info.Problems is CertificateProblems.UntrustedRoot or CertificateProblems.IncompleteChain, info.ChainStatus);
    }

    /// <summary>The certificate names a URL for its issuer. The robot must not open it, because the server chose it.</summary>
    [Fact]
    public async Task AMissingIssuerIsReportedAndNotDownloaded()
    {
        var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        try
        {
            using var issuer = TestCertificates.Authority("Missing", _root);
            using var certificate = TestCertificates.Server(issuer, issuerUrl: $"http://{web.LocalEndpoint}/issuer.cer");
            await using var server = new TlsServer(certificate);
            var info = Check(CertificateProblems.IncompleteChain, Make.Run(Step(server)));
            Assert.Equal(["CN=shop.example"], info.Chain);
            // macOS can open the URL when .NET asks it for the certificates of the server. Before .NET 10.0.16, Windows opens it for
            // the server of this test, which loads its own certificate. CertificateTests checks the chain on every system.
            if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() && Environment.Version >= new Version(10, 0, 16))
                Assert.False(web.Pending());
        }
        finally { web.Stop(); }
    }

    [Fact]
    public async Task ACertificateForAnotherPurposeIsReported()
    {
        using var certificate = TestCertificates.Server(_root, usage: TestCertificates.ClientAuth);
        await using var server = new TlsServer(certificate);
        Check(CertificateProblems.WrongUsage, Make.Run(Step(server)));
    }

    [Fact]
    public async Task ARenewedCertificateIsReadAtOnce()
    {
        using var first = TestCertificates.Server(_root, end: 2);
        using var second = TestCertificates.Server(_root, end: 80);
        await using var server = new TlsServer(first);
        Assert.Equal(first.Thumbprint, Info(Make.Run(Step(server))).Sha1Thumbprint);
        server.Certificate = second;
        Assert.Equal(second.Thumbprint, Info(Make.Run(Step(server))).Sha1Thumbprint);
    }

    [Fact]
    public async Task ParallelChecksKeepTheirResults()
    {
        using var valid = TestCertificates.Server(_root);
        using var expired = TestCertificates.Server(_root, -90, -1);
        await using var good = new TlsServer(valid);
        await using var bad = new TlsServer(expired);
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => Info(Make.Run(Step(i % 2 == 0 ? good : bad))))));
        for (int i = 0; i < results.Length; i++)
            Assert.Equal((i % 2 == 0 ? good.Source : bad.Source, i % 2 == 0), (results[i].Source, results[i].IsValid));
    }

    [Fact]
    public async Task ASilentServerEndsAtTheTimeLimit()
    {
        await using var server = new TlsServer((_, cancellation) => Task.Delay(-1, cancellation));
        var step = Step(server);
        step.Timeout = TimeSpan.FromSeconds(1);
        var error = Assert.Throws<TimeoutException>(() => Make.Run(step));
        Assert.Equal($"{server.Source} did not complete a TLS handshake within 1 seconds.", error.Message);
    }

    [Theory]
    [InlineData("220 mail.example ESMTP\r\n")]
    [InlineData("")]
    public async Task AServerWithoutTlsFailsTheStep(string text)
    {
        await using var server = new TlsServer(async (stream, cancellation) => await stream.WriteAsync(Encoding.ASCII.GetBytes(text), cancellation));
        var error = Assert.Throws<IOException>(() => Make.Run(Step(server)));
        Assert.StartsWith($"The certificate of {server.Source} could not be read.", error.Message);
        Assert.NotNull(error.InnerException);
    }

    [Fact]
    public void AClosedPortFailsTheStep()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var error = Assert.Throws<IOException>(() => Make.Run(new GetServerCertificate { Host = "127.0.0.1", Port = port }));
        Assert.IsType<SocketException>(error.InnerException);
    }

    [Fact]
    public async Task CancelingTheWorkflowEndsTheCheck()
    {
        await using var server = new TlsServer((_, cancellation) => Task.Delay(-1, cancellation));
        var step = Step(server);
        step.Timeout = TimeSpan.FromMinutes(10);
        var completed = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var application = new WorkflowApplication(step) { Completed = args => completed.SetResult(args.CompletionState) };
        application.Run();
        await server.Connected.Task.WaitAsync(TimeSpan.FromMinutes(1));
        application.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, await completed.Task.WaitAsync(TimeSpan.FromMinutes(1)));
    }

    /// <summary>
    /// The system checks the certificate inside the handshake and can download an issuer there. The server chooses the
    /// address, so the step must not wait for it.
    /// </summary>
    [Fact]
    public async Task ASlowCheckOfTheCertificateEndsAtTheTimeLimit()
    {
        using var certificate = TestCertificates.Server(_root);
        await using var server = new TlsServer(certificate);
        var release = new ManualResetEventSlim();
        var step = Step(server, () =>
        {
            release.Wait(Guard);
            throw new InvalidOperationException("The step waited for the check.");
        });
        step.Timeout = TimeSpan.FromSeconds(1);
        try { Assert.Throws<TimeoutException>(() => Make.Run(step)); }
        finally { release.Set(); }
    }

    [Fact]
    public async Task ACanceledCheckEndsTheConnectionAndHidesItsLateError()
    {
        const string text = "synthetic late error";
        using var certificate = TestCertificates.Server(_root);
        await using var server = new TlsServer(certificate);
        Assert.Empty(await UnobservedAsync(text, () => AbandonAsync(server)));

        // Keep the tasks out of the frame of the test, so that nothing holds them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static async Task<WeakReference> AbandonAsync(TlsServer server)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new ManualResetEventSlim();
            Func<X509Certificate2Collection> slow = () =>
            {
                started.TrySetResult();
                release.Wait(Guard);
                throw new InvalidOperationException(text);
            };
            using var cancel = new CancellationTokenSource();
            var reading = ServerProbe.ReadAsync("127.0.0.1", server.Port, TestCertificates.Host, TimeSpan.FromMinutes(10), slow, cancel.Token);
            await started.Task.WaitAsync(Guard);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Guard));
            // The connection has ended although the check of the certificate has not.
            await server.Ended.Task.WaitAsync(Guard);
            release.Set();
            return new WeakReference(slow);
        }
    }

    /// <summary>The first branch has failed when the second one ends and cancels it.</summary>
    [Fact]
    public async Task CancelingAfterAnErrorLeavesNoUnobservedError()
    {
        await using var server = new TlsServer(async (stream, cancellation) =>
        {
            await stream.WriteAsync("220 mail.example ESMTP\r\n"u8.ToArray(), cancellation);
            while (await stream.ReadAsync(new byte[256], cancellation) > 0) { }
        });
        Assert.Empty(await UnobservedAsync(server.Source, () => Task.FromResult(Cancel())));

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference Cancel()
        {
            var step = Step(server);
            Make.Run(new System.Activities.Statements.Parallel { CompletionCondition = true, Branches = { step, new WaitForClient { Server = server, Failed = true } } });
            return new WeakReference(step);
        }
    }

    /// <summary>The first branch has its result when the second one ends and cancels it.</summary>
    [Fact]
    public async Task CancelingAfterTheHandshakeLeavesNoResult()
    {
        using var certificate = TestCertificates.Server(_root);
        await using var server = new TlsServer(certificate);
        var step = Step(server);
        var valid = new Variable<bool>();
        step.IsValid = new OutArgument<bool>(valid);
        var seen = new Capture { Value = valid };
        Make.Run(new Sequence
        {
            Variables = { valid },
            Activities =
            {
                new System.Activities.Statements.Parallel { CompletionCondition = true, Branches = { step, new WaitForClient { Server = server } } },
                seen
            }
        });
        Assert.Equal([false], seen.Values);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://shop.example/")]
    [InlineData("shop.example:443")]
    [InlineData("[::1]:443")]
    [InlineData("[::1]:")]
    [InlineData("192.168.1.10:443")]
    [InlineData("192.168.001.010")]
    [InlineData("192.168.001.010.")]
    [InlineData("00000000000000000000177.0.0.1")]
    [InlineData("0x7f.0.0.1")]
    [InlineData("0x00000000000000007f000001")]
    [InlineData("192.168.1")]
    [InlineData("12345")]
    // .NET does not read these as addresses, but the system can. On macOS the first two are 127.0.0.1 and the third one is 127.0.0.8.
    [InlineData("6425673729")]
    [InlineData("0x17f000001")]
    [InlineData("127.0.0.08")]
    [InlineData("127.0.0.256")]
    [InlineData("shop.example.1")]
    [InlineData("shop.example/path")]
    [InlineData("user@shop.example")]
    [InlineData("a b")]
    public void AHostWithOtherPartsIsRejected(string host)
    {
        Assert.StartsWith("Host must be a name", Assert.Throws<ArgumentException>(() => Make.Run(new GetServerCertificate { Host = host })).Message);
        if (host.Length > 0)
            Assert.StartsWith("Server name must be a name",
                Assert.Throws<ArgumentException>(() => Make.Run(new GetServerCertificate { Host = "127.0.0.1", ServerName = host })).Message);
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData(" 127.0.0.1. ", "127.0.0.1")]
    [InlineData("::1", "::1")]
    [InlineData("[2001:DB8:0::1]", "2001:db8::1")]
    [InlineData("Shop.Example", "shop.example")]
    [InlineData("Shop.Example.", "shop.example.")]
    [InlineData("10.shop.example", "10.shop.example")]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("server1", "server1")]
    public void NamesAndAddressesKeepTheirTarget(string host, string expected) =>
        Assert.Equal(expected, GetServerCertificate.ReadName(host, "Host"));

    [Fact]
    public void PortAndTimeoutHaveLimits()
    {
        foreach (int port in new[] { 0, -1, 65536 })
            Assert.Equal("Port", Assert.Throws<ArgumentOutOfRangeException>(() => Make.Run(new GetServerCertificate { Host = "127.0.0.1", Port = port })).ParamName);
        foreach (var timeout in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1), TimeSpan.FromDays(1) })
            Assert.Equal("Timeout", Assert.Throws<ArgumentOutOfRangeException>(() => Make.Run(new GetServerCertificate { Host = "127.0.0.1", Timeout = timeout })).ParamName);
    }

    /// <summary>The other activities promise to work offline. Only the code of this activity calls a network class.</summary>
    [Fact]
    public void OnlyThisActivityUsesTheNetwork()
    {
        using var reader = new PEReader(File.OpenRead(typeof(GetServerCertificate).Assembly.Location));
        var metadata = reader.GetMetadataReader();
        var callers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0) continue;
            var code = reader.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
            for (int i = 0; i + 4 < code.Length; i++)
            {
                // call, callvirt and newobj, followed by a reference to a method of another assembly.
                if (code[i] is not (0x28 or 0x6F or 0x73) || code[i + 4] != 0x0A) continue;
                int row = BitConverter.ToInt32(code, i + 1) & 0xFFFFFF;
                if (row == 0 || row > metadata.GetTableRowCount(TableIndex.MemberRef)) continue;
                var member = metadata.GetMemberReference(MetadataTokens.MemberReferenceHandle(row));
                if (member.Parent.Kind != HandleKind.TypeReference) continue;
                var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
                string name = $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}";
                if (name.StartsWith("System.Net.Sockets.", StringComparison.Ordinal) || name.StartsWith("System.Net.Security.", StringComparison.Ordinal))
                    callers.Add(Outermost(metadata, method.GetDeclaringType()));
            }
        }
        Assert.Equal(["ServerProbe"], callers);
    }

    /// <summary>
    /// Runs a check whose error nobody reads and returns the errors with a text that the runtime reports for it. A host
    /// can end the process for one.
    /// </summary>
    private static async Task<string[]> UnobservedAsync(string text, Func<Task<WeakReference>> run)
    {
        var errors = new List<string>();
        void Observe(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            string error = args.Exception.ToString();
            if (error.Contains(text)) lock (errors) errors.Add(error);
        }
        TaskScheduler.UnobservedTaskException += Observe;
        try
        {
            var check = await run();
            for (int i = 0; i < 200 && check.IsAlive; i++)
            {
                await Task.Delay(10);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            lock (errors) return [.. errors];
        }
        finally { TaskScheduler.UnobservedTaskException -= Observe; }
    }

    /// <summary>Holds the thread of the workflow until the step has read the certificate or failed.</summary>
    private sealed class WaitForClient : CodeActivity
    {
        internal required TlsServer Server { get; init; }
        internal bool Failed { get; init; }
        protected override void Execute(CodeActivityContext context)
        {
            if (!Failed) Server.ClosedAsync().GetAwaiter().GetResult();
            // The step closes the connection a moment before it has its error.
            else if (Server.Ended.Task.Wait(Guard)) Thread.Sleep(100);
        }
    }

    private sealed class Capture : CodeActivity
    {
        internal List<bool> Values { get; } = [];
        public InArgument<bool> Value { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => Values.Add(Value.Get(context));
    }

    private static string Outermost(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var type = metadata.GetTypeDefinition(handle);
        return type.GetDeclaringType().IsNil ? metadata.GetString(type.Name) : Outermost(metadata, type.GetDeclaringType());
    }

    private GetServerCertificate Step(TlsServer server, Func<X509Certificate2Collection>? roots = null) => new()
    {
        Host = "127.0.0.1",
        Port = server.Port,
        ServerName = TestCertificates.Host,
        // A slow machine must not end a check that this suite expects to finish.
        Timeout = TimeSpan.FromMinutes(1),
        Roots = roots ?? (() => [_root])
    };

    private static CertificateInfo Info(IDictionary<string, object> outputs) => (CertificateInfo)outputs["Certificate"];

    /// <summary>Checks that the expected problems are reported and that no output calls the certificate valid.</summary>
    private static CertificateInfo Check(CertificateProblems expected, IDictionary<string, object> outputs)
    {
        var info = Info(outputs);
        Assert.True(info.Problems.HasFlag(expected), $"{info.Problems}. {info.ChainStatus}");
        Assert.Equal((false, false, info.Problems), (outputs["IsValid"], info.IsValid, outputs["Problems"]));
        return info;
    }
}
