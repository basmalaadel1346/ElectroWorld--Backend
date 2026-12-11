using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AssessmentBL.Services;
using AssessmentDA.Context;
using ContentBL.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shared.Assessment;
using Shared.Users;
using Volt.TestSupport;

namespace Integration.Tests;

/// <summary>
/// University admins author their own university's quizzes (migration 014), through the
/// real HTTP pipeline against the migrated database:
///
///   1. an import's inactive quiz is reviewed and activated by the University admin who
///      imported it, and a student takes it once the lesson is published;
///   2. another university's quiz, question or option is a 404 — reading, writing,
///      activating, or planting something in it;
///   3. Standalone and Placement quizzes stay the Platform admin's (403); categories
///      and topics are readable by every admin and written only by the Platform admin;
///   4. activation keeps every rule it had;
///   5. the imported-quiz writer creates one quiz per import key, even when retried.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class UniversityAdminQuizTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly VoltApp? _app;

    public UniversityAdminQuizTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString);
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    // ======================================================================= fixture

    private sealed record Campus(
        int University, int Faculty, int Year, int Subject, int Reference, int Chapter, int Lesson, ApiClient Admin);

    /// <summary>A university, faculty and year, with its own University admin appointed through the API.</summary>
    private async Task<(int University, int Faculty, int Year, ApiClient Admin)> UniversityAsync(ApiClient platform)
    {
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"q-{Guid.NewGuid():N}"[..30], name = "Quiz U" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "First", hasDepartments = false });

        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@quiz.test");
        var email = (await candidate.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/academics/universities/{university}/admins", new { email });

        return (university, faculty, year, App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin));
    }

    /// <summary>A university with one subject, reference, chapter and (draft) lesson.</summary>
    private async Task<Campus> CampusAsync(ApiClient platform)
    {
        var (university, faculty, year, admin) = await UniversityAsync(platform);

        var subject = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects", new { title = "Circuits" });
        var reference = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "book", title = "Circuit Analysis" });
        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = subject });
        var lesson = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Ohm's law", referenceId = reference });

        return new Campus(university, faculty, year, subject, reference, chapter, lesson, admin);
    }

    /// <summary>POST that answers 201 with the DTO itself (the Assessment authoring endpoints).</summary>
    private static async Task<int> CreatedAsync(ApiClient client, string url, object body)
    {
        var (status, data) = await client.PostAsync(url, body);
        Assert.True(status == HttpStatusCode.Created, $"POST {url} → {(int)status}: {data}");
        return data.GetProperty("id").GetInt32();
    }

    /// <summary>A draft lesson quiz with one answerable multiple-choice question.</summary>
    private static async Task<(int Quiz, int Question, int Option)> LessonQuizAsync(ApiClient author, int lessonId)
    {
        var quiz = await CreatedAsync(author, "/api/quizzes", new { title = "Ohm quiz", quizType = "LessonQuiz", lessonId });
        var question = await CreatedAsync(author, "/api/questions", new
        {
            quizId = quiz, questionText = "What is the unit of resistance?", questionType = "MultipleChoice",
            difficulty = "Medium", displayOrder = 1, points = 1
        });
        var option = await CreatedAsync(author, "/api/question-options", new { questionId = question, optionText = "Ohm", isCorrect = true, displayOrder = 1 });
        await CreatedAsync(author, "/api/question-options", new { questionId = question, optionText = "Volt", isCorrect = false, displayOrder = 2 });

        return (quiz, question, option);
    }

    /// <summary>Status and the envelope's message, for failures whose wording matters.</summary>
    private static async Task<(HttpStatusCode Status, string? Message)> CallAsync(
        ApiClient client, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);

        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);

        using var response = await client.Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();

        if (string.IsNullOrWhiteSpace(text))
            return (response.StatusCode, null);

        using var json = JsonDocument.Parse(text);
        return (response.StatusCode,
            json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("message", out var message)
                ? message.GetString()
                : null);
    }

    private static async Task AssertMissingAsync(ApiClient client, HttpMethod method, string url, string missingMessage, object? body = null)
    {
        var (status, message) = await CallAsync(client, method, url, body);
        Assert.True(status == HttpStatusCode.NotFound, $"{method} {url} → {(int)status}: {message}");
        Assert.Equal(missingMessage, message);
    }

    private static async Task AssertStatusAsync(ApiClient client, HttpMethod method, string url, HttpStatusCode expected, object? body = null)
    {
        var (status, message) = await CallAsync(client, method, url, body);
        Assert.True(status == expected, $"{method} {url} → {(int)status} (expected {(int)expected}): {message}");
    }

    private static List<int> Ids(JsonElement array, string property = "id") =>
        array.EnumerateArray().Select(e => e.GetProperty(property).GetInt32()).ToList();

    // ======================================================================= 1. import → activate → take

    private static byte[] Book() => TestPdf.Build(
        [
            ["Contents"],
            ["Chapter 1 Basics", "1.1 Resistance", "Resistance opposes the current."],
            [
                "Exercises",
                "1. What is the unit of resistance?", "a) Volt", "b) Ohm", "c) Ampere",
                "2. Current flows from negative to positive (T/F)",
                "3. Which law relates V and I?", "a) Ohm's law", "b) Kirchhoff's law"
            ],
            ["Answers", "1. b", "2. False"]
        ],
        bookmarks: [("Chapter 1 Basics", 2)]);

    private async Task<int> UploadBookAsync(ApiClient admin, int university, int faculty, int year)
    {
        using var form = new MultipartFormDataContent();

        var part = new ByteArrayContent(Book());
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(part, "files", "signals.pdf");

        foreach (var (key, value) in new Dictionary<string, string>
                 {
                     ["acknowledgeRights"] = "true",
                     ["universityId"] = university.ToString(),
                     ["facultyId"] = faculty.ToString(),
                     ["studyYearId"] = year.ToString(),
                     ["subjectTitle"] = "Signals",
                     ["sourceType"] = "book",
                     ["referenceTitle"] = "Signals and Systems",
                     ["academicYear"] = "2026"
                 })
            form.Add(new StringContent(value), key);

        using var response = await admin.Http.PostAsync("/api/admin/imports", form);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);

        using var json = JsonDocument.Parse(text);
        return json.RootElement.GetProperty("data").GetProperty("id").GetInt32();
    }

    private async Task ProcessQueuedAsync()
    {
        using var scope = App.Services.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<ImportProcessor>();

        while (await processor.ProcessNextAsync(CancellationToken.None))
        {
        }
    }

    [SqlFact]
    public async Task AUniversityAdminActivatesTheQuizTheirImportCreated_AndAStudentThenTakesIt()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var (university, faculty, year, admin) = await UniversityAsync(platform);
        var elsewhere = await CampusAsync(platform);
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);

        // ---- import and approve: an INACTIVE lesson quiz of INACTIVE questions
        var importId = await UploadBookAsync(admin, university, faculty, year);
        await ProcessQueuedAsync();

        var (approved, result) = await admin.PostAsync($"/api/admin/imports/{importId}/approve");
        Assert.True(approved == HttpStatusCode.OK, result.ToString());
        Assert.True(result.GetProperty("questionsCreated").GetInt32() == 3, result.ToString());
        var subject = result.GetProperty("subjectsCreated")[0].GetInt32();
        var reference = result.GetProperty("referencesCreated")[0].GetInt32();

        // ---- the University admin's list is their university's quizzes: exactly this one
        var (listed, list) = await admin.GetAsync("/api/quizzes");
        Assert.True(listed == HttpStatusCode.OK, list.ToString());
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
        var quiz = list.GetProperty("items")[0];
        Assert.Equal("LessonQuiz", quiz.GetProperty("quizType").GetString());
        Assert.False(quiz.GetProperty("isActive").GetBoolean());
        var quizId = quiz.GetProperty("id").GetInt32();
        var lessonId = quiz.GetProperty("lessonId").GetInt32();

        Assert.Equal(1, (await admin.GetAsync($"/api/quizzes?isActive=false&lessonId={lessonId}")).Data.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, (await platform.GetAsync($"/api/quizzes?lessonId={lessonId}")).Data.GetProperty("totalCount").GetInt32());

        // Another university's admin: nothing listed, nothing reachable.
        Assert.Equal(0, (await elsewhere.Admin.GetAsync("/api/quizzes")).Data.GetProperty("totalCount").GetInt32());
        await AssertMissingAsync(elsewhere.Admin, HttpMethod.Get, $"/api/quizzes/{quizId}", $"الاختبار رقم {quizId} غير موجود");

        // The approval named the quiz after its import and lesson, so a retried step
        // finds it instead of creating a second one.
        using (var scope = App.Services.CreateScope())
        {
            var key = $"import:{importId}:lesson:{lessonId}";
            var stored = await scope.ServiceProvider.GetRequiredService<AssessmentDbContext>().Quizzes.SingleAsync(q => q.Id == quizId);
            Assert.Equal(key, stored.ImportKey);

            var retried = await scope.ServiceProvider.GetRequiredService<IImportedQuestionWriter>().CreateDraftLessonQuizAsync(
                lessonId, "retried", [new ImportedQuestion("Ignored?", "TrueFalse", ["True", "False"], 0, 3)], importKey: key);
            Assert.Equal(quizId, retried.QuizId);
            Assert.Equal(3, retried.QuestionIds.Count);
        }

        // ---- review: every question and its options, inactive
        var (_, questions) = await admin.GetAsync($"/api/questions?quizId={quizId}");
        Assert.Equal(3, questions.GetArrayLength());
        Assert.All(questions.EnumerateArray(), q => Assert.False(q.GetProperty("isActive").GetBoolean()));

        var unanswered = questions.EnumerateArray().Single(q => q.GetProperty("options").EnumerateArray().All(o => !o.GetProperty("isCorrect").GetBoolean()));
        var unansweredId = unanswered.GetProperty("id").GetInt32();
        var answeredIds = Ids(questions).Where(id => id != unansweredId).ToList();

        var (_, options) = await admin.GetAsync($"/api/question-options?questionId={unansweredId}");
        Assert.Equal(2, options.GetArrayLength());

        // ---- activation keeps its rule: no correct answer, no activation
        var (refused, why) = await CallAsync(admin, HttpMethod.Patch, $"/api/questions/{unansweredId}/active?isActive=true");
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Contains("إجابة صحيحة واحدة بالضبط", why);

        await admin.OkAsync(HttpMethod.Patch, $"/api/questions/{unansweredId}/correct-option",
            new { correctOptionId = options[0].GetProperty("id").GetInt32() });

        foreach (var id in answeredIds.Append(unansweredId))
            await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/questions/{id}/active?isActive=true", HttpStatusCode.NoContent);

        await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/quizzes/{quizId}/active?isActive=true", HttpStatusCode.NoContent);
        Assert.True((await admin.GetAsync($"/api/quizzes/{quizId}")).Data.GetProperty("isActive").GetBoolean());

        // ---- still a draft lesson: no student can start it
        Assert.Equal(HttpStatusCode.NotFound, (await student.PostAsync($"/api/quiz-attempts?quizId={quizId}")).Status);

        // ---- published by the same University admin: the student takes it
        await admin.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{lessonId}/publish", new { isPublished = true });
        await admin.OkAsync(HttpMethod.Patch, $"/api/admin/academics/references/{reference}/status", new { status = "Published" });
        await admin.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{subject}/status", new { status = "Published" });

        // Enrol the student on the subject the import created: a lesson is visible to the
        // learner enrolled on its track, so without this every door answers 404.
        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = university, facultyId = faculty, studyYearId = year });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{subject}", new { referenceId = reference });

        var (found, card) = await student.GetAsync($"/api/quizzes/for-lesson/{lessonId}");
        Assert.True(found == HttpStatusCode.OK, card.ToString());
        Assert.Equal(quizId, card.GetProperty("quizId").GetInt32());
        Assert.Equal(3, card.GetProperty("totalQuestions").GetInt32());

        var (started, attempt) = await student.PostAsync($"/api/quiz-attempts?quizId={quizId}");
        Assert.True(started == HttpStatusCode.Created, attempt.ToString());
        var asked = attempt.GetProperty("questions").EnumerateArray().ToList();
        Assert.Equal(3, asked.Count);

        var answers = asked.Select(q => new
        {
            questionId = q.GetProperty("questionId").GetInt32(),
            selectedOptionId = q.GetProperty("options")[0].GetProperty("optionId").GetInt32()
        }).ToList();

        var (submitted, graded) = await student.PostAsync(
            $"/api/quiz-attempts/{attempt.GetProperty("attemptId").GetInt64()}/submit", new { answers, essayAnswers = Array.Empty<object>() });
        Assert.True(submitted == HttpStatusCode.OK, graded.ToString());
    }

    // ======================================================================= 2. another university: 404

    [SqlFact]
    public async Task AnotherUniversitysQuizIs404_ForReadingWritingActivatingAndPlanting()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var mine = await CampusAsync(platform);
        var other = await CampusAsync(platform);
        var admin = mine.Admin;

        var theirs = await LessonQuizAsync(platform, other.Lesson);
        var theirLevelQuiz = await CreatedAsync(platform, "/api/quizzes", new { title = "Chapter test", quizType = "LevelAssessment", levelId = other.Chapter });

        // The kids track belongs to no university, so to the Platform admin alone.
        var kidsLevel = await platform.CreateAsync("/api/content/levels", new { title = $"Kids world {Guid.NewGuid():N}"[..30] });
        var kidsLesson = await platform.CreateAsync("/api/content/lessons", new { levelId = kidsLevel, title = "What is electricity?" });
        var kidsQuiz = await CreatedAsync(platform, "/api/quizzes", new { title = "Kids quiz", quizType = "LessonQuiz", lessonId = kidsLesson });

        // Their own: allowed, end to end.
        var own = await LessonQuizAsync(admin, mine.Lesson);
        var ownLevelQuiz = await CreatedAsync(admin, "/api/quizzes", new { title = "Skip chapter 1", quizType = "LevelSkip", levelId = mine.Chapter });
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/quizzes/{own.Quiz}")).Status);

        var quizMissing = (int id) => $"الاختبار رقم {id} غير موجود";
        var questionMissing = $"السؤال رقم {theirs.Question} غير موجود";
        var optionMissing = $"الاختيار رقم {theirs.Option} غير موجود";

        // ---- read: exactly what a missing row says
        foreach (var quiz in new[] { theirs.Quiz, theirLevelQuiz, kidsQuiz })
        {
            await AssertMissingAsync(admin, HttpMethod.Get, $"/api/quizzes/{quiz}", quizMissing(quiz));
            await AssertMissingAsync(admin, HttpMethod.Get, $"/api/questions?quizId={quiz}", quizMissing(quiz));
        }

        await AssertMissingAsync(admin, HttpMethod.Get, $"/api/questions/{theirs.Question}", questionMissing);
        await AssertMissingAsync(admin, HttpMethod.Get, $"/api/question-options?questionId={theirs.Question}", questionMissing);

        const int nowhere = 987654;
        await AssertMissingAsync(admin, HttpMethod.Get, $"/api/quizzes/{nowhere}", quizMissing(nowhere));

        // Lists: only their own, whatever the filter names.
        var (_, list) = await admin.GetAsync("/api/quizzes?pageSize=100");
        Assert.Equal(new[] { own.Quiz, ownLevelQuiz }.OrderBy(x => x), Ids(list.GetProperty("items")).OrderBy(x => x));
        Assert.Equal(0, (await admin.GetAsync($"/api/quizzes?lessonId={other.Lesson}")).Data.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await admin.GetAsync($"/api/quizzes?levelId={other.Chapter}")).Data.GetProperty("totalCount").GetInt32());

        // ---- write
        await AssertMissingAsync(admin, HttpMethod.Put, $"/api/quizzes/{theirs.Quiz}", quizMissing(theirs.Quiz),
            new { title = "Hacked", isActive = false });
        await AssertMissingAsync(admin, HttpMethod.Put, $"/api/questions/{theirs.Question}", questionMissing,
            new { questionText = "Hacked", difficulty = "Medium", displayOrder = 1, points = 1, isActive = false });
        await AssertMissingAsync(admin, HttpMethod.Put, $"/api/questions/order?quizId={theirs.Quiz}", quizMissing(theirs.Quiz),
            new { orderedIds = new[] { theirs.Question } });
        await AssertMissingAsync(admin, HttpMethod.Put, $"/api/question-options/{theirs.Option}", optionMissing,
            new { optionText = "Hacked", isCorrect = true, displayOrder = 1 });
        await AssertMissingAsync(admin, HttpMethod.Patch, $"/api/questions/{theirs.Question}/correct-option", questionMissing,
            new { correctOptionId = theirs.Option });
        await AssertMissingAsync(admin, HttpMethod.Put, $"/api/questions/{theirs.Question}/options/order", questionMissing,
            new { orderedIds = new[] { theirs.Option } });
        await AssertMissingAsync(admin, HttpMethod.Delete, $"/api/question-options/{theirs.Option}", optionMissing);

        // ---- activate
        await AssertMissingAsync(admin, HttpMethod.Patch, $"/api/quizzes/{theirs.Quiz}/active?isActive=true", quizMissing(theirs.Quiz));
        await AssertMissingAsync(admin, HttpMethod.Patch, $"/api/quizzes/{kidsQuiz}/active?isActive=true", quizMissing(kidsQuiz));
        await AssertMissingAsync(admin, HttpMethod.Patch, $"/api/questions/{theirs.Question}/active?isActive=true", questionMissing);

        // ---- move or plant: the TARGET is checked
        await AssertMissingAsync(admin, HttpMethod.Post, "/api/quizzes", $"الدرس رقم {other.Lesson} غير موجود",
            new { title = "Planted", quizType = "LessonQuiz", lessonId = other.Lesson });
        await AssertMissingAsync(admin, HttpMethod.Post, "/api/quizzes", $"المستوى رقم {other.Chapter} غير موجود",
            new { title = "Planted", quizType = "LevelSkip", levelId = other.Chapter });
        await AssertMissingAsync(admin, HttpMethod.Post, "/api/quizzes", $"الدرس رقم {kidsLesson} غير موجود",
            new { title = "Planted", quizType = "LessonReview", lessonId = kidsLesson });
        await AssertMissingAsync(admin, HttpMethod.Post, "/api/questions", quizMissing(theirs.Quiz),
            new { quizId = theirs.Quiz, questionText = "Planted?", difficulty = "Medium", displayOrder = 9, points = 1 });
        await AssertMissingAsync(admin, HttpMethod.Post, "/api/question-options", questionMissing,
            new { questionId = theirs.Question, optionText = "Planted", isCorrect = false, displayOrder = 9 });

        // A quiz never moves: its lesson and type are not part of an update, so naming
        // another university's lesson changes nothing.
        var (moved, kept) = await admin.PutAsync($"/api/quizzes/{own.Quiz}",
            new { title = "Still mine", isActive = false, quizType = "LessonQuiz", lessonId = other.Lesson });
        Assert.True(moved == HttpStatusCode.OK, kept.ToString());
        Assert.Equal(mine.Lesson, kept.GetProperty("lessonId").GetInt32());

        // ---- nothing of theirs changed
        var (_, untouched) = await platform.GetAsync($"/api/questions?quizId={theirs.Quiz}");
        var question = untouched.EnumerateArray().Single();
        Assert.Equal("What is the unit of resistance?", question.GetProperty("questionText").GetString());
        Assert.Equal(2, question.GetProperty("options").GetArrayLength());
        Assert.False((await platform.GetAsync($"/api/quizzes/{theirs.Quiz}")).Data.GetProperty("isActive").GetBoolean());

        // A University admin whose appointment is removed is out of scope at once, even
        // with the old token.
        await platform.OkAsync(HttpMethod.Delete, $"/api/admin/academics/universities/{mine.University}/admins/{admin.UserId}");
        await AssertMissingAsync(admin, HttpMethod.Get, $"/api/quizzes/{own.Quiz}", quizMissing(own.Quiz));
        Assert.Equal(0, (await admin.GetAsync("/api/quizzes")).Data.GetProperty("totalCount").GetInt32());
    }

    // ======================================================================= 3. the platform's own

    [SqlFact]
    public async Task StandaloneAndPlacementQuizzesAndTaxonomyWritesStayThePlatformAdmins()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform);
        var admin = campus.Admin;

        var standalone = await CreatedAsync(platform, "/api/quizzes", new { title = "General knowledge", quizType = "Standalone" });
        var placement = await CreatedAsync(platform, "/api/quizzes", new { title = "Placement draft", quizType = "Placement" });

        // Creating one, in any spelling.
        await AssertStatusAsync(admin, HttpMethod.Post, "/api/quizzes", HttpStatusCode.Forbidden, new { title = "X", quizType = "placement" });
        await AssertStatusAsync(admin, HttpMethod.Post, "/api/quizzes", HttpStatusCode.Forbidden, new { title = "X", quizType = "Standalone" });

        // Reaching an existing one.
        foreach (var quiz in new[] { standalone, placement })
        {
            await AssertStatusAsync(admin, HttpMethod.Get, $"/api/quizzes/{quiz}", HttpStatusCode.Forbidden);
            await AssertStatusAsync(admin, HttpMethod.Put, $"/api/quizzes/{quiz}", HttpStatusCode.Forbidden, new { title = "Hacked", isActive = false });
            await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/quizzes/{quiz}/active?isActive=true", HttpStatusCode.Forbidden);
            await AssertStatusAsync(admin, HttpMethod.Get, $"/api/questions?quizId={quiz}", HttpStatusCode.Forbidden);
        }

        await AssertStatusAsync(admin, HttpMethod.Post, "/api/questions", HttpStatusCode.Forbidden,
            new { quizId = standalone, questionText = "X?", difficulty = "Medium", displayOrder = 1, points = 1 });

        // Asking the list for them by name.
        await AssertStatusAsync(admin, HttpMethod.Get, "/api/quizzes?quizType=Placement", HttpStatusCode.Forbidden);
        await AssertStatusAsync(admin, HttpMethod.Get, "/api/quizzes?quizType=standalone", HttpStatusCode.Forbidden);

        // The global taxonomy: a University admin READS it — the topic picker of their own
        // question form — but only the Platform admin writes it.
        var categoryName = $"Cat {Guid.NewGuid():N}"[..20];
        var category = await CreatedAsync(platform, "/api/assessment/categories", new { name = categoryName, sortOrder = 90 });
        var topic = await CreatedAsync(platform, "/api/assessment/topics",
            new { name = $"Topic {Guid.NewGuid():N}"[..24], categoryId = category, learningLevel = "Beginner" });

        var (categoriesStatus, categories) = await admin.GetAsync("/api/assessment/categories");
        Assert.Equal(HttpStatusCode.OK, categoriesStatus);
        Assert.Contains(category, categories.EnumerateArray().Select(c => c.GetProperty("id").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/assessment/categories/{category}")).Status);

        var (topicsStatus, topics) = await admin.GetAsync($"/api/assessment/topics?categoryId={category}");
        Assert.Equal(HttpStatusCode.OK, topicsStatus);
        Assert.Equal(new[] { topic }, topics.EnumerateArray().Select(t => t.GetProperty("id").GetInt32()).ToArray());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/assessment/topics/{topic}")).Status);

        await AssertStatusAsync(admin, HttpMethod.Post, "/api/assessment/categories", HttpStatusCode.Forbidden, new { name = "Hacked", sortOrder = 1 });
        await AssertStatusAsync(admin, HttpMethod.Put, $"/api/assessment/categories/{category}", HttpStatusCode.Forbidden, new { name = "Hacked", sortOrder = 1, isActive = true });
        await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/assessment/categories/{category}/active?isActive=false", HttpStatusCode.Forbidden);
        await AssertStatusAsync(admin, HttpMethod.Post, "/api/assessment/topics", HttpStatusCode.Forbidden, new { name = "Hacked", categoryId = category, learningLevel = "Beginner" });
        await AssertStatusAsync(admin, HttpMethod.Put, $"/api/assessment/topics/{topic}", HttpStatusCode.Forbidden, new { name = "Hacked", categoryId = category, learningLevel = "Beginner", isActive = true });
        await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/assessment/topics/{topic}/active?isActive=false", HttpStatusCode.Forbidden);

        // The Platform admin keeps all of it; a learner none of it.
        Assert.Equal(HttpStatusCode.OK, (await platform.GetAsync($"/api/quizzes/{placement}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await platform.GetAsync("/api/quizzes?quizType=Standalone")).Status);
        Assert.Equal(HttpStatusCode.OK, (await platform.GetAsync("/api/assessment/categories")).Status);

        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/quizzes")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/assessment/categories")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/assessment/topics")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/questions?quizId={standalone}")).Status);
    }

    // ======================================================================= 4. activation rules

    [SqlFact]
    public async Task AUniversityAdminActivatesUnderEveryExistingRule()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform);
        var admin = campus.Admin;

        var quiz = await CreatedAsync(admin, "/api/quizzes", new { title = "Ohm quiz", quizType = "LessonQuiz", lessonId = campus.Lesson });
        var question = await CreatedAsync(admin, "/api/questions", new
        {
            quizId = quiz, questionText = "Which is a conductor?", questionType = "MultipleChoice", difficulty = "Easy", displayOrder = 1, points = 1
        });

        // A picture needs a description for the AI.
        await AssertStatusAsync(admin, HttpMethod.Post, "/api/questions", HttpStatusCode.BadRequest, new
        {
            quizId = quiz, questionText = "What is shown?", imageUrl = "/uploads/lessons/x.png", difficulty = "Easy", displayOrder = 2, points = 1
        });

        // One option: not answerable yet.
        await CreatedAsync(admin, "/api/question-options", new { questionId = question, optionText = "Copper", isCorrect = false, displayOrder = 1 });
        var (one, oneWhy) = await CallAsync(admin, HttpMethod.Patch, $"/api/questions/{question}/active?isActive=true");
        Assert.Equal(HttpStatusCode.BadRequest, one);
        Assert.Contains("اختيارين على الأقل", oneWhy);

        // Two options, none correct: still not.
        var rubber = await CreatedAsync(admin, "/api/question-options", new { questionId = question, optionText = "Rubber", isCorrect = false, displayOrder = 2 });
        var (none, noneWhy) = await CallAsync(admin, HttpMethod.Patch, $"/api/questions/{question}/active?isActive=true");
        Assert.Equal(HttpStatusCode.BadRequest, none);
        Assert.Contains("إجابة صحيحة واحدة بالضبط", noneWhy);

        // An option picture needs a description too.
        await AssertStatusAsync(admin, HttpMethod.Put, $"/api/question-options/{rubber}", HttpStatusCode.BadRequest,
            new { optionText = "Rubber", imageUrl = "/uploads/lessons/rubber.png", isCorrect = false, displayOrder = 2 });

        // A level-skip challenge samples its lessons' quizzes and owns no questions.
        var skip = await CreatedAsync(admin, "/api/quizzes", new { title = "Skip", quizType = "LevelSkip", levelId = campus.Chapter });
        await AssertStatusAsync(admin, HttpMethod.Post, "/api/questions", HttpStatusCode.BadRequest,
            new { quizId = skip, questionText = "X?", difficulty = "Medium", displayOrder = 1, points = 1 });

        // Made answerable: activated; and the only correct answer of an active question
        // cannot be taken away.
        var (_, options) = await admin.GetAsync($"/api/question-options?questionId={question}");
        var copper = options.EnumerateArray().Single(o => o.GetProperty("optionText").GetString() == "Copper").GetProperty("id").GetInt32();
        await admin.OkAsync(HttpMethod.Patch, $"/api/questions/{question}/correct-option", new { correctOptionId = copper });
        await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/questions/{question}/active?isActive=true", HttpStatusCode.NoContent);
        await AssertStatusAsync(admin, HttpMethod.Put, $"/api/question-options/{copper}", HttpStatusCode.BadRequest,
            new { optionText = "Copper", isCorrect = false, displayOrder = 1 });
        await AssertStatusAsync(admin, HttpMethod.Delete, $"/api/question-options/{rubber}", HttpStatusCode.BadRequest);

        // One active quiz per lesson: publishing a second retires the first, in scope.
        await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/quizzes/{quiz}/active?isActive=true", HttpStatusCode.NoContent);
        var replacement = await CreatedAsync(admin, "/api/quizzes", new { title = "Ohm quiz v2", quizType = "LessonQuiz", lessonId = campus.Lesson });
        await AssertStatusAsync(admin, HttpMethod.Patch, $"/api/quizzes/{replacement}/active?isActive=true", HttpStatusCode.NoContent);
        Assert.False((await admin.GetAsync($"/api/quizzes/{quiz}")).Data.GetProperty("isActive").GetBoolean());
    }

    // ======================================================================= 5. one quiz per import key

    [SqlFact]
    public async Task TheImportedQuizWriterCreatesOneQuizPerImportKey()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform);
        var key = $"import:{Guid.NewGuid():N}:lesson:{campus.Lesson}";

        IReadOnlyList<ImportedQuestion> Questions() =>
        [
            new("What is the unit of resistance?", "MultipleChoice", ["Volt", "Ohm"], 1, 3),
            new("Current flows from negative to positive", "TrueFalse", ["True", "False"], 1, 3)
        ];

        async Task<ImportedQuizResult> WriteAsync(string? importKey, int lessonId)
        {
            using var scope = App.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IImportedQuestionWriter>()
                .CreateDraftLessonQuizAsync(lessonId, "Imported", Questions(), importKey);
        }

        var first = await WriteAsync(key, campus.Lesson);
        var again = await WriteAsync(key, campus.Lesson);

        Assert.Equal(first.QuizId, again.QuizId);
        Assert.Equal(first.QuestionIds, again.QuestionIds);
        Assert.Equal(2, first.QuestionIds.Count);

        // Two retries racing on a fresh key still make one quiz.
        var raceKey = key + ":race";
        var racers = await Task.WhenAll(WriteAsync(raceKey, campus.Lesson), WriteAsync(raceKey, campus.Lesson));
        Assert.Equal(racers[0].QuizId, racers[1].QuizId);

        // No key: every call creates its own, as before.
        var unkeyed = await WriteAsync(null, campus.Lesson);
        Assert.NotEqual(first.QuizId, unkeyed.QuizId);

        // A key names its lesson; reusing it for another is a caller's bug, not a quiz.
        await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(key, campus.Lesson + 1));

        using var check = App.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<AssessmentDbContext>();
        Assert.Equal(1, await db.Quizzes.CountAsync(q => q.ImportKey == key));
        Assert.Equal(1, await db.Quizzes.CountAsync(q => q.ImportKey == raceKey));
        Assert.Equal(2, await db.Questions.CountAsync(q => q.QuizId == first.QuizId));
        Assert.All(await db.Questions.Where(q => q.QuizId == first.QuizId).ToListAsync(), q => Assert.False(q.IsActive));
    }

    [SqlFact]
    public async Task LosingTheImportKeyRaceReturnsTheWinnersQuiz()
    {
        // The race above depends on timing; this one does not. Another request commits the
        // same key between this one's lookup and its save — exactly the window the unique
        // index guards — and the loser must hand back the winner's quiz, not fail.
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform);
        var key = $"import:{Guid.NewGuid():N}:lost-race";
        IReadOnlyList<ImportedQuestion> questions =
        [
            new("Which law relates V, I and R?", "MultipleChoice", ["Ohm", "Kirchhoff", "Faraday"], 0, 1),
            new("A diode conducts both ways", "TrueFalse", ["True", "False"], 1, 1)
        ];

        ImportedQuizResult? winner = null;
        var commitsFirst = new BeforeFirstSave(async () =>
        {
            using var other = App.Services.CreateScope();
            winner = await other.ServiceProvider.GetRequiredService<IImportedQuestionWriter>()
                .CreateDraftLessonQuizAsync(campus.Lesson, "Winner", questions, key);
        });

        using var scope = App.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AssessmentDbContext>>();
        await using var db = new AssessmentDbContext(
            new DbContextOptionsBuilder<AssessmentDbContext>(options).AddInterceptors(commitsFirst).Options);

        var loser = await new ImportedQuestionWriter(db).CreateDraftLessonQuizAsync(campus.Lesson, "Loser", questions, key);

        Assert.NotNull(winner);
        Assert.Equal(winner!.QuizId, loser.QuizId);
        Assert.Equal(winner.QuestionIds, loser.QuestionIds);
        Assert.Empty(db.ChangeTracker.Entries());   // nothing of the loser's is left to save later
        Assert.Equal(1, await db.Quizzes.CountAsync(q => q.ImportKey == key));
    }

    /// <summary>Runs something once, just before the context's first save.</summary>
    private sealed class BeforeFirstSave(Func<Task> action) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await action();
            }

            return result;
        }
    }
}
