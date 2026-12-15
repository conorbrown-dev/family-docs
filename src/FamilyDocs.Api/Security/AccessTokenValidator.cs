using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FamilyDocs.Api.Security;

/// <summary>Checks the signed token Cloudflare Access adds to every request it lets through.</summary>
public sealed class AccessTokenValidator(
    CloudflareAccessOptions options,
    AccessSigningKeys signingKeys,
    ILogger<AccessTokenValidator> log)
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    /// <summary>Returns who the token is for, or null unless everything about it checks out.</summary>
    public async Task<ClaimsPrincipal?> ValidateAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || !_handler.CanReadToken(token)) return null;

        string keyId;
        try { keyId = _handler.ReadJsonWebToken(token).Kid; }
        catch (ArgumentException) { return null; }

        var keys = await signingKeys.GetAsync(keyId, ct);
        var result = await _handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = options.Issuer,
            ValidAudience = options.Audience.Trim(),
            IssuerSigningKeys = keys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        });

        if (result.IsValid) return new ClaimsPrincipal(result.ClaimsIdentity);

        // The type only: the message can quote parts of the token.
        log.LogWarning("Rejected a Cloudflare Access token: {Reason}", result.Exception?.GetType().Name);
        return null;
    }
}
