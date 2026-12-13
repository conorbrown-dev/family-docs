using System.Globalization;

namespace FamilyDocs.Api.Storage;

public sealed class FileSystemDocumentStoreOptions
{
    /// <summary>Folder that holds the documents, e.g. E:\FamilyDocs or /data.</summary>
    public string Root { get; set; } = "data";

    /// <summary>File types the editor can open.</summary>
    public string[] AllowedExtensions { get; set; } =
        [".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".doc", ".xls", ".ppt", ".rtf", ".txt", ".csv", ".pdf"];
}

/// <summary>
/// Keeps documents as plain files in one folder, so they stay readable without the app.
/// Previous versions go to ".versions/&lt;document&gt;/&lt;timestamp&gt;&lt;ext&gt;".
/// </summary>
public sealed class FileSystemDocumentStore : IDocumentStore
{
    private const string VersionsFolder = ".versions";
    private const string VersionFormat = "yyyyMMdd'T'HHmmssfffffff'Z'";

    private readonly string _root;
    private readonly HashSet<string> _allowed;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public FileSystemDocumentStore(FileSystemDocumentStoreOptions options)
    {
        _root = Path.GetFullPath(options.Root);
        _allowed = new HashSet<string>(options.AllowedExtensions, StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public Task<IReadOnlyList<DocumentInfo>> ListAsync(CancellationToken ct = default)
    {
        var docs = new DirectoryInfo(_root)
            .EnumerateFiles()
            .Where(f => _allowed.Contains(f.Extension) && !f.Name.StartsWith('.'))
            .Select(ToInfo)
            .OrderByDescending(d => d.ModifiedUtc)
            .ToList();
        return Task.FromResult<IReadOnlyList<DocumentInfo>>(docs);
    }

    public Task<DocumentInfo?> GetAsync(string id, CancellationToken ct = default)
    {
        var path = PathFor(id);
        return Task.FromResult(path is not null && File.Exists(path) ? ToInfo(new FileInfo(path)) : null);
    }

    public Task<Stream?> OpenReadAsync(string id, CancellationToken ct = default)
    {
        var path = PathFor(id);
        if (path is null || !File.Exists(path)) return Task.FromResult<Stream?>(null);
        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Task.FromResult<Stream?>(stream);
    }

    public async Task<DocumentInfo> CreateAsync(string fileName, Stream content, CancellationToken ct = default)
    {
        var name = Path.GetFileName(fileName ?? "");
        var path = PathFor(name) ?? throw new ArgumentException("That file name or type isn't allowed.", nameof(fileName));

        await _writeLock.WaitAsync(ct);
        try
        {
            if (File.Exists(path)) throw new IOException($"A document called '{name}' already exists.");
            await WriteAtomicallyAsync(path, content, ct);
            return ToInfo(new FileInfo(path));
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<DocumentInfo> SaveNewVersionAsync(string id, Stream content, CancellationToken ct = default)
    {
        var path = PathFor(id) ?? throw new ArgumentException("Unknown document.", nameof(id));

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Unknown document.", id);

            var versionDir = Path.Combine(_root, VersionsFolder, id);
            Directory.CreateDirectory(versionDir);
            var stamp = File.GetLastWriteTimeUtc(path).ToString(VersionFormat, CultureInfo.InvariantCulture);
            var versionPath = Path.Combine(versionDir, stamp + Path.GetExtension(path));
            if (!File.Exists(versionPath)) File.Copy(path, versionPath);

            await WriteAtomicallyAsync(path, content, ct);
            return ToInfo(new FileInfo(path));
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task<IReadOnlyList<DocumentVersion>> ListVersionsAsync(string id, CancellationToken ct = default)
    {
        var versionDir = PathFor(id) is null ? null : Path.Combine(_root, VersionsFolder, id);
        if (versionDir is null || !Directory.Exists(versionDir))
            return Task.FromResult<IReadOnlyList<DocumentVersion>>([]);

        var versions = new DirectoryInfo(versionDir)
            .EnumerateFiles()
            .Select(f => new DocumentVersion(
                Path.GetFileNameWithoutExtension(f.Name),
                DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f.Name), VersionFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                    ? new DateTimeOffset(t, TimeSpan.Zero)
                    : new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero),
                f.Length))
            .OrderByDescending(v => v.SavedUtc)
            .ToList();
        return Task.FromResult<IReadOnlyList<DocumentVersion>>(versions);
    }

    /// <summary>
    /// Maps a document id (its file name) to a path inside the root, or null when the
    /// name could escape the folder, is hidden, or has a type the editor can't open.
    /// </summary>
    internal string? PathFor(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 200) return null;
        if (id != Path.GetFileName(id) || id.StartsWith('.')) return null;
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains('/') || id.Contains('\\')) return null;
        if (!_allowed.Contains(Path.GetExtension(id))) return null;

        var full = Path.GetFullPath(Path.Combine(_root, id));
        return Path.GetDirectoryName(full) == _root ? full : null;
    }

    private DocumentInfo ToInfo(FileInfo f)
    {
        var versionDir = Path.Combine(_root, VersionsFolder, f.Name);
        var versions = Directory.Exists(versionDir) ? Directory.GetFiles(versionDir).Length : 0;
        return new DocumentInfo(
            f.Name,
            Path.GetFileNameWithoutExtension(f.Name),
            f.Extension.TrimStart('.').ToLowerInvariant(),
            f.Length,
            new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero),
            versions);
    }

    private static async Task WriteAtomicallyAsync(string path, Stream content, CancellationToken ct)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(output, ct);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
