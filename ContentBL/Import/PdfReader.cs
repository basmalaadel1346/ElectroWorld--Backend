using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Outline;

namespace ContentBL.Import;

/// <summary>
/// Everything the import reads out of a PDF, through PdfPig (Apache-2.0 — checked; the
/// spec warns that some PDF libraries are AGPL).
///
/// * <b>Text</b>, page by page, in reading order (PdfPig's content-order extractor).
/// * <b>Scanned pages</b>: a page with an image and almost no text layer. It is flagged,
///   not guessed at: OCR is a provider chain of its own (spec 12.3) and a page is never
///   silently treated as empty.
/// * <b>Bookmarks</b> — the PDF's own table of contents, the second rule of chapter
///   splitting.
/// * <b>Word boxes</b> for one page, on demand — what lets the split-screen review
///   highlight where an item came from, without storing the geometry of every word of
///   every book.
/// * <b>Images</b> embedded on a page, as PNG, for lessons.
///
/// No AI, no network. Reads files from the private media root only.
/// </summary>
public static class PdfReader
{
    public static PdfReadResult Read(string path, int maxPages, int scannedCharThreshold)
    {
        using var document = PdfDocument.Open(path, new ParsingOptions { UseLenientParsing = true });

        if (document.NumberOfPages > maxPages)
            throw new InvalidDataException($"الملف فيه {document.NumberOfPages} صفحة، والحد الأقصى {maxPages}");

        var pages = new List<PdfPageText>(document.NumberOfPages);

        foreach (var page in document.GetPages())
        {
            string text;

            try
            {
                text = ContentOrderTextExtractor.GetText(page);
            }
            catch (Exception)
            {
                // A page whose layout the extractor cannot order still has its letters.
                text = page.Text;
            }

            // A page with Arabic is rebuilt from glyph positions: the stored order may be
            // visual (reversed words), which no left-to-right extractor gets right.
            if (BidiText.HasArabic(text))
            {
                try
                {
                    text = BidiText.Assemble(page.Letters
                        .Select(l => new PdfGlyph(
                            l.Value,
                            l.BoundingBox.Left,
                            l.StartBaseLine.Y,
                            Math.Max(l.BoundingBox.Width, l.Width),
                            Math.Max(l.BoundingBox.Height, l.PointSize * 0.7)))
                        .ToList());
                }
                catch (Exception)
                {
                    // Keep the extractor's text: imperfect order beats no text.
                }
            }

            text = Normalize(text);

            var scanned = text.Length < scannedCharThreshold && page.NumberOfImages > 0;
            pages.Add(new PdfPageText(page.Number, text, scanned));
        }

        return new PdfReadResult(document.NumberOfPages, pages, Bookmarks(document));
    }

    /// <summary>The top-level bookmarks with the page they open, in document order.</summary>
    public static List<(string Title, int Page)> Bookmarks(PdfDocument document)
    {
        var result = new List<(string, int)>();

        if (!document.TryGetBookmarks(out var bookmarks))
            return result;

        foreach (var node in bookmarks.GetNodes().Where(n => n.Level == 0))
            if (node is DocumentBookmarkNode documentNode)
                result.Add((node.Title, documentNode.PageNumber));

        return result;
    }

    /// <summary>One page's words with their boxes, in PDF points with the origin at the top-left.</summary>
    public static PdfPageWords Words(string path, int pageNumber)
    {
        using var document = PdfDocument.Open(path, new ParsingOptions { UseLenientParsing = true });

        if (pageNumber < 1 || pageNumber > document.NumberOfPages)
            throw new ArgumentOutOfRangeException(nameof(pageNumber));

        var page = document.GetPage(pageNumber);

        var words = page.GetWords()
            .Select(w => new PdfWord(
                w.Text,
                Math.Round(w.BoundingBox.Left, 1),
                // PDF y runs upwards from the bottom; screens run downwards from the top.
                Math.Round(page.Height - w.BoundingBox.Top, 1),
                Math.Round(w.BoundingBox.Width, 1),
                Math.Round(w.BoundingBox.Height, 1)))
            .ToList();

        return new PdfPageWords(pageNumber, Math.Round(page.Width, 1), Math.Round(page.Height, 1), words);
    }

    /// <summary>
    /// The images on a page large enough to be content rather than decoration (rules,
    /// logos, bullets), as PNG bytes. An image PdfPig cannot convert is skipped.
    /// </summary>
    public static List<byte[]> Images(PdfDocument document, int pageNumber, int minSide = 120, int maxImages = 6)
    {
        var result = new List<byte[]>();
        Page page;

        try
        {
            page = document.GetPage(pageNumber);
        }
        catch (Exception)
        {
            return result;
        }

        foreach (var image in page.GetImages())
        {
            if (result.Count >= maxImages)
                break;

            if (image.WidthInSamples < minSide || image.HeightInSamples < minSide)
                continue;

            try
            {
                if (image.TryGetPng(out var png) && png is { Length: > 0 })
                    result.Add(png);
            }
            catch (Exception)
            {
                // An exotic colour space or filter: skip the picture, keep the page.
            }
        }

        return result;
    }

    /// <summary>
    /// The picture of a scanned page — its largest image — as bytes an OCR model accepts
    /// (PNG, or the JPEG a scanner usually stores as-is). Null when the page has none that
    /// can be handed over.
    /// </summary>
    public static (byte[] Bytes, string MediaType)? ScanImage(PdfDocument document, int pageNumber)
    {
        Page page;

        try
        {
            page = document.GetPage(pageNumber);
        }
        catch (Exception)
        {
            return null;
        }

        foreach (var image in page.GetImages().OrderByDescending(i => (long)i.WidthInSamples * i.HeightInSamples))
        {
            try
            {
                // A scanner's JPEG (DCTDecode) is already a complete file.
                var raw = image.RawBytes.ToArray();
                if (raw.Length > 3 && raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF)
                    return (raw, "image/jpeg");

                if (image.TryGetPng(out var png) && png is { Length: > 0 })
                    return (png, "image/png");
            }
            catch (Exception)
            {
                // Try the next image on the page.
            }
        }

        return null;
    }

    /// <summary>Unix newlines, trimmed lines, no runs of blank lines — stable text to split and match on.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.Trim());

        var cleaned = new List<string>();

        foreach (var line in lines)
        {
            if (line.Length == 0 && (cleaned.Count == 0 || cleaned[^1].Length == 0))
                continue;

            cleaned.Add(line);
        }

        return string.Join('\n', cleaned).Trim();
    }
}

public sealed record PdfReadResult(int PageCount, IReadOnlyList<PdfPageText> Pages, IReadOnlyList<(string Title, int Page)> Bookmarks);

public sealed record PdfPageText(int Number, string Text, bool IsScanned);

public sealed record PdfPageWords(int PageNumber, double Width, double Height, IReadOnlyList<PdfWord> Words);

/// <param name="X">Left edge, points from the page's left.</param>
/// <param name="Y">Top edge, points from the page's top.</param>
public sealed record PdfWord(string Text, double X, double Y, double Width, double Height);
