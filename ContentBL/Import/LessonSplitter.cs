using System.Text.RegularExpressions;

namespace ContentBL.Import;

/// <summary>
/// Splits one chapter into lessons: at its numbered sub-headings ("2.3 Kirchhoff's
/// Laws", "أولاً: …", "Lesson 4") when it has at least two, otherwise into fixed blocks of
/// pages. Each lesson keeps its page range, so every lesson — and every block in it —
/// points back at the page it came from.
/// </summary>
public static class LessonSplitter
{
    private static readonly Regex SubHeading = new(
        @"^\s*(?:(?<n>\d{1,2}[\.\-]\d{1,2})\s+(?<t>\S.{2,90})|(?<t>(?:lesson|section)\s+\d{1,2}\b.{0,90})|(?<t>(?:أولاً|أولا|ثانياً|ثانيا|ثالثاً|ثالثا|رابعاً|رابعا|خامساً|خامسا|الدرس\s+\S+).{0,90}))$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <param name="chapterTitle">Used to name size-based lessons ("Chapter 3 — part 2").</param>
    /// <param name="pages">The chapter's pages: (page number, text), in order.</param>
    /// <param name="pagesPerLesson">The size fallback.</param>
    public static IReadOnlyList<ProposedLesson> Split(
        string chapterTitle, IReadOnlyList<(int Page, string Text)> pages, int pagesPerLesson)
    {
        if (pages.Count == 0)
            return [];

        var first = pages[0].Page;
        var last = pages[^1].Page;

        var headings = new List<(string Title, int Page)>();

        foreach (var (page, text) in pages)
        {
            var match = SubHeading.Match(text ?? string.Empty);

            if (match.Success && headings.All(h => h.Page != page))
                headings.Add((Clip(match.Groups["t"].Value.Trim(), match.Groups["n"].Value), page));
        }

        if (headings.Count >= 2)
        {
            var lessons = new List<ProposedLesson>();

            // Pages before the first sub-heading are the chapter's introduction — content,
            // unlike a book's front matter, so they become a lesson of their own.
            if (headings[0].Page > first)
                lessons.Add(new ProposedLesson($"{chapterTitle} — introduction", first, headings[0].Page - 1));

            for (var i = 0; i < headings.Count; i++)
            {
                var end = i + 1 < headings.Count ? headings[i + 1].Page - 1 : last;
                lessons.Add(new ProposedLesson(headings[i].Title, headings[i].Page, Math.Max(headings[i].Page, end)));
            }

            return lessons;
        }

        var size = Math.Clamp(pagesPerLesson, 1, 50);
        var count = (int)Math.Ceiling((last - first + 1) / (double)size);
        var result = new List<ProposedLesson>(count);

        for (var i = 0; i < count; i++)
        {
            var start = first + i * size;
            var end = Math.Min(last, start + size - 1);
            result.Add(new ProposedLesson(count == 1 ? chapterTitle : $"{chapterTitle} — part {i + 1}", start, end));
        }

        return result;
    }

    private static string Clip(string title, string number)
    {
        var full = string.IsNullOrEmpty(number) ? title : $"{number} {title}";
        return full.Length <= 200 ? full : full[..200];
    }
}

public sealed record ProposedLesson(string Title, int StartPage, int EndPage);
