using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Hellmachine.Link.Core.Computing;

namespace Hellmachine.Link.Windows.Security;

[SupportedOSPlatform("windows")]
public sealed class DpapiHarnessCredentials(DpapiCredentialStore vault) : IHarnessCredentials
{
    public async Task<byte[]?> ReadAsync(Uri endpoint, CancellationToken token)
    {
        try { return await vault.ReadAsync(CredentialSlot.AiHarness, token, Scope(endpoint)).ConfigureAwait(false); }
        catch (Exception exception) when (exception is CryptographicException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public async Task<bool> StoreAsync(Uri endpoint, byte[] credential, CancellationToken token)
    {
        if (!ComputeValidation.IsBearer(credential)) { return false; }
        try
        {
            await vault.StoreAsync(CredentialSlot.AiHarness, credential, token, Scope(endpoint)).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is CryptographicException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static byte[] Scope(Uri endpoint) => Encoding.UTF8.GetBytes("Hellmachine.Link.Harness.v1/" + endpoint.AbsoluteUri);
}
