using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using FamilyDocs.Api.Security;
using FamilyDocs.Api.Storage;

namespace FamilyDocs.Api.Editor;

/// <summary>
/// Talks to Euro-Office Document Server, which uses the same API as ONLYOFFICE Docs:
/// the browser gets a signed config, and the server calls back when a document is
/// ready to save.
/// </summary>
public sealed class EuroOfficeEditorService(
    EuroOfficeOptions options,
    IDocumentStore store,
    Hs256Jwt jwt,
    FileLinkSigner links,
    IHttpClientFactory httpFactory,
    ILogger<EuroOfficeEditorService> log,
    TimeProvider? clock = null) : IEditorService
{
    // Callback statuses from the document server.
    private const int StatusEditing = 1;
    private const int StatusReadyForSaving = 2;
    private const int StatusSaveError = 3;
    private const int StatusClosedUnchanged = 4;
    private const int StatusForceSave = 6;

    // In case the call saying a document was closed never arrives.
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromHours(24);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    // Lost on restart, which only matters for documents left open across it.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _open = new(StringComparer.OrdinalIgnoreCase);

    public bool IsOpen(string documentId) =>
        _open.TryGetValue(documentId, out var seen) && _clock.GetUtcNow() - seen < OpenTimeout;

    public string ClientScriptUrl => $"{options.PublicUrl.TrimEnd('/')}/web-apps/apps/api/documents/api.js";

    public JsonObject BuildEditorConfig(DocumentInfo document, FamilyMember member, string lang = "en")
    {
        var (expires, signature) = links.Sign(document.Id, options.FileLinkLifetime);
        var appUrl = options.AppUrlForEditor.TrimEnd('/');
        var encodedId = Uri.EscapeDataString(document.Id);

        var config = new JsonObject
        {
            ["documentType"] = DocumentTypeFor(document.Extension),
            ["document"] = new JsonObject
            {
                ["fileType"] = document.Extension,
                ["key"] = document.EditorKey,
                ["title"] = string.IsNullOrEmpty(document.FileName) ? document.Id : document.FileName,
                ["url"] = $"{appUrl}/editor-files/{encodedId}?expires={expires}&sig={signature}",
                ["permissions"] = new JsonObject { ["edit"] = true, ["download"] = true, ["print"] = true },
            },
            ["editorConfig"] = new JsonObject
            {
                ["mode"] = "edit",
                ["lang"] = lang,
                ["callbackUrl"] = $"{appUrl}/editor-callback/{encodedId}",
                ["user"] = new JsonObject { ["id"] = member.Id, ["name"] = member.Name },
                ["customization"] = new JsonObject { ["forcesave"] = true },
            },
        };

        // The token is a signature over the same settings, which the server checks.
        config["token"] = jwt.Sign(config);
        return config;
    }

    public async Task<EditorCallbackResult> HandleCallbackAsync(
        string documentId, JsonObject body, string? authorizationHeader, CancellationToken ct)
    {
        // With JWT on, the real callback data is inside a signed token, either in the
        // body's "token" field or in the Authorization header.
        var token = body["token"]?.GetValue<string>();
        if (token is null && authorizationHeader?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true)
            token = authorizationHeader["Bearer ".Length..].Trim();

        var verified = jwt.Verify(token);
        if (verified is null)
        {
            log.LogWarning("Rejected an editor callback for {Document}: missing or bad signature", documentId);
            return new EditorCallbackResult(false, false, "invalid token");
        }

        // The header form wraps the data in "payload"; the body form puts it at the top.
        var data = verified["payload"] as JsonObject ?? verified;
        var status = data["status"]?.GetValue<int>() ?? 0;
        var key = data["key"]?.GetValue<string>();

        var document = await store.GetAsync(documentId, ct);
        if (document is null) return new EditorCallbackResult(false, false, "unknown document");

        if (status == StatusSaveError)
            log.LogError("The editor reported a save error for {Document}", documentId);

        if (status == StatusEditing) _open[documentId] = _clock.GetUtcNow();
        if (status is StatusSaveError or StatusClosedUnchanged) _open.TryRemove(documentId, out _);

        if (status is not (StatusReadyForSaving or StatusForceSave)) return new EditorCallbackResult(true, false);

        if (key != document.EditorKey && status == StatusReadyForSaving)
            log.LogInformation("Saving {Document} although its key changed since it was opened", documentId);

        var downloadUrl = data["url"]?.GetValue<string>();
        if (string.IsNullOrEmpty(downloadUrl)) return new EditorCallbackResult(false, false, "no download url");

        var url = RewriteToInternal(downloadUrl);
        if (url is null)
        {
            log.LogWarning("Rejected a save for {Document}: download link isn't on the document server", documentId);
            return new EditorCallbackResult(false, false, "unexpected download host");
        }

        using var http = httpFactory.CreateClient("euro-office");
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(ct);
        await store.SaveNewVersionAsync(documentId, content, ct);
        // Status 2 is the last call for a document; 6 is a save while it stays open.
        if (status == StatusReadyForSaving) _open.TryRemove(documentId, out _);

        log.LogInformation("Saved a new version of {Document} (status {Status})", documentId, status);
        return new EditorCallbackResult(true, true);
    }

    /// <summary>
    /// Only download saved files from the document server itself. The link it sends
    /// uses whatever address it was reached at, so point it at the internal address.
    /// </summary>
    internal Uri? RewriteToInternal(string downloadUrl)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var given)) return null;
        var publicBase = new Uri(options.PublicUrl);
        var internalBase = new Uri(options.InternalUrl);

        var knownHosts = new[] { publicBase.Authority, internalBase.Authority };
        if (!knownHosts.Contains(given.Authority, StringComparer.OrdinalIgnoreCase)) return null;

        return new UriBuilder(given)
        {
            Scheme = internalBase.Scheme,
            Host = internalBase.Host,
            Port = internalBase.Port,
        }.Uri;
    }

    internal static string DocumentTypeFor(string extension) => extension.ToLowerInvariant() switch
    {
        "xlsx" or "xls" or "ods" or "csv" => "cell",
        "pptx" or "ppt" or "odp" => "slide",
        "pdf" => "pdf",
        _ => "word",
    };
}
