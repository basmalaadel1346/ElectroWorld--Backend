using System.IO.Compression;

namespace ContentBL.Import;

/// <summary>Bound from "Import". Every limit has a floor and a ceiling.</summary>
public sealed class ImportSettings
{
    public const string SectionName = "Import";

    /// <summary>Largest single upload (a PDF, a ZIP, or a whole folder), in MB.</summary>
    public int MaxUploadMegabytes { get; set; } = 300;

    /// <summary>Most files in one upload (a folder's files, or a ZIP's entries).</summary>
    public int MaxFiles { get; set; } = 200;

    /// <summary>Most bytes a ZIP may expand to, in MB — the decompression-bomb ceiling.</summary>
    public int MaxUncompressedMegabytes { get; set; } = 1024;

    /// <summary>Highest compression ratio a large ZIP entry may have. Real PDFs compress little.</summary>
    public int MaxCompressionRatio { get; set; } = 100;

    /// <summary>Most pages one PDF may have.</summary>
    public int MaxPagesPerFile { get; set; } = 2000;

    /// <summary>Pages per chapter when nothing else splits a book.</summary>
    public int DefaultChapterPages { get; set; } = 20;

    /// <summary>A page with fewer characters than this and an image on it is treated as scanned.</summary>
    public int ScannedPageCharThreshold { get; set; } = 25;

    /// <summary>
    /// Whether this instance runs queued imports. Off on an instance that should only serve
    /// requests — and in tests that drive <see cref="ImportProcessor"/> themselves.
    /// </summary>
    public bool ProcessInBackground { get; set; } = true;

    /// <summary>How often the background worker looks for queued imports, in seconds.</summary>
    public int ProcessingIntervalSeconds { get; set; } = 10;

    public TimeSpan ProcessingInterval => TimeSpan.FromSeconds(Math.Clamp(ProcessingIntervalSeconds, 1, 3600));

    /// <summary>
    /// How long an import may sit in Processing (or Fetching) before it is taken to be
    /// abandoned by a crashed instance and requeued, in minutes. Large books near
    /// <see cref="MaxPagesPerFile"/> with OCR can legitimately take a while: raise it
    /// rather than have a slow import read twice.
    /// </summary>
    public int StuckProcessingMinutes { get; set; } = 30;

    public TimeSpan StuckProcessingAfter => TimeSpan.FromMinutes(Math.Clamp(StuckProcessingMinutes, 5, 1440));

    /// <summary>Read scanned pages with the OCR provider chain (the free Gemini model first).</summary>
    public bool OcrEnabled { get; set; } = true;

    /// <summary>Most scanned pages one import sends to OCR — a scanned 2000-page book is a budget decision.</summary>
    public int MaxOcrPagesPerImport { get; set; } = 300;

    public int EffectiveMaxOcrPagesPerImport => Math.Clamp(MaxOcrPagesPerImport, 0, 5000);

    /// <summary>AI-generated questions proposed per chapter, when an import asks for them.</summary>
    public int GeneratedQuestionsPerChapter { get; set; } = 5;

    public int EffectiveGeneratedQuestionsPerChapter => Math.Clamp(GeneratedQuestionsPerChapter, 1, 20);

    /// <summary>Most AI-generated questions per import.</summary>
    public int MaxGeneratedQuestionsPerImport { get; set; } = 150;

    public int EffectiveMaxGeneratedQuestionsPerImport => Math.Clamp(MaxGeneratedQuestionsPerImport, 0, 1000);

    /// <summary>Size of one chunk of a resumable upload, in MB.</summary>
    public int UploadChunkMegabytes { get; set; } = 8;

    public long UploadChunkBytes => Math.Clamp(UploadChunkMegabytes, 1, 64) * 1024L * 1024L;

    /// <summary>How long an unfinished resumable upload is kept before it is deleted, in hours.</summary>
    public int UploadSessionHours { get; set; } = 24;

    public TimeSpan UploadSessionLifetime => TimeSpan.FromHours(Math.Clamp(UploadSessionHours, 1, 168));

