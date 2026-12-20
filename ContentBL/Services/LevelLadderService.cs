using ContentDA.Entities;
using ContentDA.Interfaces;
using Shared.Assessment;

namespace ContentBL.Services;

public sealed class LevelLadderService
{
    private readonly ILevelRepository _levels;
    private readonly ILessonRepository _lessons;
    private readonly IChapterCompletionRepository _chapters;
    private readonly ILessonQuizGate _quizGate;

    public LevelLadderService(
        ILevelRepository levels,
        ILessonRepository lessons,
        IChapterCompletionRepository chapters,
        ILessonQuizGate quizGate)
    {
        _levels = levels;
        _lessons = lessons;
        _chapters = chapters;
        _quizGate = quizGate;
    }

    public async Task<LevelLadder> OfAsync(Guid userId, Track track, CancellationToken ct = default)
    {
        var levels = await _levels.GetByTrackIdAsync(track.Id, ct);

        if (levels.Count == 0)
            return LevelLadder.Empty;

        var levelIds = levels.Select(l => l.Id).ToList();

        var lessons = (await _lessons.GetPublishedAsync(userId, ct))
            .Where(l => levelIds.Contains(l.LevelId))
            .ToList();

        var completed = (await _chapters.GetAsync(userId, levelIds, ct))
            .Select(c => c.LevelId)
            .ToHashSet();

        if (!track.UsesChapters && lessons.Count > 0)
        {
            var passed = await _quizGate.GetPassedLessonIdsAsync(
                userId, lessons.Select(l => l.Id).ToList(), ct);

            foreach (var level in levels)
            {
                var ofLevel = lessons.Where(l => l.LevelId == level.Id).ToList();

                if (ofLevel.Count > 0 && ofLevel.All(l => passed.Contains(l.Id)))
                    completed.Add(level.Id);
            }
        }

        var withLessons = lessons.Select(l => l.LevelId).ToHashSet();

        var shown = levels
            .OrderBy(l => l.Order)
            .ThenBy(l => l.Id)
            .Where(l => withLessons.Contains(l.Id) || completed.Contains(l.Id))
            .ToList();

        var rungs = new List<LadderRung>(shown.Count);

        for (var index = 0; index < shown.Count; index++)
        {
            var level = shown[index];
            var previous = index == 0 ? null : shown[index - 1];

            rungs.Add(new LadderRung(
                level.Id,
                level.Title,
                index,
                previous?.Id,
                previous?.Title,
                previous is null || completed.Contains(previous.Id),
                completed.Contains(level.Id)));
        }

        return new LevelLadder(rungs);
    }
}

public sealed record LevelLadder(IReadOnlyList<LadderRung> Rungs)
{
    public static LevelLadder Empty { get; } = new LevelLadder([]);

    public LadderRung? RungOf(int levelId) => Rungs.FirstOrDefault(r => r.LevelId == levelId);

    public int CurrentIndex
    {
        get
        {
            for (var index = 0; index < Rungs.Count; index++)
                if (!Rungs[index].IsCompleted)
                    return index;

            return Rungs.Count;
        }
    }
}

public sealed record LadderRung(
    int LevelId,
    string Title,
    int Index,
    int? PreviousLevelId,
    string? PreviousTitle,
    bool PreviousCompleted,
    bool IsCompleted);
