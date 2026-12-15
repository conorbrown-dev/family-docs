using System.Net;
using System.Net.Http.Json;
using System.Text;
using FamilyDocs.Api.Security;
using FamilyDocs.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FamilyDocs.Api.Tests;

public sealed class FolderTests : IDisposable
{
    private const string Secret = "a-test-secret-that-is-at-least-32-bytes-long";

    private readonly TempFolder _temp = new();
    private readonly FileSystemDocumentStore _store;
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;

    public FolderTests()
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

    private async Task<string> Read(string id)
    {
        await using var stream = await _store.OpenReadAsync(id);
        using var reader = new StreamReader(stream!);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task Folders_nest_and_are_real_folders_on_disk()
    {
        await _store.CreateFolderAsync("", "Finances");
        await _store.CreateFolderAsync("Finances", "Taxes");

        var folders = await _store.ListFoldersAsync();

        Assert.Equal(["Finances", "Finances/Taxes"], folders.Select(f => f.Path));
        Assert.Equal("Finances", folders[1].Parent);
        Assert.Equal("Taxes", folders[1].Name);
        Assert.True(Directory.Exists(InRoot("Finances", "Taxes")));
    }

    [Fact]
    public async Task Documents_in_folders_are_listed_with_their_folder()
    {
        await _store.CreateFolderAsync("", "School");
        var created = await _store.CreateAsync("School", "Reading log.docx", Text("x"));
        await _store.CreateAsync("Top.docx", Text("y"));

        var docs = await _store.ListAsync();

        Assert.Equal(2, docs.Count);
        Assert.Equal("School|Reading log.docx", created.Id);
        Assert.Equal("School", created.Folder);
        Assert.Equal("Reading log.docx", created.FileName);
        Assert.Equal("", docs.Single(d => d.Name == "Top").Folder);
        Assert.True(File.Exists(InRoot("School", "Reading log.docx")));
        Assert.Equal("x", await Read(created.Id));
    }

    [Fact]
    public async Task Saving_in_a_folder_keeps_versions_under_the_same_folders()
    {
        await _store.CreateFolderAsync("", "School");
        var doc = await _store.CreateAsync("School", "Notes.docx", Text("first"));
        await Task.Delay(20);

        await _store.SaveNewVersionAsync(doc.Id, Text("second"));

        Assert.Single(Directory.GetFiles(InRoot(".versions", "School", "Notes.docx")));
        Assert.Equal(1, (await _store.GetAsync(doc.Id))!.VersionCount);
        Assert.Equal("second", await Read(doc.Id));
    }

    [Fact]
    public async Task Moving_a_document_takes_its_versions_and_tidies_up()
    {
        await _store.CreateFolderAsync("", "School");
        await _store.CreateFolderAsync("", "Archive me");
        var doc = await _store.CreateAsync("School", "Notes.docx", Text("first"));
        await Task.Delay(20);
        await _store.SaveNewVersionAsync(doc.Id, Text("second"));

        var moved = await _store.MoveAsync(doc.Id, "Archive me");

        Assert.Equal("Archive me|Notes.docx", moved.Id);
        Assert.Equal(1, moved.VersionCount);
        Assert.False(File.Exists(InRoot("School", "Notes.docx")));
        Assert.False(Directory.Exists(InRoot(".versions", "School")));

        var back = await _store.MoveAsync(moved.Id, "");
        Assert.Equal("Notes.docx", back.Id);
        Assert.Equal("second", await Read(back.Id));
        Assert.Equal(1, back.VersionCount);
    }

    [Fact]
    public async Task Moving_never_overwrites_a_document()
    {
        await _store.CreateFolderAsync("", "School");
        await _store.CreateAsync("School", "Plan.docx", Text("school"));
        await _store.CreateAsync("Plan.docx", Text("top"));

        await Assert.ThrowsAsync<IOException>(() => _store.MoveAsync("Plan.docx", "School"));

        Assert.Equal("school", await Read("School|Plan.docx"));
        Assert.Equal("top", await Read("Plan.docx"));
    }

    [Fact]
    public async Task Renaming_a_folder_takes_documents_and_versions()
    {
        await _store.CreateFolderAsync("", "Taxes");
        await _store.CreateFolderAsync("Taxes", "2025");
        var doc = await _store.CreateAsync("Taxes/2025", "Return.xlsx", Text("a"));
        await Task.Delay(20);
        await _store.SaveNewVersionAsync(doc.Id, Text("b"));

        var renamed = await _store.RenameFolderAsync("Taxes", "Money");

        Assert.Equal("Money", renamed.Path);
        var moved = Assert.Single(await _store.ListAsync());
        Assert.Equal("Money|2025|Return.xlsx", moved.Id);
        Assert.Equal(1, moved.VersionCount);
        Assert.False(Directory.Exists(InRoot("Taxes")));
        Assert.False(Directory.Exists(InRoot(".versions", "Taxes")));
    }

    [Fact]
    public async Task A_folder_can_change_only_its_capitals()
    {
        await _store.CreateFolderAsync("", "recipes");
        await _store.CreateAsync("recipes", "Soup.docx", Text("a"));

        await _store.RenameFolderAsync("recipes", "Recipes");

        Assert.Equal("Recipes", Assert.Single(await _store.ListFoldersAsync()).Path);
        Assert.Equal("Recipes|Soup.docx", Assert.Single(await _store.ListAsync()).Id);
    }

    [Fact]
    public async Task Moving_a_folder_inside_another()
    {
        await _store.CreateFolderAsync("", "Home");
        await _store.CreateFolderAsync("", "Recipes");
        var doc = await _store.CreateAsync("Recipes", "Soup.docx", Text("a"));
        await Task.Delay(20);
        await _store.SaveNewVersionAsync(doc.Id, Text("b"));

        var moved = await _store.MoveFolderAsync("Recipes", "Home");

        Assert.Equal("Home/Recipes", moved.Path);
        var soup = Assert.Single(await _store.ListAsync());
        Assert.Equal("Home|Recipes|Soup.docx", soup.Id);
        Assert.Equal(1, soup.VersionCount);
    }

    [Fact]
    public async Task A_folder_cant_go_inside_itself()
    {
        await _store.CreateFolderAsync("", "Home");
        await _store.CreateFolderAsync("Home", "Kitchen");

        await Assert.ThrowsAsync<ArgumentException>(() => _store.MoveFolderAsync("Home", "Home"));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.MoveFolderAsync("Home", "Home/Kitchen"));
        Assert.True(Directory.Exists(InRoot("Home", "Kitchen")));
    }

