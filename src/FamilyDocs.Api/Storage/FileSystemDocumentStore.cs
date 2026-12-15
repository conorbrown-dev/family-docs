using System.Globalization;
using System.Text.RegularExpressions;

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
/// Archived documents go to ".archive/&lt;timestamp&gt;/", their versions beside them.
/// </summary>
public sealed class FileSystemDocumentStore : IDocumentStore
{
    private const string VersionsFolder = ".versions";
    private const string ArchiveFolder = ".archive";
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
        var path = NewPathFor(name);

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

    public async Task<DocumentInfo> RenameAsync(string id, string newFileName, CancellationToken ct = default)
    {
        var path = PathFor(id) ?? throw new FileNotFoundException("Unknown document.", id);
        var newPath = NewPathFor(newFileName);
        if (!string.Equals(Path.GetExtension(id), Path.GetExtension(newFileName), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Renaming can't change the file type.", nameof(newFileName));

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Unknown document.", id);
            if (id == newFileName) return ToInfo(new FileInfo(path));

            // A change of capitals only is the same file on a Windows disk, so it "exists".
            var sameButForCase = string.Equals(id, newFileName, StringComparison.OrdinalIgnoreCase);
            if (!sameButForCase && File.Exists(newPath))
                throw new IOException($"A document called '{newFileName}' already exists.");

            var versions = Path.Combine(_root, VersionsFolder, id);
            var newVersions = Path.Combine(_root, VersionsFolder, newFileName);

            // Versions first: if moving the file then fails, they are put back.
            var movedVersions = Directory.Exists(versions);
            if (movedVersions) MoveVersions(versions, newVersions);
            try
            {
                if (sameButForCase)
                {
                    var step = path + ".tmp-" + Guid.NewGuid().ToString("N");
                    File.Move(path, step);
                    File.Move(step, newPath);
                }
                else File.Move(path, newPath);
            }
            catch when (movedVersions)
            {
                MoveVersions(newVersions, versions);
                throw;
            }
            return ToInfo(new FileInfo(newPath));
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ArchiveAsync(string id, CancellationToken ct = default)
    {
        var path = PathFor(id) ?? throw new FileNotFoundException("Unknown document.", id);

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Unknown document.", id);

            // A new folder each time, so archiving the same name twice keeps both.
            var stamp = DateTime.UtcNow.ToString(VersionFormat, CultureInfo.InvariantCulture);
            var archive = Path.Combine(_root, ArchiveFolder, stamp);
            Directory.CreateDirectory(archive);

            // The file first: if it's in use, nothing has moved.
            File.Move(path, Path.Combine(archive, id));
            var versions = Path.Combine(_root, VersionsFolder, id);
            if (Directory.Exists(versions)) MoveVersions(versions, Path.Combine(archive, VersionsFolder, id));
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

    /// <summary>
    /// Like <see cref="PathFor"/>, for a name that is about to be made. It also refuses
    /// what Windows can't store, because the app may run on Linux over a Windows folder.
    /// </summary>
    private string NewPathFor(string name)
    {
        var path = PathFor(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        if (path is null || name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c))
            || string.IsNullOrWhiteSpace(stem)
            || ReservedName.IsMatch(stem))
            throw new ArgumentException("That file name or type isn't allowed.", nameof(name));
        return path;
    }

    private static readonly Regex ReservedName =
        new(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)", RegexOptions.IgnoreCase);

    // File by file, so versions already under that name are kept and not overwritten.
    private static void MoveVersions(string from, string to)
    {
        // Capitals only: rename the folder itself, by way of another name.
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            var step = from + ".tmp-" + Guid.NewGuid().ToString("N");
            Directory.Move(from, step);
            Directory.Move(step, to);
            return;
        }

        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            for (var n = 2; File.Exists(target); n++)
                target = Path.Combine(to, $"{Path.GetFileNameWithoutExtension(file)}-{n}{Path.GetExtension(file)}");
            File.Move(file, target);
        }
        Directory.Delete(from);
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
