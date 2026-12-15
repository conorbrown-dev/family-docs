using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using FamilyDocs.Api.Storage;

namespace FamilyDocs.Api.Import;

/// <summary>What one import did. Skipped files are listed so nothing is lost quietly.</summary>
public sealed record ImportResult(
    string Folder,
    int Imported,
    int AlreadyThere,
    int FoldersMade,
    int SkippedCount,
    IReadOnlyList<SkippedFile> Skipped);

public sealed record SkippedFile(string Path, string Reason);

/// <summary>
/// Brings documents in from a zip that Google made: a Google Takeout of Drive, or a
/// folder downloaded from drive.google.com. Google converts Docs, Sheets and Slides
/// to .docx, .xlsx and .pptx in both. Drive's folders become folders here, inside one
/// folder the import goes into. A file that is already there by name is left alone,
/// so the parts of a split Takeout, or the same zip twice, can go into the same folder.
/// </summary>
public sealed class GoogleImporter(IDocumentStore store, ILogger<GoogleImporter> log)
{
    // Limits on what one zip may unpack to, so a bad zip can't fill the disk.
    public const long MaxFileBytes = 500L * 1024 * 1024;
    public const long MaxTotalBytes = 50L * 1024 * 1024 * 1024;
    public const int MaxEntries = 100_000;
    // Takeout splits its zips at 2 GB unless told otherwise; this leaves room for 50 GB parts.
    public const long MaxZipBytes = 55L * 1024 * 1024 * 1024;
    // Only the first ones are listed back; a Takeout can hold thousands of pictures.
    private const int MaxListedSkips = 200;

    // Names that only Google's own wrappers use.
    private static readonly string[] TakeoutDrive = ["Takeout", "Drive"];
    private static readonly string[] MyDriveNames = ["My Drive", "Meine Ablage", "Mi unidad", "Mon Drive"];

    private static readonly Regex Reserved = new(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)", RegexOptions.IgnoreCase);

    public async Task<ImportResult> ImportZipAsync(
        Stream zip, string parent, string folderName, IReadOnlySet<string> allowedExtensions, CancellationToken ct,
        Action<int, int>? progress = null)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException($"That zip holds more than {MaxEntries:N0} files.");

        var known = (await store.ListFoldersAsync(ct)).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var foldersBefore = known.Count;
        var target = await EnsureFolderAsync(parent, [SafeFolderName(folderName, allowedExtensions)], ct, known);
        var existing = (await store.ListAsync(ct)).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var files = archive.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).ToList();
        var inTakeout = files.Any(e => IsUnderTakeoutDrive(Split(e.FullName)));

        int imported = 0, already = 0;
        long total = 0;
        var skipped = new List<SkippedFile>();
        var skippedCount = 0;
        void Skip(string path, string reason)
        {
            skippedCount++;
            if (skipped.Count < MaxListedSkips) skipped.Add(new(path, reason));
        }

        var done = 0;
        foreach (var entry in files)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(done++, files.Count);
            var parts = Split(entry.FullName);
            var shown = string.Join('/', parts);

            if (inTakeout)
            {
                // Takeout puts other things beside Drive (an index page, other products).
                if (!IsUnderTakeoutDrive(parts)) continue;
                parts = parts[2..];
                if (parts.Length > 1 && MyDriveNames.Contains(parts[0], StringComparer.OrdinalIgnoreCase)) parts = parts[1..];
                shown = string.Join('/', parts);
            }
            if (parts.Length == 0) continue;

            var fileName = SafeFileName(parts[^1]);
            if (!allowedExtensions.Contains(Path.GetExtension(fileName)))
            {
                Skip(shown, "The editor can't open this type of file.");
                continue;
            }
            if (entry.Length > MaxFileBytes)
            {
                Skip(shown, "It's bigger than 500 MB.");
                continue;
            }
            total += entry.Length;
            if (total > MaxTotalBytes) throw new InvalidDataException("That zip unpacks to more than 50 GB.");

            var folders = parts[..^1].Select(p => SafeFolderName(p, allowedExtensions)).ToArray();
            try
            {
                var folder = await EnsureFolderAsync(target, folders, ct, known);
                var id = FileSystemDocumentStore.IdFor([.. Split(folder), fileName]);
                if (existing.Contains(id))
                {
                    already++;
                    continue;
                }
                await using var content = entry.Open();
                var created = await store.CreateAsync(folder, fileName, content, ct);
                existing.Add(created.Id);
                imported++;
            }
            catch (ArgumentException)
            {
                Skip(shown, "Its name, with its folders, is too long or can't be used.");
            }
            catch (IOException e) when (e is not FileNotFoundException and not DirectoryNotFoundException)
            {
                Skip(shown, "Something with that name is already there.");
            }
        }

        progress?.Invoke(files.Count, files.Count);
        log.LogInformation("Imported {Imported} documents into {Folder}; {Already} already there, {Skipped} skipped",
            imported, target, already, skippedCount);
        return new ImportResult(target, imported, already, known.Count - foldersBefore, skippedCount, skipped);
    }

    /// <summary>Makes each folder in turn under the parent, using any that are there, and returns the path.</summary>
    private async Task<string> EnsureFolderAsync(
        string parent, string[] names, CancellationToken ct, HashSet<string>? known = null)
    {
        known ??= (await store.ListFoldersAsync(ct)).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var path = parent;
        foreach (var name in names)
        {
            var next = path == "" ? name : $"{path}/{name}";
            if (!known.Contains(next))
            {
                var made = await store.CreateFolderAsync(path, name, ct);
                next = made.Path;
                known.Add(next);
            }
            else next = known.First(k => string.Equals(k, next, StringComparison.OrdinalIgnoreCase));
            path = next;
        }
        return path;
    }

    private static string[] Split(string path) =>
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != "." && p != "..")
            .ToArray();

    private static bool IsUnderTakeoutDrive(string[] parts) =>
        parts.Length > 2
        && string.Equals(parts[0], TakeoutDrive[0], StringComparison.OrdinalIgnoreCase)
        && string.Equals(parts[1], TakeoutDrive[1], StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Drive allows names that Windows doesn't, like "Q1/Q2 plan" or "Notes?". This keeps
    /// the name readable and swaps each such character for a safe one.
    /// </summary>
    internal static string SafeFileName(string name)
    {
        var ext = Path.GetExtension(name);
        if (ext.Length > 10 || ext.Contains(' ')) ext = "";
        var stem = Clean(name[..^ext.Length], 120);
        if (stem == "") stem = "Untitled";
        return stem + ext.ToLowerInvariant();
    }

    internal static string SafeFolderName(string name, IReadOnlySet<string> allowedExtensions)
    {
        var clean = Clean(name, 80);
        if (clean == "") return "Untitled folder";
        // A folder name ending in a document type would look like a document.
        var ext = Path.GetExtension(clean);
        if (allowedExtensions.Contains(ext)) clean = clean[..^ext.Length] + "_" + ext[1..];
        return clean;
    }

    private static string Clean(string name, int max)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormC))
            sb.Append(c < ' ' || "<>:\"/\\|?*".Contains(c) ? '_' : c);
        var clean = sb.ToString().Trim().TrimStart('.').TrimEnd('.', ' ');
        if (clean.Length > max) clean = clean[..max].TrimEnd('.', ' ');
        if (Reserved.IsMatch(clean)) clean = "_" + clean;
        return clean;
    }
}
