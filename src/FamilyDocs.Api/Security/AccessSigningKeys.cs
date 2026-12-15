using Microsoft.IdentityModel.Tokens;

namespace FamilyDocs.Api.Security;

/// <summary>
/// Fetches and caches the Access team's public signing keys. Access rotates them,
/// so they are re-read hourly, and sooner when a token names a key we don't have.
/// </summary>
public sealed class AccessSigningKeys(
    CloudflareAccessOptions options,
    IHttpClientFactory httpFactory,
    TimeProvider clock,
    ILogger<AccessSigningKeys> log)
{
    public const string HttpClientName = "cloudflare-access";

    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);
    // Keeps made-up key ids from turning into a request to Cloudflare each.
    private static readonly TimeSpan MinRefreshInterval = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<SecurityKey> _keys = [];
    private DateTimeOffset _fetched = DateTimeOffset.MinValue;
    private DateTimeOffset _attempted = DateTimeOffset.MinValue;

    public async Task<IReadOnlyList<SecurityKey>> GetAsync(string keyId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            var stale = now - _fetched >= MaxAge || !_keys.Any(k => k.KeyId == keyId);
            if (stale && now - _attempted >= MinRefreshInterval) await RefreshAsync(now, ct);
            return _keys;
        }
        finally { _gate.Release(); }
    }

    private async Task RefreshAsync(DateTimeOffset now, CancellationToken ct)
    {
        var url = $"{options.Issuer}/cdn-cgi/access/certs";
        try
        {
            using var http = httpFactory.CreateClient(HttpClientName);
            var keys = new JsonWebKeySet(await http.GetStringAsync(url, ct)).GetSigningKeys();
            if (keys.Count == 0) throw new InvalidOperationException("The response held no signing keys.");
            _keys = [.. keys];
            _fetched = now;
        }
        // A cancelled request says nothing about Cloudflare, so it isn't counted as an attempt.
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Keep the keys we have. With none, every token is refused.
            log.LogError(e, "Couldn't fetch the Cloudflare Access signing keys from {Url}", url);
        }
        if (!ct.IsCancellationRequested) _attempted = now;
    }
}
