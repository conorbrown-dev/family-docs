using System.Text;
using FamilyDocs.Api.Storage;

namespace FamilyDocs.Api.Tests;

public class FileSystemDocumentStoreTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FileSystemDocumentStore _store;

    public FileSystemDocumentStoreTests() =>
        _store = new FileSystemDocumentStore(new FileSystemDocumentStoreOptions { Root = _temp.Path });

    public void Dispose() => _temp.Dispose();

    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));

    [Fact]
    public async Task Create_then_list_shows_the_document()
    {
        await _store.CreateAsync("Budget.xlsx", Text("v1"));

        var docs = await _store.ListAsync();

        var doc = Assert.Single(docs);
        Assert.Equal("Budget.xlsx", doc.Id);
        Assert.Equal("xlsx", doc.Extension);
        Assert.Equal(0, doc.VersionCount);
    }

    [Fact]
    public async Task Saving_keeps_the_previous_version()
    {
        await _store.CreateAsync("Letter.docx", Text("first"));
        await Task.Delay(20);

        await _store.SaveNewVersionAsync("Letter.docx", Text("second"));

        await using (var current = await _store.OpenReadAsync("Letter.docx"))
        using (var reader = new StreamReader(current!))
            Assert.Equal("second", await reader.ReadToEndAsync());

        var version = Assert.Single(await _store.ListVersionsAsync("Letter.docx"));
        var versionFile = Directory.GetFiles(Path.Combine(_temp.Path, ".versions", "Letter.docx")).Single();
        Assert.Equal("first", await File.ReadAllTextAsync(versionFile));
        Assert.Equal(1, (await _store.GetAsync("Letter.docx"))!.VersionCount);
        Assert.True(version.SavedUtc <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Saving_changes_the_editor_key()
    {
        var before = await _store.CreateAsync("Notes.docx", Text("a"));
        await Task.Delay(20);

        var after = await _store.SaveNewVersionAsync("Notes.docx", Text("b"));

        Assert.NotEqual(before.EditorKey, after.EditorKey);
    }

    [Fact]
    public async Task Creating_a_duplicate_name_fails()
    {
        await _store.CreateAsync("Plan.docx", Text("a"));

        await Assert.ThrowsAsync<IOException>(() => _store.CreateAsync("Plan.docx", Text("b")));
    }

    [Theory]
    [InlineData("../secret.docx")]
    [InlineData("..\\secret.docx")]
    [InlineData("sub/file.docx")]
    [InlineData(".hidden.docx")]
    [InlineData("script.exe")]
    [InlineData("")]
    public void Unsafe_or_unsupported_names_are_refused(string name)
    {
        Assert.Null(_store.PathFor(name));
    }

    [Fact]
    public async Task Hidden_and_unsupported_files_are_not_listed()
    {
        await File.WriteAllTextAsync(Path.Combine(_temp.Path, "notes.exe"), "x");
        await File.WriteAllTextAsync(Path.Combine(_temp.Path, ".draft.docx"), "x");
        await _store.CreateAsync("Real.docx", Text("x"));

        var doc = Assert.Single(await _store.ListAsync());
        Assert.Equal("Real.docx", doc.Id);
    }
}
