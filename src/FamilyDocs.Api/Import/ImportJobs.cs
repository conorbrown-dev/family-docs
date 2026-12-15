using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using FamilyDocs.Api.Storage;

namespace FamilyDocs.Api.Import;

public sealed record ImportJob(
    string Id,
    string Status,
    int FilesDone,
    int FilesTotal,
    ImportResult? Result,
    string? Error);

/// <summary>
/// Takes a big zip in pieces and imports it in the background. Cloudflare caps one
/// request at 100 MB and waits about 100 seconds for an answer, and a Takeout zip is
/// 1 GB or more, so the page sends it in pieces and then asks how the import is going.
/// The pieces are kept in the library's hidden ".import" folder and removed afterwards.
/// What a job did is lost on restart; the documents it brought in are not.
/// </summary>
public sealed partial class ImportJobs(
    GoogleImporter importer, FileSystemDocumentStoreOptions options, ILogger<ImportJobs> log)
{
    // Left-over pieces from an upload that never finished go after a day.
    private static readonly TimeSpan Abandoned = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<string, ImportJob> _jobs = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _uploadLocks = new();

    private string Holding => Path.Combine(Path.GetFullPath(options.Root), ".import");

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex IdPattern();

    private string? ZipPath(string id) => IdPattern().IsMatch(id) ? Path.Combine(Holding, id + ".zip") : null;

    public string StartUpload()
    {
        Directory.CreateDirectory(Holding);
        foreach (var old in new DirectoryInfo(Holding).EnumerateFiles("*.zip"))
            if (DateTime.UtcNow - old.LastWriteTimeUtc > Abandoned)
                try { old.Delete(); } catch (IOException) { /* in use; next time */ }

        var id = Guid.NewGuid().ToString("N");
        File.WriteAllBytes(ZipPath(id)!, []);
        return id;
    }

    /// <summary>
    /// Adds a piece at the given offset and returns the size so far. A piece that was
    /// already added (a retry) is accepted without writing it twice.
    /// </summary>
    public async Task<long> AppendAsync(string id, long offset, Stream piece, CancellationToken ct)
    {
        var path = ZipPath(id);
        if (path is null || !File.Exists(path)) throw new FileNotFoundException("No upload with that id.");
        var gate = _uploadLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            if (offset != file.Length)
            {
                // The page sends pieces in order; a different offset means one was lost or sent twice.
                if (offset < file.Length) return file.Length;
                throw new InvalidOperationException($"Expected the piece at {file.Length}.");
            }
            file.Seek(0, SeekOrigin.End);
            await piece.CopyToAsync(file, ct);
            if (file.Length > GoogleImporter.MaxZipBytes) throw new InvalidDataException("That zip is too big.");
            return file.Length;
        }
        finally
        {
            gate.Release();
        }
    }

    public ImportJob Finish(string id, string parent, string name, IReadOnlySet<string> allowed)
    {
        var path = ZipPath(id);
        if (path is null || !File.Exists(path)) throw new FileNotFoundException("No upload with that id.");
        var job = new ImportJob(id, "running", 0, 0, null, null);
        if (!_jobs.TryAdd(id, job)) return _jobs[id];
        _uploadLocks.TryRemove(id, out _);

        _ = Task.Run(async () =>
        {
            try
            {
                await using var zip = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 81920,
                    FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                var result = await importer.ImportZipAsync(zip, parent, name, allowed, CancellationToken.None,
                    (done, total) => _jobs[id] = _jobs[id] with { FilesDone = done, FilesTotal = total });
                _jobs[id] = _jobs[id] with { Status = "done", Result = result };
            }
            catch (Exception e)
            {
                log.LogError(e, "Import {Id} failed", id);
                var message = e switch
                {
                    InvalidDataException d when d.Message.StartsWith("That zip") => d.Message,
                    InvalidDataException => "That file isn't a zip that can be read.",
                    DirectoryNotFoundException or ArgumentException => e.Message,
                    _ => "The import stopped part way. Anything already brought in is kept; importing the same zip again picks up the rest.",
                };
                _jobs[id] = _jobs[id] with { Status = "failed", Error = message };
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        });
        return job;
    }

    public ImportJob? Get(string id) => _jobs.TryGetValue(id, out var job) ? job : null;
}
