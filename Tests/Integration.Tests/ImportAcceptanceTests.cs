using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AssessmentDA.Context;
using ContentBL.Import;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Users;
using Volt.TestSupport;

namespace Integration.Tests;

/// <summary>
/// Spec phase 2 end to end, through HTTP against the migrated database: a University
/// admin uploads a ZIP of a subject's book and slides → the server reads it → the preview
/// places, splits and finds questions → the admin edits → approval creates DRAFT content
/// only, which no student can see → a second upload adds to what exists instead of
/// duplicating it. And the upload's safety rules.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ImportAcceptanceTests : IDisposable
{
    private readonly VoltApp? _app;

    public ImportAcceptanceTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString);
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    // ======================================================================= fixture

    private sealed record Campus(int UniversityId, int FacultyId, int YearId, ApiClient Admin);

    private async Task<Campus> BuildCampusAsync(ApiClient platform, string suffix)
    {
        var code = $"imp-{suffix}-{Guid.NewGuid():N}"[..30];
        var university = await platform.CreateAsync("/api/admin/academics/universities", new { code, name = $"Import U {suffix}" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "Second", hasDepartments = false });

        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@import.test");
        var email = (await candidate.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/academics/universities/{university}/admins", new { email });

        return new Campus(university, faculty, year, App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin));
    }

    private static byte[] Book() => TestPdf.Build(
        [
            ["Contents"],
            ["Chapter 1 Basics", "1.1 Charge", "Charge is measured in coulombs."],
            ["1.2 Current", "Current is the flow of charge."],
            [
                "Exercises",
                "1. What is the unit of resistance?", "a) Volt", "b) Ohm", "c) Ampere",
                "2. Current flows from negative to positive (T/F)",
                "3. Which law relates V and I?", "a) Ohm's law", "b) Kirchhoff's law"
            ],
            ["Chapter 2 Laws", "2.1 Ohm's law", "V equals I times R."],
            ["2.2 Power", "P equals V times I."],
            ["Answers", "1. b", "2. False"]
        ],
        bookmarks: [("Chapter 1 Basics", 2), ("Chapter 2 Laws", 5)],
        imagePages: new HashSet<int> { 3 });

    private static byte[] Slides() => TestPdf.Build(
    [
        ["Chapter 1 Basics", "Slide about charge."],
        ["Chapter 2 Laws", "Slide about Ohm."]
    ]);

    private static async Task<(HttpStatusCode Status, JsonElement Data)> UploadAsync(
        ApiClient client, IEnumerable<(string Name, byte[] Bytes)> files, Dictionary<string, string> fields)
    {
        using var form = new MultipartFormDataContent();

        foreach (var (name, bytes) in files)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "files", name);
        }

        foreach (var (key, value) in fields)
            form.Add(new StringContent(value), key);

        using var response = await client.Http.PostAsync("/api/admin/imports", form);
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement.Clone();

        return (response.StatusCode, root.TryGetProperty("data", out var data) ? data : root);
    }

    private async Task ProcessQueuedAsync()
    {
        using var scope = App.Services.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<ImportProcessor>();

        while (await processor.ProcessNextAsync(CancellationToken.None))
        {
        }
    }

    private static JsonElement FileNamed(JsonElement import, string suffix) =>
        import.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("relativePath").GetString()!.EndsWith(suffix));

    // ======================================================================= the flow

    [SqlFact]
    public async Task AZipBecomesAnEditablePreviewThenDraftContentThatNoStudentSees()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await BuildCampusAsync(platform, "a");
        var elsewhere = await BuildCampusAsync(platform, "b");
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);

        var zip = TestPdf.Zip(
            ("Circuits 1/Books/Circuit Analysis (2026, Dr Ahmed Samy)/book.pdf", Book()),
            ("Circuits 1/Slides/Lectures (2026, Eng Sara Ali)/slides.pdf", Slides()),
            ("Circuits 1/notes.txt", "just notes"u8.ToArray()));

        var fields = new Dictionary<string, string>
        {
            ["acknowledgeRights"] = "true",
            ["universityId"] = campus.UniversityId.ToString(),
            ["facultyId"] = campus.FacultyId.ToString(),
            ["studyYearId"] = campus.YearId.ToString(),
            ["lessonPages"] = "3"
        };

        // ---- upload: accepted at once, queued
        var (status, queued) = await UploadAsync(campus.Admin, [("circuits.zip", zip)], fields);
        Assert.True(status == HttpStatusCode.OK, queued.ToString());
        Assert.Equal("Queued", queued.GetProperty("status").GetString());
        Assert.Equal("zip", queued.GetProperty("sourceKind").GetString());
        var id = queued.GetProperty("id").GetInt32();

        // Another university's admin, and students, never see it.
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.Admin.GetAsync($"/api/admin/imports/{id}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/admin/imports/{id}")).Status);

        // ---- processing
        await ProcessQueuedAsync();

        var (_, preview) = await campus.Admin.GetAsync($"/api/admin/imports/{id}");
        Assert.Equal("ReadyForReview", preview.GetProperty("status").GetString());

        var notes = FileNamed(preview, "notes.txt");
        Assert.Equal("Skipped", notes.GetProperty("status").GetString());

        var book = FileNamed(preview, "book.pdf");
        var bookId = book.GetProperty("id").GetInt32();
        Assert.Equal("Extracted", book.GetProperty("status").GetString());
        Assert.Equal("Circuits 1", book.GetProperty("subjectTitle").GetString());
        Assert.Equal("book", book.GetProperty("sourceType").GetString());
        Assert.Equal("Circuit Analysis", book.GetProperty("referenceTitle").GetString());
        Assert.Equal(2026, book.GetProperty("academicYear").GetInt32());
        Assert.Equal("Ahmed Samy", book.GetProperty("instructorName").GetString());
        Assert.Equal("Create", book.GetProperty("subjectAction").GetString());
        Assert.Equal("Bookmarks", book.GetProperty("chapterSplitMethod").GetString());
        Assert.Equal(1, book.GetProperty("unassignedPages").GetInt32());
        Assert.Equal(3, book.GetProperty("questionCount").GetInt32());
        Assert.Equal(1, book.GetProperty("questionsWithoutAnswer").GetInt32());
        Assert.Equal(1, book.GetProperty("scannedPageCount").GetInt32() + 1); // page 3 has text AND a picture: not scanned

        var chapters = book.GetProperty("chapters").EnumerateArray().ToList();
        Assert.Equal([(2, 4), (5, 7)], chapters.Select(c => (c.GetProperty("startPage").GetInt32(), c.GetProperty("endPage").GetInt32())));
        Assert.Equal(["1.1 Charge", "1.2 Current"],
            chapters[0].GetProperty("lessons").EnumerateArray().Select(l => l.GetProperty("title").GetString()));

        var slides = FileNamed(preview, "slides.pdf");
        Assert.Equal("slides", slides.GetProperty("sourceType").GetString());
        Assert.Equal("TA", slides.GetProperty("instructorRole").GetString());
        Assert.Equal("Headings", slides.GetProperty("chapterSplitMethod").GetString());

        // ---- split-screen material: page text with word boxes, and the original PDF (admins only)
        var (_, page) = await campus.Admin.GetAsync($"/api/admin/imports/{id}/files/{bookId}/pages/2");
        Assert.Contains("Chapter 1 Basics", page.GetProperty("text").GetString());
        Assert.NotEmpty(page.GetProperty("words").EnumerateArray());

        using (var original = await campus.Admin.Http.GetAsync($"/api/admin/imports/{id}/files/{bookId}/original"))
        {
            Assert.Equal(HttpStatusCode.OK, original.StatusCode);
            Assert.Equal("application/pdf", original.Content.Headers.ContentType?.MediaType);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.Admin.GetAsync($"/api/admin/imports/{id}/files/{bookId}/original")).Status);

        // ---- edits: split a chapter and merge it back; answer a question next to its page
        var chapter2 = chapters[1].GetProperty("id").GetInt32();
        var (splitStatus, afterSplit) = await campus.Admin.PostAsync($"/api/admin/imports/{id}/chapters/{chapter2}/split", new { atPage = 6, newTitle = "Power" });
        Assert.True(splitStatus == HttpStatusCode.OK, afterSplit.ToString());
        var split = FileNamed(afterSplit, "book.pdf").GetProperty("chapters").EnumerateArray().ToList();
        Assert.Equal(3, split.Count);

        await campus.Admin.OkAsync(HttpMethod.Post, $"/api/admin/imports/{id}/chapters/merge",
            new { chapterIds = new[] { split[1].GetProperty("id").GetInt32(), split[2].GetProperty("id").GetInt32() } });

        var (_, questions) = await campus.Admin.GetAsync($"/api/admin/imports/{id}/questions?fileId={bookId}");
        // The API leaves null properties out.
        var unanswered = questions.EnumerateArray().Single(q => !q.TryGetProperty("correctIndex", out var c) || c.ValueKind == JsonValueKind.Null);
        var (patched, answered) = await campus.Admin.PatchAsync($"/api/admin/imports/{id}/questions/{unanswered.GetProperty("id").GetInt32()}", new { correctIndex = 0 });
        Assert.True(patched == HttpStatusCode.OK, answered.ToString());
        Assert.Equal("Admin", answered.GetProperty("answerSource").GetString());

        // ---- approve: everything a Draft
        var (approved, result) = await campus.Admin.PostAsync($"/api/admin/imports/{id}/approve");
        Assert.True(approved == HttpStatusCode.OK, result.ToString());
        Assert.Single(result.GetProperty("subjectsCreated").EnumerateArray());   // both files, one subject
        Assert.Equal(2, result.GetProperty("referencesCreated").GetArrayLength());
        Assert.Equal(2, result.GetProperty("chaptersCreated").GetInt32());       // the book's chapters…
        Assert.Equal(2, result.GetProperty("chaptersAddedTo").GetInt32());       // …which the slides joined
        Assert.Equal(6, result.GetProperty("lessonsCreated").GetInt32());
        Assert.Equal(1, result.GetProperty("imagesExtracted").GetInt32());
        Assert.True(result.GetProperty("questionsCreated").GetInt32() == 3, result.ToString());

        var subjectId = result.GetProperty("subjectsCreated")[0].GetInt32();

        // Once only, and frozen afterwards.
        Assert.Equal(HttpStatusCode.Conflict, (await campus.Admin.PostAsync($"/api/admin/imports/{id}/approve")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await campus.Admin.PostAsync($"/api/admin/imports/{id}/cancel")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await campus.Admin.DeleteAsync($"/api/admin/imports/{id}/chapters/{chapter2}")).Status);

        using (var scope = App.Services.CreateScope())
        {
            var content = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            var assessment = scope.ServiceProvider.GetRequiredService<AssessmentDbContext>();

            var subject = await content.Tracks.SingleAsync(t => t.Id == subjectId);
            Assert.Equal(ContentStatuses.Draft, subject.Status);
            Assert.Equal(campus.UniversityId, subject.UniversityId);

            var references = await content.SubjectReferences.Where(s => s.TrackId == subjectId).Select(s => s.Reference).ToListAsync();
            Assert.All(references, r => Assert.Equal(ContentStatuses.Draft, r.Status));

            var lessons = await content.Lessons.Include(l => l.LessonContents).Where(l => l.Level.TrackId == subjectId).ToListAsync();
            Assert.Equal(6, lessons.Count);
            Assert.All(lessons, l => Assert.Equal((LessonStates.Draft, false), (l.Status, l.IsPublished)));
            Assert.All(lessons, l => Assert.NotNull(l.SourceFileId));
            Assert.All(lessons.SelectMany(l => l.LessonContents), c => Assert.NotNull(c.SourcePage));

            var lessonIds = lessons.Select(l => l.Id).ToList();
            var quiz = await assessment.Quizzes.Include(q => q.Questions).ThenInclude(q => q.QuestionOptions)
                .SingleAsync(q => q.LessonId != null && lessonIds.Contains(q.LessonId.Value));
            Assert.False(quiz.IsActive);
            Assert.All(quiz.Questions, q => Assert.False(q.IsActive));
            Assert.All(quiz.Questions, q => Assert.Single(q.QuestionOptions, o => o.IsCorrect));

            // ---- no student sees any of it
            var withPicture = lessons.Single(l => l.LessonContents.Any(c => c.MediaUrl != null));
            Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/api/content/lessons/{withPicture.Id}")).Status);

            var (_, subjects) = await student.GetAsync($"/api/academics/years/{campus.YearId}/subjects");
            Assert.DoesNotContain(subjectId,
                subjects.ValueKind == JsonValueKind.Array ? subjects.EnumerateArray().Select(s => s.GetProperty("id").GetInt32()) : []);

            // ---- the split-screen for an approved lesson
            var (_, source) = await campus.Admin.GetAsync($"/api/content/lessons/{withPicture.Id}/source");
            Assert.Equal(bookId, source.GetProperty("fileId").GetInt32());
            Assert.Equal(id, source.GetProperty("importId").GetInt32());
            Assert.Contains(source.GetProperty("blocks").EnumerateArray(), b => b.GetProperty("contentType").GetString() == "Image");
            Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.Admin.GetAsync($"/api/content/lessons/{withPicture.Id}/source")).Status);

            // The extracted picture is a protected lesson image like any other.
            var url = withPicture.LessonContents.First(c => c.MediaUrl != null).MediaUrl!;
            using var picture = await campus.Admin.Http.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
            Assert.Equal("image/png", picture.Content.Headers.ContentType?.MediaType);
        }

        // ---- a second upload ADDS to the subject: the 2027 edition is a new reference, its chapters the same chapters
        var (secondStatus, second) = await UploadAsync(campus.Admin, [("book-2027.pdf", Book())], new Dictionary<string, string>
        {
            ["acknowledgeRights"] = "true",
            ["universityId"] = campus.UniversityId.ToString(),
            ["facultyId"] = campus.FacultyId.ToString(),
            ["studyYearId"] = campus.YearId.ToString(),
            ["subjectTitle"] = "Circuits 1",
            ["sourceType"] = "book",
            ["referenceTitle"] = "Circuit Analysis",
            ["academicYear"] = "2027"
        });
        Assert.True(secondStatus == HttpStatusCode.OK, second.ToString());
        Assert.Equal("pdf", second.GetProperty("sourceKind").GetString());

        await ProcessQueuedAsync();

        var secondId = second.GetProperty("id").GetInt32();
        var (_, again) = await campus.Admin.GetAsync($"/api/admin/imports/{secondId}");
        var edition = FileNamed(again, "book-2027.pdf");
        Assert.Equal("AddTo", edition.GetProperty("subjectAction").GetString());
        Assert.Equal(subjectId, edition.GetProperty("matchedSubjectId").GetInt32());
        Assert.Equal("Create", edition.GetProperty("referenceAction").GetString());
        Assert.All(edition.GetProperty("chapters").EnumerateArray(), c => Assert.Equal("AddTo", c.GetProperty("action").GetString()));

        // Cancelled instead: its originals go with it.
        await campus.Admin.OkAsync(HttpMethod.Post, $"/api/admin/imports/{secondId}/cancel");
        Assert.Equal(HttpStatusCode.NotFound,
            (await campus.Admin.GetAsync($"/api/admin/imports/{secondId}/files/{edition.GetProperty("id").GetInt32()}/original")).Status);
    }

    [SqlFact]
    public async Task CancellingAnImportWhileItIsBeingReadWins()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await BuildCampusAsync(platform, "e");

        var (_, queued) = await UploadAsync(campus.Admin, [("a.pdf", Slides())], new Dictionary<string, string>
        {
            ["acknowledgeRights"] = "true",
            ["universityId"] = campus.UniversityId.ToString(),
            ["studyYearId"] = campus.YearId.ToString(),
            ["subjectTitle"] = "Logic 1"
        });
        var id = queued.GetProperty("id").GetInt32();

        // As if a worker had just claimed it.
        using (var scope = App.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ContentDbContext>().ImportJobs
                .Where(j => j.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ImportJobStatuses.Processing).SetProperty(j => j.ProcessingStartedAt, DateTime.UtcNow));

        await campus.Admin.OkAsync(HttpMethod.Post, $"/api/admin/imports/{id}/cancel");

        using (var scope = App.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ImportProcessor>().ProcessAsync(id, CancellationToken.None);

        var (_, after) = await campus.Admin.GetAsync($"/api/admin/imports/{id}");
        Assert.Equal("Cancelled", after.GetProperty("status").GetString());
    }

    // ======================================================================= the upload's rules

    [SqlFact]
    public async Task UploadsAreRefusedWithoutRightsOutsideScopeOrWhenUnsafe()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await BuildCampusAsync(platform, "c");
        var elsewhere = await BuildCampusAsync(platform, "d");

        Dictionary<string, string> Fields(int universityId, bool rights = true) => new()
        {
            ["acknowledgeRights"] = rights ? "true" : "false",
            ["universityId"] = universityId.ToString(),
            ["studyYearId"] = campus.YearId.ToString()
        };

        var pdf = Slides();

        // The rights acknowledgement is required.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await UploadAsync(campus.Admin, [("a.pdf", pdf)], Fields(campus.UniversityId, rights: false))).Status);

        // Another university: as if it did not exist.
        Assert.Equal(HttpStatusCode.NotFound,
            (await UploadAsync(elsewhere.Admin, [("a.pdf", pdf)], Fields(campus.UniversityId))).Status);

        // The kids track is the Platform admin's.
        int kids;
        using (var scope = App.Services.CreateScope())
            kids = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Tracks
                .Where(t => t.UniversityId == null && t.LearnerType == LearnerTypes.Child).Select(t => t.Id).FirstAsync();

        var kidsFields = new Dictionary<string, string> { ["acknowledgeRights"] = "true", ["trackId"] = kids.ToString() };
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(campus.Admin, [("a.pdf", pdf)], kidsFields)).Status);
        var (kidsStatus, kidsImport) = await UploadAsync(platform, [("a.pdf", pdf)], kidsFields);
        Assert.True(kidsStatus == HttpStatusCode.OK, kidsImport.ToString());
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/imports/{kidsImport.GetProperty("id").GetInt32()}/cancel");

        // A file that only CLAIMS to be a PDF.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await UploadAsync(campus.Admin, [("evil.pdf", "MZ this is a program"u8.ToArray())], Fields(campus.UniversityId))).Status);

        // Zip slip: the whole upload is refused, and nothing is queued.
        var (_, before) = await campus.Admin.GetAsync("/api/admin/imports");
        var slip = TestPdf.Zip(("ok/a.pdf", pdf), ("../../escape.pdf", pdf));
        var (slipStatus, slipBody) = await UploadAsync(campus.Admin, [("x.zip", slip)], Fields(campus.UniversityId));
        Assert.Equal(HttpStatusCode.BadRequest, slipStatus);
        Assert.Contains("آمن", slipBody.ToString());
        var (_, after) = await campus.Admin.GetAsync("/api/admin/imports");
        Assert.Equal(before.GetArrayLength(), after.GetArrayLength());
    }
}
