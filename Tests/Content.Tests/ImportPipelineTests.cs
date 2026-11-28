using System.IO.Compression;
using ContentBL.Import;
using ContentDA.Entities;
using UglyToad.PdfPig;
using Volt.TestSupport;

namespace Content.Tests;

/// <summary>
/// The deterministic parts of the import (spec 5.2): where a file goes, how a book is cut
/// into chapters and lessons, which printed questions are found and answered from the key,
/// what an upload must look like to be accepted, and how chapters are matched by number.
/// No database: these are the rules, tested on their own.
/// </summary>
public class ImportPipelineTests
{
    // ================================================================== path → placement

    [Fact]
    public void Path_names_the_structure_subject_type_and_reference()
    {
        var p = ImportPathParser.Parse(
            "Cairo University/Engineering/Third/Electrical/Circuits 1/Books/Circuit Analysis (2026, Dr Ahmed Samy)/book.pdf");

        Assert.Equal(["Cairo University", "Engineering", "Third", "Electrical"], p.StructureLevels);
        Assert.Equal("Circuits 1", p.SubjectTitle);
        Assert.Equal(ReferenceSourceTypes.Book, p.SourceType);
        Assert.Equal("Circuit Analysis", p.ReferenceTitle);
        Assert.Equal((short)2026, p.AcademicYear);
        Assert.Equal("Ahmed Samy", p.InstructorName);
        Assert.Equal(InstructorRoles.Doctor, p.InstructorRole);
    }

    [Fact]
    public void Reference_folder_with_only_year_and_TA_falls_back_to_the_file_name()
    {
        var p = ImportPathParser.Parse("Circuits 1/Slides/2027 - م. سارة علي/lecture1.pdf");

        Assert.Equal("Circuits 1", p.SubjectTitle);
        Assert.Equal(ReferenceSourceTypes.Slides, p.SourceType);
        Assert.Equal((short)2027, p.AcademicYear);
        Assert.Equal("سارة علي", p.InstructorName);
        Assert.Equal(InstructorRoles.TeachingAssistant, p.InstructorRole);
        Assert.Equal("lecture1", p.ReferenceTitle);
    }

    [Fact]
    public void Arabic_type_folder_and_doctor_are_read()
    {
        var p = ImportPathParser.Parse("دوائر 1/كتب/الكتاب 2026 د. أحمد/ch.pdf");

        Assert.Equal("دوائر 1", p.SubjectTitle);
        Assert.Equal(ReferenceSourceTypes.Book, p.SourceType);
        Assert.Equal("الكتاب", p.ReferenceTitle);
        Assert.Equal("أحمد", p.InstructorName);
        Assert.Equal(InstructorRoles.Doctor, p.InstructorRole);
    }

    [Fact]
    public void Without_a_type_folder_the_last_folder_is_the_subject_and_the_type_is_left_to_the_admin()
    {
        var p = ImportPathParser.Parse("Circuits 1/book.pdf");

        Assert.Equal("Circuits 1", p.SubjectTitle);
        Assert.Null(p.SourceType);
        Assert.Equal("book", p.ReferenceTitle);
        Assert.Empty(p.StructureLevels);
    }

    // ================================================================== chapters

    [Fact]
    public void Bookmarks_split_chapters_and_front_matter_belongs_to_none()
    {
        var pages = Enumerable.Range(1, 10).Select(i => $"page {i}").ToList();

        var split = ChapterSplitter.Split(pages, [("Chapter 1 Basics", 3), ("Chapter 2 Laws", 6)], chapterCount: null);

        Assert.Equal(ChapterSplitMethods.Bookmarks, split.Method);
        Assert.Equal([(3, 5), (6, 10)], split.Chapters.Select(c => (c.StartPage, c.EndPage)));
        Assert.Equal("Chapter 1 Basics", split.Chapters[0].Title);
    }

    [Fact]
    public void Headings_at_the_top_of_a_page_split_chapters_but_a_mid_page_mention_does_not()
    {
        var pages = new List<string>
        {
            "Contents",
            "Chapter 1 Basics\nCharge and current",
            "more text",
            "line 1\nline 2\nline 3\nline 4\nline 5\nline 6\nas we will see in Chapter 3 later",
            "Chapter 2 Laws\nOhm",
            "more"
        };

        var split = ChapterSplitter.Split(pages, [], chapterCount: null);

        Assert.Equal(ChapterSplitMethods.Headings, split.Method);
        Assert.Equal([(2, 4), (5, 6)], split.Chapters.Select(c => (c.StartPage, c.EndPage)));
    }

