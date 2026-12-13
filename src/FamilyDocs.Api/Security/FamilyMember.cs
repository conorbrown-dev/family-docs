namespace FamilyDocs.Api.Security;

public sealed record FamilyMember(string Id, string Name);

/// <summary>
/// Works out who is using the app. For now this trusts the email header that
/// Cloudflare Access adds; checking the signed Cf-Access-Jwt-Assertion token is
/// the next step before the app goes on the tunnel.
/// </summary>
public static class FamilyMemberResolver
{
    public const string AccessEmailHeader = "Cf-Access-Authenticated-User-Email";

    public static FamilyMember Resolve(HttpContext context, string fallbackName)
    {
        var email = context.Request.Headers[AccessEmailHeader].ToString();
        if (string.IsNullOrWhiteSpace(email)) return new FamilyMember("local", fallbackName);

        var name = email.Split('@')[0];
        return new FamilyMember(email.ToLowerInvariant(), name);
    }
}
