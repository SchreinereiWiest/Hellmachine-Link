using System.Buffers.Binary;
using System.Text.Json;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Core.Ipc;

public static class PipeFrame
{
    public const int MaxPayloadBytes = 64 * 1024;

    public static async Task<JsonDocument> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxPayloadBytes)
        {
            throw new InvalidDataException("Invalid IPC frame size.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(payload, LinkJson.DocumentOptions);
    }

    public static T Deserialize<T>(JsonDocument document) =>
        document.RootElement.Deserialize<T>(LinkJson.Options) ?? throw new JsonException("Missing IPC message.");

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, LinkJson.Options);
        if (bytes.Length > MaxPayloadBytes)
        {
            throw new InvalidDataException("IPC frame exceeds its size limit.");
        }

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        try
        {
            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
