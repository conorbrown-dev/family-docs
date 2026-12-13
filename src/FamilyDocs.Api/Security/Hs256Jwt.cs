using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FamilyDocs.Api.Security;

/// <summary>
/// Signs and checks the HS256 tokens Euro-Office uses (JWT_ENABLED=true on the
/// document server). Kept small on purpose, with no extra packages.
/// </summary>
public sealed class Hs256Jwt
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly byte[] _key;

    public Hs256Jwt(string secret)
    {
        if (string.IsNullOrEmpty(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new ArgumentException("The Euro-Office JWT secret must be at least 32 bytes.", nameof(secret));
        _key = Encoding.UTF8.GetBytes(secret);
    }

    public string Sign(object payload)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));
        var signingInput = $"{header}.{body}";
        return $"{signingInput}.{Base64Url(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(signingInput)))}";
    }

    /// <summary>Returns the payload when the signature is good and the token hasn't expired.</summary>
    public JsonObject? Verify(string? token, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 3) return null;

        try
        {
            var header = JsonNode.Parse(FromBase64Url(parts[0])) as JsonObject;
            if (header?["alg"]?.GetValue<string>() != "HS256") return null;

            var expected = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"));
            if (!CryptographicOperations.FixedTimeEquals(expected, FromBase64Url(parts[2]))) return null;

            var payload = JsonNode.Parse(FromBase64Url(parts[1])) as JsonObject;
            if (payload is null) return null;

            if (payload["exp"] is JsonValue exp && exp.TryGetValue<long>(out var expSeconds))
            {
                var current = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
                if (current > expSeconds) return null;
            }
            return payload;
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }
}
