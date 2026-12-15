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

    /// <summary>
    /// Renames a document, taking its previous versions with it. The file type can't
    /// change, and another document is never overwritten.
    /// </summary>
    Task<DocumentInfo> RenameAsync(string id, string newFileName, CancellationToken ct = default);

    /// <summary>Takes a document out of the library without deleting it or its versions.</summary>
    Task ArchiveAsync(string id, CancellationToken ct = default);

    Task<IReadOnlyList<DocumentVersion>> ListVersionsAsync(string id, CancellationToken ct = default);
}
