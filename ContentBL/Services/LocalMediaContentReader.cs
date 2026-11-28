using Shared.Content;

namespace ContentBL.Services;


// Reads an uploaded image (strictly under /uploads/lessons) to forward to a vision-capable AI model.
// Any other path or traversal sequence ("../") is rejected — files outside the upload directory are never read.
public class LocalMediaContentReader : IMediaContentReader
{
    private static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp"
    };

    private readonly MediaStorage _storage;

    public LocalMediaContentReader(MediaStorage storage) => _storage = storage;

    public async Task<MediaContent?> ReadImageAsync(
        string serverRelativeUrl,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        var prefix = $"/{LocalImageStorageService.UploadsFolder}/";

        if (string.IsNullOrWhiteSpace(serverRelativeUrl)
            || !serverRelativeUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        // Whatever the stored URL says, never read outside the media root.
        var fullPath = _storage.PathForUrl(serverRelativeUrl);

        if (fullPath is null || !MediaTypes.TryGetValue(Path.GetExtension(fullPath), out var mediaType))
            return null;

        var file = new FileInfo(fullPath);

        if (!file.Exists || file.Length > maxBytes)
            return null;

        return new MediaContent(mediaType, await File.ReadAllBytesAsync(fullPath, cancellationToken));
    }
}
