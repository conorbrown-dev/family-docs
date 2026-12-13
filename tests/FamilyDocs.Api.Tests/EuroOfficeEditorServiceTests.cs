using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FamilyDocs.Api.Editor;
using FamilyDocs.Api.Security;
using FamilyDocs.Api.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace FamilyDocs.Api.Tests;

public class EuroOfficeEditorServiceTests : IDisposable
{
    private const string Secret = "a-test-secret-that-is-at-least-32-bytes-long";

    private readonly TempFolder _temp = new();
    private readonly FileSystemDocumentStore _store;
    private readonly Hs256Jwt _jwt = new(Secret);
    private readonly FakeHttp _http = new();
    private readonly EuroOfficeEditorService _editor;

    public EuroOfficeEditorServiceTests()
    {
        _store = new FileSystemDocumentStore(new FileSystemDocumentStoreOptions { Root = _temp.Path });
        var options = new EuroOfficeOptions
        {
            PublicUrl = "https://office.example.net",
            InternalUrl = "http://127.0.0.1:8080",
            AppUrlForEditor = "http://host.docker.internal:5080",
            JwtSecret = Secret,
        };
        _editor = new EuroOfficeEditorService(options, _store, _jwt,
            new FileLinkSigner(Secret, TimeProvider.System), _http, NullLogger<EuroOfficeEditorService>.Instance);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Config_is_signed_and_points_at_the_app()
    {
        var doc = await _store.CreateAsync("Budget.xlsx", new MemoryStream([1, 2, 3]));

        var config = _editor.BuildEditorConfig(doc, new FamilyMember("conor@example.com", "conor"));

        Assert.Equal("cell", config["documentType"]!.GetValue<string>());
        Assert.StartsWith("http://host.docker.internal:5080/editor-files/Budget.xlsx?",
            config["document"]!["url"]!.GetValue<string>());
        Assert.Equal("http://host.docker.internal:5080/editor-callback/Budget.xlsx",
            config["editorConfig"]!["callbackUrl"]!.GetValue<string>());

        var signed = _jwt.Verify(config["token"]!.GetValue<string>());
        Assert.NotNull(signed);
        Assert.Equal(doc.EditorKey, signed!["document"]!["key"]!.GetValue<string>());
        Assert.Equal("https://office.example.net/web-apps/apps/api/documents/api.js", _editor.ClientScriptUrl);
    }

    [Fact]
    public async Task Ready_to_save_callback_downloads_and_keeps_old_version()
    {
        var doc = await _store.CreateAsync("Letter.docx", new MemoryStream(Encoding.UTF8.GetBytes("old")));
        _http.Respond("http://127.0.0.1:8080/cache/files/letter/output.docx", "new");
        var body = new JsonObject
        {
            ["token"] = _jwt.Sign(new
            {
                key = doc.EditorKey,
                status = 2,
                url = "https://office.example.net/cache/files/letter/output.docx",
            }),
        };

        var result = await _editor.HandleCallbackAsync("Letter.docx", body, null, CancellationToken.None);

        Assert.True(result.Accepted);
        Assert.True(result.Saved);
        await using var current = await _store.OpenReadAsync("Letter.docx");
        Assert.Equal("new", await new StreamReader(current!).ReadToEndAsync());
        Assert.Single(await _store.ListVersionsAsync("Letter.docx"));
    }

    [Fact]
    public async Task Callback_in_authorization_header_is_accepted()
    {
        var doc = await _store.CreateAsync("Notes.docx", new MemoryStream([1]));
        var token = _jwt.Sign(new { payload = new { key = doc.EditorKey, status = 1 } });

        var result = await _editor.HandleCallbackAsync("Notes.docx", new JsonObject(), "Bearer " + token, CancellationToken.None);

        Assert.True(result.Accepted);
        Assert.False(result.Saved);
    }

    [Fact]
    public async Task Unsigned_callback_is_rejected()
    {
        await _store.CreateAsync("Notes.docx", new MemoryStream([1]));
        var body = new JsonObject { ["status"] = 2, ["url"] = "http://127.0.0.1:8080/x.docx" };

        var result = await _editor.HandleCallbackAsync("Notes.docx", body, null, CancellationToken.None);

        Assert.False(result.Accepted);
        Assert.Empty(_http.Requested);
    }

    [Fact]
    public async Task Download_from_another_host_is_refused()
    {
        var doc = await _store.CreateAsync("Notes.docx", new MemoryStream([1]));
        var body = new JsonObject
        {
            ["token"] = _jwt.Sign(new { key = doc.EditorKey, status = 2, url = "https://evil.example.com/x.docx" }),
        };

        var result = await _editor.HandleCallbackAsync("Notes.docx", body, null, CancellationToken.None);

        Assert.False(result.Accepted);
        Assert.Empty(_http.Requested);
    }

    [Theory]
    [InlineData("docx", "word")]
    [InlineData("xlsx", "cell")]
    [InlineData("csv", "cell")]
    [InlineData("pptx", "slide")]
    [InlineData("pdf", "pdf")]
    public void Document_types(string ext, string expected) =>
        Assert.Equal(expected, EuroOfficeEditorService.DocumentTypeFor(ext));

    private sealed class FakeHttp : IHttpClientFactory
    {
        private readonly Dictionary<string, string> _responses = new();
        public List<string> Requested { get; } = [];

        public void Respond(string url, string content) => _responses[url] = content;

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var url = request.RequestUri!.ToString();
                owner.Requested.Add(url);
                return Task.FromResult(owner._responses.TryGetValue(url, out var body)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }
    }
}
