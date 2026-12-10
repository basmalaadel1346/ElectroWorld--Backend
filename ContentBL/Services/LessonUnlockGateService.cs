using ContentBL.Interfaces;
using Shared.Content;

namespace ContentBL.Services;

/// <summary>
/// <see cref="ILessonUnlockGate"/> for the modules that cannot see ContentBL: the same answer
/// <see cref="ILearningProgressService.GetLessonAccessAsync"/> gives the learner's own
/// screens, so the padlock cannot disagree with itself.
/// </summary>
public sealed class LessonUnlockGateService : ILessonUnlockGate
{
    private readonly ILearningProgressService _progress;

    public LessonUnlockGateService(ILearningProgressService progress) => _progress = progress;

    public async Task<LessonLock> CheckAsync(
        LessonGateActor actor, int lessonId, CancellationToken cancellationToken = default)
    {
        if (!actor.IsLearner)
            return LessonLock.Open;

        var access = await _progress.GetLessonAccessAsync(actor.UserId, lessonId, cancellationToken);

        // A lesson this learner may not see — a draft, or a chapter they never started — is
        // the caller's own 404. Answering "locked" would confirm the draft exists.
        if (!access.IsSuccess)
            return LessonLock.Open;

        return access.Value!.IsUnlocked
            ? LessonLock.Open
            : LessonLock.Locked(access.Value.Message);
    }
}
