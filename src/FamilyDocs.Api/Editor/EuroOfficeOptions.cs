namespace FamilyDocs.Api.Editor;

public sealed class EuroOfficeOptions
{
    /// <summary>Where browsers reach the document server, e.g. https://office.orangecastle.net.</summary>
    public string PublicUrl { get; set; } = "http://127.0.0.1:8080";

    /// <summary>
    /// Where this app reaches the document server to download saved files. Saved-file
    /// links from the editor are rewritten to this address, so the download doesn't
    /// have to go back out through the tunnel and Access.
    /// </summary>
    public string InternalUrl { get; set; } = "http://127.0.0.1:8080";

    /// <summary>
    /// Where the document server reaches this app (to open files and send saves).
    /// From inside Docker Desktop that's usually http://host.docker.internal:5080.
    /// </summary>
    public string AppUrlForEditor { get; set; } = "http://host.docker.internal:5080";

    /// <summary>Same secret as JWT_SECRET on the euro-office container. Keep it out of git.</summary>
    public string JwtSecret { get; set; } = "";

    /// <summary>
    /// Or a file that holds the secret, e.g. C:\Users\you\.euro-office-test\jwt_secret.txt.
    /// Used when JwtSecret is empty.
    /// </summary>
    public string? JwtSecretFile { get; set; }

    public string ResolveJwtSecret()
    {
        if (!string.IsNullOrWhiteSpace(JwtSecret)) return JwtSecret.Trim();
        if (!string.IsNullOrWhiteSpace(JwtSecretFile) && File.Exists(JwtSecretFile))
            return File.ReadAllText(JwtSecretFile).Trim();
        throw new InvalidOperationException(
            "Set EuroOffice:JwtSecret or EuroOffice:JwtSecretFile to the euro-office container's JWT_SECRET.");
    }

    /// <summary>How long a file link given to the editor stays valid.</summary>
    public TimeSpan FileLinkLifetime { get; set; } = TimeSpan.FromHours(12);
}
