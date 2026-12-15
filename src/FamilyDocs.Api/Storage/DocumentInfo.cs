namespace FamilyDocs.Api.Storage;

/// <summary>
/// One document in the family library. <see cref="Folder"/> is its folder, like
/// "Finances/Taxes", or "" for the top of the library. <see cref="Id"/> is the folder
/// and file name joined by '|', a character no file or folder name can hold.
/// </summary>
public sealed record DocumentInfo(
    string Id,
    string Name,
    string Extension,
    long SizeBytes,
    DateTimeOffset ModifiedUtc,
    int VersionCount,
    string Folder = "",
    string FileName = "")
{
    /// <summary>
    /// A key that changes whenever the file changes. Euro-Office uses it to tell
    /// whether its cached copy of the document is still current.
    /// </summary>
    public string EditorKey => DocumentKeys.For(Id, ModifiedUtc);
}

public sealed record DocumentVersion(string VersionId, DateTimeOffset SavedUtc, long SizeBytes);

/// <summary>A folder in the library. <see cref="Path"/> is like "Finances/Taxes".</summary>
public sealed record FolderInfo(string Path, string Name, string Parent);
