using AssessmentBL.Services.Constants;
using AssessmentDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Content;

namespace AssessmentBL.Services
{
    /// <summary>
    /// The rules of the level-skip challenge: a child who already knows a level
    /// proves it once instead of sitting through every lesson.
    ///
    /// Like the placement test, the level-skip quiz owns no questions — it samples
    /// the level's own LessonQuiz quizzes, which are by definition what that level
    /// teaches. Short (about ten questions), against a three-minute clock and a
    /// few hearts, so it rewards knowing the material rather than working it out.
    ///
    /// Questions are spread ROUND-ROBIN across the level's lessons rather than
    /// taken lesson by lesson, so a child cannot pass by knowing only lesson one;
    /// and the sample is rotated by how many times this child has taken the
    /// challenge, so a second attempt is a different paper.
    /// </summary>
    /// <summary>What a level's visible lessons can supply for one learner's next run.</summary>
    /// <param name="VisibleLessons">Lessons of the level this learner may see.</param>
    /// <param name="AvailableQuestions">Answerable, auto-graded questions in those lessons' active quizzes.</param>
    /// <param name="RequiredQuestions">The full paper (<c>EffectiveLevelSkipQuestionCount</c>).</param>
    /// <param name="QuestionIds">The paper, in serving order; empty unless it is full.</param>
    public sealed record LevelSkipPaper(int VisibleLessons, int AvailableQuestions, int RequiredQuestions, List<int> QuestionIds)
    {
        public static LevelSkipPaper Empty(int visibleLessons, int required) => new(visibleLessons, 0, required, []);
    }

    public sealed class LevelSkipEngine
    {
        private readonly AssessmentDbContext _db;
        private readonly ILessonAvailability _lessons;
        private readonly AssessmentSettings _settings;

        public LevelSkipEngine(
            AssessmentDbContext db,
            ILessonAvailability lessons,
            IOptions<AssessmentSettings> settings)
        {
            _db = db;
            _lessons = lessons;
            _settings = settings.Value;
        }

        /// <summary>The active level-skip quiz of a level, if one is published.</summary>
        public Task<int?> FindActiveQuizIdAsync(int levelId, CancellationToken cancellationToken = default) =>
            _db.Quizzes
                .AsNoTracking()
                .Where(q => q.QuizType == QuizTypes.LevelSkip && q.LevelId == levelId && q.IsActive)
                .OrderByDescending(q => q.Id)
                .Select(q => (int?)q.Id)
                .FirstOrDefaultAsync(cancellationToken);

        /// <summary>
        /// The questions of one run of the challenge, in the order they are served.
        /// Empty when the level's published lessons cannot supply a full challenge
        /// (<c>Assessment:LevelSkipQuestionCount</c>) — which the caller reports as
        /// "not available" rather than starting a short or empty attempt.
        /// </summary>
        public async Task<List<int>> SelectQuestionIdsAsync(
            int levelId,
            Guid userId,
            CancellationToken cancellationToken = default) =>
            (await BuildPaperAsync(levelId, userId, cancellationToken)).QuestionIds;