    [Fact]
    public void The_admins_chapter_count_wins_over_size()
    {
        var pages = Enumerable.Range(1, 9).Select(i => $"page {i}").ToList();

        var split = ChapterSplitter.Split(pages, [], chapterCount: 3);

        Assert.Equal(ChapterSplitMethods.Manual, split.Method);
        Assert.Equal([(1, 3), (4, 6), (7, 9)], split.Chapters.Select(c => (c.StartPage, c.EndPage)));
    }

    [Fact]
    public void Nothing_else_splits_by_size()
    {
        var pages = Enumerable.Range(1, 45).Select(i => $"page {i}").ToList();

        var split = ChapterSplitter.Split(pages, [], chapterCount: null, pagesPerChapter: 20);

        Assert.Equal(ChapterSplitMethods.Size, split.Method);
        Assert.Equal(3, split.Chapters.Count);
        Assert.Equal(45, split.Chapters[^1].EndPage);
    }

    // ================================================================== lessons

    [Fact]
    public void Sub_headings_make_lessons_and_the_pages_before_them_an_introduction()
    {
        var pages = new List<(int, string)>
        {
            (9, "Chapter 3 intro"),
            (10, "3.1 Ohm's law\ntext"),
            (11, "text"),
            (12, "3.2 Power\ntext"),
            (13, "text"),
            (14, "text")
        };

        var lessons = LessonSplitter.Split("Chapter 3", pages, pagesPerLesson: 4);

        Assert.Equal(
            [("Chapter 3 — introduction", 9, 9), ("3.1 Ohm's law", 10, 11), ("3.2 Power", 12, 14)],
            lessons.Select(l => (l.Title, l.StartPage, l.EndPage)));
    }

    [Fact]
    public void Without_sub_headings_lessons_are_cut_by_size()
    {
        var pages = Enumerable.Range(1, 10).Select(i => (i, "plain text")).ToList();

        var lessons = LessonSplitter.Split("Chapter 1", pages, pagesPerLesson: 4);

        Assert.Equal([(1, 4), (5, 8), (9, 10)], lessons.Select(l => (l.StartPage, l.EndPage)));
        Assert.Equal("Chapter 1 — part 2", lessons[1].Title);
    }

    // ================================================================== questions

    [Fact]
    public void Questions_are_found_with_their_options_and_answered_from_the_key()
    {
        var pages = new List<(int, string)>
        {
            (1, """
                1. Introduction
                2. What is the unit of resistance?
                a) Volt
                b) Ohm
                c) Ampere
                3. Current flows from negative to positive (T/F)
                ٤. ما وحدة الجهد؟
                أ) فولت
                ب) أوم
                5. Which law relates V and I?
                a) Ohm's law
                b) Kirchhoff's law
                """),
            (2, """
                Answers
                2. b   3. False
                ٤- أ
                """)
        };

        var questions = QuestionExtractor.Extract(pages);

        // "1. Introduction" has no options: a numbered list item, not a question.
        Assert.Equal(["2", "3", "4", "5"], questions.Select(q => q.Number));

        var mcq = questions[0];
        Assert.Equal("MultipleChoice", mcq.Kind);
        Assert.Equal(["Volt", "Ohm", "Ampere"], mcq.Options);
        Assert.Equal(1, mcq.CorrectIndex);
        Assert.Equal(1, mcq.Page);

        var tf = questions[1];
        Assert.Equal("TrueFalse", tf.Kind);
        Assert.Equal(["True", "False"], tf.Options);
        Assert.Equal(1, tf.CorrectIndex);
        Assert.DoesNotContain("T/F", tf.Text);

        var arabic = questions[2];
        Assert.Equal(["فولت", "أوم"], arabic.Options);
        Assert.Equal(0, arabic.CorrectIndex);

        // Not in the key: no answer until the admin sets one next to the page.
        Assert.Null(questions[3].CorrectIndex);
    }

    // ================================================================== upload safety

    [Fact]
    public void File_type_comes_from_the_content_never_the_name()
    {
        Assert.Equal(UploadInspector.PdfType, UploadInspector.Sniff("%PDF-1.7\n"u8));
        Assert.Equal(UploadInspector.ZipType, UploadInspector.Sniff([0x50, 0x4B, 0x03, 0x04, 0x14]));
        Assert.Null(UploadInspector.Sniff("MZ\x90\0"u8));
        Assert.Null(UploadInspector.Sniff("%PD"u8));
    }

    [Theory]
    [InlineData("../etc/passwd", null)]
    [InlineData("a/../../b.pdf", null)]
    [InlineData("/abs/b.pdf", null)]
    [InlineData("C:\\windows\\b.pdf", null)]
    [InlineData("a/./b//c.pdf", "a/b/c.pdf")]
    [InlineData("Circuits 1\\Books\\b.pdf", "Circuits 1/Books/b.pdf")]
    public void Paths_that_leave_the_upload_are_refused(string path, string? expected) =>
        Assert.Equal(expected, UploadInspector.SafeRelativePath(path));

