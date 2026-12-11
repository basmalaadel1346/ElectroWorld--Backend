using System.Text.RegularExpressions;
using ContentDA.Entities;

namespace ContentBL.Import;

/// <summary>
/// Splits a book into chapters, in the approved order — no AI:
///
///   1. the number of chapters the admin asked for;
///   2. otherwise the PDF's bookmarks (its table of contents);
///   3. otherwise headings like "Chapter N" / "الفصل" / "الباب";
///   4. otherwise plain size (a fixed number of pages per chapter).
///
/// (5., AI as a last resort, belongs to phase 3.) Whatever it proposes, the admin can
/// merge, split, move pages and reorder before approving.
///
/// Pure: pages in, page ranges out.
/// </summary>
public static class ChapterSplitter
{
    // "Chapter 3", "CHAPTER III", "Ch. 4", "Unit 2", "Part One" — at the start of a line.
    private static readonly Regex EnglishHeading = new(
        @"^\s*(?:chapter|ch\.|unit|part)\s+(?:\d{1,3}|[ivxlc]{1,7}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b.{0,80}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    // "الفصل الأول", "الباب الثاني", "الوحدة 3" — at the start of a line.
    private static readonly Regex ArabicHeading = new(
        @"^\s*(?:الفصل|الباب|الوحدة)\s+\S+.{0,80}$",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <param name="pages">Page texts, page 1 first.</param>
    /// <param name="bookmarks">Top-level bookmarks (title, 1-based page), as the PDF gives them.</param>
    /// <param name="chapterCount">The admin's count, or null.</param>
    /// <param name="pagesPerChapter">The size fallback.</param>
    public static ChapterSplit Split(
        IReadOnlyList<string> pages,
        IReadOnlyList<(string Title, int Page)> bookmarks,
        int? chapterCount,
        int pagesPerChapter = 20,
        string? fileLabel = null)
    {
        var total = pages.Count;

        if (total == 0)
            return new ChapterSplit([], ChapterSplitMethods.Size);

        var fromBookmarks = Starts(bookmarks.Where(b => b.Page >= 1 && b.Page <= total).ToList());
        var fromHeadings = Starts(FindHeadings(pages));

        if (chapterCount is int wanted && wanted > 0)
        {
            // The admin said how many. If the book's own structure agrees, keep its titles
            // and page boundaries; otherwise divide evenly — the admin's number wins.
            var agreeing = fromBookmarks.Count == wanted ? fromBookmarks
                : fromHeadings.Count == wanted ? fromHeadings
                : null;

            return new ChapterSplit(
                agreeing is not null ? ToRanges(agreeing, total) : Even(total, Math.Min(wanted, total), fileLabel),
                ChapterSplitMethods.Manual);
        }

        if (fromBookmarks.Count >= 2)
            return new ChapterSplit(ToRanges(fromBookmarks, total), ChapterSplitMethods.Bookmarks);

        if (fromHeadings.Count >= 2)
            return new ChapterSplit(ToRanges(fromHeadings, total), ChapterSplitMethods.Headings);

        var size = Math.Clamp(pagesPerChapter, 1, 500);
        return new ChapterSplit(Even(total, (int)Math.Ceiling(total / (double)size), fileLabel), ChapterSplitMethods.Size);
    }

    /// <summary>The first chapter-heading line of each page that has one.</summary>
    public static List<(string Title, int Page)> FindHeadings(IReadOnlyList<string> pages)
    {
        var headings = new List<(string, int)>();

        for (var i = 0; i < pages.Count; i++)
        {
            // Only the top of the page: a heading that starts a chapter starts the page; the
            // same words mid-page are a cross-reference ("see Chapter 3").
            var top = string.Join('\n', (pages[i] ?? string.Empty)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Take(5));

            var match = EnglishHeading.Match(top);
            if (!match.Success)
                match = ArabicHeading.Match(top);

            if (match.Success)
                headings.Add((Clip(match.Value.Trim()), i + 1));
        }

        return headings;
    }

    /// <summary>Distinct start pages in order, keeping the first title for a page.</summary>
    private static List<(string Title, int Page)> Starts(IReadOnlyList<(string Title, int Page)> marks) =>
        marks
            .Where(m => !string.IsNullOrWhiteSpace(m.Title))
            .GroupBy(m => m.Page)
            .Select(g => (Clip(g.First().Title.Trim()), g.Key))
            .OrderBy(m => m.Key)
            .ToList();

    /// <summary>
    /// Ranges from start pages. Pages before the first start are front matter (cover,
    /// contents, preface) and belong to no chapter; the preview reports them so the admin
    /// can pull them in if they matter.
    /// </summary>
    private static List<ProposedChapter> ToRanges(IReadOnlyList<(string Title, int Page)> starts, int total)
    {
        var chapters = new List<ProposedChapter>(starts.Count);

        for (var i = 0; i < starts.Count; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1].Page - 1 : total;
            chapters.Add(new ProposedChapter(starts[i].Title, starts[i].Page, Math.Max(starts[i].Page, end)));
        }

        return chapters;
    }

    private static List<ProposedChapter> Even(int total, int count, string? fileLabel = null)
    {
        count = Math.Max(1, count);
        var chapters = new List<ProposedChapter>(count);
        var size = total / (double)count;

        for (var i = 0; i < count; i++)
        {
            var start = (int)Math.Round(i * size) + 1;
            var end = i == count - 1 ? total : (int)Math.Round((i + 1) * size);
            // A name nobody wrote in the document must not collide with a real chapter
            // title: "Chapter 1" from every heading-less file would merge them all into one
            // chapter at approval. Use the file's own name instead.
            var title = string.IsNullOrWhiteSpace(fileLabel)
                ? $"Chapter {i + 1}"
                : count == 1 ? fileLabel! : $"{fileLabel} ({i + 1})";

            chapters.Add(new ProposedChapter(title, start, Math.Max(start, end)));
        }

        return chapters;
    }

    private static string Clip(string title) => title.Length <= 200 ? title : title[..200];
}

public sealed record ChapterSplit(IReadOnlyList<ProposedChapter> Chapters, string Method);

public sealed record ProposedChapter(string Title, int StartPage, int EndPage);
