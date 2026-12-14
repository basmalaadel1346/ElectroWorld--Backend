using System.Net;
using System.Text.Json;
using Shared.Users;

namespace Integration.Tests;

/// <summary>
/// The acceptance test the spec requires before any import or generation work starts:
///
///   1. a student does not see a draft;
///   2. a University admin does not go outside their university;
///   3. student progress is not lost.
///
/// Every assertion goes through the real HTTP pipeline — routing, JWT, roles,
/// controllers — against a database built from the repository's own migrations.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class Phase1AcceptanceTests : IDisposable
{
    private readonly TestDatabase _db;
    private readonly VoltApp? _app;

    public Phase1AcceptanceTests(TestDatabase db)
    {
        _db = db;

        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString);
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    // ======================================================================= fixture data

    /// <summary>
    /// One university with: a faculty, a First year (no departments), a published subject,
    /// two published references, and a chapter holding a published lesson from each
    /// reference plus a DRAFT lesson from the first; and a second chapter holding only a
    /// draft lesson.
    /// </summary>
    private sealed record University(
        int Id, int FacultyId, int YearId, int SubjectId, int BookId, int SlidesId,
        int Chapter1, int Chapter2, int BookLesson, int DraftLesson, int SlidesLesson, int OnlyDraftLesson);

    private async Task<University> BuildUniversityAsync(ApiClient platform, string suffix)
    {
        var code = $"u-{suffix}-{Guid.NewGuid():N}"[..30];

        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code, name = $"University {suffix}" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties",
            new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years",
            new { kind = "First", hasDepartments = false });
        var subject = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects",
            new { title = "Electric Circuits 1" });
        var book = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "book", title = "Circuit Analysis", academicYear = 2026, instructorName = "Dr A", instructorRole = "Doctor" });
        var slides = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "slides", title = "Lecture slides", academicYear = 2026, instructorName = "Eng B", instructorRole = "TA" });

        var chapter1 = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = subject });
        var chapter2 = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 2", trackId = subject });

        var bookLesson = await platform.CreateAsync("/api/content/lessons",
            new { levelId = chapter1, title = "Ohm's law", referenceId = book });
        var draftLesson = await platform.CreateAsync("/api/content/lessons",
            new { levelId = chapter1, title = "Unpublished draft", referenceId = book });
        var slidesLesson = await platform.CreateAsync("/api/content/lessons",
            new { levelId = chapter1, title = "Ohm's law (slides)", referenceId = slides });
        var onlyDraft = await platform.CreateAsync("/api/content/lessons",
            new { levelId = chapter2, title = "Draft only", referenceId = book });

        foreach (var lesson in new[] { bookLesson, slidesLesson })
            await platform.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{lesson}/publish", new { isPublished = true });

        foreach (var reference in new[] { book, slides })
            await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/references/{reference}/status", new { status = "Published" });

        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{subject}/status", new { status = "Published" });

        return new University(university, faculty, year, subject, book, slides,
            chapter1, chapter2, bookLesson, draftLesson, slidesLesson, onlyDraft);
    }

    private static List<int> Ids(JsonElement array, string property = "id") =>
        array.EnumerateArray().Select(e => e.GetProperty(property).GetInt32()).ToList();

    // ======================================================================= 1. drafts

    [SqlFact]
    public async Task AStudentDoesNotSeeADraft_InAnyListAnyCountOrAnyWrite()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var u = await BuildUniversityAsync(platform, "drafts");
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);
        var parent = await App.SignInAsync(AppRoles.Parent);

        // Enrolled on the subject before anything is read: a lesson is visible only to the
        // learner enrolled on its track, so without this the student sees nothing and every
        // assertion below measures an empty list instead of the draft rule.
        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = u.Id, facultyId = u.FacultyId, studyYearId = u.YearId });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{u.SubjectId}", new { referenceId = u.BookId });

        // The level's lesson list: the published ones only.
        var (_, lessons) = await student.GetAsync($"/api/content/levels/{u.Chapter1}/lessons");
        Assert.Equal(new[] { u.BookLesson, u.SlidesLesson }.OrderBy(x => x), Ids(lessons).OrderBy(x => x));

        // Opening, reading progress, writing progress, asking access: all as if it did not exist.
        foreach (var who in new[] { student, parent })
            Assert.Equal(HttpStatusCode.NotFound, (await who.GetAsync($"/api/content/lessons/{u.DraftLesson}")).Status);

        Assert.Equal(HttpStatusCode.NotFound, (await student.PostAsync($"/api/content/lessons/{u.DraftLesson}/progress")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/api/content/lessons/{u.DraftLesson}/progress")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/api/content/lessons/{u.DraftLesson}/access")).Status);

        // Lesson locking: the draft neither appears in the level's access list nor locks anything.
        var (_, access) = await student.GetAsync($"/api/content/levels/{u.Chapter1}/access");
        Assert.DoesNotContain(u.DraftLesson, Ids(access, "lessonId"));
        Assert.All(access.EnumerateArray(), a => Assert.True(a.GetProperty("isUnlocked").GetBoolean()));

        // A chapter with nothing but drafts is not a chapter: not listed, not openable.
        var (_, levels) = await student.GetAsync("/api/content/levels");
        Assert.Contains(u.Chapter1, Ids(levels));
        Assert.DoesNotContain(u.Chapter2, Ids(levels));
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/api/content/levels/{u.Chapter2}")).Status);

        // The home feed.
        var (_, feed) = await student.GetAsync("/api/content/lessons/published");
        Assert.DoesNotContain(u.DraftLesson, Ids(feed, "lessonId"));

        // The chapter map and its counters.

        var (_, map) = await student.GetAsync($"/api/content/chapters?trackId={u.SubjectId}");
        var chapters = map.GetProperty("chapters");
        Assert.Equal(new[] { u.Chapter1 }, Ids(chapters, "levelId"));

        var bookPath = chapters[0].GetProperty("references").EnumerateArray()
            .Single(r => r.GetProperty("referenceId").GetInt32() == u.BookId);
        Assert.Equal(1, bookPath.GetProperty("lessonCount").GetInt32());   // the draft is not counted

        // The admin responsible sees it, with its state.
        var (status, adminView) = await platform.GetAsync($"/api/content/lessons/{u.DraftLesson}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Draft", adminView.GetProperty("status").GetString());
    }

    [SqlFact]
    public async Task ADraftSubjectAndASuspendedUniversityAreInvisibleToStudents()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var u = await BuildUniversityAsync(platform, "hidden");
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);

        var (_, subjects) = await student.GetAsync($"/api/academics/years/{u.YearId}/subjects");
        Assert.Contains(u.SubjectId, Ids(subjects));

        // Subject back to draft (nobody enrolled yet): gone, lessons included.
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{u.SubjectId}/status", new { status = "Draft" });

        (_, subjects) = await student.GetAsync($"/api/academics/years/{u.YearId}/subjects");
        Assert.DoesNotContain(u.SubjectId, Ids(subjects));
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/api/content/lessons/{u.BookLesson}")).Status);

        // Published again, then the whole university suspended: gone again.
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{u.SubjectId}/status", new { status = "Published" });

        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = u.Id, facultyId = u.FacultyId, studyYearId = u.YearId });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{u.SubjectId}", new { referenceId = u.BookId });

        Assert.Equal(HttpStatusCode.OK, (await student.GetAsync($"/api/content/lessons/{u.BookLesson}")).Status);

        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/universities/{u.Id}/status", new { status = "Suspended" });

        Assert.Equal(HttpStatusCode.NotFound, (await student.GetAsync($"/api/content/lessons/{u.BookLesson}")).Status);
        var (_, universities) = await student.GetAsync("/api/academics/universities");
        Assert.DoesNotContain(u.Id, Ids(universities));
    }

    // ======================================================================= 2. scope

    [SqlFact]
    public async Task AUniversityAdminDoesNotGoOutsideTheirUniversity_EvenKnowingTheIds()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var mine = await BuildUniversityAsync(platform, "mine");
        var other = await BuildUniversityAsync(platform, "other");

        // Appointed through the API, then signed in with the role the appointment gave.
        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@uni.test");
        var email = (await candidate.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/academics/universities/{mine.Id}/admins", new { email });
        var admin = App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin);

        // Their own university: full access.
        var (_, universities) = await admin.GetAsync("/api/admin/academics/universities");
        Assert.Equal(new[] { mine.Id }, Ids(universities));
        await admin.CreateAsync($"/api/admin/academics/universities/{mine.Id}/faculties", new { name = "Science" });
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/content/lessons/{mine.DraftLesson}")).Status);

        // Anything of the other university reads exactly like something that does not exist.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/academics/universities/{other.Id}/faculties")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/academics/universities/{other.Id}/faculties", new { name = "X" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/academics/faculties/{other.FacultyId}/years")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsync($"/api/admin/academics/subjects/{other.SubjectId}", new { title = "Hacked" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsync($"/api/admin/academics/references/{other.BookId}/status", new { status = "Archived" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/content/levels/admin?trackId={other.SubjectId}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/content/lessons/{other.DraftLesson}")).Status);

        // Writes into the other university's chapters and lessons fail.
        Assert.NotEqual(HttpStatusCode.OK, (await admin.PostAsync("/api/content/levels", new { title = "X", trackId = other.SubjectId })).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await admin.PostAsync("/api/content/lessons", new { levelId = other.Chapter1, title = "X" })).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await admin.PatchAsync($"/api/content/lessons/{other.DraftLesson}/publish", new { isPublished = true })).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/content/lessons/{other.DraftLesson}")).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await admin.PostAsync($"/api/content/lessons/{other.BookLesson}/contents",
            new { contentTypeId = 1, content = "x" })).Status);

        // Reading the other university's lessons gives only what any student sees.
        var (_, lessons) = await admin.GetAsync($"/api/content/levels/{other.Chapter1}/lessons");
        Assert.DoesNotContain(other.DraftLesson, Ids(lessons));

        // The kids track and the platform's own powers stay the Platform admin's.
        Assert.NotEqual(HttpStatusCode.OK, (await admin.PostAsync("/api/content/levels", new { title = "Kids world" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync("/api/admin/academics/universities", new { code = "evil-u", name = "X" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/tutoring/admin/status")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/admin/academics/universities/" + mine.Id + "/admins")).Status);
    }

    // ======================================================================= 3. progress

    [SqlFact]
    public async Task StudentProgressIsNeverLost_AcrossReferenceUniversityAndContentChanges()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var u = await BuildUniversityAsync(platform, "progress");
        var elsewhere = await BuildUniversityAsync(platform, "elsewhere");
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 21);

        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = u.Id, facultyId = u.FacultyId, studyYearId = u.YearId });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{u.SubjectId}", new { referenceId = u.BookId });

        // The book's only published lesson in chapter 1: finishing it finishes the book's path,
        // so the chapter is complete — by that reference.
        await student.OkAsync(HttpMethod.Post, $"/api/content/lessons/{u.BookLesson}/progress");

        async Task<JsonElement> ChapterAsync()
        {
            var (_, map) = await student.GetAsync($"/api/content/chapters?trackId={u.SubjectId}");
            return map.GetProperty("chapters").EnumerateArray()
                .Single(c => c.GetProperty("levelId").GetInt32() == u.Chapter1);
        }

        var chapter = await ChapterAsync();
        Assert.True(chapter.GetProperty("isCompleted").GetBoolean());
        Assert.Equal("reference", chapter.GetProperty("completedVia").GetString());
        Assert.Equal(u.BookId, chapter.GetProperty("completedReferenceId").GetInt32());

        // Switch to the slides: the chapter stays complete.
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{u.SubjectId}", new { referenceId = u.SlidesId });
        Assert.True((await ChapterAsync()).GetProperty("isCompleted").GetBoolean());

        // Move to another university: the old enrolment and its progress stay.
        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = elsewhere.Id, facultyId = elsewhere.FacultyId, studyYearId = elsewhere.YearId });
        var (_, me) = await student.GetAsync("/api/academics/me");
        var old = me.GetProperty("enrollments").EnumerateArray().Single(e => e.GetProperty("subjectId").GetInt32() == u.SubjectId);
        Assert.Equal(1, old.GetProperty("chaptersCompleted").GetInt32());

        // The admin hides the lesson: progress stays; it can no longer be deleted.
        var (_, hidden) = await platform.PatchAsync($"/api/content/lessons/{u.BookLesson}/publish", new { isPublished = false });
        Assert.Equal("Hidden", hidden.GetProperty("status").GetString());
        Assert.Equal(1, hidden.GetProperty("affectedLearners").GetInt32());

        var (_, completed) = await student.GetAsync("/api/content/progress");
        Assert.Contains(u.BookLesson, completed.EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(HttpStatusCode.Conflict, (await platform.DeleteAsync($"/api/content/lessons/{u.BookLesson}")).Status);

        // The chapter cannot be deleted either — only archived — and stays on the map of the
        // student who started it.
        Assert.Equal(HttpStatusCode.Conflict, (await platform.DeleteAsync($"/api/content/levels/{u.Chapter1}")).Status);
        await platform.OkAsync(HttpMethod.Patch, $"/api/content/levels/{u.Chapter1}/archive", new { isArchived = true });
        Assert.True((await ChapterAsync()).GetProperty("isCompleted").GetBoolean());

        // A newcomer does not see the archived chapter. (Chapter 2 gets a published lesson
        // first: a subject with no published content left is, correctly, closed to
        // newcomers altogether.)
        await platform.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{u.OnlyDraftLesson}/publish", new { isPublished = true });

        var newcomer = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 19);
        await newcomer.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = u.Id, facultyId = u.FacultyId, studyYearId = u.YearId });
        await newcomer.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{u.SubjectId}", new { referenceId = u.SlidesId });
        var (_, fresh) = await newcomer.GetAsync($"/api/content/chapters?trackId={u.SubjectId}");
        Assert.Equal(new[] { u.Chapter2 }, Ids(fresh.GetProperty("chapters"), "levelId"));
    }

    // ======================================================================= account type

    [SqlFact]
    public async Task TheAccountTypeIsChosenOnce_AndDecidesTheTrack()
    {
        var newcomer = await App.SignInAsync(AppRoles.Child, accountType: null, age: 20);

        var (_, me) = await newcomer.GetAsync("/api/users/me");
        Assert.True(me.GetProperty("accountTypeRequired").GetBoolean());

        // Not chosen yet: the university catalogue asks to choose first.
        Assert.Equal(HttpStatusCode.Conflict, (await newcomer.GetAsync("/api/academics/universities")).Status);

        await newcomer.OkAsync(HttpMethod.Put, "/api/users/me/account-type", new { accountType = "UniversityStudent" });
        Assert.Equal(HttpStatusCode.OK, (await newcomer.GetAsync("/api/academics/universities")).Status);

        // Once only: the same choice again is fine, a different one is a 409.
        await newcomer.OkAsync(HttpMethod.Put, "/api/users/me/account-type", new { accountType = "UniversityStudent" });
        Assert.Equal(HttpStatusCode.Conflict,
            (await newcomer.PutAsync("/api/users/me/account-type", new { accountType = "Child" })).Status);
        Assert.Equal(HttpStatusCode.Conflict,
            (await newcomer.PutAsync("/api/content/learner-type", new { learnerType = "Child" })).Status);

        // A child account never reaches the university catalogue.
        var child = await App.SignInAsync(AppRoles.Child, "Child", age: 9);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync("/api/academics/universities")).Status);

        // Age per account type: a 9-year-old cannot choose University Student.
        var young = await App.SignInAsync(AppRoles.Child, accountType: null, age: 9);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await young.PutAsync("/api/users/me/account-type", new { accountType = "UniversityStudent" })).Status);

        // Support's change goes through a Platform admin, with a reason.
        var platform = await App.SignInAsync(AppRoles.Admin);
        await platform.OkAsync(HttpMethod.Put, $"/api/admin/users/{child.UserId}/account-type",
            new { accountType = "Child", reason = "confirmed with the parent" });
    }

    // ======================================================================= files

    [SqlFact]
    public async Task UploadedImagesAreServedOnlyWithAToken()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);

        using var form = new MultipartFormDataContent();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
        form.Add(new ByteArrayContent(png), "file", "circuit.png");

        using var upload = await platform.Http.PostAsync("/api/content/media/images", form);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);

        var url = JsonDocument.Parse(await upload.Content.ReadAsStringAsync()).RootElement
            .GetProperty("data").GetProperty("url").GetString()!;
        Assert.StartsWith("/uploads/lessons/", url);

        var anonymous = App.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);

        var student = await App.SignInAsync(AppRoles.Child, "Child", age: 10);
        using var authorised = await student.Http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, authorised.StatusCode);
        Assert.Equal("image/png", authorised.Content.Headers.ContentType?.MediaType);

        // A file that is not an image is refused whatever its name says.
        using var fake = new MultipartFormDataContent();
        fake.Add(new ByteArrayContent("<script>alert(1)</script>"u8.ToArray()), "file", "innocent.png");
        using var refused = await platform.Http.PostAsync("/api/content/media/images", fake);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        // And nothing escapes the media root.
        Assert.Equal(HttpStatusCode.NotFound, (await student.Http.GetAsync("/uploads/../appsettings.json")).StatusCode);
    }
}
