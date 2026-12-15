using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Xml.Linq;
using FamilyDocs.Api.Security;
using FamilyDocs.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FamilyDocs.Api.Tests;

public sealed class ManageDocumentsTests : IDisposable
{
    private const string Secret = "a-test-secret-that-is-at-least-32-bytes-long";

    private readonly TempFolder _temp = new();
    private readonly FileSystemDocumentStore _store;
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;

    public ManageDocumentsTests()
    {
        _store = new FileSystemDocumentStore(new FileSystemDocumentStoreOptions { Root = _temp.Path });
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseSetting("Storage:Root", _temp.Path);
            web.UseSetting("EuroOffice:JwtSecret", Secret);
            web.UseSetting("CloudflareAccess:TeamDomain", "");
            web.UseSetting("CloudflareAccess:Audience", "");
        });
        _client = _app.CreateClient();
    }

    public void Dispose()
    {
        _app.Dispose();
        _temp.Dispose();
    }

    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));

    private string InRoot(params string[] parts) => Path.Combine([_temp.Path, .. parts]);

    private async Task MakeWithOneVersion(string name)
    {
        await _store.CreateAsync(name, Text("first"));
        await Task.Delay(20);
        await _store.SaveNewVersionAsync(name, Text("second"));
    }

    [Theory]
    [InlineData("docx", "word/document.xml")]
    [InlineData("xlsx", "xl/workbook.xml")]
    [InlineData("pptx", "ppt/presentation.xml")]
    public async Task New_document_is_a_complete_package(string type, string mainPart)
    {
        var response = await _client.PostAsJsonAsync("/api/documents/new", new { name = " Plan ", type });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var zip = ZipFile.OpenRead(InRoot($"Plan.{type}"));
        Assert.NotNull(zip.GetEntry(mainPart));
        var parts = zip.Entries.Select(e => e.FullName).ToHashSet();
        foreach (var entry in zip.Entries)
        {
            using var stream = entry.Open();
            var xml = XDocument.Load(stream); // every part is well-formed
            if (!entry.FullName.EndsWith(".rels")) continue;

            // Every relationship names a part that is there.
            var folder = entry.FullName[..entry.FullName.IndexOf("_rels/", StringComparison.Ordinal)];
            foreach (var target in xml.Root!.Elements().Select(e => e.Attribute("Target")!.Value))
                Assert.Contains(new Uri(new Uri("http://zip/" + folder), target).AbsolutePath.TrimStart('/'), parts);
        }
    }

    [Theory]
    [InlineData("Plan", "exe")]
    [InlineData("../Plan", "docx")]
    [InlineData("a:b", "docx")]
    [InlineData("what?", "docx")]
    [InlineData("CON", "docx")]
    [InlineData("   ", "docx")]
    [InlineData(".hidden", "docx")]
    public async Task Bad_new_names_are_refused(string name, string type)
    {
        var response = await _client.PostAsJsonAsync("/api/documents/new", new { name, type });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(Directory.GetFiles(_temp.Path));
    }

    [Fact]
    public async Task New_document_doesnt_overwrite_one()
    {
        await _store.CreateAsync("Plan.docx", Text("mine"));

        var response = await _client.PostAsJsonAsync("/api/documents/new", new { name = "Plan.docx", type = "docx" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("mine", await File.ReadAllTextAsync(InRoot("Plan.docx")));
    }

    [Fact]
    public async Task Rename_takes_the_versions_along()
    {
        await MakeWithOneVersion("Old.docx");

        var response = await _client.PostAsJsonAsync("/api/documents/Old.docx/rename", new { name = "New" });

        var renamed = await response.Content.ReadFromJsonAsync<DocumentInfo>();
        Assert.Equal("New.docx", renamed!.Id);
        Assert.Equal(1, renamed.VersionCount);
        Assert.Equal("second", await File.ReadAllTextAsync(InRoot("New.docx")));
        Assert.False(File.Exists(InRoot("Old.docx")));
        Assert.False(Directory.Exists(InRoot(".versions", "Old.docx")));
    }

    [Fact]
    public async Task Rename_can_change_only_the_capitals()
    {
        await MakeWithOneVersion("budget.xlsx");

        var renamed = await _store.RenameAsync("budget.xlsx", "Budget.xlsx");

        Assert.Equal("Budget.xlsx", Assert.Single(await _store.ListAsync()).Id);
        Assert.Equal(1, renamed.VersionCount);
        var folder = Assert.Single(Directory.GetDirectories(InRoot(".versions")));
        Assert.Equal("Budget.xlsx", Path.GetFileName(folder));
    }

    [Fact]
    public async Task Uploads_keep_accepting_spaces_before_the_type()
    {
        var created = await _store.CreateAsync("Scan .pdf", Text("x"));

        Assert.Equal("Scan .pdf", created.Id);
    }

    [Fact]
    public async Task Rename_never_overwrites_or_changes_type()
    {
        await _store.CreateAsync("A.docx", Text("a"));
        await _store.CreateAsync("B.docx", Text("b"));

        var taken = await _client.PostAsJsonAsync("/api/documents/A.docx/rename", new { name = "B" });
        var unsafeName = await _client.PostAsJsonAsync("/api/documents/A.docx/rename", new { name = "../A" });

        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unsafeName.StatusCode);
        await Assert.ThrowsAsync<ArgumentException>(() => _store.RenameAsync("A.docx", "A.pdf"));
        Assert.Equal("a", await File.ReadAllTextAsync(InRoot("A.docx")));
        Assert.Equal("b", await File.ReadAllTextAsync(InRoot("B.docx")));
    }

    [Fact]
    public async Task Archive_keeps_the_file_and_its_versions_out_of_the_library()
    {
        await MakeWithOneVersion("Letter.docx");

        var response = await _client.DeleteAsync("/api/documents/Letter.docx");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await _store.ListAsync());
        var archived = Assert.Single(Directory.GetDirectories(InRoot(".archive")));
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(archived, "Letter.docx")));
        var version = Assert.Single(Directory.GetFiles(Path.Combine(archived, ".versions", "Letter.docx")));
        Assert.Equal("first", await File.ReadAllTextAsync(version));
    }

    [Fact]
    public async Task Archiving_the_same_name_twice_keeps_both()
    {
        foreach (var body in new[] { "one", "two" })
        {
            await _store.CreateAsync("Note.docx", Text(body));
            await _store.ArchiveAsync("Note.docx");
            await Task.Delay(20);
        }

        Assert.Equal(2, Directory.GetDirectories(InRoot(".archive")).Length);
    }

    [Fact]
    public async Task Open_documents_cant_be_renamed_or_archived_until_closed()
    {
        await _store.CreateAsync("Open.docx", Text("x"));
        var jwt = new Hs256Jwt(Secret);
        Task Callback(int status) => _client.PostAsJsonAsync(
            "/editor-callback/Open.docx", new { token = jwt.Sign(new { status, key = "k" }) });

        await Callback(1);
        var rename = await _client.PostAsJsonAsync("/api/documents/Open.docx/rename", new { name = "Other" });
        var archive = await _client.DeleteAsync("/api/documents/Open.docx");
        Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, archive.StatusCode);
        Assert.True(File.Exists(InRoot("Open.docx")));

        await Callback(4);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync("/api/documents/Open.docx")).StatusCode);
    }

    [Fact]
    public async Task Unknown_documents_are_not_found()
    {
        var rename = await _client.PostAsJsonAsync("/api/documents/nope.docx/rename", new { name = "x" });

        Assert.Equal(HttpStatusCode.NotFound, rename.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/api/documents/nope.docx")).StatusCode);
    }
}
