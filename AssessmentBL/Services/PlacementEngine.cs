using AssessmentBL.DTOs.Placement;
using AssessmentBL.Services.Constants;
using AssessmentDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using Shared.Common.Exceptions;
using Shared.Content;

namespace AssessmentBL.Services
{
    /// <summary>
    /// What the placement test is allowed to ask about: which levels are in the
    /// learner's track, which of them have questions, and which questions.
    ///
    /// The placement quiz owns no questions of its own. It samples each level's active
    /// LevelAssessment quiz — the content that already defines what a learner at that
    /// level must know.
    ///
    /// It used to also RUN the test, sampling every level up front and grading the lot
    /// at the end. That is gone: with forty levels it asked a hundred and sixty
    /// questions, which nobody finishes. <see cref="AdaptivePlacementService"/> now runs
    /// the test in stages and <see cref="PlacementSearch"/> decides which level to probe
    /// next, leaving this class as the read-only view of what can be asked.
    /// </summary>
    public sealed class PlacementEngine
    {
        private readonly AssessmentDbContext _db;
        private readonly ILevelCatalog _levels;
        private readonly ILessonAvailability _lessons;
        private readonly IDateTimeProvider _clock;
        private readonly AssessmentSettings _settings;
        private readonly ILogger<PlacementEngine> _logger;

        public PlacementEngine(
            AssessmentDbContext db,
            ILevelCatalog levels,
            ILessonAvailability lessons,
            IDateTimeProvider clock,
            IOptions<AssessmentSettings> settings,
            ILogger<PlacementEngine> logger)
        {
            _db = db;
            _levels = levels;
            _lessons = lessons;
            _clock = clock;
            _settings = settings.Value;
            _logger = logger;
        }

        /// <summary>The active placement quiz. The DB allows at most one; newest wins regardless.</summary>
        public Task<int?> FindActivePlacementQuizIdAsync(CancellationToken cancellationToken = default) =>
            _db.Quizzes
                .AsNoTracking()
                .Where(q => q.QuizType == QuizTypes.Placement && q.IsActive)
                .OrderByDescending(q => q.Id)
                .Select(q => (int?)q.Id)
                .FirstOrDefaultAsync(cancellationToken);

