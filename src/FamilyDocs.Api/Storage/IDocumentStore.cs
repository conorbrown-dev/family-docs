namespace FamilyDocs.Api.Storage;

/// <summary>
/// Where documents live. The first version keeps them in one folder on disk;
/// personal spaces and a shared Family folder come later behind this same interface.
/// </summary>
public interface IDocumentStore
{
    Task<IReadOnlyList<DocumentInfo>> ListAsync(CancellationToken ct = default);

    Task<DocumentInfo?> GetAsync(string id, CancellationToken ct = default);

    Task<Stream?> OpenReadAsync(string id, CancellationToken ct = default);

    /// <summary>Adds a new document. Fails if one with the same name exists.</summary>
    Task<DocumentInfo> CreateAsync(string fileName, Stream content, CancellationToken ct = default);

    /// <summary>
    /// Replaces a document's content. The current content is kept as a previous
    /// version first, so a save never loses anything.
    /// </summary>
    Task<DocumentInfo> SaveNewVersionAsync(string id, Stream content, CancellationToken ct = default);

    Task<IReadOnlyList<DocumentVersion>> ListVersionsAsync(string id, CancellationToken ct = default);
}
