using System.Security.Cryptography;
using Siren.Core.Security;

namespace Siren.Security;

public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "Siren.Secrets.v1"u8.ToArray();

    public string SchemeId => "dpapi-current-user-v1";

    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        var copy = plaintext.ToArray();
        try
        {
            return ProtectedData.Protect(copy, Entropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(copy);
        }
    }

    public byte[] Unprotect(ReadOnlySpan<byte> ciphertext)
    {
        var copy = ciphertext.ToArray();
        try
        {
            return ProtectedData.Unprotect(copy, Entropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(copy);
        }
    }
}
