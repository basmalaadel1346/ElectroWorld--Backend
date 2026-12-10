using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentBL.Services;
using Shared.Common.Results;
using Shared.Content;

namespace Content.Tests;

/// <summary>
/// The padlock other modules ask about: one answer, the Content module's own.
///
/// It exists because the lock used to be enforced on one door only — GET the lesson —
/// while the three paths that write (progress, the quiz header, starting an attempt)
/// walked straight past it, so a learner could finish a course without opening a lesson.
/// </summary>
public class LessonUnlockGateTests
{
    private static readonly LessonAccessResponse LockedLesson =
        new(1003, false, false, 1002, "الدائرة الكهربية", null,
            LessonAccessReasons.PreviousLessonQuizNotPassed,
            "لازم تنجح في اختبار درس \"الدائرة الكهربية\" الأول عشان تفتح الدرس ده.");

    private static LessonUnlockGateService Gate(Result<LessonAccessResponse> answer) =>
        new(new StubProgress(answer));

    [Fact]
    public async Task ALockedLessonIsRefused_WithTheMessageTheAccessEndpointGives()
    {
        var answer = await Gate(Result<LessonAccessResponse>.Success(LockedLesson))
            .CheckAsync(new LessonGateActor(Guid.NewGuid(), IsLearner: true), 1003);

        Assert.False(answer.IsUnlocked);
        Assert.Equal(LockedLesson.Message, answer.Message);
    }

    [Fact]
    public async Task AnUnlockedLessonIsAllowed()
    {
        var unlocked = LockedLesson with
        {
            IsUnlocked = true,
            Reason = LessonAccessReasons.Unlocked,
            Message = "الدرس متاح، يلا نبدأ!"
        };

        var answer = await Gate(Result<LessonAccessResponse>.Success(unlocked))
            .CheckAsync(new LessonGateActor(Guid.NewGuid(), IsLearner: true), 1003);

        Assert.True(answer.IsUnlocked);
    }

    [Fact]
    public async Task ALessonTheLearnerCannotSeeIsLeftToTheCallersOwn404()
    {
        // A draft, or a chapter they never started: answering "locked" would confirm the
        // lesson exists, which is exactly what must not leak.
        var answer = await Gate(Result<LessonAccessResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound))
            .CheckAsync(new LessonGateActor(Guid.NewGuid(), IsLearner: true), 1003);

        Assert.True(answer.IsUnlocked);
    }

    [Fact]
    public async Task AParentOrAnAdminIsNotOnTheLadder()
    {
        var answer = await Gate(Result<LessonAccessResponse>.Success(LockedLesson))
            .CheckAsync(new LessonGateActor(Guid.NewGuid(), IsLearner: false), 1003);

        Assert.True(answer.IsUnlocked);
    }

    /// <summary>Only the access question matters to the gate; the rest is not its business.</summary>
    private sealed class StubProgress : ILearningProgressService
    {
        private readonly Result<LessonAccessResponse> _answer;

        public StubProgress(Result<LessonAccessResponse> answer) => _answer = answer;

        public Task<Result<List<int>>> GetCompletedLessonIdsAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult(Result<List<int>>.Success([]));

        public Task<Result<LessonProgressStatusResponse>> GetLessonProgressAsync(
            Guid userId, int lessonId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Result<LessonProgressResponse>> MarkLessonCompleteAsync(
            Guid userId, int lessonId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Result<LessonAccessResponse>> GetLessonAccessAsync(
            Guid userId, int lessonId, CancellationToken ct = default) =>
            Task.FromResult(_answer);

        public Task<Result<List<LessonAccessResponse>>> GetLevelAccessAsync(
            Guid userId, int levelId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
