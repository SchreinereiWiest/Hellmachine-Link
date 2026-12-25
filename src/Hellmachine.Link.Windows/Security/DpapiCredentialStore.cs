using System.Runtime.Versioning;
using System.Security.Cryptography;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Windows.Security;

public enum CredentialSlot
{
    AiHarness,
    HomeAssistant,
}

/// <summary>Stores DPAPI ciphertext under the configured process account. Callers own and clear plaintext.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiCredentialStore(string directory)
{
    private const int MaxSecretBytes = 4096;

    public async Task StoreAsync(CredentialSlot slot, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken,
        byte[]? scope = null)
    {
        if (secret.Length is 0 or > MaxSecretBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(secret));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var plaintext = secret.ToArray();
        try
        {
            var encrypted = ProtectedData.Protect(plaintext, scope, DataProtectionScope.CurrentUser);
            await AtomicFile.WriteAsync(GetPath(slot), encrypted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public async Task<byte[]?> ReadAsync(CredentialSlot slot, CancellationToken cancellationToken, byte[]? scope = null)
    {
        try
        {
            var encrypted = await AtomicFile.ReadAsync(GetPath(slot), 16 * 1024, cancellationToken).ConfigureAwait(false);
            return ProtectedData.Unprotect(encrypted, scope, DataProtectionScope.CurrentUser);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private string GetPath(CredentialSlot slot) => Path.Combine(directory, slot switch
    {
        CredentialSlot.AiHarness => "ai-harness.dpapi",
        CredentialSlot.HomeAssistant => "home-assistant.dpapi",
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    });
}
