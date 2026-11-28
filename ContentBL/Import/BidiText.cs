using System.Globalization;
using System.Text;

namespace ContentBL.Import;

/// <summary>One drawn character of a page, where the PDF put it (points; y is the baseline, upwards).</summary>
public sealed record PdfGlyph(string Text, double X, double Y, double Width, double Height);

/// <summary>
/// Rebuilds the reading order of a page that contains Arabic.
///
/// A PDF stores glyphs in whatever order its producer chose. For right-to-left text
/// there are two common choices: LOGICAL order (first letter first, drawn right to
/// left) and VISUAL order (drawn left to right, so the word is stored backwards, often
/// in Arabic presentation forms). A left-to-right text extractor reads the second
/// kind as reversed words in reversed order — and then "الفصل الثالث" is no chapter
/// heading, "أ)" is no option and "الإجابات" is no answer key.
///
/// So the order is rebuilt from WHERE each glyph is, not from where it was stored:
/// 1. glyphs are grouped into lines by baseline;
/// 2. each line's direction is its majority script (Arabic → right to left);
/// 3. within a line, glyphs are split into words at gaps and spaces;
/// 4. an Arabic word reads right to left, a number or Latin word left to right; the
///    words of a right-to-left line are ordered right to left;
/// 5. presentation forms (U+FB50–U+FEFF) are folded back to ordinary letters (NFKC),
///    so the text matches the patterns, the search and the screen.
///
/// Pure: works on positions only, so both storage orders are tested without a PDF.
/// </summary>
public static class BidiText
{
    /// <summary>True when the text has an Arabic letter, in either ordinary or presentation form.</summary>
    public static bool HasArabic(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(IsArabic);

    public static string Assemble(IReadOnlyList<PdfGlyph> glyphs)
    {
        var visible = glyphs
            .Where(g => !string.IsNullOrEmpty(g.Text))
            .Select(g => g with { Text = g.Text.Normalize(NormalizationForm.FormKC) })
            .ToList();

        if (visible.Count == 0)
            return string.Empty;

        var lines = new List<string>();

        foreach (var line in Lines(visible))
        {
            var words = Words(line);
            var rtl = line.Count(g => g.Text.Any(IsArabic)) > line.Count(g => g.Text.Any(IsLatin));

            var ordered = rtl
                ? words.OrderByDescending(w => w.Min(g => g.X))
                : words.OrderBy(w => w.Min(g => g.X));

            lines.Add(string.Join(' ', ordered.Select(WordText)).Trim());
        }

        return string.Join('\n', lines.Where(l => l.Length > 0));
    }

    /// <summary>Lines top to bottom: glyphs whose baselines are within half a glyph height of each other.</summary>
    private static List<List<PdfGlyph>> Lines(List<PdfGlyph> glyphs)
    {
        var lines = new List<List<PdfGlyph>>();

        foreach (var glyph in glyphs.OrderByDescending(g => g.Y))
        {
            var tolerance = Math.Max(2, glyph.Height * 0.5);
            var line = lines.LastOrDefault();

            if (line is not null && Math.Abs(line.Average(g => g.Y) - glyph.Y) <= tolerance)
                line.Add(glyph);
            else
                lines.Add([glyph]);
        }

        return lines;
    }

    /// <summary>Words of one line, at spaces and at gaps wider than a quarter of the glyph height.</summary>
    private static List<List<PdfGlyph>> Words(List<PdfGlyph> line)
    {
        var words = new List<List<PdfGlyph>>();
        List<PdfGlyph>? current = null;
        PdfGlyph? previous = null;

        foreach (var glyph in line.OrderBy(g => g.X))
        {
            if (string.IsNullOrWhiteSpace(glyph.Text))
            {
                current = null;
                previous = glyph;
                continue;
            }

            var gap = previous is null ? 0 : glyph.X - (previous.X + previous.Width);
            var limit = Math.Max(0.8, Math.Max(glyph.Height, previous?.Height ?? 0) * 0.25);

            if (current is null || gap > limit)
            {
                current = [];
                words.Add(current);
            }

            current.Add(glyph);
            previous = glyph;
        }

        return words;
    }

    /// <summary>An Arabic word reads right to left; anything else — numbers, Latin — left to right.</summary>
    private static string WordText(List<PdfGlyph> word)
    {
        // Digits — Arabic-Indic ones included — read left to right even inside Arabic text,
        // so only Arabic LETTERS turn a word around.
        var arabic = word.Any(g => g.Text.Any(c => IsArabic(c) && !IsDigit(c)));
        var ordered = arabic ? word.OrderByDescending(g => g.X) : word.OrderBy(g => g.X);

        // A glyph that already holds several characters (a ligature folded by NFKC, or a
        // producer that drew a whole run at once) keeps its own internal order.
        return string.Concat(ordered.Select(g => g.Text));
    }

    private static bool IsArabic(char c) =>
        c is >= '؀' and <= 'ۿ'       // Arabic
        or >= 'ݐ' and <= 'ݿ'         // Arabic Supplement
        or >= 'ࢠ' and <= 'ࣿ'         // Arabic Extended-A
        or >= 'ﭐ' and <= '﷿'         // Presentation Forms-A
        or >= 'ﹰ' and <= '﻿';        // Presentation Forms-B

    private static bool IsDigit(char c) => char.IsDigit(c) || c is >= '\u0660' and <= '\u0669' or >= '\u06F0' and <= '\u06F9';

    private static bool IsLatin(char c) =>
        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
        || char.GetUnicodeCategory(c) == UnicodeCategory.UppercaseLetter && c < 'ɐ'
        || char.GetUnicodeCategory(c) == UnicodeCategory.LowercaseLetter && c < 'ɐ';
}
