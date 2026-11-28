using ContentBL.Import;

namespace Content.Tests;

/// <summary>
/// Arabic reading order rebuilt from glyph POSITIONS, whatever order the PDF stored
/// them in. Each line below is laid out as it would be drawn on a page (right to left,
/// numbers left to right inside it), then handed over in both storage orders a PDF
/// producer uses: visual (left to right — the order that used to come out reversed)
/// and logical.
/// </summary>
public class BidiTextTests
{
    private const double Width = 6;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnArabicLineReadsTheSameWhicheverOrderThePdfStoredIt(bool visualStorage)
    {
        var glyphs = Store(RtlLine(700, "الفصل", "الثالث"), visualStorage);

        Assert.Equal("الفصل الثالث", BidiText.Assemble(glyphs));
    }

    [Fact]
    public void NumbersInsideArabicTextStayLeftToRight()
    {
        var glyphs = Store(RtlLine(700, "الفصل", "12"), visualStorage: true);

        Assert.Equal("الفصل 12", BidiText.Assemble(glyphs));
    }

    [Fact]
    public void ArabicIndicDigitsAreNotReversedEither()
    {
        var glyphs = Store(RtlLine(700, "سؤال", "١٢"), visualStorage: true);

        Assert.Equal("سؤال ١٢", BidiText.Assemble(glyphs));
    }

    [Fact]
    public void PresentationFormsAreFoldedBackToOrdinaryLetters()
    {
        // ﺍﻟﻔﺼﻞ is "الفصل" in presentation forms, as visual-order PDFs often store it.
        var glyphs = Store(RtlLine(700, "ﺍﻟﻔﺼﻞ"), visualStorage: true);

        Assert.Equal("الفصل", BidiText.Assemble(glyphs));
    }

    [Fact]
    public void LinesComeOutTopToBottom_AndOptionsKeepTheirMarker()
    {
        var glyphs = RtlLine(700, "الفصل", "الأول")
            .Concat(RtlLine(680, "أ)", "فولت"))
            .ToList();

        Assert.Equal("الفصل الأول\nأ) فولت", BidiText.Assemble(Store(glyphs, visualStorage: true)));
    }

    [Fact]
    public void ALatinLineStaysLeftToRight()
    {
        var glyphs = LtrLine(700, "Chapter", "3");

        Assert.Equal("Chapter 3", BidiText.Assemble(glyphs));
    }

    [Fact]
    public void TheRebuiltTextIsWhatTheHeadingAndQuestionRulesNeed()
    {
        var page = BidiText.Assemble(Store(
            RtlLine(700, "الفصل", "الثالث")
                .Concat(RtlLine(680, "١.", "ما", "وحدة", "المقاومة؟"))
                .Concat(RtlLine(660, "أ)", "فولت"))
                .Concat(RtlLine(640, "ب)", "أوم"))
                .ToList(),
            visualStorage: true));

        Assert.Single(ChapterSplitter.FindHeadings([page]));

        var question = Assert.Single(QuestionExtractor.Extract([(1, page)]));
        Assert.Equal(["فولت", "أوم"], question.Options);
    }

    [Fact]
    public void TextWithoutArabicIsLeftAlone() =>
        Assert.False(BidiText.HasArabic("Chapter 3: Ohm's law"));

    // ------------------------------------------------------------------ layout helpers

    /// <summary>Words drawn right to left from x = 500; Arabic letters right to left, other runs left to right.</summary>
    private static List<PdfGlyph> RtlLine(double y, params string[] words)
    {
        var glyphs = new List<PdfGlyph>();
        var right = 500.0;

        foreach (var word in words)
        {
            var width = word.Length * Width;
            var left = right - width;
            var arabic = word.Any(c => c is >= 'ء' and <= 'ي' or >= 'ﭐ' and <= '﻿');

            for (var i = 0; i < word.Length; i++)
            {
                // Arabic: first letter at the right edge. Digits/Latin: first character at the left edge.
                var x = arabic ? right - (i + 1) * Width : left + i * Width;
                glyphs.Add(new PdfGlyph(word[i].ToString(), x, y, Width, 10));
            }

            right = left - Width; // one space
        }

        return glyphs;
    }

    private static List<PdfGlyph> LtrLine(double y, params string[] words)
    {
        var glyphs = new List<PdfGlyph>();
        var x = 40.0;

        foreach (var word in words)
        {
            foreach (var c in word)
            {
                glyphs.Add(new PdfGlyph(c.ToString(), x, y, Width, 10));
                x += Width;
            }

            x += Width;
        }

        return glyphs;
    }

    /// <summary>Visual storage: left to right on the page. Logical storage: the order the text was typed (right to left here).</summary>
    private static List<PdfGlyph> Store(List<PdfGlyph> glyphs, bool visualStorage) =>
        visualStorage
            ? glyphs.OrderByDescending(g => g.Y).ThenBy(g => g.X).ToList()
            : glyphs.OrderByDescending(g => g.Y).ThenByDescending(g => g.X).ToList();
}