    [Fact]
    public async Task Moving_or_renaming_onto_another_folder_is_refused()
    {
        await _store.CreateFolderAsync("", "A");
        await _store.CreateFolderAsync("", "B");
        await _store.CreateFolderAsync("B", "A");

        await Assert.ThrowsAsync<IOException>(() => _store.RenameFolderAsync("A", "B"));
        await Assert.ThrowsAsync<IOException>(() => _store.MoveFolderAsync("A", "B"));
        Assert.Equal(3, (await _store.ListFoldersAsync()).Count);
    }

    [Fact]
    public async Task Only_empty_folders_can_be_removed()
    {
        await _store.CreateFolderAsync("", "Full");
        await _store.CreateFolderAsync("", "Empty");
        await _store.CreateAsync("Full", "Keep.docx", Text("x"));
        await File.WriteAllTextAsync(InRoot("Full", ".hidden-note"), "x");

        await Assert.ThrowsAsync<IOException>(() => _store.DeleteFolderAsync("Full"));
        await _store.DeleteFolderAsync("Empty");

        Assert.True(File.Exists(InRoot("Full", "Keep.docx")));
        Assert.False(Directory.Exists(InRoot("Empty")));
    }

    [Fact]
    public async Task Archiving_from_a_folder_keeps_the_folder_in_the_archive()
    {
        await _store.CreateFolderAsync("", "School");
        var doc = await _store.CreateAsync("School", "Old.docx", Text("first"));
        await Task.Delay(20);
        await _store.SaveNewVersionAsync(doc.Id, Text("second"));

        await _store.ArchiveAsync(doc.Id);

        var archived = Assert.Single(Directory.GetDirectories(InRoot(".archive")));
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(archived, "School", "Old.docx")));
        Assert.Single(Directory.GetFiles(Path.Combine(archived, ".versions", "School", "Old.docx")));
        Assert.Empty(await _store.ListAsync());
        Assert.False(Directory.Exists(InRoot(".versions", "School")));
    }

    [Fact]
    public async Task Hidden_folders_are_not_listed()
    {
        Directory.CreateDirectory(InRoot(".secret"));
        await File.WriteAllTextAsync(InRoot(".secret", "Plan.docx"), "x");
        await _store.CreateAsync("Plan.docx", Text("x"));
        await _store.SaveNewVersionAsync("Plan.docx", Text("y"));

        Assert.Empty(await _store.ListFoldersAsync());
        Assert.Equal("Plan.docx", Assert.Single(await _store.ListAsync()).Id);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a|b")]
    [InlineData("what?")]
    [InlineData("CON")]
    [InlineData("ends.")]
    [InlineData("Looks like.docx")]
    [InlineData("   ")]
    public async Task Bad_folder_names_are_refused(string name)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.CreateFolderAsync("", name));
        Assert.Empty(Directory.GetDirectories(_temp.Path));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("Nope")]
    [InlineData(".versions")]
    [InlineData("a//b")]
    public async Task Folders_outside_the_library_or_not_there_are_not_found(string folder)
    {
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => _store.CreateAsync(folder, "x.docx", Text("x")));
    }

    [Theory]
    [InlineData("..|secret.docx")]
    [InlineData(".versions|Plan.docx")]
    [InlineData("a||b.docx")]
    [InlineData("School|")]
    public void Unsafe_ids_in_folders_are_refused(string id)
    {
        Assert.Null(_store.PathFor(id));
    }

    [Fact]
    public async Task The_api_makes_folders_and_puts_new_documents_in_them()
    {
        var created = await _client.PostAsJsonAsync("/api/folders", new { parent = "", name = " Trips " });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var nested = await _client.PostAsJsonAsync("/api/folders", new { parent = "Trips", name = "Lake" });
        Assert.Equal(HttpStatusCode.Created, nested.StatusCode);

        var doc = await _client.PostAsJsonAsync("/api/documents/new", new { name = "Packing", type = "xlsx", folder = "Trips/Lake" });
        Assert.Equal(HttpStatusCode.Created, doc.StatusCode);
        Assert.True(File.Exists(InRoot("Trips", "Lake", "Packing.xlsx")));

        var folders = await _client.GetFromJsonAsync<FolderInfo[]>("/api/folders");
        Assert.Equal(["Trips", "Trips/Lake"], folders!.Select(f => f.Path));
        var docs = await _client.GetFromJsonAsync<DocumentInfo[]>("/api/documents");
        Assert.Equal("Trips/Lake", Assert.Single(docs!).Folder);
    }

    [Fact]
    public async Task The_api_uploads_into_a_folder()
    {
        await _store.CreateFolderAsync("", "Scans");
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Scans"), "folder" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes("hello")), "file", "Note.txt" },
        };

        var response = await _client.PostAsync("/api/documents", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("hello", await File.ReadAllTextAsync(InRoot("Scans", "Note.txt")));
    }

    [Fact]
    public async Task The_api_moves_documents_and_folders()
    {
        await _store.CreateFolderAsync("", "Home");
        await _store.CreateFolderAsync("", "Recipes");
        await _store.CreateAsync("Soup.docx", Text("a"));

        var move = await _client.PostAsJsonAsync("/api/documents/Soup.docx/move", new { folder = "Recipes" });
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Equal("Recipes|Soup.docx", (await move.Content.ReadFromJsonAsync<DocumentInfo>())!.Id);

        var folder = await _client.PostAsJsonAsync("/api/folders/move", new { path = "Recipes", parent = "Home" });
        Assert.Equal(HttpStatusCode.OK, folder.StatusCode);
        Assert.True(File.Exists(InRoot("Home", "Recipes", "Soup.docx")));

        var download = await _client.GetAsync("/api/documents/" + Uri.EscapeDataString("Home|Recipes|Soup.docx") + "/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("Soup.docx", download.Content.Headers.ContentDisposition!.FileName);

        var inside = await _client.PostAsJsonAsync("/api/folders/move", new { path = "Home", parent = "Home/Recipes" });
        Assert.Equal(HttpStatusCode.BadRequest, inside.StatusCode);
    }

    [Fact]
    public async Task The_api_removes_only_empty_folders()
    {
        await _store.CreateFolderAsync("", "Full");
        await _store.CreateFolderAsync("", "Empty");
        await _store.CreateAsync("Full", "Keep.docx", Text("x"));

        Assert.Equal(HttpStatusCode.Conflict, (await _client.DeleteAsync("/api/folders?path=Full")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync("/api/folders?path=Empty")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/api/folders?path=Empty")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.DeleteAsync("/api/folders?path=")).StatusCode);
    }

    [Fact]
    public async Task Folders_with_an_open_document_cant_be_moved_or_renamed()
    {
        await _store.CreateFolderAsync("", "Home");
        await _store.CreateFolderAsync("Home", "Kitchen");
        await _store.CreateFolderAsync("", "Other");
        await _store.CreateAsync("Home/Kitchen", "Open.docx", Text("x"));
        var jwt = new Hs256Jwt(Secret);
        var callback = "/editor-callback/" + Uri.EscapeDataString("Home|Kitchen|Open.docx");
        Task Callback(int status) => _client.PostAsJsonAsync(callback, new { token = jwt.Sign(new { status, key = "k" }) });

        await Callback(1);
        var rename = await _client.PostAsJsonAsync("/api/folders/rename", new { path = "Home", name = "House" });
        var move = await _client.PostAsJsonAsync("/api/folders/move", new { path = "Home", parent = "Other" });
        var moveDoc = await _client.PostAsJsonAsync(
            "/api/documents/" + Uri.EscapeDataString("Home|Kitchen|Open.docx") + "/move", new { folder = "" });
        Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, move.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, moveDoc.StatusCode);
        Assert.True(File.Exists(InRoot("Home", "Kitchen", "Open.docx")));

        await Callback(4);
        rename = await _client.PostAsJsonAsync("/api/folders/rename", new { path = "Home", name = "House" });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
    }
}
