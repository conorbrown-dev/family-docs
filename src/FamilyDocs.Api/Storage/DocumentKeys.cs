using System.Security.Cryptography;
using System.Text;

namespace FamilyDocs.Api.Storage;

internal static class DocumentKeys
{
    /// <summary>
    /// Euro-Office document keys allow at most 128 characters from [0-9a-zA-Z.=_-],
    /// so the key is a short hash of the document id and its last change time.
    /// </summary>
    public static string For(string id, DateTimeOffset modifiedUtc)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{id}|{modifiedUtc.UtcTicks}"));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }
}
