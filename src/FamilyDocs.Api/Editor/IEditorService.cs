using System.Text.Json.Nodes;
using FamilyDocs.Api.Security;
using FamilyDocs.Api.Storage;

namespace FamilyDocs.Api.Editor;

/// <summary>
/// Everything the app knows about the editor engine sits behind this interface,
/// so Euro-Office could be swapped for Collabora or ONLYOFFICE without touching the rest.
/// </summary>
public interface IEditorService
{
    /// <summary>Address of the script the browser loads to show the editor.</summary>
    string ClientScriptUrl { get; }

    /// <summary>Settings the browser passes to the editor to open one document.</summary>
    JsonObject BuildEditorConfig(DocumentInfo document, FamilyMember member, string lang = "en");

    /// <summary>Handles the editor's call back to the app, saving the document when it's ready.</summary>
    Task<EditorCallbackResult> HandleCallbackAsync(string documentId, JsonObject body, string? authorizationHeader, CancellationToken ct);

    /// <summary>Whether someone has the document open, going by the editor's calls back.</summary>
    bool IsOpen(string documentId);
}

public sealed record EditorCallbackResult(bool Accepted, bool Saved, string? Error = null);
