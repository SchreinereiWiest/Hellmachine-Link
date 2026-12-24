namespace Hellmachine.Link.Core.Settings;

public static class AtomicFile
{
    public static async Task<byte[]> ReadAsync(string path, int maxBytes, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);

        if (file.Length > maxBytes)
        {
            throw new InvalidDataException("File exceeds its size limit.");
        }

        var bytes = new byte[maxBytes + 1];
        var length = await file.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken)
            .ConfigureAwait(false);
        if (length > maxBytes)
        {
            throw new InvalidDataException("File exceeds its size limit.");
        }

        return bytes[..length];
    }

    public static async Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous))
            {
                await file.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Preserve the original operation's result if temporary-file cleanup fails.
            }
        }
    }
}
