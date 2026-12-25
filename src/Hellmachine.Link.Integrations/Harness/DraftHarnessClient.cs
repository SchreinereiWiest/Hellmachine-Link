using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hellmachine.Link.Core.Computing;

namespace Hellmachine.Link.Integrations.Harness;

public sealed class DraftHarnessClient(HttpClient client) : IHarnessTransport
{
    public const int MaxFrame = 24 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 16,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) },
    };

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(3),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 1,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public Task<HarnessResult<RegistrationReply>> RegisterAsync(Uri? endpoint, ReadOnlyMemory<byte> credential,
        NodeRegistration request, CancellationToken token) =>
        ExchangeAsync<NodeRegistration, RegistrationReply>(endpoint, HarnessContract.RegisterPath, credential, request,
            reply => reply.Version == HarnessContract.Version && reply.NodeId == request.NodeId && reply.EnrollmentId != Guid.Empty,
            token);

    public Task<HarnessResult<HeartbeatReply>> HeartbeatAsync(Uri? endpoint, ReadOnlyMemory<byte> credential,
        NodeHeartbeat request, CancellationToken token) =>
        ExchangeAsync<NodeHeartbeat, HeartbeatReply>(endpoint, HarnessContract.HeartbeatPath, credential, request,
            reply => reply.Version == HarnessContract.Version && reply.NodeId == request.NodeId &&
                reply.EnrollmentId == request.EnrollmentId, token);

    private async Task<HarnessResult<TReply>> ExchangeAsync<TRequest, TReply>(Uri? endpoint, string path,
        ReadOnlyMemory<byte> credential, TRequest body, Func<TReply, bool> validateReply, CancellationToken token)
        where TReply : class
    {
        if (endpoint is not { IsAbsoluteUri: true } || ComputeValidation.NormalizeBase(endpoint.AbsoluteUri) is not { } address)
        {
            return new(null, HarnessPhase.ContractPending);
        }

        if (!ComputeValidation.IsBearer(credential.Span))
        {
            return new(null, HarnessPhase.CredentialMissing);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(body, Json);
            if (bytes.Length > MaxFrame) { return new(null, HarnessPhase.Incompatible); }
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, path))
            {
                Content = new ByteArrayContent(bytes),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Encoding.ASCII.GetString(credential.Span));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var phase = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => HarnessPhase.InvalidCredentials,
                    HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => HarnessPhase.Throttled,
                    HttpStatusCode.NotFound or HttpStatusCode.UpgradeRequired or HttpStatusCode.Conflict or
                    HttpStatusCode.BadRequest => HarnessPhase.Incompatible,
                    _ when (int)response.StatusCode is >= 300 and < 400 => HarnessPhase.Incompatible,
                    _ => HarnessPhase.Offline,
                };
                var after = response.Headers.RetryAfter?.Delta ??
                    (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
                return new(null, phase, after);
            }

            if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength > MaxFrame)
            {
                return new(null, HarnessPhase.Incompatible);
            }

            var output = new byte[MaxFrame + 1];
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var length = await stream.ReadAtLeastAsync(output, output.Length, false, limit.Token).ConfigureAwait(false);
            if (length > MaxFrame) { return new(null, HarnessPhase.Incompatible); }
            var value = JsonSerializer.Deserialize<TReply>(output.AsSpan(0, length), Json);
            return value is not null && validateReply(value) ? new(value, HarnessPhase.Online) : new(null, HarnessPhase.Incompatible);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(null, HarnessPhase.Offline);
        }
        catch (HttpRequestException exception)
        {
            return new(null, exception.HttpRequestError == HttpRequestError.SecureConnectionError
                ? HarnessPhase.TlsRejected : HarnessPhase.Offline);
        }
        catch (IOException) { return new(null, HarnessPhase.Offline); }
        catch (JsonException) { return new(null, HarnessPhase.Incompatible); }
    }
}
