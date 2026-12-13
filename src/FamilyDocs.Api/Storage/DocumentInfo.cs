namespace FamilyDocs.Api.Storage;

/// <summary>One document in the family library.</summary>
public sealed record DocumentInfo(
    string Id,
    string Name,
    string Extension,
    long SizeBytes,
    DateTimeOffset ModifiedUtc,
    int VersionCount)
{
    /// <summary>
    /// A key that changes whenever the file changes. Euro-Office uses it to tell
    /// whether its cached copy of the document is still current.
    /// </summary>
    public string EditorKey => DocumentKeys.For(Id, ModifiedUtc);
}

public sealed record DocumentVersion(string VersionId, DateTimeOffset SavedUtc, long SizeBytes);
