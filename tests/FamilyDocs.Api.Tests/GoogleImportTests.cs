using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FamilyDocs.Api.Import;
using FamilyDocs.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FamilyDocs.Api.Tests;

public sealed class GoogleImportTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FileSystemDocumentStore _store;
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;

    public GoogleImportTests()
    {
        _store = new FileSystemDocumentStore(new FileSystemDocumentStoreOptions { Root = _temp.Path });
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseSetting("Storage:Root", _temp.Path);
            web.UseSetting("EuroOffice:JwtSecret", "a-test-secret-that-is-at-least-32-bytes-long");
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

    private string InRoot(params string[] parts) => Path.Combine([_temp.Path, .. parts]);

    private static byte[] Zip(params (string Path, string Text)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(text);
            }
        return memory.ToArray();
    }

    private async Task<(HttpStatusCode Status, ImportResult? Result)> Import(byte[] zip, string query = "", string type = "application/zip")
    {
        var content = new ByteArrayContent(zip);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        var response = await _client.PostAsync("/api/import/google" + query, content);
        return (response.StatusCode,
            response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<ImportResult>() : null);
    }

    private static readonly byte[] Takeout = Zip(
        ("Takeout/archive_browser.html", "index"),
        ("Takeout/Drive/My Drive/Budget.xlsx", "budget"),
        ("Takeout/Drive/My Drive/School/Reading log.docx", "log"),
        ("Takeout/Drive/My Drive/School/Year 2/Science.pptx", "slides"),
        ("Takeout/Drive/My Drive/School/photo.jpg", "jpeg"),
        ("Takeout/Drive/My Drive/Q1: plans/What now?.docx", "odd names"),
        ("Takeout/Mail/All mail.mbox", "mail"));

    [Fact]
    public async Task A_takeout_keeps_drives_folders_inside_one_folder()
    {
        var (status, result) = await Import(Takeout);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("From Google", result!.Folder);
        Assert.Equal(4, result.Imported);
        Assert.Equal("budget", await File.ReadAllTextAsync(InRoot("From Google", "Budget.xlsx")));
        Assert.Equal("log", await File.ReadAllTextAsync(InRoot("From Google", "School", "Reading log.docx")));
        Assert.True(File.Exists(InRoot("From Google", "School", "Year 2", "Science.pptx")));
        Assert.True(File.Exists(InRoot("From Google", "Q1_ plans", "What now_.docx")));
        Assert.Equal(4, result.FoldersMade);

        var skipped = Assert.Single(result.Skipped);
        Assert.Equal("School/photo.jpg", skipped.Path);
        Assert.False(File.Exists(InRoot("From Google", "archive_browser.html")));
        Assert.False(Directory.Exists(InRoot("From Google", "Mail")));
    }

    [Fact]
    public async Task Importing_again_leaves_what_is_there_alone()
    {
        await Import(Takeout);
        await File.WriteAllTextAsync(InRoot("From Google", "Budget.xlsx"), "edited here");

        var (_, result) = await Import(Takeout);

        Assert.Equal(0, result!.Imported);
        Assert.Equal(4, result.AlreadyThere);
        Assert.Equal(0, result.FoldersMade);
        Assert.Equal("edited here", await File.ReadAllTextAsync(InRoot("From Google", "Budget.xlsx")));
    }

    [Fact]
    public async Task A_drive_folder_download_goes_into_the_folder_asked_for()
    {
        await _store.CreateFolderAsync("", "Family");
        var zip = Zip(("Trip/Packing.xlsx", "list"), ("Trip/Ideas.docx", "ideas"));

        var (status, result) = await Import(zip, "?parent=Family&name=Lake%20trip");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Family/Lake trip", result!.Folder);
        Assert.Equal(2, result.Imported);
        Assert.True(File.Exists(InRoot("Family", "Lake trip", "Trip", "Packing.xlsx")));
    }

    [Fact]
    public async Task Only_zips_are_taken()
    {
        var (status, _) = await Import(Takeout, type: "text/plain");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);

        (status, _) = await Import(Encoding.UTF8.GetBytes("not a zip"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Empty(Directory.GetFiles(InRoot(".import")));
    }

    [Fact]
    public async Task An_unknown_parent_folder_is_not_found()
    {
        var (status, _) = await Import(Takeout, "?parent=Nope");

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    private record Started(string Id);
    private record Progress(long Received);

    private async Task<HttpResponseMessage> Put(string id, long offset, byte[] piece)
    {
        var content = new ByteArrayContent(piece);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await _client.PutAsync($"/api/import/uploads/{id}?offset={offset}", content);
    }

    [Fact]
    public async Task A_big_zip_can_come_in_pieces_and_import_in_the_background()
    {
        var start = await (await _client.PostAsync("/api/import/uploads", null)).Content.ReadFromJsonAsync<Started>();
        var half = Takeout.Length / 2;

        Assert.Equal(HttpStatusCode.OK, (await Put(start!.Id, 0, Takeout[..half])).StatusCode);
        // A retried piece is accepted once, and a gap is refused.
        Assert.Equal(half, (await (await Put(start.Id, 0, Takeout[..half])).Content.ReadFromJsonAsync<Progress>())!.Received);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(start.Id, half + 10, Takeout[half..])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(start.Id, half, Takeout[half..])).StatusCode);

        var finish = await _client.PostAsync($"/api/import/uploads/{start.Id}/finish?name=Google", null);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);

        ImportJob? job = null;
        for (var i = 0; i < 100 && job?.Status is null or "running"; i++)
        {
            await Task.Delay(50);
            job = await _client.GetFromJsonAsync<ImportJob>($"/api/import/jobs/{start.Id}");
        }
        Assert.Equal("done", job!.Status);
        Assert.Equal(4, job.Result!.Imported);
        Assert.True(File.Exists(InRoot("Google", "School", "Reading log.docx")));
        Assert.Empty(Directory.GetFiles(InRoot(".import")));
    }

    [Fact]
    public async Task Upload_ids_must_be_ones_the_app_made()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Put("..%2F..%2Fescape", 0, [1])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(new string('a', 32), 0, [1])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/import/jobs/{new string('b', 32)}")).StatusCode);
    }

    [Theory]
    [InlineData("CON.docx", "_CON.docx")]
    [InlineData("  .hidden notes.docx", "hidden notes.docx")]
    [InlineData("a|b<c>.XLSX", "a_b_c_.xlsx")]
    [InlineData(".docx", "Untitled.docx")]
    public void Drive_names_become_names_windows_can_keep(string drive, string expected)
    {
        Assert.Equal(expected, GoogleImporter.SafeFileName(drive));
    }

    [Fact]
    public void A_drive_folder_named_like_a_document_doesnt_look_like_one()
    {
        var allowed = new HashSet<string>([".docx"], StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Old_docx", GoogleImporter.SafeFolderName("Old.docx", allowed));
        Assert.Equal("v1.2", GoogleImporter.SafeFolderName("v1.2", allowed));
    }
}