    [Fact]
    public void A_zip_slip_entry_rejects_the_whole_zip()
    {
        using var zip = Open(TestPdf.Zip(("ok.pdf", "%PDF-1.4"u8.ToArray()), ("../evil.pdf", "%PDF-1.4"u8.ToArray())));

        Assert.Throws<InvalidDataException>(() => UploadInspector.InspectZip(zip, new ImportSettings()));
    }

    [Fact]
    public void A_decompression_bomb_is_refused_before_anything_is_extracted()
    {
        using var zip = Open(TestPdf.Zip(("zeros.pdf", new byte[8 * 1024 * 1024])));

        var error = Assert.Throws<InvalidDataException>(() => UploadInspector.InspectZip(zip, new ImportSettings()));
        Assert.Contains("ضغط", error.Message);
    }

    [Fact]
    public void Too_many_files_or_too_many_bytes_is_refused()
    {
        using var many = Open(TestPdf.Zip(("a.pdf", [1]), ("b.pdf", [2]), ("c.pdf", [3])));
        Assert.Throws<InvalidDataException>(() => UploadInspector.InspectZip(many, new ImportSettings { MaxFiles = 2 }));

        var random = new byte[2 * 1024 * 1024];
        new Random(7).NextBytes(random);
        using var big = Open(TestPdf.Zip(("big.pdf", random)));
        Assert.Throws<InvalidDataException>(() => UploadInspector.InspectZip(big, new ImportSettings { MaxUncompressedMegabytes = 1 }));
    }

    // ================================================================== chapter matching

    [Theory]
    [InlineData("Chapter 3: Basic Laws", 3)]
    [InlineData("CHAPTER IV", 4)]
    [InlineData("Ch. 4 Thevenin", 4)]
    [InlineData("Unit 2", 2)]
    [InlineData("الفصل الثالث", 3)]
    [InlineData("الباب الأول: مقدمة", 1)]
    [InlineData("3. Basic laws", 3)]
    [InlineData("I-V characteristics", null)]
    [InlineData("3.5 Superposition", null)]
    [InlineData("2026 edition", null)]
    [InlineData("Chapterhouse", null)]
    public void Chapter_numbers_are_read_only_where_they_are_chapter_numbers(string title, int? expected) =>
        Assert.Equal(expected, ImportMatcher.NumberOf(title));

    [Fact]
    public void Names_match_loosely()
    {
        Assert.Equal(ImportMatcher.Norm("circuit analysis"), ImportMatcher.Norm("  Circuit-Analysis "));
        Assert.Equal(ImportMatcher.Norm("الدوائر الكهربائية"), ImportMatcher.Norm("الدوائر الكهربائيه"));
        Assert.Equal(ImportMatcher.Norm("أساسيات"), ImportMatcher.Norm("اساسيات"));
    }

    // ================================================================== reading a real PDF

    [Fact]
    public void A_pdf_is_read_page_by_page_with_bookmarks_words_and_scanned_pages()
    {
        var bytes = TestPdf.Build(
            [
                ["Contents"],
                ["Chapter 1 Basics", "Charge and current."],
                [],
                ["Chapter 2 Laws", "Ohm's law."]
            ],
            bookmarks: [("Chapter 1 Basics", 2), ("Chapter 2 Laws", 4)],
            imagePages: new HashSet<int> { 3 });

        var path = Path.Combine(Path.GetTempPath(), $"volt-test-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);

        try
        {
            var read = PdfReader.Read(path, maxPages: 100, scannedCharThreshold: 25);

            Assert.Equal(4, read.PageCount);
            Assert.Contains("Chapter 1 Basics", read.Pages[1].Text);
            Assert.False(read.Pages[1].IsScanned);

            // An image and no text: flagged for OCR, never silently empty.
            Assert.True(read.Pages[2].IsScanned);

            Assert.Equal([("Chapter 1 Basics", 2), ("Chapter 2 Laws", 4)], read.Bookmarks);

            var words = PdfReader.Words(path, 2);
            var chapter = Assert.Single(words.Words, w => w.Text == "Chapter");
            Assert.InRange(chapter.Y, 0, 120); // near the TOP of the page: the y axis was flipped

            using var document = PdfDocument.Open(path);
            var png = Assert.Single(PdfReader.Images(document, 3));
            Assert.Equal("image/png", ContentBL.Services.MediaStorage.SniffImageType(png));

            Assert.Throws<InvalidDataException>(() => PdfReader.Read(path, maxPages: 3, scannedCharThreshold: 25));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static ZipArchive Open(byte[] bytes) => new(new MemoryStream(bytes), ZipArchiveMode.Read);
}
