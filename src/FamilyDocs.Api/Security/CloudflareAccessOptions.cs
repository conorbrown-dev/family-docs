namespace FamilyDocs.Api.Security;

public sealed class CloudflareAccessOptions
{
    /// <summary>The Access team domain, e.g. yourteam.cloudflareaccess.com.</summary>
    public string TeamDomain { get; set; } = "";

    /// <summary>The Application Audience (AUD) tag of the Access application.</summary>
    public string Audience { get; set; } = "";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(TeamDomain) && !string.IsNullOrWhiteSpace(Audience);

    /// <summary>The "iss" claim Access puts in its tokens: https://yourteam.cloudflareaccess.com.</summary>
    public string Issuer
    {
        get
        {
            var value = TeamDomain.Trim().TrimEnd('/');
            if (!value.Contains("://")) value = "https://" + value;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps || uri.AbsolutePath != "/" || !uri.Host.Contains('.'))
                throw new InvalidOperationException(
                    "CloudflareAccess:TeamDomain must look like yourteam.cloudflareaccess.com.");
            return uri.GetLeftPart(UriPartial.Authority);
        }
    }

    /// <summary>Stops the app at startup on settings that would otherwise be silently wrong.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(TeamDomain) != string.IsNullOrWhiteSpace(Audience))
            throw new InvalidOperationException(
                "Set both CloudflareAccess:TeamDomain and CloudflareAccess:Audience, or neither.");
        if (IsConfigured) _ = Issuer;
    }
}
