using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace ContentBL.Services;

/// <summary>Bound from "Media". Where uploaded files live — never under wwwroot.</summary>
public sealed class MediaStorageSettings
{
    public const string SectionName = "Media";

    /// <summary>
    /// The private root. Relative paths resolve against the content root. Default
    /// <c>App_Data/media</c>: outside wwwroot, so the static-file middleware can never
    /// serve it, whatever its configuration.
    /// </summary>
    public string RootPath { get; set; } = "App_Data/media";
}

/// <summary>
/// The one place that knows where uploaded files are, and the one place that turns a
/// stored URL into a file path — safely.
///
/// <b>Files behind login.</b> Lesson images used to live in <c>wwwroot/uploads</c> and be
/// served by the static-file middleware to anyone with the URL, token or not. They now
/// live under a private root and are served only through an authenticated endpoint. The
/// stored URLs did not change (<c>/uploads/lessons/{guid}.png</c>), so no row in the
/// database had to.
///
/// Every path a caller gives is resolved under the root and refused if it escapes it —
/// a stored URL is data, and "../" in data must never read a file it was not meant to.
/// </summary>
public sealed class MediaStorage
{
    /// <summary>The public URL prefix every stored media URL starts with.</summary>
    public const string UrlPrefix = "/uploads/";

    /// <summary>Lesson and question images. Any signed-in user may read them.</summary>
    public const string LessonImagesFolder = "uploads/lessons";

    /// <summary>
    /// Original uploads — the PDFs and ZIPs an import is made from. For admins only, and
    /// never served under <see cref="UrlPrefix"/>: a student sees the extracted lessons,
    /// never the book.
    /// </summary>
    public const string OriginalsFolder = "originals";

    public MediaStorage(IOptions<MediaStorageSettings> settings, IWebHostEnvironment environment)
    {
        var configured = settings.Value.RootPath;

        Root = Path.GetFullPath(Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(environment.ContentRootPath, configured));
    }

    public string Root { get; }

    /// <summary>
    /// The file behind a stored media URL, or null when the URL is not ours or points
    /// outside the root. Does not check that the file exists.
    /// </summary>
    public string? PathForUrl(string? mediaUrl)
    {
        if (string.IsNullOrWhiteSpace(mediaUrl) || !mediaUrl.StartsWith(UrlPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        // Confined to the uploads folder, not just the root: the root also holds the import
        // originals, which no /uploads URL may ever reach — however its "../" is spelled.
        var full = Resolve(mediaUrl.TrimStart('/'));
        var uploads = Path.Combine(Root, "uploads") + Path.DirectorySeparatorChar;

        return full is not null && full.StartsWith(uploads, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>
    /// The canonical stored URL of a file under the root (<c>/uploads/lessons/x.png</c>),
    /// whatever spelling of it a request used. Authorisation compares THIS with the stored
    /// <c>MediaUrl</c>: comparing the raw request path would let <c>/uploads/lessons/./x.png</c>
    /// or a doubled slash reach the same file without matching the lesson that owns it.
    /// </summary>
    public string UrlForPath(string fullPath) =>
        "/" + Path.GetRelativePath(Root, fullPath).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>A path under the root, or null when it would escape it.</summary>
    public string? Resolve(string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    public string EnsureFolder(string relativeFolder)
    {
        var folder = Resolve(relativeFolder) ?? throw new InvalidOperationException("Invalid media folder.");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// The real type of an image, from its first bytes — never from its extension or the
    /// client's Content-Type, both of which the client chooses. Null when it is not one
    /// of the image types the app accepts.
    /// </summary>
    public static string? SniffImageType(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 8 && head[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return "image/png";

        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
            return "image/jpeg";

        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WEBP"u8))
            return "image/webp";

        return null;
    }

    /// <summary>The media type a stored file is served with, from its extension (we wrote the extension).</summary>
    public static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        _ => "application/octet-stream"
    };
}
