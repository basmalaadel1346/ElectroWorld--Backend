using System.Net;
using ContentDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Users;
using static Integration.Tests.GateFixtures;

namespace Integration.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class LevelGateTests : IDisposable
{
    private readonly VoltApp? _app;
    private readonly List<int> _isolatedKidsTrackIds = [];

    public LevelGateTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString, new Dictionary<string, string?>
            {
                ["Assessment:LevelSkipQuestionCount"] = "3"
            });
    }

    public void Dispose()
    {
        if (_app is null)
            return;

        try
        {
            if (_isolatedKidsTrackIds.Count > 0)
            {
                using var scope = App.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
                var tracks = db.Tracks.Where(t => _isolatedKidsTrackIds.Contains(t.Id)).ToList();

                foreach (var track in tracks)
                    track.IsActive = false;

                db.SaveChanges();
            }
        }
        finally
        {
            _app.Dispose();
        }
    }

    private VoltApp App => _app!;

    private async Task<int> NewKidsTrackAsync()
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        var track = new ContentDA.Entities.Track
        {
            Code = $"gate-{Guid.NewGuid():N}",
            LearnerType = ContentDA.Entities.LearnerTypes.Child,
            Title = "Level gate test track",
            IsActive = true
        };

        db.Tracks.Add(track);
        await db.SaveChangesAsync();
        _isolatedKidsTrackIds.Add(track.Id);

        return track.Id;
    }

    private static async Task<(int Level, int Lesson)> NewKidsLevelAsync(
        ApiClient platform, int trackId, string title)
    {
        var level = await platform.CreateAsync("/api/content/levels", new { title = title, trackId });
        var lesson = await platform.CreateAsync("/api/content/lessons", new { levelId = level, title = $"Lesson of {title}" });

        await platform.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{lesson}/publish", new { isPublished = true });

        return (level, lesson);
    }

    private async Task<bool> LessonUnlockedAsync(ApiClient child, int levelId)
    {
        var (status, access) = await child.GetAsync($"/api/content/levels/{levelId}/access");

        Assert.True(status == HttpStatusCode.OK, access.ToString());

        return access.EnumerateArray().Single().GetProperty("isUnlocked").GetBoolean();
    }

    private async Task<(int Chapters, int Lessons)> CreditRowsAsync(Guid userId, int levelId, int lessonId)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();

        return (await db.ChapterCompletions.CountAsync(c => c.UserId == userId && c.LevelId == levelId),
                await db.LearningProgresses.CountAsync(p => p.UserId == userId && p.LessonId == lessonId));
    }

    private async Task DeleteCreditAsync(Guid userId, int levelId, int lessonId)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();

        db.ChapterCompletions.RemoveRange(
            await db.ChapterCompletions.Where(c => c.UserId == userId && c.LevelId == levelId).ToListAsync());
        db.LearningProgresses.RemoveRange(
            await db.LearningProgresses.Where(p => p.UserId == userId && p.LessonId == lessonId).ToListAsync());

        await db.SaveChangesAsync();
    }

    [SqlFact]
    public async Task ALockedLevelsAssessmentAndItsLessonsOpenOnceThePreviousLevelsLessonsArePassed()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var label = Guid.NewGuid().ToString("N")[..8];
        var kidsTrack = await NewKidsTrackAsync();

        var (_, firstLesson) = await NewKidsLevelAsync(platform, kidsTrack, $"Gate world one {label}");
        var (second, secondLesson) = await NewKidsLevelAsync(platform, kidsTrack, $"Gate world two {label}");

        var (lessonQuiz, lessonQuestions) = await LessonQuizAsync(platform, firstLesson, 1);
        await LessonQuizAsync(platform, secondLesson, 1);
        var (secondQuiz, _) = await LevelAssessmentAsync(platform, second, 1);

        var child = await App.SignInAsync(AppRoles.Child);
        await child.OkAsync(HttpMethod.Put, "/api/content/learner-type", new { learnerType = "Child", trackId = kidsTrack });

        Assert.False(await LessonUnlockedAsync(child, second));

        var (refused, refusal) = await CallAsync(child, HttpMethod.Post, $"/api/quiz-attempts?quizId={secondQuiz}");

        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Contains("مقفول", refusal);

        await TakeAsync(child, lessonQuiz, lessonQuestions);

        Assert.True(await LessonUnlockedAsync(child, second));

        var (allowed, attempt) = await child.PostAsync($"/api/quiz-attempts?quizId={secondQuiz}");

        Assert.True(allowed == HttpStatusCode.Created, attempt.ToString());
        Assert.Single(attempt.GetProperty("questions").EnumerateArray());
    }

    [SqlFact]
    public async Task AnEmptyLevelIsNotCompleted_AndDoesNotUnlockTheLevelAfterIt()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var label = Guid.NewGuid().ToString("N")[..8];
        var kidsTrack = await NewKidsTrackAsync();

        var (_, firstLesson) = await NewKidsLevelAsync(platform, kidsTrack, $"Gate world one {label}");
        var empty = await platform.CreateAsync("/api/content/levels", new { title = $"Gate world empty {label}", trackId = kidsTrack });
        var (third, thirdLesson) = await NewKidsLevelAsync(platform, kidsTrack, $"Gate world three {label}");

        var (lessonQuiz, lessonQuestions) = await LessonQuizAsync(platform, firstLesson, 1);
        await LessonQuizAsync(platform, thirdLesson, 1);
        var (thirdQuiz, _) = await LevelAssessmentAsync(platform, third, 1);

        var child = await App.SignInAsync(AppRoles.Child);
        await child.OkAsync(HttpMethod.Put, "/api/content/learner-type", new { learnerType = "Child", trackId = kidsTrack });

        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync($"/api/content/levels/{empty}")).Status);

        var (refused, refusal) = await CallAsync(child, HttpMethod.Post, $"/api/quiz-attempts?quizId={thirdQuiz}");

        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Contains("مقفول", refusal);

        await TakeAsync(child, lessonQuiz, lessonQuestions);

        var (allowed, attempt) = await child.PostAsync($"/api/quiz-attempts?quizId={thirdQuiz}");

        Assert.True(allowed == HttpStatusCode.Created, attempt.ToString());
    }

    [SqlFact]
    public async Task AnotherSubjectsLevelAssessmentIsNotFound_EvenByItsQuizId()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var label = Guid.NewGuid().ToString("N")[..8];

        var mine = await CampusAsync(platform, $"mine{label}", 1);
        var theirs = await CampusAsync(platform, $"theirs{label}", 1);

        var (theirQuiz, _) = await LevelAssessmentAsync(platform, theirs.Chapters[0], 1);

        var student = await StudentOfAsync(App, mine);

        var (status, _) = await CallAsync(student, HttpMethod.Post, $"/api/quiz-attempts?quizId={theirQuiz}");
        var (card, _) = await CallAsync(student, HttpMethod.Get, $"/api/quizzes/for-level/{theirs.Chapters[0]}");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(HttpStatusCode.NotFound, card);
    }

    [SqlFact]
    public async Task TwoLearnersDoNotShareTheCachedLevelQuiz()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var label = Guid.NewGuid().ToString("N")[..8];

        var mine = await CampusAsync(platform, $"cachemine{label}", 1);
        var theirs = await CampusAsync(platform, $"cachetheirs{label}", 1);

        await LevelAssessmentAsync(platform, mine.Chapters[0], 1);

        var insider = await StudentOfAsync(App, mine);
        var outsider = await StudentOfAsync(App, theirs);

        var (first, card) = await insider.GetAsync($"/api/quizzes/for-level/{mine.Chapters[0]}");
        Assert.True(first == HttpStatusCode.OK, card.ToString());

        var (second, _) = await outsider.GetAsync($"/api/quizzes/for-level/{mine.Chapters[0]}");

        Assert.Equal(HttpStatusCode.NotFound, second);
    }

    [SqlFact]
    public async Task ALevelSkipIsRefusedForALevelTheLearnerHasNotReached()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var label = Guid.NewGuid().ToString("N")[..8];

        var campus = await CampusAsync(platform, $"skip{label}", 3);
        var student = await StudentOfAsync(App, campus);

        await LessonQuizAsync(platform, campus.Lessons[0], 3);
        await LessonQuizAsync(platform, campus.Lessons[2], 3);
        await LevelSkipQuizAsync(platform, campus.Chapters[0]);
        await LevelSkipQuizAsync(platform, campus.Chapters[2]);

        var (refused, refusal) = await CallAsync(student, HttpMethod.Post,
            $"/api/level-skip/{campus.Chapters[2]}/start");

        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Contains("تتخطى", refusal);

        var (status, far) = await student.GetAsync($"/api/level-skip/{campus.Chapters[2]}");

        Assert.True(status == HttpStatusCode.OK, far.ToString());
        Assert.Equal("Unavailable", far.GetProperty("status").GetString());
        Assert.Equal("LevelNotReached", far.GetProperty("unavailableReason").GetString());

        var (current, currentStatus) = await student.GetAsync($"/api/level-skip/{campus.Chapters[0]}");

        Assert.True(current == HttpStatusCode.OK, currentStatus.ToString());
        Assert.Equal("Available", currentStatus.GetProperty("status").GetString());
    }

    [SqlFact]
    public async Task ALevelSkipIsAllowedForTheLevelAfterTheCurrentOne_AndRefusedForACompletedLevel()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var label = Guid.NewGuid().ToString("N")[..8];

        var campus = await CampusAsync(platform, $"reach{label}", 3);
        var student = await StudentOfAsync(App, campus);

        await LessonQuizAsync(platform, campus.Lessons[1], 3);
        await LevelSkipQuizAsync(platform, campus.Chapters[0]);
        await LevelSkipQuizAsync(platform, campus.Chapters[1]);

        await student.OkAsync(HttpMethod.Post, $"/api/content/chapters/{campus.Chapters[0]}/complete");

        var (next, paper) = await student.PostAsync($"/api/level-skip/{campus.Chapters[1]}/start");
        Assert.True(next == HttpStatusCode.OK, paper.ToString());

        var (completed, refusal) = await CallAsync(student, HttpMethod.Post,
            $"/api/level-skip/{campus.Chapters[0]}/start");

        Assert.Equal(HttpStatusCode.BadRequest, completed);
        Assert.Contains("تتخطى", refusal);
    }

    [SqlFact]
    public async Task ASkippedLevelIsCreditedOnce_AndReadingTheResultRepairsAMissingCredit()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var label = Guid.NewGuid().ToString("N")[..8];

        var campus = await CampusAsync(platform, $"credit{label}", 2);
        var student = await StudentOfAsync(App, campus);

        var chapter = campus.Chapters[0];
        var lesson = campus.Lessons[0];

        var (_, questions) = await LessonQuizAsync(platform, lesson, 3);
        await LevelSkipQuizAsync(platform, chapter);

        var (started, paper) = await student.PostAsync($"/api/level-skip/{chapter}/start");
        Assert.True(started == HttpStatusCode.OK, paper.ToString());

        var attemptId = paper.GetProperty("attemptId").GetInt64();
        var asked = paper.GetProperty("questions").EnumerateArray()
            .Select(q => q.GetProperty("questionId").GetInt32())
            .ToList();
        var options = questions.ToDictionary(q => q.Question, q => q.CorrectOption);
        var answers = asked.Select(id => (Question: id, CorrectOption: options[id])).ToList();

        await SubmitAsync(student, attemptId, answers);

        Assert.Equal((1, 1), await CreditRowsAsync(student.UserId, chapter, lesson));

        await SubmitAsync(student, attemptId, answers);
        Assert.Equal((1, 1), await CreditRowsAsync(student.UserId, chapter, lesson));

        await DeleteCreditAsync(student.UserId, chapter, lesson);
        Assert.Equal((0, 0), await CreditRowsAsync(student.UserId, chapter, lesson));

        var (repaired, result) = await student.GetAsync($"/api/quiz-attempts/{attemptId}/result");

        Assert.True(repaired == HttpStatusCode.OK, result.ToString());
        Assert.Equal((1, 1), await CreditRowsAsync(student.UserId, chapter, lesson));
    }
}
