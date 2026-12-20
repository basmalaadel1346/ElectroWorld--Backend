using System.Net;
using System.Text.Json;
using Shared.Users;

namespace Integration.Tests;

internal sealed record Campus(
    int University, int Faculty, int Year, int Subject, int Book, int[] Chapters, int[] Lessons)
{
    internal int Chapter => Chapters[0];

    internal int Lesson => Lessons[0];
}

internal static class GateFixtures
{
    internal static Task<Campus> CampusAsync(ApiClient platform, string label) =>
        CampusAsync(platform, label, 1);

    internal static async Task<Campus> CampusAsync(ApiClient platform, string label, int chapters)
    {
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"g-{label}-{Guid.NewGuid():N}"[..30], name = $"Level gate {label}" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties",
            new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years",
            new { kind = "First", hasDepartments = false });
        var subject = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects",
            new { title = $"Circuits {label}" });
        var book = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "book", title = "Circuit Analysis", academicYear = 2026, instructorName = "Dr A", instructorRole = "Doctor" });

        var levelIds = new List<int>();
        var lessonIds = new List<int>();

        for (var number = 1; number <= chapters; number++)
        {
            var chapter = await platform.CreateAsync("/api/content/levels",
                new { title = $"Chapter {number}", trackId = subject });
            var lesson = await platform.CreateAsync("/api/content/lessons",
                new { levelId = chapter, title = $"Lesson {number}", referenceId = book });

            levelIds.Add(chapter);
            lessonIds.Add(lesson);
        }

        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/references/{book}/status",
            new { status = "Published" });
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{subject}/status",
            new { status = "Published" });

        foreach (var lesson in lessonIds)
            await platform.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{lesson}/publish", new { isPublished = true });

        return new Campus(university, faculty, year, subject, book, [.. levelIds], [.. lessonIds]);
    }

    internal static async Task<ApiClient> StudentOfAsync(VoltApp app, Campus campus)
    {
        var student = await app.SignInAsync(AppRoles.Child, "UniversityStudent", age: 20);

        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = campus.University, facultyId = campus.Faculty, studyYearId = campus.Year });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{campus.Subject}",
            new { referenceId = campus.Book });

        return student;
    }

    internal static async Task<int> CreatedAsync(ApiClient client, string url, object body)
    {
        var (status, data) = await client.PostAsync(url, body);

        Assert.True(status == HttpStatusCode.Created, $"POST {url} → {(int)status}: {data}");

        return data.GetProperty("id").GetInt32();
    }

    internal static async Task NoContentAsync(ApiClient client, HttpMethod method, string url)
    {
        var (status, data) = await client.SendAsync(method, url);

        Assert.True(status == HttpStatusCode.NoContent, $"{method} {url} → {(int)status}: {data}");
    }

    internal static async Task<(HttpStatusCode Status, string? Message)> CallAsync(
        ApiClient client, HttpMethod method, string url)
    {
        using var request = new HttpRequestMessage(method, url);
        using var response = await client.Http.SendAsync(request);

        var text = await response.Content.ReadAsStringAsync();

        if (string.IsNullOrWhiteSpace(text))
            return (response.StatusCode, null);

        using var json = JsonDocument.Parse(text);

        return (response.StatusCode,
            json.RootElement.TryGetProperty("message", out var message) ? message.GetString() : null);
    }

    internal static async Task<(int Quiz, List<(int Question, int CorrectOption)> Questions)> LevelAssessmentAsync(
        ApiClient author, int levelId, int count)
    {
        var quiz = await CreatedAsync(author, "/api/quizzes",
            new { title = $"Assessment of level {levelId}", quizType = "LevelAssessment", levelId });

        var questions = await QuestionsAsync(author, quiz, count);

        await NoContentAsync(author, HttpMethod.Patch, $"/api/quizzes/{quiz}/active?isActive=true");

        return (quiz, questions);
    }

    internal static async Task<int> LevelSkipQuizAsync(ApiClient author, int levelId)
    {
        var quiz = await CreatedAsync(author, "/api/quizzes",
            new { title = $"Skip level {levelId}", quizType = "LevelSkip", levelId });

        await NoContentAsync(author, HttpMethod.Patch, $"/api/quizzes/{quiz}/active?isActive=true");

        return quiz;
    }

    internal static async Task<(int Quiz, List<(int Question, int CorrectOption)> Questions)> LessonQuizAsync(
        ApiClient author, int lessonId, int count)
    {
        var quiz = await CreatedAsync(author, "/api/quizzes",
            new { title = $"Quiz of lesson {lessonId}", quizType = "LessonQuiz", lessonId });

        var questions = await QuestionsAsync(author, quiz, count);

        await NoContentAsync(author, HttpMethod.Patch, $"/api/quizzes/{quiz}/active?isActive=true");

        return (quiz, questions);
    }

    internal static async Task<List<(int Question, int CorrectOption)>> QuestionsAsync(
        ApiClient author, int quiz, int count)
    {
        var questions = new List<(int Question, int CorrectOption)>();

        for (var number = 1; number <= count; number++)
        {
            var question = await CreatedAsync(author, "/api/questions", new
            {
                quizId = quiz,
                questionText = $"Question {number} of quiz {quiz}?",
                questionType = "MultipleChoice",
                difficulty = "Medium",
                displayOrder = number,
                points = 1
            });

            var correct = await CreatedAsync(author, "/api/question-options",
                new { questionId = question, optionText = "Right", isCorrect = true, displayOrder = 1 });

            await CreatedAsync(author, "/api/question-options",
                new { questionId = question, optionText = "Wrong", isCorrect = false, displayOrder = 2 });
            await NoContentAsync(author, HttpMethod.Patch, $"/api/questions/{question}/active?isActive=true");

            questions.Add((question, correct));
        }

        return questions;
    }

    internal static async Task<long> StartAsync(ApiClient student, int quiz)
    {
        var (started, attempt) = await student.PostAsync($"/api/quiz-attempts?quizId={quiz}");
        Assert.True(started == HttpStatusCode.Created, $"status={(int)started}");

        return attempt.GetProperty("attemptId").GetInt64();
    }

    internal static async Task TakeAsync(
        ApiClient student, int quiz, List<(int Question, int CorrectOption)> questions)
    {
        var attemptId = await StartAsync(student, quiz);

        await SubmitAsync(student, attemptId, questions);
    }

    internal static async Task SubmitAsync(
        ApiClient student, long attemptId, List<(int Question, int CorrectOption)> questions)
    {
        var answers = questions
            .Select(q => new { questionId = q.Question, selectedOptionId = q.CorrectOption })
            .ToList();

        var (submitted, result) = await student.PostAsync(
            $"/api/quiz-attempts/{attemptId}/submit",
            new { answers, essayAnswers = Array.Empty<object>() });

        Assert.True(submitted == HttpStatusCode.OK, result.ToString());
    }

    internal static async Task<int> TotalXpAsync(ApiClient student)
    {
        var (status, progress) = await student.GetAsync("/api/user-topic-stats");

        if (status != HttpStatusCode.OK)
        {
            using var response = await student.Http.GetAsync("/api/user-topic-stats");
            var body = await response.Content.ReadAsStringAsync();
            Assert.Fail($"GET /api/user-topic-stats → {(int)status}: {body}");
        }

        return progress.GetProperty("totalXp").GetInt32();
    }
}