        /// <summary>
        /// Everything the status endpoint needs to say WHY a challenge is or is not
        /// available: how many lessons this learner can see in the level, how many
        /// answerable questions their quizzes hold, how many a paper needs, and the paper
        /// itself (empty unless it is full). The same sampling as
        /// <see cref="SelectQuestionIdsAsync"/>, so the status and the start never disagree.
        /// </summary>
        public async Task<LevelSkipPaper> BuildPaperAsync(
            int levelId,
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var required = _settings.EffectiveLevelSkipQuestionCount;

            // The lessons THIS learner may see: an archived chapter they never started has
            // none, so it can never be sampled for them.
            var lessons = await _lessons.GetPublishedLessonsAsync(levelId, userId, cancellationToken);

            if (lessons.Count == 0)
                return LevelSkipPaper.Empty(0, required);

            var lessonIds = lessons.Select(l => l.Id).ToList();

            var quizzes = await _db.Quizzes
                .AsNoTracking()
                .Where(q => q.QuizType == QuizTypes.LessonQuiz
                         && q.IsActive
                         && q.LessonId != null
                         && lessonIds.Contains(q.LessonId.Value))
                .Select(q => new { q.Id, q.LessonId })
                .ToListAsync(cancellationToken);

            // Newest active quiz per lesson — the same tie-break GET /for-lesson uses.
            var quizIdByLesson = quizzes
                .GroupBy(q => q.LessonId!.Value)
                .ToDictionary(g => g.Key, g => g.Max(q => q.Id));

            if (quizIdByLesson.Count == 0)
                return LevelSkipPaper.Empty(lessons.Count, required);

            var quizIds = quizIdByLesson.Values.ToList();

            // Auto-graded only (an Essay cannot be scored against the clock) and
            // answerable only (a question with no correct option would fail the
            // attempt snapshot).
            var candidates = await _db.Questions
                .AsNoTracking()
                .Where(q => quizIds.Contains(q.QuizId)
                         && q.IsActive
                         && q.QuestionType != QuestionTypes.Essay
                         && q.QuestionOptions.Any(o => o.IsCorrect))
                .OrderBy(q => q.DisplayOrder)
                .ThenBy(q => q.Id)
                .Select(q => new { q.Id, q.QuizId })
                .ToListAsync(cancellationToken);

            if (candidates.Count == 0)
                return LevelSkipPaper.Empty(lessons.Count, required);

            // How many times this child has already taken the challenge for this
            // level. Rotating by it means a retake starts one question further into
            // each lesson, so it is a different paper without any randomness to
            // make a resumed attempt inconsistent.
            var previousRuns = await _db.QuizAttempts
                .AsNoTracking()
                .CountAsync(
                    a => a.UserId == userId
                      && a.Quiz.QuizType == QuizTypes.LevelSkip
                      && a.Quiz.LevelId == levelId
                      && a.Status != QuizAttemptStatuses.InProgress,
                    cancellationToken);

            var byQuiz = candidates
                .GroupBy(c => c.QuizId)
                .ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToList());

            // Lesson order is the level's own teaching order.
            var pools = lessons
                .Where(l => quizIdByLesson.ContainsKey(l.Id))
                .Select(l => byQuiz.GetValueOrDefault(quizIdByLesson[l.Id]))
                .Where(pool => pool is { Count: > 0 })
                .Select(pool => pool!)
                .ToList();

            if (pools.Count == 0)
                return LevelSkipPaper.Empty(lessons.Count, required);

            // A question belongs to one quiz, so the pools never share one: their sizes add up
            // to the distinct questions available.
            return new LevelSkipPaper(
                lessons.Count,
                pools.Sum(p => p.Count),
                required,
                FullPaper(pools, required, previousRuns));
        }

        /// <summary>
        /// The approved rule: Level Skip draws ONLY from published lessons (the pools), and
        /// is offered only when they can fill the whole challenge (LevelSkipQuestionCount,
        /// 10 by default). A short paper is not a shorter test of the level — passing 3
        /// questions is not evidence of a chapter — so fewer than required is empty, which
        /// the caller reports as "not available", exactly like no questions at all.
        /// </summary>
        public static List<int> FullPaper(IReadOnlyList<IReadOnlyList<int>> pools, int required, int rotation = 0)
        {
            var selected = TakeRoundRobin(pools, required, rotation);
            return selected.Count < required ? [] : selected;
        }

        /// <summary>
        /// One question from each pool in turn until <paramref name="count"/> are
        /// picked or every pool is exhausted, starting <paramref name="rotation"/>
        /// questions into each pool (wrapping). Pure, so the sampling rule is
        /// pinned by tests.
        /// </summary>
        public static List<int> TakeRoundRobin(
            IReadOnlyList<IReadOnlyList<int>> pools,
            int count,
            int rotation = 0)
        {
            var selected = new List<int>(count);
            var taken = new HashSet<int>();
            var deepest = pools.Count == 0 ? 0 : pools.Max(p => p.Count);

            for (var round = 0; round < deepest && selected.Count < count; round++)
            {
                foreach (var pool in pools)
                {
                    if (selected.Count >= count)
                        break;

                    if (pool.Count == 0)
                        continue;

                    // Modulo, so a rotation larger than the pool simply wraps.
                    var index = (round + rotation) % pool.Count;

                    // A question can sit in only one pool, so this only ever skips a
                    // slot a wrapped rotation has already used.
                    if (taken.Add(pool[index]))
                        selected.Add(pool[index]);
                }
            }

            return selected;
        }
    }
}
