using ContentBL.Interfaces;
using Microsoft.AspNetCore.Http;

namespace ContentBL.Services;

/// <summary>
/// Lesson images: saved under the private media root (<see cref="MediaStorage"/>) and
/// served only to signed-in users. The URL it returns, and that the database stores, is
/// unchanged: <c>/uploads/lessons/{guid}.ext</c>.
/// </summary>
public class LocalImageStorageService : IImageStorageService
{
    private static readonly Dictionary<string, string> ExtensionFor = new()
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp"
    };

    private const long MaxFileSizeBytes = 5 * 1024 * 1024; // 5MB
    internal const string UploadsFolder = MediaStorage.LessonImagesFolder;

    private readonly MediaStorage _storage;

    public LocalImageStorageService(MediaStorage storage) => _storage = storage;

    public async Task<string> SaveImageAsync(IFormFile file, CancellationToken ct = default)
    {
        if (file.Length == 0)
            throw new InvalidOperationException("الملف فاضي");

        if (file.Length > MaxFileSizeBytes)
            throw new InvalidOperationException("حجم الصورة أكبر من 5 ميجا");

        // The type is read from the file's own bytes. An extension (or a Content-Type
        // header) is the client's claim, and a script renamed to .png is still a script.
        var head = new byte[12];
        int read;

        await using (var probe = file.OpenReadStream())
            read = await probe.ReadAsync(head, ct);

        var mediaType = MediaStorage.SniffImageType(head.AsSpan(0, read))
            ?? throw new InvalidOperationException("الملف مش صورة - المسموح بس jpg, jpeg, png, webp");

        var targetDirectory = _storage.EnsureFolder(UploadsFolder);

        // Cryptographically random filename prevents enumeration or overwriting another upload.
        // The extension is derived from the validated MIME/file type, never the client filename.
        var fileName = $"{Guid.NewGuid()}{ExtensionFor[mediaType]}";
        var fullPath = Path.Combine(targetDirectory, fileName);

        await using (var stream = new FileStream(fullPath, FileMode.CreateNew))
        {
            await file.CopyToAsync(stream, ct);
        }

        // Relative URL persisted in the database under MediaUrl.
        return $"/{UploadsFolder}/{fileName}";
    }

    public void DeleteImage(string? mediaUrl)
    {
        // Only manage locally uploaded assets under /{UploadsFolder}/, ignoring external URLs.
        if (string.IsNullOrWhiteSpace(mediaUrl)
            || !mediaUrl.StartsWith($"/{UploadsFolder}/", StringComparison.OrdinalIgnoreCase))
            return;

        var fullPath = _storage.PathForUrl(mediaUrl);

        if (fullPath is not null && File.Exists(fullPath))
            File.Delete(fullPath);
    }
}
