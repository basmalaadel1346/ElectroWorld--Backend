using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shared.Users;

namespace Integration.Tests;

/// <summary>
///
///   * an archived chapter is gone for every learner who never started it — by id, in
///     lists, the home feed, progress, quizzes, level skip and images — and stays, whole,
///     for the learners who did;
///   * a chapter's drafts are published in one call, scoped like the single publish;
///   * failures carry a machine-readable <c>code</c>, specific on the refused deletes;
///   * the level-skip rule end to end, with the reason it is unavailable;
///   * a draft lesson's image is not served to learners;
///   * the admin subject list costs the same queries for one subject or many.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class KnownLimitsContentTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TestDatabase _db;
    private readonly VoltApp? _app;

    public KnownLimitsContentTests(TestDatabase db)
    {
        _db = db;

        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString);
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;


    private sealed record Campus(int University, int Faculty, int Year, int Subject, int Book, int Slides);

    /// <summary>A university, faculty, First year and a subject with two references (book and slides), all still Drafts.</summary>
    private static async Task<Campus> CampusAsync(ApiClient platform, string label)
    {
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"k-{label}-{Guid.NewGuid():N}"[..30], name = $"Known limits {label}" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "First", hasDepartments = false });
        var subject = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects", new { title = "Electric Circuits 1" });
        var book = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "book", title = "Circuit Analysis", academicYear = 2026, instructorName = "Dr A", instructorRole = "Doctor" });
        var slides = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "slides", title = "Lecture slides", academicYear = 2026, instructorName = "Eng B", instructorRole = "TA" });

        return new Campus(university, faculty, year, subject, book, slides);
    }

    private static async Task OpenAsync(ApiClient platform, Campus campus)
    {
        foreach (var reference in new[] { campus.Book, campus.Slides })
            await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/references/{reference}/status", new { status = "Published" });

        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{campus.Subject}/status", new { status = "Published" });
    }

    private static Task PublishAsync(ApiClient admin, int lesson) =>
        admin.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{lesson}/publish", new { isPublished = true });

    private async Task<ApiClient> StudentOfAsync(Campus campus, int referenceId)
    {
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);
        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = campus.University, facultyId = campus.Faculty, studyYearId = campus.Year });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{campus.Subject}", new { referenceId });
        return student;
    }

    private async Task<ApiClient> UniversityAdminOfAsync(ApiClient platform, int university)
    {
        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@limits.test");
        var email = (await candidate.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/academics/universities/{university}/admins", new { email });
        return App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin);
    }

    /// <summary>POST that answers 201 with the DTO itself (the Assessment authoring endpoints).</summary>
    private static async Task<int> CreatedAsync(ApiClient client, string url, object body)
    {
        var (status, data) = await client.PostAsync(url, body);
        Assert.True(status == HttpStatusCode.Created, $"POST {url} → {(int)status}: {data}");
        return data.GetProperty("id").GetInt32();
    }

    private static async Task NoContentAsync(ApiClient client, HttpMethod method, string url)
    {
        var (status, data) = await client.SendAsync(method, url);
        Assert.True(status == HttpStatusCode.NoContent, $"{method} {url} → {(int)status}: {data}");
    }

    /// <summary>An active lesson quiz with <paramref name="count"/> answerable questions; returns the quiz and its question ids.</summary>
    private static async Task<(int Quiz, List<int> Questions)> ActiveLessonQuizAsync(ApiClient author, int lessonId, int count)
    {
        var quiz = await CreatedAsync(author, "/api/quizzes", new { title = $"Quiz of {lessonId}", quizType = "LessonQuiz", lessonId });
        var questions = new List<int>();

        for (var i = 1; i <= count; i++)
        {
            var question = await CreatedAsync(author, "/api/questions", new
            {
                quizId = quiz, questionText = $"Question {i} of lesson {lessonId}?", questionType = "MultipleChoice",
                difficulty = "Medium", displayOrder = i, points = 1
            });
            await CreatedAsync(author, "/api/question-options", new { questionId = question, optionText = "Right", isCorrect = true, displayOrder = 1 });
            await CreatedAsync(author, "/api/question-options", new { questionId = question, optionText = "Wrong", isCorrect = false, displayOrder = 2 });
            await NoContentAsync(author, HttpMethod.Patch, $"/api/questions/{question}/active?isActive=true");
            questions.Add(question);
        }

        await NoContentAsync(author, HttpMethod.Patch, $"/api/quizzes/{quiz}/active?isActive=true");
        return (quiz, questions);
    }

    /// <summary>The whole envelope (success, message, data, code), not just data.</summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body)> EnvelopeAsync(
        ApiClient client, HttpMethod method, string url, object? body = null, string? rawJson = null)
    {
        using var request = new HttpRequestMessage(method, url);

        if (rawJson is not null)
            request.Content = new StringContent(rawJson, System.Text.Encoding.UTF8, "application/json");
        else if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);

        using var response = await client.Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        return (response.StatusCode, document.RootElement.Clone());
    }

    private static string? CodeOf(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("code", out var code) ? code.GetString() : null;

    private static List<int> Ids(JsonElement array, string property = "id") =>
        array.EnumerateArray().Select(e => e.GetProperty(property).GetInt32()).ToList();


    [SqlFact]
    public async Task AnArchivedChapterIsGoneForNewcomers_AndStaysWholeForTheLearnersWhoStartedIt()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform, "arch");

        var chapter1 = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = campus.Subject });
        var chapter2 = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 2", trackId = campus.Subject });
        var first = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter1, title = "Ohm's law", referenceId = campus.Book });
        var second = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter1, title = "Power", referenceId = campus.Book });
        var later = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter2, title = "Nodal analysis", referenceId = campus.Book });

        foreach (var lesson in new[] { first, second, later })
            await PublishAsync(platform, lesson);

        await OpenAsync(platform, campus);

        var (quiz, _) = await ActiveLessonQuizAsync(platform, second, count: 1);
        var skip = await CreatedAsync(platform, "/api/quizzes", new { title = "Skip chapter 1", quizType = "LevelSkip", levelId = chapter1 });
        await NoContentAsync(platform, HttpMethod.Patch, $"/api/quizzes/{skip}/active?isActive=true");

        // A learner starts chapter 1; then the admin archives it.
        var starter = await StudentOfAsync(campus, campus.Book);
        await starter.OkAsync(HttpMethod.Post, $"/api/content/lessons/{first}/progress");
        await platform.OkAsync(HttpMethod.Patch, $"/api/content/levels/{chapter1}/archive", new { isArchived = true });

        var newcomer = await StudentOfAsync(campus, campus.Book);

        foreach (var lesson in new[] { first, second })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await newcomer.GetAsync($"/api/content/lessons/{lesson}")).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await newcomer.GetAsync($"/api/content/lessons/{lesson}/access")).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await newcomer.GetAsync($"/api/content/lessons/{lesson}/progress")).Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await newcomer.PostAsync($"/api/content/lessons/{second}/progress")).Status);
        Assert.Equal(0, (await newcomer.GetAsync($"/api/content/levels/{chapter1}/lessons")).Data.GetArrayLength());
        Assert.Equal(0, (await newcomer.GetAsync($"/api/content/levels/{chapter1}/access")).Data.GetArrayLength());

        var newcomerFeed = Ids((await newcomer.GetAsync("/api/content/lessons/published")).Data, "lessonId");
        Assert.DoesNotContain(first, newcomerFeed);
        Assert.DoesNotContain(second, newcomerFeed);
        Assert.Contains(later, newcomerFeed);

        var newcomerMap = (await newcomer.GetAsync($"/api/content/chapters?trackId={campus.Subject}")).Data;
        Assert.Equal(new[] { chapter2 }, Ids(newcomerMap.GetProperty("chapters"), "levelId"));

        Assert.Equal(HttpStatusCode.NotFound, (await newcomer.PostAsync($"/api/quiz-attempts?quizId={quiz}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await newcomer.GetAsync($"/api/level-skip/{chapter1}")).Status);

        // The quiz header follows the same rule as the lesson it belongs to: a chapter the
        // newcomer never started is gone here too, not only in the lesson list.
        Assert.Equal(HttpStatusCode.NotFound, (await newcomer.GetAsync($"/api/quizzes/for-lesson/{second}")).Status);

        foreach (var lesson in new[] { first, second })
            Assert.Equal(HttpStatusCode.OK, (await starter.GetAsync($"/api/content/lessons/{lesson}")).Status);

        Assert.Equal(new[] { first, second }, Ids((await starter.GetAsync($"/api/content/levels/{chapter1}/lessons")).Data));
        Assert.Equal(2, (await starter.GetAsync($"/api/content/levels/{chapter1}/access")).Data.GetArrayLength());

        var starterFeed = Ids((await starter.GetAsync("/api/content/lessons/published")).Data, "lessonId");
        Assert.Contains(first, starterFeed);
        Assert.Contains(second, starterFeed);

        var starterMap = (await starter.GetAsync($"/api/content/chapters?trackId={campus.Subject}")).Data;
        Assert.Equal(new[] { chapter1, chapter2 }, Ids(starterMap.GetProperty("chapters"), "levelId"));

        await starter.OkAsync(HttpMethod.Post, $"/api/content/lessons/{second}/progress");
        var (started, _) = await starter.PostAsync($"/api/quiz-attempts?quizId={quiz}");
        Assert.Equal(HttpStatusCode.Created, started);

        var starterSkip = (await starter.GetAsync($"/api/level-skip/{chapter1}")).Data;
        Assert.Equal("NotEnoughQuestions", starterSkip.GetProperty("unavailableReason").GetString());

        
        int ChapterCount(JsonElement me) => me.GetProperty("enrollments").EnumerateArray()
            .Single(e => e.GetProperty("subjectId").GetInt32() == campus.Subject).GetProperty("chapterCount").GetInt32();

        Assert.Equal(2, ChapterCount((await starter.GetAsync("/api/academics/me")).Data));
        Assert.Equal(1, ChapterCount((await newcomer.GetAsync("/api/academics/me")).Data));

        Assert.DoesNotContain(chapter1, Ids((await starter.GetAsync("/api/content/levels")).Data));
    }


    [SqlFact]
    public async Task AChaptersDraftsArePublishedInOneCall_ScopedLikeTheSinglePublish_AndHiddenOnesStayHidden()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform, "bulk");
        var elsewhere = await CampusAsync(platform, "else");
        var admin = await UniversityAdminOfAsync(platform, campus.University);
        var otherAdmin = await UniversityAdminOfAsync(platform, elsewhere.University);

        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = campus.Subject });
        var book1 = await admin.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Book 1", referenceId = campus.Book });
        var book2 = await admin.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Book 2", referenceId = campus.Book });
        var slides1 = await admin.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Slides 1", referenceId = campus.Slides });
        var withdrawn = await admin.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Withdrawn", referenceId = campus.Book });
        await PublishAsync(admin, withdrawn);
        await admin.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{withdrawn}/publish", new { isPublished = false });

        var url = $"/api/content/levels/{chapter}/lessons/publish";

        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PatchAsync(url, new { })).Status);

        var (outOfScope, outOfScopeBody) = await EnvelopeAsync(otherAdmin, HttpMethod.Patch, url, new { });
        Assert.Equal(HttpStatusCode.NotFound, outOfScope);
        Assert.Equal("NotFound", CodeOf(outOfScopeBody));

        var (wrongReference, wrongReferenceBody) = await EnvelopeAsync(admin, HttpMethod.Patch, url, new { referenceId = elsewhere.Book });
        Assert.Equal(HttpStatusCode.BadRequest, wrongReference);
        Assert.Equal("Validation", CodeOf(wrongReferenceBody));

        var (_, byBook) = await admin.PatchAsync(url, new { referenceId = campus.Book });
        Assert.Equal(2, byBook.GetProperty("publishedCount").GetInt32());
        Assert.Equal(new[] { book1, book2 }, byBook.GetProperty("publishedLessonIds").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(1, byBook.GetProperty("hiddenLessonsLeft").GetInt32());

        var (_, rest) = await admin.PatchAsync(url, new { });
        Assert.Equal(new[] { slides1 }, rest.GetProperty("publishedLessonIds").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(0, (await admin.PatchAsync(url, new { })).Data.GetProperty("publishedCount").GetInt32());

        var states = (await admin.GetAsync($"/api/content/levels/{chapter}/lessons")).Data.EnumerateArray()
            .ToDictionary(l => l.GetProperty("id").GetInt32(), l => l.GetProperty("status").GetString());
        Assert.Equal("Published", states[book1]);
        Assert.Equal("Published", states[book2]);
        Assert.Equal("Published", states[slides1]);
        Assert.Equal("Hidden", states[withdrawn]);

        using (var scope = App.Services.CreateScope())
        {
            var lessons = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Lessons.AsNoTracking()
                .Where(l => l.LevelId == chapter).ToListAsync();

            Assert.All(lessons.Where(l => l.Id != withdrawn), l =>
            {
                Assert.True(l.IsPublished);
                Assert.NotNull(l.PublishedAt);
            });
        }
    }

    [SqlFact]
    public async Task FailuresCarryAMachineReadableCode_AndTheRefusedDeletesSayWhatToOfferInstead()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform, "codes");
        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = campus.Subject });
        var lesson = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Ohm's law", referenceId = campus.Book });
        await PublishAsync(platform, lesson);
        await OpenAsync(platform, campus);

        var (publishedDelete, publishedBody) = await EnvelopeAsync(platform, HttpMethod.Delete, $"/api/content/lessons/{lesson}");
        Assert.Equal(HttpStatusCode.Conflict, publishedDelete);
        Assert.False(publishedBody.GetProperty("success").GetBoolean());
        Assert.Equal("Published", CodeOf(publishedBody));
        Assert.False(string.IsNullOrWhiteSpace(publishedBody.GetProperty("message").GetString()));

        var student = await StudentOfAsync(campus, campus.Book);
        await student.OkAsync(HttpMethod.Post, $"/api/content/lessons/{lesson}/progress");

        var (levelDelete, levelBody) = await EnvelopeAsync(platform, HttpMethod.Delete, $"/api/content/levels/{chapter}");
        Assert.Equal(HttpStatusCode.Conflict, levelDelete);
        Assert.Equal("HasLearners", CodeOf(levelBody));

        var (subjectDelete, subjectBody) = await EnvelopeAsync(platform, HttpMethod.Delete, $"/api/admin/academics/subjects/{campus.Subject}");
        Assert.Equal(HttpStatusCode.Conflict, subjectDelete);
        Assert.Equal("InUse", CodeOf(subjectBody));

        Assert.Equal("NotFound", CodeOf((await EnvelopeAsync(platform, HttpMethod.Delete, "/api/content/lessons/987654321")).Body));
        Assert.Equal("Validation", CodeOf((await EnvelopeAsync(platform, HttpMethod.Post, "/api/content/lessons",
            rawJson: """{ "levelId": "not a number", "title": "x" }""")).Body));
        Assert.Equal("NotFound", CodeOf((await EnvelopeAsync(student, HttpMethod.Get, "/api/tutoring/conversations/987654321")).Body));

        var (ok, okBody) = await EnvelopeAsync(platform, HttpMethod.Get, $"/api/content/lessons/{lesson}");
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.False(okBody.TryGetProperty("code", out _));
    }


    [SqlFact]
    public async Task TheLevelSkipChallengeNeedsAFullPaperFromPublishedLessons_AndSaysWhyNot()
    {
        using var app = new VoltApp(_db.ConnectionString, new Dictionary<string, string?>
        {
            ["Assessment:LevelSkipQuestionCount"] = "5"
        });

        var platform = await app.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform, "skip");
        var anchorChapter = await platform.CreateAsync("/api/content/levels",
            new { title = "Enrollment anchor", trackId = campus.Subject });
        var anchorLesson = await platform.CreateAsync("/api/content/lessons",
            new { levelId = anchorChapter, title = "Published enrollment anchor", referenceId = campus.Book });
        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = campus.Subject });
        var published = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Published lesson", referenceId = campus.Book });
        var draft = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Draft lesson", referenceId = campus.Book });
        await OpenAsync(platform, campus);
        await PublishAsync(platform, anchorLesson);

        var student = await app.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);

        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = campus.University, facultyId = campus.Faculty, studyYearId = campus.Year });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{campus.Subject}", new { referenceId = campus.Book });

        async Task<JsonElement> StatusAsync()
        {
            var (status, body) = await student.GetAsync($"/api/level-skip/{chapter}");
            Assert.True(status == HttpStatusCode.OK, $"status={(int)status}");
            return body;
        }

        var noQuiz = await StatusAsync();
        Assert.Equal("Unavailable", noQuiz.GetProperty("status").GetString());
        Assert.Equal("NoQuiz", noQuiz.GetProperty("unavailableReason").GetString());

        var skip = await CreatedAsync(platform, "/api/quizzes", new { title = "Skip chapter 1", quizType = "LevelSkip", levelId = chapter });
        await NoContentAsync(platform, HttpMethod.Patch, $"/api/quizzes/{skip}/active?isActive=true");
        Assert.Equal("NoPublishedLessons", (await StatusAsync()).GetProperty("unavailableReason").GetString());

        var (_, publishedQuestions) = await ActiveLessonQuizAsync(platform, published, count: 3);
        var (_, draftQuestions) = await ActiveLessonQuizAsync(platform, draft, count: 3);
        await PublishAsync(platform, published);

        var short_ = await StatusAsync();
        Assert.Equal("Unavailable", short_.GetProperty("status").GetString());
        Assert.Equal("NotEnoughQuestions", short_.GetProperty("unavailableReason").GetString());
        Assert.Equal(3, short_.GetProperty("availableQuestions").GetInt32());
        Assert.Equal(5, short_.GetProperty("requiredQuestions").GetInt32());

        var (refused, refusal) = await EnvelopeAsync(student, HttpMethod.Post, $"/api/level-skip/{chapter}/start");
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Contains("أقل من 5 سؤال", refusal.GetProperty("message").GetString());

        
        await PublishAsync(platform, draft);

        var available = await StatusAsync();
        Assert.Equal("Available", available.GetProperty("status").GetString());
        Assert.Equal(5, available.GetProperty("questionCount").GetInt32());
        Assert.False(available.TryGetProperty("unavailableReason", out _));
        Assert.False(available.TryGetProperty("availableQuestions", out _));

        var (started, attempt) = await student.PostAsync($"/api/level-skip/{chapter}/start");
        Assert.True(started == HttpStatusCode.OK, attempt.ToString());

        var asked = attempt.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty("questionId").GetInt32()).ToList();
        Assert.Equal(5, asked.Count);
        Assert.All(asked, id => Assert.Contains(id, publishedQuestions.Concat(draftQuestions)));
        Assert.True(asked.Count(publishedQuestions.Contains) >= 2 && asked.Count(draftQuestions.Contains) >= 2,
            "round-robin: both lessons are in the paper");

        Assert.Equal("InProgress", (await StatusAsync()).GetProperty("status").GetString());
    }


    [SqlFact]
    public async Task ADraftLessonsImageIsNotServedToLearners_ButIsToItsAdmins_AndQuestionImagesKeepTheirRule()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform, "media");
        var elsewhere = await CampusAsync(platform, "away");
        var admin = await UniversityAdminOfAsync(platform, campus.University);
        var otherAdmin = await UniversityAdminOfAsync(platform, elsewhere.University);

        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = campus.Subject });
        var visible = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Visible", referenceId = campus.Book });
        var draft = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Draft with a picture", referenceId = campus.Book });
        await PublishAsync(platform, visible);
        await OpenAsync(platform, campus);

        var lessonImage = await UploadPngAsync(platform);
        var questionImage = await UploadPngAsync(platform);

        int imageType;
        using (var scope = App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            var type = await db.ContentTypes.FirstOrDefaultAsync(t => t.Name == "Image");

            if (type is null)
            {
                type = new ContentType { Name = "Image" };
                db.ContentTypes.Add(type);
                await db.SaveChangesAsync();
            }

            imageType = type.Id;
        }

        await platform.CreateAsync($"/api/content/lessons/{draft}/contents", new { contentTypeId = imageType, mediaUrl = lessonImage });

        var starter = await StudentOfAsync(campus, campus.Book);

        async Task<HttpStatusCode> FetchAsync(ApiClient who, string url)
        {
            using var response = await who.Http.GetAsync(url);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.NotFound, await FetchAsync(starter, lessonImage));
        Assert.NotEqual(HttpStatusCode.OK, await FetchAsync(starter, lessonImage.Replace("/lessons/", "/lessons/./")));
        Assert.NotEqual(HttpStatusCode.OK, await FetchAsync(starter, lessonImage.Replace("/lessons/", "/lessons//")));

        Assert.Equal(HttpStatusCode.OK, await FetchAsync(platform, lessonImage));
        Assert.Equal(HttpStatusCode.OK, await FetchAsync(admin, lessonImage));
        Assert.Equal(HttpStatusCode.NotFound, await FetchAsync(otherAdmin, lessonImage));

        Assert.Equal(HttpStatusCode.OK, await FetchAsync(starter, questionImage));

        await PublishAsync(platform, draft);
        Assert.Equal(HttpStatusCode.OK, await FetchAsync(starter, lessonImage));

        await starter.OkAsync(HttpMethod.Post, $"/api/content/lessons/{visible}/progress");
        await platform.OkAsync(HttpMethod.Patch, $"/api/content/levels/{chapter}/archive", new { isArchived = true });

        var newcomer = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 19);
        Assert.Equal(HttpStatusCode.NotFound, await FetchAsync(newcomer, lessonImage));
        Assert.Equal(HttpStatusCode.OK, await FetchAsync(starter, lessonImage));
    }

    private static async Task<string> UploadPngAsync(ApiClient admin)
    {
        using var form = new MultipartFormDataContent();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
        form.Add(new ByteArrayContent(png), "file", "picture.png");

        using var upload = await admin.Http.PostAsync("/api/content/media/images", form);
        var text = await upload.Content.ReadAsStringAsync();
        Assert.True(upload.StatusCode == HttpStatusCode.OK, text);

        return JsonDocument.Parse(text).RootElement.GetProperty("data").GetProperty("url").GetString()!;
    }


    [SqlFact]
    public async Task TheAdminSubjectListCostsTheSameQueriesForOneSubjectOrMany_AndItsCountsAreRight()
    {
        var counter = new ContentCommandCounter();
        var connection = _db.ConnectionString;

        using var app = new VoltApp(connection, services: services =>
        {
            // The Content context with a command counter, everything else as in production.
            services.RemoveAll<DbContextOptions<ContentDbContext>>();
            services.AddScoped(_ => new DbContextOptionsBuilder<ContentDbContext>()
                .UseSqlServer(connection)
                .AddInterceptors(counter)
                .Options);
        });

        var platform = await app.SignInAsync(AppRoles.Admin);
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"k-list-{Guid.NewGuid():N}"[..30], name = "Subject list U" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "First", hasDepartments = false });

        var open = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects", new { title = "Open subject" });
        var book = await platform.CreateAsync($"/api/admin/academics/subjects/{open}/references", new { sourceType = "book", title = "Book" });
        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = open });
        await platform.CreateAsync("/api/content/levels", new { title = "Chapter 2", trackId = open });
        var lesson = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Lesson", referenceId = book });
        await PublishAsync(platform, lesson);
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/references/{book}/status", new { status = "Published" });
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{open}/status", new { status = "Published" });

        var student = await app.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);
        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile", new { universityId = university, facultyId = faculty, studyYearId = year });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{open}", new { referenceId = book });

        async Task<(int Queries, JsonElement Subjects)> ListAsync()
        {
            counter.Reset();
            var (status, subjects) = await platform.GetAsync($"/api/admin/academics/years/{year}/subjects");
            Assert.True(status == HttpStatusCode.OK, subjects.ToString());
            return (counter.Count, subjects);
        }

        var (one, single) = await ListAsync();
        var openRow = single.EnumerateArray().Single();
        Assert.True(openRow.GetProperty("isVisibleToStudents").GetBoolean());
        Assert.Equal(2, openRow.GetProperty("chapterCount").GetInt32());
        Assert.Equal(1, openRow.GetProperty("referenceCount").GetInt32());
        Assert.Equal(1, openRow.GetProperty("enrolledLearners").GetInt32());

        for (var i = 1; i <= 4; i++)
        {
            var subject = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects", new { title = $"Draft subject {i}" });

            if (i % 2 == 0)
                await platform.CreateAsync("/api/content/levels", new { title = "Only chapter", trackId = subject });
        }

        var (many, list) = await ListAsync();

        Assert.Equal(5, list.GetArrayLength());
        Assert.Equal(one, many);
        Assert.True(many <= 3, $"the subject list ran {many} queries");

        var drafts = list.EnumerateArray().Where(s => s.GetProperty("id").GetInt32() != open).ToList();
        Assert.All(drafts, s => Assert.False(s.GetProperty("isVisibleToStudents").GetBoolean()));
        Assert.Equal(new[] { 0, 1, 0, 1 }, drafts.OrderBy(s => s.GetProperty("title").GetString())
            .Select(s => s.GetProperty("chapterCount").GetInt32()));
        Assert.All(drafts, s => Assert.Equal(0, s.GetProperty("enrolledLearners").GetInt32()));
    }


    /// <summary>
    /// Publication says a lesson is ready for learners; the enrolment says it is ready for
    /// THIS learner. A child enrolled in the kids track must not reach a published university
    /// lesson by any door, and must not lose their own content to the rule that stops them.
    /// </summary>
    [SqlFact]
    public async Task ALessonInATrackTheLearnerIsNotEnrolledIn_IsGoneByEveryDoor()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);

        var campus = await CampusAsync(platform, "xtrack");
        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = campus.Subject });
        var lesson = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Ohm's law", referenceId = campus.Book });
        await PublishAsync(platform, lesson);
        await OpenAsync(platform, campus);
        var (quiz, _) = await ActiveLessonQuizAsync(platform, lesson, count: 1);

        int kidsTrack;
        using (var scope = App.Services.CreateScope())
            kidsTrack = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Tracks
                .Where(t => t.UniversityId == null && t.LearnerType == LearnerTypes.Child)
                .Select(t => t.Id)
                .FirstAsync();

        var kidsLevel = await platform.CreateAsync("/api/content/levels", new { title = "World 1", trackId = kidsTrack });
        var kidsLesson = await platform.CreateAsync("/api/content/lessons", new { levelId = kidsLevel, title = "Counting" });
        await PublishAsync(platform, kidsLesson);

        var child = await App.SignInAsync(AppRoles.Child, "Child", age: 9);
        await child.OkAsync(HttpMethod.Put, "/api/content/learner-type", new { learnerType = "Child", trackId = kidsTrack });

        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync($"/api/content/lessons/{kidsLesson}")).Status);
        Assert.Contains(kidsLesson, Ids((await child.GetAsync("/api/content/lessons/published")).Data, "lessonId"));

        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync($"/api/content/lessons/{lesson}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync($"/api/content/lessons/{lesson}/access")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync($"/api/content/lessons/{lesson}/progress")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await child.PostAsync($"/api/content/lessons/{lesson}/progress")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync($"/api/quizzes/for-lesson/{lesson}")).Status);
        Assert.Equal(0, (await child.GetAsync($"/api/content/levels/{chapter}/lessons")).Data.GetArrayLength());
        Assert.Equal(0, (await child.GetAsync($"/api/content/levels/{chapter}/access")).Data.GetArrayLength());
        Assert.DoesNotContain(lesson, Ids((await child.GetAsync("/api/content/lessons/published")).Data, "lessonId"));
        Assert.Equal(HttpStatusCode.NotFound, (await child.PostAsync($"/api/quiz-attempts?quizId={quiz}")).Status);

        var student = await StudentOfAsync(campus, campus.Book);
        Assert.Equal(HttpStatusCode.OK, (await student.GetAsync($"/api/content/lessons/{lesson}")).Status);
        Assert.Contains(lesson, Ids((await student.GetAsync("/api/content/lessons/published")).Data, "lessonId"));
        Assert.Equal(HttpStatusCode.OK, (await student.GetAsync($"/api/quizzes/for-lesson/{lesson}")).Status);
    }

    /// <summary>Counts the SQL commands the Content context sends.</summary>
    private sealed class ContentCommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}
