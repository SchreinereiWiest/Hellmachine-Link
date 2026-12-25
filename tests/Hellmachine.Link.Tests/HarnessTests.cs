using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Integrations.Harness;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class HarnessTests
{
    [Fact]
    public async Task EnrollmentHeartbeatLossBackoffAndReconciliationRunInOrder()
    {
        var clock = new TestClock(DateTimeOffset.UnixEpoch.AddDays(1));
        using var handler = new MockHttp();
        using var http = new HttpClient(handler);
        var transport = new DraftHarnessClient(http);
        var session = new HarnessSession(clock, () => 0.5);
        var options = new HarnessConfiguration(HarnessMode.DraftTest, "https://harness.example.invalid/prefix", 10);
        session.Configure(options, 0);
        Uri? baseUri = ComputeValidation.NormalizeBase(options.BaseUrl);
        var credential = Encoding.ASCII.GetBytes("example-test-token-123");
        var enrollment = Guid.NewGuid();
        var node = new NodeRegistration(1, Guid.NewGuid(), "0.6.0", false, []);
        handler.Enqueue(HttpStatusCode.Created, $$"""{"version":1,"nodeId":"{{node.NodeId}}","enrollmentId":"{{enrollment}}"}""");
        handler.Enqueue(HttpStatusCode.OK, Beat(node.NodeId, enrollment, true));
        handler.Enqueue(HttpStatusCode.ServiceUnavailable, "test failure", TimeSpan.FromMinutes(8));
        handler.Enqueue(HttpStatusCode.Created, $$"""{"version":1,"nodeId":"{{node.NodeId}}","enrollmentId":"{{enrollment}}"}""");
        handler.Enqueue(HttpStatusCode.OK, Beat(node.NodeId, enrollment, false));
        handler.Enqueue(HttpStatusCode.OK, Beat(node.NodeId, enrollment, true));

        NodeHeartbeat Request(Guid id) => new(1, node.NodeId, id, Capacity.Unknown,
            new(ComputeDisposition.Unknown, PolicyReason.PresenceUnknown, [], 0, 0, 0, 0), PresenceState.Unknown, [], null);

        Assert.Null(await session.TickAsync(transport, baseUri, credential, node, Request, CancellationToken.None));
        Assert.Equal(HarnessPhase.Reconciling, session.Status.Phase);
        Assert.Equal("/prefix/link-draft/v1/register", handler.Paths.Single());
        clock.Advance(1);
        Assert.True((await session.TickAsync(transport, baseUri, credential, node, Request, CancellationToken.None))!.Reconciled);
        Assert.Equal(HarnessPhase.Online, session.Status.Phase);
        var last = session.Status.LastSeenUtc;
        clock.Advance(12);
        Assert.Null(await session.TickAsync(transport, baseUri, credential, node, Request, CancellationToken.None));
        Assert.Equal(HarnessPhase.Throttled, session.Status.Phase);
        Assert.Equal(last, session.Status.LastSeenUtc);
        Assert.True(session.Status.NextAttemptUtc >= clock.GetUtcNow().AddMinutes(8));
        Assert.Null(await session.TickAsync(transport, baseUri, credential, node, Request, CancellationToken.None));
        Assert.Equal(3, handler.Paths.Count);
        clock.Advance(481);
        await session.TickAsync(transport, baseUri, credential, node, Request, CancellationToken.None);
        clock.Advance(1);
        Assert.False((await session.TickAsync(transport, baseUri, credential, node, Request, CancellationToken.None))!.Reconciled);
        Assert.Equal(HarnessPhase.Reconciling, session.Status.Phase);
        clock.Advance(12);
        Assert.True((await session.TickAsync(transport, baseUri, credential, node, Request, CancellationToken.None))!.Reconciled);
        Assert.All(handler.Authorizations, value => Assert.Equal("Bearer example-test-token-123", value));
        Assert.DoesNotContain(handler.Requests, body => body.Contains("example-test-token-123", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RejectsHttpCredentialsErrorsRedirectsWrongVersionsAndOversizeReplies()
    {
        using var handler = new MockHttp();
        using var http = new HttpClient(handler);
        var transport = new DraftHarnessClient(http);
        var node = new NodeRegistration(1, Guid.NewGuid(), "0.6.0", false, []);
        var token = Encoding.ASCII.GetBytes("example-test-token-123");
        var endpoint = new Uri("https://harness.example.invalid/");
        Assert.Equal(HarnessPhase.ContractPending,
            (await transport.RegisterAsync(new("http://harness.example.invalid/"), token, node, CancellationToken.None)).Phase);
        Assert.Equal(HarnessPhase.CredentialMissing,
            (await transport.RegisterAsync(endpoint, Encoding.ASCII.GetBytes("too-short"), node, CancellationToken.None)).Phase);
        Assert.Empty(handler.Paths);

        handler.Enqueue(HttpStatusCode.Unauthorized, "");
        handler.Enqueue(HttpStatusCode.Redirect, "");
        handler.Enqueue(HttpStatusCode.OK, $$"""{"version":2,"nodeId":"{{node.NodeId}}","enrollmentId":"{{Guid.NewGuid()}}"}""");
        handler.Enqueue(HttpStatusCode.OK, new string('x', DraftHarnessClient.MaxFrame + 1));
        Assert.Equal(HarnessPhase.InvalidCredentials, (await transport.RegisterAsync(endpoint, token, node, CancellationToken.None)).Phase);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HarnessPhase.Incompatible, (await transport.RegisterAsync(endpoint, token, node, CancellationToken.None)).Phase);
        }
    }

    [Fact]
    public async Task ProductionHttpHandlerRejectsAnUntrustedTlsCertificate()
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = ServeAsync(listener, cert, lifetime.Token);
        using var client = DraftHarnessClient.CreateHttpClient();
        var adapter = new DraftHarnessClient(client);
        var result = await adapter.RegisterAsync(new($"https://127.0.0.1:{port}/"), Encoding.ASCII.GetBytes("example-test-token-123"),
            new(1, Guid.NewGuid(), "0.6.0", false, []), lifetime.Token);
        await serve;
        Assert.Equal(HarnessPhase.TlsRejected, result.Phase);
    }

    private static async Task ServeAsync(TcpListener listener, X509Certificate2 certificate, CancellationToken token)
    {
        using var socket = await listener.AcceptTcpClientAsync(token);
        await using var tls = new SslStream(socket.GetStream());
        try { await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token); }
        catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException) { }
    }

    private static string Beat(Guid node, Guid enrollment, bool ready) =>
        $$"""{"version":1,"nodeId":"{{node}}","enrollmentId":"{{enrollment}}","reconciled":{{(ready ? "true" : "false")}},"directive":null}""";

    private sealed class MockHttp : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Code, string Body, TimeSpan? Retry)> responses = new();
        public List<string> Paths { get; } = [];
        public List<string?> Authorizations { get; } = [];
        public List<string> Requests { get; } = [];

        public void Enqueue(HttpStatusCode code, string body, TimeSpan? retry = null) => responses.Enqueue((code, body, retry));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Authorizations.Add(request.Headers.Authorization?.ToString());
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var (code, body, retry) = responses.Dequeue();
            var response = new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (retry is { } delay) { response.Headers.RetryAfter = new(delay); }
            return response;
        }
    }
}
