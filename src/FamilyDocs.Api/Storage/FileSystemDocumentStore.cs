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
/// Keeps documents as plain files in a folder and its subfolders, so they stay readable
/// without the app. A document's previous versions go to
/// ".versions/&lt;folders&gt;/&lt;document&gt;/&lt;timestamp&gt;&lt;ext&gt;".
/// Archived documents go to ".archive/&lt;timestamp&gt;/&lt;folders&gt;/", their versions beside them.
/// Names starting with a dot are hidden, at every level.
/// </summary>
public sealed class FileSystemDocumentStore : IDocumentStore
{
    private const string VersionsFolder = ".versions";
    private const string ArchiveFolder = ".archive";
    private const string VersionFormat = "yyyyMMdd'T'HHmmssfffffff'Z'";

    /// <summary>Joins the folders and file name in a document id. No name on Windows can hold it.</summary>
    public const char IdSeparator = '|';

    /// <summary>Joins folder names in a folder path, like "Finances/Taxes".</summary>
    public const char FolderSeparator = '/';

    // Keeps the full path of a version or an archived copy under Windows' usual 260 characters.
    private const int MaxNewPathLength = 180;
    private const int MaxDepth = 20;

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
        var docs = new List<DocumentInfo>();
        Walk(new DirectoryInfo(_root), [], (dir, folder) =>
        {
            foreach (var f in dir.EnumerateFiles())
                if (_allowed.Contains(f.Extension) && IsReadableName(f.Name))
                    docs.Add(ToInfo(f, [.. folder, f.Name]));
        });
        return Task.FromResult<IReadOnlyList<DocumentInfo>>(docs.OrderByDescending(d => d.ModifiedUtc).ToList());
    }

    public Task<IReadOnlyList<FolderInfo>> ListFoldersAsync(CancellationToken ct = default)
    {
        var folders = new List<FolderInfo>();
        Walk(new DirectoryInfo(_root), [], (_, folder) =>
        {
            if (folder.Length > 0) folders.Add(ToFolderInfo(folder));
        });
        return Task.FromResult<IReadOnlyList<FolderInfo>>(
            folders.OrderBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    public Task<DocumentInfo?> GetAsync(string id, CancellationToken ct = default)
    {
        var segments = SegmentsOfId(id);
        var path = segments is null ? null : FullPath(segments);
        return Task.FromResult(path is not null && File.Exists(path) ? ToInfo(new FileInfo(path), segments!) : null);
    }

    public Task<Stream?> OpenReadAsync(string id, CancellationToken ct = default)
    {
        var path = PathFor(id);
        if (path is null || !File.Exists(path)) return Task.FromResult<Stream?>(null);
        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Task.FromResult<Stream?>(stream);
    }

    public Task<DocumentInfo> CreateAsync(string fileName, Stream content, CancellationToken ct = default) =>
        CreateAsync("", fileName, content, ct);

    public async Task<DocumentInfo> CreateAsync(string folder, string fileName, Stream content, CancellationToken ct = default)
    {
        var name = Path.GetFileName(fileName ?? "");
        var folderSegments = ExistingFolder(folder);
        string[] segments = [.. folderSegments, CheckNewFileName(name)];
        var path = NewPath(segments);

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(FullPath(folderSegments))) throw NoSuchFolder();
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException($"Something called '{name}' is already in that folder.");
            await WriteAtomicallyAsync(path, content, ct);
            return ToInfo(new FileInfo(path), segments);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<DocumentInfo> SaveNewVersionAsync(string id, Stream content, CancellationToken ct = default)
    {
        var segments = SegmentsOfId(id) ?? throw new ArgumentException("Unknown document.", nameof(id));
        var path = FullPath(segments);

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Unknown document.", id);

            var versionDir = VersionsPath(segments);
            Directory.CreateDirectory(versionDir);
            var stamp = File.GetLastWriteTimeUtc(path).ToString(VersionFormat, CultureInfo.InvariantCulture);
            var versionPath = Path.Combine(versionDir, stamp + Path.GetExtension(path));
            if (!File.Exists(versionPath)) File.Copy(path, versionPath);

            await WriteAtomicallyAsync(path, content, ct);
            return ToInfo(new FileInfo(path), segments);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<DocumentInfo> RenameAsync(string id, string newFileName, CancellationToken ct = default)
    {
        var segments = SegmentsOfId(id) ?? throw new FileNotFoundException("Unknown document.", id);
        var oldName = segments[^1];
        string[] newSegments = [.. segments[..^1], CheckNewFileName(newFileName)];
        var path = FullPath(segments);
        var newPath = NewPath(newSegments);
        if (!string.Equals(Path.GetExtension(oldName), Path.GetExtension(newFileName), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Renaming can't change the file type.", nameof(newFileName));

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Unknown document.", id);
            if (oldName == newFileName) return ToInfo(new FileInfo(path), segments);

            // A change of capitals only is the same file on a Windows disk, so it "exists".
            var sameButForCase = string.Equals(oldName, newFileName, StringComparison.OrdinalIgnoreCase);
            if (!sameButForCase && (File.Exists(newPath) || Directory.Exists(newPath)))
                throw new IOException($"Something called '{newFileName}' is already in that folder.");

            MoveFileWithVersions(segments, newSegments, sameButForCase);
            return ToInfo(new FileInfo(newPath), newSegments);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<DocumentInfo> MoveAsync(string id, string folder, CancellationToken ct = default)
    {
        var segments = SegmentsOfId(id) ?? throw new FileNotFoundException("Unknown document.", id);
        var folderSegments = ExistingFolder(folder);
        string[] newSegments = [.. folderSegments, segments[^1]];
        var path = FullPath(segments);
        var newPath = NewPath(newSegments);

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Unknown document.", id);
            if (!Directory.Exists(FullPath(folderSegments))) throw NoSuchFolder();
            if (string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase)) return ToInfo(new FileInfo(path), segments);
            if (File.Exists(newPath) || Directory.Exists(newPath))
                throw new IOException($"Something called '{segments[^1]}' is already in that folder.");

            MoveFileWithVersions(segments, newSegments, sameButForCase: false);
            return ToInfo(new FileInfo(newPath), newSegments);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<FolderInfo> CreateFolderAsync(string parent, string name, CancellationToken ct = default)
    {
        var parentSegments = ExistingFolder(parent);
        string[] segments = [.. parentSegments, CheckNewFolderName(name)];
        var path = NewPath(segments);

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(FullPath(parentSegments))) throw NoSuchFolder();
            if (Directory.Exists(path) || File.Exists(path))
                throw new IOException($"Something called '{segments[^1]}' is already in that folder.");
            Directory.CreateDirectory(path);
            return ToFolderInfo(segments);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<FolderInfo> RenameFolderAsync(string path, string newName, CancellationToken ct = default)
    {
        var segments = ExistingFolder(path);
        if (segments.Length == 0) throw new ArgumentException("The top of the library can't be renamed.", nameof(path));
        string[] newSegments = [.. segments[..^1], CheckNewFolderName(newName)];

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(FullPath(segments))) throw NoSuchFolder();
            if (segments[^1] == newSegments[^1]) return ToFolderInfo(segments);
            var sameButForCase = string.Equals(segments[^1], newSegments[^1], StringComparison.OrdinalIgnoreCase);
            MoveFolderWithVersions(segments, newSegments, sameButForCase);
            return ToFolderInfo(newSegments);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<FolderInfo> MoveFolderAsync(string path, string newParent, CancellationToken ct = default)
    {
        var segments = ExistingFolder(path);
        if (segments.Length == 0) throw new ArgumentException("The top of the library can't be moved.", nameof(path));
        var parentSegments = ExistingFolder(newParent);
        if (IsSameOrInside(parentSegments, segments))
            throw new ArgumentException("A folder can't go inside itself.", nameof(newParent));
        string[] newSegments = [.. parentSegments, segments[^1]];

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(FullPath(segments)) || !Directory.Exists(FullPath(parentSegments))) throw NoSuchFolder();
            if (IsSameOrInside(segments[..^1], parentSegments) && IsSameOrInside(parentSegments, segments[..^1]))
                return ToFolderInfo(segments);
            MoveFolderWithVersions(segments, newSegments, sameButForCase: false);
            return ToFolderInfo(newSegments);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task DeleteFolderAsync(string path, CancellationToken ct = default)
    {
        var segments = ExistingFolder(path);
        if (segments.Length == 0) throw new ArgumentException("The top of the library can't be removed.", nameof(path));

        await _writeLock.WaitAsync(ct);
        try
        {
            var full = FullPath(segments);
            if (!Directory.Exists(full)) throw NoSuchFolder();
            // Anything at all, hidden files included, keeps the folder: this never deletes a file.
            if (Directory.EnumerateFileSystemEntries(full).Any())
                throw new IOException("That folder isn't empty. Move or archive what's in it first.");
            Directory.Delete(full);

            // Its versions folder only holds empty folders by now, since its documents moved away.
            var versions = VersionsPath(segments);
            if (Directory.Exists(versions) && !Directory.EnumerateFiles(versions, "*", SearchOption.AllDirectories).Any())
                Directory.Delete(versions, recursive: true);
            PruneEmptyParents(versions);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ArchiveAsync(string id, CancellationToken ct = default)
    {
        var segments = SegmentsOfId(id) ?? throw new FileNotFoundException("Unknown document.", id);
        var path = FullPath(segments);

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Unknown document.", id);

            // A new folder each time, so archiving the same name twice keeps both.
            // Inside it the document keeps its folders, so it's clear where it came from.
            var stamp = DateTime.UtcNow.ToString(VersionFormat, CultureInfo.InvariantCulture);
            var archive = Path.Combine(_root, ArchiveFolder, stamp);
            var target = Path.Combine([archive, .. segments]);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            // The file first: if it's in use, nothing has moved.
            File.Move(path, target);
            var versions = VersionsPath(segments);
            if (Directory.Exists(versions))
            {
                MoveVersions(versions, Path.Combine([archive, VersionsFolder, .. segments]));
                PruneEmptyParents(versions);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task<IReadOnlyList<DocumentVersion>> ListVersionsAsync(string id, CancellationToken ct = default)
    {
        var segments = SegmentsOfId(id);
        var versionDir = segments is null ? null : VersionsPath(segments);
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
    /// Maps a document id to a path inside the root, or null when the id could escape
    /// the folder, names something hidden, or has a type the editor can't open.
    /// </summary>
    internal string? PathFor(string id) => SegmentsOfId(id) is { } segments ? FullPath(segments) : null;

    /// <summary>The id of the document at these folders and file name.</summary>
    public static string IdFor(IEnumerable<string> segments) => string.Join(IdSeparator, segments);

    private string[]? SegmentsOfId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 1000) return null;
        var segments = id.Split(IdSeparator);
        if (segments.Length > MaxDepth + 1 || !segments.All(IsReadableName)) return null;
        if (!_allowed.Contains(Path.GetExtension(segments[^1]))) return null;
        return FullPath(segments) is null ? null : segments;
    }

    /// <summary>
    /// The names in a folder path like "Finances/Taxes" ("" for the top), or a
    /// not-found error for a path that is bad or names something hidden.
    /// It doesn't check that the folder is there.
    /// </summary>
    private string[] ExistingFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return [];
        if (folder.Length > 1000) throw NoSuchFolder();
        var segments = folder.Split(FolderSeparator);
        if (segments.Length > MaxDepth || !segments.All(IsReadableName) || FullPath(segments) is null) throw NoSuchFolder();
        return segments;
    }

    private static DirectoryNotFoundException NoSuchFolder() => new("That folder isn't there.");

    /// <summary>
    /// A name the app will show and open: not hidden, and free of the characters it
    /// uses to join names. Files and folders made outside the app only need this.
    /// </summary>
    private static bool IsReadableName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && !name.StartsWith('.')
        && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(['/', '\\', IdSeparator]) < 0;

    /// <summary>
    /// A file name the app may make. It also refuses what Windows can't store, because
    /// the app may run on Linux over a Windows folder.
    /// </summary>
    private string CheckNewFileName(string name)
    {
        name ??= "";
        var stem = Path.GetFileNameWithoutExtension(name);
        if (!IsWindowsSafe(name) || string.IsNullOrWhiteSpace(stem) || !_allowed.Contains(Path.GetExtension(name)))
            throw new ArgumentException("That file name or type isn't allowed.", nameof(name));
        return name;
    }

    /// <summary>
    /// A folder name the app may make. Windows drops a dot or space at the end, so those
    /// are refused. So are names ending in a document type, so a folder never looks like one.
    /// </summary>
    private string CheckNewFolderName(string? name)
    {
        name = name?.Trim();
        if (!IsWindowsSafe(name) || name!.EndsWith('.'))
            throw new ArgumentException("That folder name can't be used.", nameof(name));
        if (_allowed.Contains(Path.GetExtension(name)))
            throw new ArgumentException($"A folder name can't end in {Path.GetExtension(name)}.", nameof(name));
        return name;
    }

    private static bool IsWindowsSafe(string? name) =>
        name is not null && IsReadableName(name) && name.Length <= 150 && !name.EndsWith(' ')
        && !name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c))
        && !ReservedName.IsMatch(name);

    private static readonly Regex ReservedName =
        new(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)", RegexOptions.IgnoreCase);

    /// <summary>The full path for these names, or null if it would land outside the root.</summary>
    private string? FullPath(string[] segments)
    {
        var full = Path.GetFullPath(Path.Combine([_root, .. segments]));
        return segments.Length == 0 ? _root
            : full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>The full path for something about to be made or moved there, which can't be too long.</summary>
    private string NewPath(string[] segments)
    {
        if (string.Join(FolderSeparator, segments).Length > MaxNewPathLength)
            throw new ArgumentException("That name, with its folders, is too long.", nameof(segments));
        return FullPath(segments) ?? throw new ArgumentException("That name can't be used.", nameof(segments));
    }

    private string VersionsPath(string[] segments) => Path.Combine([_root, VersionsFolder, .. segments]);

    private static bool IsSameOrInside(string[] candidate, string[] folder) =>
        candidate.Length >= folder.Length
        && folder.Select((name, i) => string.Equals(name, candidate[i], StringComparison.OrdinalIgnoreCase)).All(same => same);

    private static void Walk(DirectoryInfo dir, string[] folder, Action<DirectoryInfo, string[]> visit)
    {
        visit(dir, folder);
        if (folder.Length >= MaxDepth) return;
        foreach (var sub in dir.EnumerateDirectories())
        {
            // Links could point outside the library or back into it.
            if (!IsReadableName(sub.Name) || sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            Walk(sub, [.. folder, sub.Name], visit);
        }
    }

    // Versions first: if moving the file then fails, they are put back.
    private void MoveFileWithVersions(string[] from, string[] to, bool sameButForCase)
    {
        var path = FullPath(from)!;
        var newPath = FullPath(to)!;
        var versions = VersionsPath(from);
        var newVersions = VersionsPath(to);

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
        if (movedVersions) PruneEmptyParents(versions);
    }

    // The folder first: if it's in use, nothing has moved. If its versions then can't
    // follow, the folder is put back.
    private void MoveFolderWithVersions(string[] from, string[] to, bool sameButForCase)
    {
        var path = FullPath(from)!;
        var newPath = NewPath(to);
        if (!sameButForCase && (Directory.Exists(newPath) || File.Exists(newPath)))
            throw new IOException($"Something called '{to[^1]}' is already in that folder.");

        MoveDirectory(path, newPath, sameButForCase);
        var versions = VersionsPath(from);
        if (!Directory.Exists(versions)) return;
        try
        {
            MoveTree(versions, VersionsPath(to), sameButForCase);
        }
        catch
        {
            MoveDirectory(newPath, path, sameButForCase);
            throw;
        }
        PruneEmptyParents(versions);
    }

    private static void MoveDirectory(string from, string to, bool sameButForCase)
    {
        if (sameButForCase)
        {
            var step = from + ".tmp-" + Guid.NewGuid().ToString("N");
            Directory.Move(from, step);
            Directory.Move(step, to);
        }
        else Directory.Move(from, to);
    }

    // A whole versions tree: in one step when nothing is there yet, otherwise merged in,
    // so versions already under that name are kept and not overwritten.
    private static void MoveTree(string from, string to, bool sameButForCase)
    {
        if (sameButForCase || !Directory.Exists(to))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            MoveDirectory(from, to, sameButForCase);
            return;
        }
        foreach (var sub in Directory.GetDirectories(from))
            MoveTree(sub, Path.Combine(to, Path.GetFileName(sub)), sameButForCase: false);
        MoveVersions(from, to);
    }

    // File by file, so versions already under that name are kept and not overwritten.
    private static void MoveVersions(string from, string to)
    {
        // Capitals only: rename the folder itself, by way of another name.
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            MoveDirectory(from, to, sameButForCase: true);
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
        if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
    }

    // Tidies the empty folders left in .versions after its contents moved away.
    private void PruneEmptyParents(string path)
    {
        var stop = Path.Combine(_root, VersionsFolder);
        for (var dir = Path.GetDirectoryName(path);
             dir is not null && dir.Length > stop.Length && dir.StartsWith(stop + Path.DirectorySeparatorChar, StringComparison.Ordinal);
             dir = Path.GetDirectoryName(dir))
        {
            if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) return;
            Directory.Delete(dir);
        }
    }

    private DocumentInfo ToInfo(FileInfo f, string[] segments)
    {
        var versionDir = VersionsPath(segments);
        var versions = Directory.Exists(versionDir) ? Directory.GetFiles(versionDir).Length : 0;
        return new DocumentInfo(
            IdFor(segments),
            Path.GetFileNameWithoutExtension(f.Name),
            f.Extension.TrimStart('.').ToLowerInvariant(),
            f.Length,
            new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero),
            versions,
            string.Join(FolderSeparator, segments[..^1]),
            segments[^1]);
    }

    private static FolderInfo ToFolderInfo(string[] segments) =>
        new(string.Join(FolderSeparator, segments), segments[^1], string.Join(FolderSeparator, segments[..^1]));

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
