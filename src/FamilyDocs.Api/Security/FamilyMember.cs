namespace FamilyDocs.Api.Security;

public sealed record FamilyMember(string Id, string Name);

/// <summary>
/// Works out who is using the app, from the email in the verified Cloudflare Access
/// token. The plain email header is never trusted: anyone can send one.
/// </summary>
public static class FamilyMemberResolver
{
    public static FamilyMember Resolve(HttpContext context, string fallbackName)
    {
        var email = context.User.FindFirst("email")?.Value;
        if (string.IsNullOrWhiteSpace(email)) return new FamilyMember("local", fallbackName);

        var name = email.Split('@')[0];
        return new FamilyMember(email.ToLowerInvariant(), name);
    }
}
