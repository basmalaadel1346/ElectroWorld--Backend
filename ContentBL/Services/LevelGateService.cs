using ContentDA.Interfaces;
using Shared.Content;

namespace ContentBL.Services;

public sealed class LevelGateService : ILevelUnlockGate
{
    private const string SkipRefused =
        "مينفعش تتخطى المستوى ده من هنا. تقدر تتخطى المستوى اللي إنت فيه أو اللي بعده بس.";

    private readonly ILevelRepository _levels;
    private readonly ITrackRepository _tracks;
    private readonly ILearnerEnrollmentRepository _enrollments;
    private readonly LevelLadderService _ladder;

    public LevelGateService(
        ILevelRepository levels,
        ITrackRepository tracks,
        ILearnerEnrollmentRepository enrollments,
        LevelLadderService ladder)
    {
        _levels = levels;
        _tracks = tracks;
        _enrollments = enrollments;
        _ladder = ladder;
    }

    public Task<LevelGate> CheckAsync(
        LessonGateActor actor, int levelId, CancellationToken cancellationToken = default) =>
        EvaluateAsync(actor, levelId, forSkip: false, cancellationToken);

    public Task<LevelGate> CheckSkipAsync(
        LessonGateActor actor, int levelId, CancellationToken cancellationToken = default) =>
        EvaluateAsync(actor, levelId, forSkip: true, cancellationToken);

    private async Task<LevelGate> EvaluateAsync(
        LessonGateActor actor, int levelId, bool forSkip, CancellationToken cancellationToken)
    {
        if (!actor.IsLearner)
            return await _levels.GetByIdAsync(levelId, cancellationToken) is null
                ? LevelGate.Hidden
                : LevelGate.Open;

        var level = await _levels.GetVisibleByIdAsync(levelId, actor.UserId, cancellationToken);

        if (level?.TrackId is not int trackId)
            return LevelGate.Hidden;

        var track = await _tracks.GetByIdAsync(trackId, cancellationToken);

        if (track is null
            || await _enrollments.GetAsync(actor.UserId, trackId, cancellationToken) is not { } enrollment
            || !string.Equals(enrollment.LearnerType, track.LearnerType, StringComparison.OrdinalIgnoreCase))
            return LevelGate.Hidden;

        var ladder = await _ladder.OfAsync(actor.UserId, track, cancellationToken);
        var rung = ladder.RungOf(levelId);

        if (rung is null)
            return LevelGate.Hidden;

        if (forSkip)
            return rung.Index == ladder.CurrentIndex || rung.Index == ladder.CurrentIndex + 1
                ? LevelGate.Open
                : LevelGate.Locked(SkipRefused);

        if (track.AllowsSelfDeclaredSkip || rung.IsCompleted || rung.PreviousCompleted)
            return LevelGate.Open;

        return LevelGate.Locked(
            $"المستوى ده مقفول، لازم تخلّص \"{rung.PreviousTitle}\" الأول عشان تفتحه.");
    }
}