    /// <summary>Automatic quiz retries after an approval whose quiz step failed (the admin can always retry by hand).</summary>
    public int MaxAutomaticQuizRetries { get; set; } = 5;

    public int EffectiveMaxAutomaticQuizRetries => Math.Clamp(MaxAutomaticQuizRetries, 0, 20);

    public long MaxUploadBytes => Math.Clamp(MaxUploadMegabytes, 1, 2048) * 1024L * 1024L;

    public int EffectiveMaxFiles => Math.Clamp(MaxFiles, 1, 2000);

    public long MaxUncompressedBytes => Math.Clamp(MaxUncompressedMegabytes, 1, 8192) * 1024L * 1024L;

    public int EffectiveMaxCompressionRatio => Math.Clamp(MaxCompressionRatio, 5, 1000);

    public int EffectiveMaxPagesPerFile => Math.Clamp(MaxPagesPerFile, 1, 10_000);

    public int EffectiveDefaultChapterPages => Math.Clamp(DefaultChapterPages, 1, 500);
}

/// <summary>
/// The security check every upload passes before anything reads it (spec step 2):
/// size, file count, and the type of each file verified from its CONTENT.
///
/// An extension is the uploader's claim. A file is a PDF because it starts with
/// <c>%PDF-</c>, and a ZIP because it starts with <c>PK\x03\x04</c> — nothing else is
/// trusted. A ZIP is additionally checked, before a single entry is extracted, for:
/// * entries whose path climbs out of the upload ("../", absolute paths, drive letters) —
///   the "zip slip" that would write files anywhere on the server;
/// * too many entries, or too many bytes once expanded, or an entry whose compression
///   ratio only a decompression bomb would have.
/// Any of those rejects the whole upload: it is not an accident.
/// </summary>
public static class UploadInspector
{
    public const string PdfType = "application/pdf";
    public const string ZipType = "application/zip";

    /// <summary>The real type from the first bytes, or null.</summary>
    public static string? Sniff(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 5 && head[..5].SequenceEqual("%PDF-"u8))
            return PdfType;

        if (head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04)
            return ZipType;

        return null;
    }

    /// <summary>
    /// A path inside an upload, made safe: forward slashes, no empty or "." segments, and
    /// null when it tries to leave the upload.
    /// </summary>
    public static string? SafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var normalized = path.Replace('\\', '/');

        if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Contains('\0'))
            return null;

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s != ".")
            .ToList();

        if (segments.Count == 0 || segments.Any(s => s == ".." || s.Trim().Length == 0))
            return null;

        return string.Join('/', segments);
    }

    /// <summary>
    /// Checks a ZIP's directory without extracting anything. Throws
    /// <see cref="InvalidDataException"/> with an Arabic message the admin can read.
    /// </summary>
    public static IReadOnlyList<ZipArchiveEntry> InspectZip(ZipArchive zip, ImportSettings settings)
    {
        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();

        if (files.Count == 0)
            throw new InvalidDataException("ملف الـ ZIP فاضي");

        if (files.Count > settings.EffectiveMaxFiles)
            throw new InvalidDataException($"عدد الملفات أكبر من المسموح ({settings.EffectiveMaxFiles})");

        long total = 0;

        foreach (var entry in files)
        {
            if (SafeRelativePath(entry.FullName) is null)
                throw new InvalidDataException("الـ ZIP فيه مسار ملف غير آمن، فاترفض بالكامل");

            total += entry.Length;

            if (total > settings.MaxUncompressedBytes)
                throw new InvalidDataException("حجم الملفات بعد فك الضغط أكبر من المسموح");

            // A ratio check only means something on entries big enough to matter.
            if (entry.Length > 1024 * 1024
                && entry.CompressedLength > 0
                && entry.Length / entry.CompressedLength > settings.EffectiveMaxCompressionRatio)
                throw new InvalidDataException("الـ ZIP فيه ملف نسبة ضغطه غير طبيعية، فاترفض بالكامل");
        }

        return files;
    }
}
