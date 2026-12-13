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

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(storageOptions);
builder.Services.AddSingleton(editorOptions);
builder.Services.AddSingleton<IDocumentStore, FileSystemDocumentStore>();
builder.Services.AddSingleton(new Hs256Jwt(jwtSecret));
builder.Services.AddSingleton(sp => new FileLinkSigner(jwtSecret, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<IEditorService, EuroOfficeEditorService>();
builder.Services.AddHttpClient("euro-office", c => c.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddProblemDetails();

var app = builder.Build();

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
});

// Called by the document server when a document changes. Protected by the editor's JWT.
app.MapPost("/editor-callback/{id}", async (string id, HttpContext ctx, IEditorService editor, CancellationToken ct) =>
{
    var body = await ctx.Request.ReadFromJsonAsync<JsonObject>(ct) ?? new JsonObject();
    var result = await editor.HandleCallbackAsync(id, body, ctx.Request.Headers.Authorization, ct);
    // The document server expects {"error":0} when all is well.
    return Results.Json(new { error = result.Accepted ? 0 : 1 });
}).DisableAntiforgery();

app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
