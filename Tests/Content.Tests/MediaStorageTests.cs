using ContentBL.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace Content.Tests;

/// <summary>
/// A stored media URL is data, and "../" in data must never read a file it was not meant
/// to. In particular no <c>/uploads</c> URL may reach the import originals, which live
/// under the same private root.
/// </summary>
public class MediaStorageTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "volt-media-tests");

    private static MediaStorage Storage() =>
        new(Options.Create(new MediaStorageSettings { RootPath = Root }), new FakeEnvironment());

    [Fact]
    public void An_uploads_url_resolves_inside_the_uploads_folder()
    {
        var path = Storage().PathForUrl("/uploads/lessons/abc.png");

        Assert.Equal(Path.Combine(Path.GetFullPath(Root), "uploads", "lessons", "abc.png"), path);
    }

    [Theory]
    [InlineData("/uploads/../originals/1234/book.pdf")]
    [InlineData("/uploads/lessons/../../originals/1234/book.pdf")]
    [InlineData("/uploads/../../etc/passwd")]
    [InlineData("/uploads/..")]
    [InlineData("/originals/1234/book.pdf")]
    [InlineData("https://elsewhere.test/uploads/a.png")]
    [InlineData("")]
    public void Nothing_outside_the_uploads_folder_is_reachable(string url) =>
        Assert.Null(Storage().PathForUrl(url));

    [Theory]
    [InlineData("/uploads/lessons/abc.png")]
    [InlineData("/uploads/lessons/./abc.png")]
    [InlineData("/uploads/lessons//abc.png")]
    [InlineData("/uploads/other/../lessons/abc.png")]
    public void Every_spelling_of_a_file_has_one_canonical_url(string url)
    {
        // Lesson-image authorisation compares the stored MediaUrl with THIS, so no spelling
        // of the path can reach a draft's image without matching the lesson that shows it.
        var storage = Storage();

        Assert.Equal("/uploads/lessons/abc.png", storage.UrlForPath(storage.PathForUrl(url)!));
    }

    private sealed class FakeEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Testing";
    }
}
