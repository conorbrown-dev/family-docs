using System.Text.Json.Nodes;
using FamilyDocs.Api.Editor;
using FamilyDocs.Api.Security;
using FamilyDocs.Api.Storage;
using Microsoft.AspNetCore.Http.Features;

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

api.MapPost("/documents", async (IFormFile file, IDocumentStore store, CancellationToken ct) =>
{
    try
    {
        await using var stream = file.OpenReadStream();
        var created = await store.CreateAsync(file.FileName, stream, ct);
        return Results.Created($"/api/documents/{Uri.EscapeDataString(created.Id)}", created);
    }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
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
        var created = await store.CreateAsync(FileNameFor(request.Name, type), stream, ct);
        return Results.Created($"/api/documents/{Uri.EscapeDataString(created.Id)}", created);
    }
    // The page's name box allows anything, so check before the store drops a folder part.
    catch (ArgumentException) { return BadName(); }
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
    await store.OpenReadAsync(id, ct) is { } stream
        ? Results.File(stream, "application/octet-stream", id)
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
        ? Results.File(stream, "application/octet-stream", id)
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

static IResult BadName() => Results.BadRequest(new { error = "That name can't be used." });

static IResult StillOpen() => Results.Conflict(new
{
    error = "Someone has this document open. Close it, wait a few seconds and try again.",
});

public sealed record NewDocument(string? Name, string? Type);

public sealed record RenameDocument(string? Name);

public partial class Program;
