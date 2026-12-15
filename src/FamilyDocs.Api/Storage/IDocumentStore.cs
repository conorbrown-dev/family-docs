namespace FamilyDocs.Api.Storage;

/// <summary>
/// Where documents live. The first version keeps them as files in a folder on disk,
/// in subfolders the family makes; personal spaces and a shared Family folder come
/// later behind this same interface.
/// </summary>
public interface IDocumentStore
{
    /// <summary>Every document, in every folder.</summary>
    Task<IReadOnlyList<DocumentInfo>> ListAsync(CancellationToken ct = default);

    /// <summary>Every folder, at any depth.</summary>
    Task<IReadOnlyList<FolderInfo>> ListFoldersAsync(CancellationToken ct = default);

    Task<DocumentInfo?> GetAsync(string id, CancellationToken ct = default);

    Task<Stream?> OpenReadAsync(string id, CancellationToken ct = default);

    /// <summary>Adds a new document. Fails if one with the same name exists.</summary>
    Task<DocumentInfo> CreateAsync(string fileName, Stream content, CancellationToken ct = default);

    /// <summary>Adds a new document to a folder ("" for the top). Fails if one with the same name is there.</summary>
    Task<DocumentInfo> CreateAsync(string folder, string fileName, Stream content, CancellationToken ct = default);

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

    /// <summary>
    /// Moves a document into another folder ("" for the top), taking its previous
    /// versions with it. Another document is never overwritten.
    /// </summary>
    Task<DocumentInfo> MoveAsync(string id, string folder, CancellationToken ct = default);

    /// <summary>Makes a folder inside another one ("" for the top).</summary>
    Task<FolderInfo> CreateFolderAsync(string parent, string name, CancellationToken ct = default);

    /// <summary>Renames a folder. Its documents and their versions go with it.</summary>
    Task<FolderInfo> RenameFolderAsync(string path, string newName, CancellationToken ct = default);

    /// <summary>
    /// Moves a folder into another one ("" for the top). Its documents and their versions
    /// go with it. A folder can't go inside itself.
    /// </summary>
    Task<FolderInfo> MoveFolderAsync(string path, string newParent, CancellationToken ct = default);

    /// <summary>Removes a folder, only when nothing at all is in it.</summary>
    Task DeleteFolderAsync(string path, CancellationToken ct = default);

    /// <summary>Takes a document out of the library without deleting it or its versions.</summary>
    Task ArchiveAsync(string id, CancellationToken ct = default);

    Task<IReadOnlyList<DocumentVersion>> ListVersionsAsync(string id, CancellationToken ct = default);
}
