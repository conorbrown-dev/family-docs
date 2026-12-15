using System.Text.Json.Nodes;
using FamilyDocs.Api.Editor;
using FamilyDocs.Api.Import;
using FamilyDocs.Api.Security;
using FamilyDocs.Api.Storage;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

const long MaxUploadBytes = 200L * 1024 * 1024;
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = MaxUploadBytes);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = MaxUploadBytes);

var storageOptions = builder.Configuration.GetSection("Storage").Get<FileSystemDocumentStoreOptions>() ?? new();
var editorOptions = builder.Configuration.GetSection("EuroOffice").Get<EuroOfficeOptions>() ?? new();
var jwtSecret = editorOptions.ResolveJwtSecret();
var accessOptions = builder.Configuration.GetSection("CloudflareAccess").Get<CloudflareAccessOptions>() ?? new();
accessOptions.Validate();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(storageOptions);
builder.Services.AddSingleton(editorOptions);
builder.Services.AddSingleton<IDocumentStore, FileSystemDocumentStore>();
builder.Services.AddSingleton(new Hs256Jwt(jwtSecret));
builder.Services.AddSingleton(sp => new FileLinkSigner(jwtSecret, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<IEditorService, EuroOfficeEditorService>();
builder.Services.AddSingleton<GoogleImporter>();
builder.Services.AddSingleton<ImportJobs>();
builder.Services.AddHttpClient("euro-office", c => c.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(accessOptions);
builder.Services.AddSingleton<AccessSigningKeys>();
builder.Services.AddSingleton<AccessTokenValidator>();
builder.Services.AddHttpClient(AccessSigningKeys.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));

var app = builder.Build();

if (!accessOptions.IsConfigured)
    app.Logger.LogWarning(
        "Cloudflare Access isn't set up, so there is no sign-in check. Keep the app on 127.0.0.1.");

// Before the static files, so the page itself needs a token too.
app.UseMiddleware<AccessMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

api.MapGet("/health", () => Results.Ok(new { status = "ok" }));

api.MapGet("/me", (HttpContext ctx) => FamilyMemberResolver.Resolve(ctx, "Family"));

api.MapGet("/documents", async (IDocumentStore store, CancellationToken ct) =>
    Results.Ok(await store.ListAsync(ct)));

api.MapGet("/folders", async (IDocumentStore store, CancellationToken ct) =>
    Results.Ok(await store.ListFoldersAsync(ct)));

api.MapPost("/folders", (NewFolder request, IDocumentStore store, CancellationToken ct) =>
    FolderResult(async () => Results.Created("/api/folders", await store.CreateFolderAsync(request.Parent ?? "", request.Name ?? "", ct))));

api.MapPost("/folders/rename", (RenameFolder request, IDocumentStore store, IEditorService editor, CancellationToken ct) =>
    FolderResult(async () =>
    {
        if (await AnyOpenIn(request.Path, store, editor, ct)) return StillOpenIn();
        return Results.Ok(await store.RenameFolderAsync(request.Path ?? "", request.Name ?? "", ct));
    }));

api.MapPost("/folders/move", (MoveFolder request, IDocumentStore store, IEditorService editor, CancellationToken ct) =>
    FolderResult(async () =>
    {
        if (await AnyOpenIn(request.Path, store, editor, ct)) return StillOpenIn();
        return Results.Ok(await store.MoveFolderAsync(request.Path ?? "", request.Parent ?? "", ct));
    }));

// Only an empty folder goes, so this never deletes a document.
api.MapDelete("/folders", (string? path, IDocumentStore store, CancellationToken ct) =>
    FolderResult(async () =>
    {
        await store.DeleteFolderAsync(path ?? "", ct);
        return Results.NoContent();
    }));

api.MapPost("/documents", async (IFormFile file, [FromForm] string? folder, IDocumentStore store, CancellationToken ct) =>
{
    try
    {
        await using var stream = file.OpenReadStream();
        var created = await store.CreateAsync(folder ?? "", file.FileName, stream, ct);
        return Results.Created($"/api/documents/{Uri.EscapeDataString(created.Id)}", created);
    }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (DirectoryNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
    catch (IOException e) { return Results.Conflict(new { error = e.Message }); }
}).DisableAntiforgery();

api.MapPost("/documents/new", async (NewDocument request, IDocumentStore store, CancellationToken ct) =>
{
    var type = request.Type?.ToLowerInvariant() ?? "";
    if (BlankDocuments.Create(type) is not { } blank)
        return Results.BadRequest(new { error = "New documents can be docx, xlsx or pptx." });
    try
    {
        using var stream = new MemoryStream(blank);
        var created = await store.CreateAsync(request.Folder ?? "", FileNameFor(request.Name, type), stream, ct);
        return Results.Created($"/api/documents/{Uri.EscapeDataString(created.Id)}", created);
    }
    // The page's name box allows anything, so check before the store drops a folder part.
    catch (ArgumentException) { return BadName(); }
    catch (DirectoryNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
    catch (IOException e) { return Results.Conflict(new { error = e.Message }); }
});

api.MapPost("/documents/{id}/rename", async (string id, RenameDocument request, IDocumentStore store, IEditorService editor, CancellationToken ct) =>
{
    var doc = await store.GetAsync(id, ct);
    if (doc is null) return Results.NotFound();
    if (editor.IsOpen(id)) return StillOpen();
    try
    {
        return Results.Ok(await store.RenameAsync(id, FileNameFor(request.Name, doc.Extension), ct));
    }
    catch (ArgumentException) { return BadName(); }
    catch (FileNotFoundException) { return Results.NotFound(); }
    catch (IOException e) { return Results.Conflict(new { error = e.Message }); }
});

api.MapPost("/documents/{id}/move", async (string id, MoveDocument request, IDocumentStore store, IEditorService editor, CancellationToken ct) =>
{
    if (await store.GetAsync(id, ct) is null) return Results.NotFound();
    if (editor.IsOpen(id)) return StillOpen();
    try
    {
        return Results.Ok(await store.MoveAsync(id, request.Folder ?? "", ct));
    }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (FileNotFoundException) { return Results.NotFound(); }
    catch (DirectoryNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
    catch (IOException e) { return Results.Conflict(new { error = e.Message }); }
});

// Brings in a zip from Google: a Takeout of Drive or a folder downloaded from Drive.
// The body is the zip itself. Requiring a zip content type means another site can't
// send one from a family member's browser without the browser asking first.
api.MapPost("/import/google", async (HttpContext ctx, string? parent, string? name,
    GoogleImporter importer, FileSystemDocumentStoreOptions options, CancellationToken ct) =>
{
    var type = ctx.Request.ContentType?.Split(';')[0].Trim().ToLowerInvariant();
    if (type is not ("application/zip" or "application/x-zip-compressed" or "application/octet-stream"))
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);

    // Kept on the library's own disk while it unpacks, and gone afterwards.
    var holding = Path.Combine(Path.GetFullPath(options.Root), ".import");
    Directory.CreateDirectory(holding);
    var temp = Path.Combine(holding, Guid.NewGuid().ToString("N") + ".zip");
    try
    {
        await using var zip = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await ctx.Request.Body.CopyToAsync(zip, ct);
        zip.Position = 0;
        var allowed = new HashSet<string>(options.AllowedExtensions, StringComparer.OrdinalIgnoreCase);
        var result = await importer.ImportZipAsync(zip, parent ?? "", string.IsNullOrWhiteSpace(name) ? "From Google" : name, allowed, ct);
        return Results.Ok(result);
    }
    catch (InvalidDataException e)
    {
        return Results.BadRequest(new { error = e.Message.StartsWith("That zip") ? e.Message : "That file isn't a zip that can be read." });
    }
    catch (DirectoryNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (IOException e) { return Results.Conflict(new { error = e.Message }); }
    finally
    {
        if (File.Exists(temp)) File.Delete(temp);
    }
}).WithMetadata(new RequestSizeLimitAttribute(GoogleImporter.MaxZipBytes));

// The same import for a big zip, sent in pieces through Cloudflare: start, send each
// piece with its offset, then finish and ask how it's going.
api.MapPost("/import/uploads", (ImportJobs jobs) => Results.Ok(new { id = jobs.StartUpload() }));

api.MapPut("/import/uploads/{id}", async (string id, long offset, HttpContext ctx, ImportJobs jobs, CancellationToken ct) =>
{
    if (ctx.Request.ContentType?.Split(';')[0].Trim() != "application/octet-stream")
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    try
    {
        return Results.Ok(new { received = await jobs.AppendAsync(id, offset, ctx.Request.Body, ct) });
    }
    catch (FileNotFoundException) { return Results.NotFound(); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
    catch (InvalidDataException e) { return Results.BadRequest(new { error = e.Message }); }
}).WithMetadata(new RequestSizeLimitAttribute(100L * 1024 * 1024));

api.MapPost("/import/uploads/{id}/finish", (string id, string? parent, string? name,
    ImportJobs jobs, FileSystemDocumentStoreOptions options) =>
{
    try
    {
        var allowed = new HashSet<string>(options.AllowedExtensions, StringComparer.OrdinalIgnoreCase);
        return Results.Ok(jobs.Finish(id, parent ?? "", string.IsNullOrWhiteSpace(name) ? "From Google" : name, allowed));
    }
    catch (FileNotFoundException) { return Results.NotFound(); }
});

api.MapGet("/import/jobs/{id}", (string id, ImportJobs jobs) =>
    jobs.Get(id) is { } job ? Results.Ok(job) : Results.NotFound());

// DELETE takes a document out of the library but keeps it, in .archive. Other sites
// can't make a family member's browser send a DELETE.
api.MapDelete("/documents/{id}", async (string id, IDocumentStore store, IEditorService editor, CancellationToken ct) =>
{
    if (await store.GetAsync(id, ct) is null) return Results.NotFound();
    if (editor.IsOpen(id)) return StillOpen();
    try
    {
        await store.ArchiveAsync(id, ct);
        return Results.NoContent();
    }
    catch (FileNotFoundException) { return Results.NotFound(); }
    catch (IOException) { return Results.Conflict(new { error = "Couldn't archive it just now. Try again." }); }
});

api.MapGet("/documents/{id}", async (string id, IDocumentStore store, CancellationToken ct) =>
    await store.GetAsync(id, ct) is { } doc ? Results.Ok(doc) : Results.NotFound());

api.MapGet("/documents/{id}/download", async (string id, IDocumentStore store, CancellationToken ct) =>
    await store.GetAsync(id, ct) is { } doc && await store.OpenReadAsync(id, ct) is { } stream
        ? Results.File(stream, "application/octet-stream", doc.FileName)
        : Results.NotFound());

api.MapGet("/documents/{id}/versions", async (string id, IDocumentStore store, CancellationToken ct) =>
    await store.GetAsync(id, ct) is null ? Results.NotFound() : Results.Ok(await store.ListVersionsAsync(id, ct)));

api.MapGet("/documents/{id}/editor", async (string id, HttpContext ctx, IDocumentStore store, IEditorService editor, CancellationToken ct) =>
{
    var doc = await store.GetAsync(id, ct);
    if (doc is null) return Results.NotFound();
    var member = FamilyMemberResolver.Resolve(ctx, "Family");
    return Results.Ok(new { scriptUrl = editor.ClientScriptUrl, config = editor.BuildEditorConfig(doc, member) });
});

// Called by the document server, not by browsers. Protected by a signed, expiring link.
app.MapGet("/editor-files/{id}", async (string id, long expires, string? sig, FileLinkSigner links, IDocumentStore store, CancellationToken ct) =>
{
    if (!links.IsValid(id, expires, sig)) return Results.Unauthorized();
    return await store.OpenReadAsync(id, ct) is { } stream
        ? Results.File(stream, "application/octet-stream", id.Split(FileSystemDocumentStore.IdSeparator)[^1])
        : Results.NotFound();
}).WithMetadata(new SkipAccessCheck());

// Called by the document server when a document changes. Protected by the editor's JWT.
app.MapPost("/editor-callback/{id}", async (string id, HttpContext ctx, IEditorService editor, CancellationToken ct) =>
{
    var body = await ctx.Request.ReadFromJsonAsync<JsonObject>(ct) ?? new JsonObject();
    var result = await editor.HandleCallbackAsync(id, body, ctx.Request.Headers.Authorization, ct);
    // The document server expects {"error":0} when all is well.
    return Results.Json(new { error = result.Accepted ? 0 : 1 });
}).DisableAntiforgery().WithMetadata(new SkipAccessCheck());

app.MapFallbackToFile("index.html");

app.Run();

// The page sends names without the type; add it unless it was typed anyway.
// Refuses slashes and colons here, since the store would cut the name off at them.
static string FileNameFor(string? name, string extension)
{
    var trimmed = name?.Trim() ?? "";
    if (trimmed.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
        trimmed = trimmed[..^(extension.Length + 1)].TrimEnd();
    if (trimmed.IndexOfAny(['/', '\\', ':']) >= 0) throw new ArgumentException("Bad name.", nameof(name));
    return $"{trimmed}.{extension}";
}

// Runs a folder change and turns the store's refusals into answers the page can show.
static async Task<IResult> FolderResult(Func<Task<IResult>> change)
{
    try { return await change(); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (DirectoryNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
    catch (IOException e) { return Results.Conflict(new { error = e.Message }); }
}

// Whether someone has a document open in this folder or any folder inside it.
static async Task<bool> AnyOpenIn(string? folder, IDocumentStore store, IEditorService editor, CancellationToken ct)
{
    if (string.IsNullOrEmpty(folder)) return false;
    return (await store.ListAsync(ct)).Any(d =>
        (string.Equals(d.Folder, folder, StringComparison.OrdinalIgnoreCase)
         || d.Folder.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
        && editor.IsOpen(d.Id));
}

static IResult StillOpenIn() => Results.Conflict(new
{
    error = "Someone has a document in this folder open. Close it, wait a few seconds and try again.",
});

static IResult BadName() => Results.BadRequest(new { error = "That name can't be used." });

static IResult StillOpen() => Results.Conflict(new
{
    error = "Someone has this document open. Close it, wait a few seconds and try again.",
});

public sealed record NewDocument(string? Name, string? Type, string? Folder = null);

public sealed record MoveDocument(string? Folder);

public sealed record NewFolder(string? Parent, string? Name);

public sealed record RenameFolder(string? Path, string? Name);

public sealed record MoveFolder(string? Path, string? Parent);

public sealed record RenameDocument(string? Name);

public partial class Program;
