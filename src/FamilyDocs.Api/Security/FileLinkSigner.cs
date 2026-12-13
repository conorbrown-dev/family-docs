using System.Security.Cryptography;
using System.Text;

namespace FamilyDocs.Api.Security;

/// <summary>
/// Makes short-lived signed links so the document server can fetch a file
/// without a family member's sign-in.
/// </summary>
public sealed class FileLinkSigner(string secret, TimeProvider clock)
{
    private readonly byte[] _key = SHA256.HashData(Encoding.UTF8.GetBytes("family-docs-file-link|" + secret));

    public (long Expires, string Signature) Sign(string id, TimeSpan lifetime)
    {
        var expires = clock.GetUtcNow().Add(lifetime).ToUnixTimeSeconds();
        return (expires, Compute(id, expires));
    }

    public bool IsValid(string id, long expires, string? signature)
    {
        if (string.IsNullOrEmpty(signature) || clock.GetUtcNow().ToUnixTimeSeconds() > expires) return false;
        var expected = Encoding.ASCII.GetBytes(Compute(id, expires));
        var given = Encoding.ASCII.GetBytes(signature);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    private string Compute(string id, long expires) =>
        Hs256Jwt.Base64Url(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{id}|{expires}")));
}