        /// <summary>An open, not-yet-expired placement attempt of this user, if any.</summary>
        public Task<long?> FindResumableAttemptIdAsync(
            Guid userId,
            int placementQuizId,
            CancellationToken cancellationToken = default)
        {
            var cutoff = _settings.AbandonCutoff(_clock.UtcNow);

            return _db.QuizAttempts
                .AsNoTracking()
                .Where(a => a.UserId == userId
                         && a.QuizId == placementQuizId
                         && a.Status == QuizAttemptStatuses.InProgress
                         && a.StartedAt > cutoff)
                .OrderByDescending(a => a.Id)
                .Select(a => (long?)a.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        /// <summary>
        /// The levels of the track a learner is placed within, in learning order.
        ///
        /// Track-scoped rather than global: a university student taking Circuits 1 must
        /// be bisected inside Circuits 1's ladder, not inside one that also contains a
        /// child's "what is electricity". A null track falls back to every level, which
        /// is how a database that predates tracks behaves.
        /// </summary>
        public Task<IReadOnlyList<LevelSummary>> GetLevelsAsync(
            int? trackId, CancellationToken cancellationToken = default) =>
            trackId is int track
                ? _levels.GetLevelsInOrderAsync(track, cancellationToken)
                : _levels.GetLevelsInOrderAsync(cancellationToken);

        /// <summary>
        /// Which of <paramref name="levelsInOrder"/> can actually be asked about: the
        /// ones whose newest active LevelAssessment quiz has at least one answerable
        /// auto-graded question.
        ///
        /// The ranks it returns are positions in <paramref name="levelsInOrder"/>, which
        /// is what the bisection works in. A level missing from the result is a WALL —
        /// nothing can be concluded about it, so no learner is placed above it.
        /// </summary>
        public async Task<PlacementProbeMap> BuildProbeMapAsync(
            IReadOnlyList<LevelSummary> levelsInOrder, CancellationToken cancellationToken = default)
        {
            if (levelsInOrder.Count == 0)
                return PlacementProbeMap.Empty;

            var levelIds = levelsInOrder.Select(l => l.Id).ToList();

            var assessments = await _db.Quizzes
                .AsNoTracking()
                .Where(q => q.QuizType == QuizTypes.LevelAssessment
                         && q.IsActive
                         && q.LevelId != null
                         && levelIds.Contains(q.LevelId.Value))
                .Select(q => new { q.Id, q.LevelId })
                .ToListAsync(cancellationToken);

            // Newest active assessment per level — the same tie-break the lesson lookup uses.
            var quizIdByLevel = assessments
                .GroupBy(q => q.LevelId!.Value)
                .ToDictionary(g => g.Key, g => g.Max(q => q.Id));

            if (quizIdByLevel.Count == 0)
                return PlacementProbeMap.Empty;

            var quizIds = quizIdByLevel.Values.ToList();

            // Auto-graded and answerable only, for the same reasons the exhaustive
            // sampler applies: an Essay cannot be scored on submit, and a question with
            // no correct option would fail the attempt snapshot.
            var counts = (await _db.Questions
                    .AsNoTracking()
                    .Where(q => quizIds.Contains(q.QuizId)
                             && q.IsActive
                             && q.QuestionType != QuestionTypes.Essay
                             && q.QuestionOptions.Any(o => o.IsCorrect))
                    .GroupBy(q => q.QuizId)
                    .Select(g => new { QuizId = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken))
                .ToDictionary(x => x.QuizId, x => x.Count);

            var probeableRanks = new HashSet<int>();
            var quizByLevelId = new Dictionary<int, int>();

            for (var rank = 0; rank < levelsInOrder.Count; rank++)
            {
                var levelId = levelsInOrder[rank].Id;

                if (!quizIdByLevel.TryGetValue(levelId, out var quizId) || counts.GetValueOrDefault(quizId) == 0)
                    continue;

                probeableRanks.Add(rank);
                quizByLevelId[levelId] = quizId;
            }

            return new PlacementProbeMap(probeableRanks, quizByLevelId);
        }

        /// <summary>
        /// Up to <paramref name="count"/> questions from one level's assessment quiz, in
        /// its DisplayOrder.
        ///
        /// <paramref name="skip"/> rotates the window, so a learner retaking placement
        /// after a reset is not asked the identical three questions. Rotated rather than
        /// randomised: a random sample would make a resumed attempt inconsistent with
        /// the one that was started.
        /// </summary>
        public async Task<List<int>> SelectLevelQuestionIdsAsync(
            int quizId, int count, int skip = 0, CancellationToken cancellationToken = default)
        {
            if (count <= 0)
                return [];

            var candidates = await _db.Questions
                .AsNoTracking()
                .Where(q => q.QuizId == quizId
                         && q.IsActive
                         && q.QuestionType != QuestionTypes.Essay
                         && q.QuestionOptions.Any(o => o.IsCorrect))
                .OrderBy(q => q.DisplayOrder)
                .ThenBy(q => q.Id)
                .Select(q => q.Id)
                .ToListAsync(cancellationToken);

            if (candidates.Count == 0)
                return [];

            // Wraps, so a rotation larger than the pool simply comes round again.
            var offset = candidates.Count == 0 ? 0 : skip % candidates.Count;

            return candidates
                .Skip(offset)
                .Concat(candidates.Take(offset))
                .Take(count)
                .ToList();
        }

    }

    /// <param name="ProbeableRanks">
    /// Positions in the track's level list that can be asked about. A rank missing
    /// from this set is a wall nobody is placed above.
    /// </param>
    /// <param name="AssessmentQuizByLevelId">The quiz each probeable level's questions come from.</param>
    public sealed record PlacementProbeMap(
        IReadOnlySet<int> ProbeableRanks,
        IReadOnlyDictionary<int, int> AssessmentQuizByLevelId)
    {
        public static PlacementProbeMap Empty { get; } =
            new(new HashSet<int>(), new Dictionary<int, int>());

        public bool HasAnything => ProbeableRanks.Count > 0;
    }

}
