using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Writer;

namespace Volt.TestSupport;

/// <summary>
/// Builds small, real PDFs for the import tests — with PdfPig's own writer, so the tests
/// read exactly what a PDF on disk would give the importer. Text is Helvetica (Latin only).
/// </summary>
public static class TestPdf
{
    /// <param name="pages">Each page's lines, top to bottom.</param>
    /// <param name="bookmarks">Top-level bookmarks: (title, 1-based page).</param>
    /// <param name="imagePages">1-based pages that get a 200×200 picture.</param>
    public static byte[] Build(
        IReadOnlyList<string[]> pages,
        IReadOnlyList<(string Title, int Page)>? bookmarks = null,
        IReadOnlySet<int>? imagePages = null)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        for (var i = 0; i < pages.Count; i++)
        {
            var page = builder.AddPage(PageSize.A4);
            var y = 780.0;

            foreach (var line in pages[i])
            {
                page.AddText(line, 11, new PdfPoint(40, y), font);
                y -= 18;
            }

            if (imagePages?.Contains(i + 1) == true)
                page.AddPng(Png(200, 200), new PdfRectangle(100, 100, 300, 300));
        }

        if (bookmarks is not null)
            builder.Bookmarks = new Bookmarks(bookmarks
                .Select(b => (BookmarkNode)new DocumentBookmarkNode(
                    b.Title, 0,
                    new ExplicitDestination(b.Page, ExplicitDestinationType.FitPage, ExplicitDestinationCoordinates.Empty),
                    Array.Empty<BookmarkNode>()))
                .ToList());

        return builder.Build();
    }

    /// <summary>A page of numbered lines — filler that splits into lessons by size.</summary>
    public static string[] Filler(string title, int lines = 6) =>
        Enumerable.Range(1, lines).Select(i => $"{title} line {i} about resistors and current.").ToArray();

    /// <summary>A minimal RGB PNG with a gradient, encoded by hand (no imaging library).</summary>
    public static byte[] Png(int width, int height)
    {
        using var raw = new MemoryStream();

        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter: none

            for (var x = 0; x < width; x++)
            {
                raw.WriteByte((byte)(x * 255 / width));
                raw.WriteByte((byte)(y * 255 / height));
                raw.WriteByte(128);
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(raw.ToArray());

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        WriteInt(header, 0, width);
        WriteInt(header, 4, height);
        header[8] = 8;  // bit depth
        header[9] = 2;  // colour type: RGB
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);

        return png.ToArray();
    }

    /// <summary>A ZIP built in memory: (path inside the zip, bytes).</summary>
    public static byte[] Zip(params (string Path, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();

        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
                using var output = entry.Open();
                output.Write(content);
            }
        }

        return stream.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        output.Write(length);

        var typeAndData = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        output.Write(typeAndData);

        var crc = new byte[4];
        WriteInt(crc, 0, unchecked((int)Crc32(typeAndData)));
        output.Write(crc);
    }

    private static void WriteInt(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;

        foreach (var b in data)
        {
            crc ^= b;

            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return ~crc;
    }
}
