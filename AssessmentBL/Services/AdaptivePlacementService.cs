using AssessmentBL.DTOs.Placement;
using AssessmentBL.DTOs.QuizAttempt;
using AssessmentBL.Interfaces;
using AssessmentBL.Services.Constants;
using AssessmentDA.Context;
using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using Shared.Common.Exceptions;
using Shared.Content;
using Shared.Gamification;

namespace AssessmentBL.Services
{
    /// <summary>
    /// The placement test, served a few questions at a time.
    ///
    /// **The problem it solves.** The original test sampled every level — four
    /// questions each. Three levels is twelve questions and fine; forty levels is a
    /// hundred and sixty questions standing between a new learner and the app, which
    /// in practice means nobody finishes it. Capping the old design would not have
    /// helped either: a cap on an exhaustive sweep just truncates it somewhere
    /// arbitrary.
    ///
    /// **What replaces it.** Levels are ordered and mastery is monotonic, so "the
    /// first level not mastered" is a boundary — and a boundary is found by bisection
    /// in about log₂(n) probes. Each probe is one stage: a few questions about one
    /// level, graded before the next stage is served. Forty levels resolve in roughly
    /// six stages, eighteen questions, whatever the learner's true level is. The rule
    /// itself lives in <see cref="PlacementSearch"/>, pure and tested; this class is
    /// the lifecycle around it.
    ///
    /// **Small curricula are untouched.** When the whole ladder fits inside the
    /// budget the exhaustive sweep is still used: it makes no monotonicity assumption
    /// and is strictly more accurate, so there is no reason to approximate something
    /// affordable.
    ///
    /// **Placement is per track.** A university student taking Circuits 1 is bisected
    /// inside Circuits 1's levels and placed there; taking Logic 1 as well places them
    /// separately, with its own progress.
    /// </summary>
    public sealed class AdaptivePlacementService : IAdaptivePlacementService
    {
        private const string AlreadyPlacedMessage =
            "تم تحديد مستواك بالفعل في هذا المسار، لا يمكن إعادة اختبار تحديد المستوى";

        private readonly AssessmentDbContext _db;
        private readonly PlacementEngine _placement;
        private readonly ILearnerEnrollment _enrollment;
        private readonly ILessonAvailability _lessons;
        private readonly ILessonProgressWriter _lessonProgress;
        private readonly IChapterProgress _chapters;
        private readonly IUserTopicStatService _stats;
        private readonly ILearningRewards _rewards;
        private readonly IDateTimeProvider _clock;
        private readonly AssessmentSettings _settings;
        private readonly ILogger<AdaptivePlacementService> _logger;

        public AdaptivePlacementService(
            AssessmentDbContext db,
            PlacementEngine placement,
            ILearnerEnrollment enrollment,
            ILessonAvailability lessons,
            ILessonProgressWriter lessonProgress,
            IChapterProgress chapters,
            IUserTopicStatService stats,
            ILearningRewards rewards,
            IDateTimeProvider clock,
            IOptions<AssessmentSettings> settings,
            ILogger<AdaptivePlacementService> logger)
        {
            _db = db;
            _placement = placement;
            _enrollment = enrollment;
            _lessons = lessons;
            _lessonProgress = lessonProgress;
            _chapters = chapters;
            _stats = stats;
            _rewards = rewards;
            _clock = clock;
            _settings = settings.Value;
            _logger = logger;
        }

        // ───────────────────────────── status ─────────────────────────────

        public async Task<PlacementStatusDto> GetStatusAsync(
            Guid userId, CancellationToken cancellationToken = default)
        {
            var status = new PlacementStatusDto
            {
                Status = PlacementStatuses.Unavailable,
                MaxQuestions = _settings.EffectivePlacementMaxQuestions
            };

            // The track comes first, because there is nothing to place a learner
            // within until they have chosen one. This is the state the landing page
            // exists to resolve, and reporting it plainly is what lets the app send
            // them there instead of showing an empty test.
            var enrollment = await _enrollment.GetCurrentAsync(userId, cancellationToken);

            if (enrollment is null)
            {
                status.Status = PlacementStatuses.TrackNotChosen;
                return status;
            }

            status.TrackId = enrollment.TrackId;
            status.TrackTitle = enrollment.TrackTitle;

            var stored = await _db.UserPlacements
                .AsNoTracking()
                .Where(p => p.UserId == userId && p.TrackId == enrollment.TrackId)
                .Select(p => new { p.QuizAttemptId })
                .FirstOrDefaultAsync(cancellationToken);

            if (stored is not null)
            {
                status.Status = PlacementStatuses.Completed;
                status.AttemptId = stored.QuizAttemptId;
                status.Result = await DescribeAsync(stored.QuizAttemptId, cancellationToken);
                return status;
            }

            var quizId = await _placement.FindActivePlacementQuizIdAsync(cancellationToken);

            if (quizId is null)
                return status;

            status.PlacementQuizId = quizId;

            var open = await FindOpenAttemptAsync(userId, quizId.Value, cancellationToken);

            if (open is not null)
            {
                var stage = await CurrentStageAsync(open.Id, cancellationToken);

                status.Status = PlacementStatuses.InProgress;
                status.AttemptId = open.Id;
                status.CurrentStageNumber = stage?.StageNumber;
                status.QuestionsAsked = await CountAskedAsync(open.Id, cancellationToken);
                return status;
            }

            // Nothing to sample: tell the app to skip rather than show a test that
            // cannot start.
            var levels = await _placement.GetLevelsAsync(enrollment.TrackId, cancellationToken);

            if (levels.Count == 0)
                return status;

            var probes = await _placement.BuildProbeMapAsync(levels, cancellationToken);

            if (!probes.HasAnything)
                return status;

            // A learner who already completed quizzes before placement existed is not
            // forced through it; a brand-new one is.
            var hasHistory = await _db.QuizAttempts
                .AsNoTracking()
                .AnyAsync(a => a.UserId == userId && a.Status == QuizAttemptStatuses.Completed, cancellationToken);

            status.Status = hasHistory ? PlacementStatuses.Optional : PlacementStatuses.Required;
            return status;
        }

        // ───────────────────────────── start ─────────────────────────────

        public async Task<PlacementStageDto> StartAsync(
            Guid userId, string? language = null, CancellationToken cancellationToken = default)
        {
            var resolved = ContentLanguages.Normalize(language);

            var enrollment = await _enrollment.GetCurrentAsync(userId, cancellationToken)
                ?? throw new BusinessRuleException(
                    "اختر إن كنت طفلًا أو طالبًا جامعيًا أولًا من شاشة البداية");

            if (await _db.UserPlacements
                    .AsNoTracking()
                    .AnyAsync(p => p.UserId == userId && p.TrackId == enrollment.TrackId, cancellationToken))
                throw new ConflictException(AlreadyPlacedMessage);

            var quizId = await _placement.FindActivePlacementQuizIdAsync(cancellationToken)
                ?? throw new KeyNotFoundException("لا يوجد اختبار تحديد مستوى متاح حاليًا");

            // An open test is RESUMED, never restarted: a double-tapped Start must not
            // throw away the stages the learner has already answered.
            var open = await FindOpenAttemptAsync(userId, quizId, cancellationToken);

            if (open is not null)
                return await DescribeCurrentStageAsync(open, enrollment.TrackId, resolved, cancellationToken);

            var levels = await _placement.GetLevelsAsync(enrollment.TrackId, cancellationToken);

            if (levels.Count == 0)
                throw new BusinessRuleException(
                    "اختبار تحديد المستوى غير متاح حاليًا: لا توجد مستويات في هذا المسار");

            var probes = await _placement.BuildProbeMapAsync(levels, cancellationToken);

            if (!probes.HasAnything)
                throw new BusinessRuleException(
                    "اختبار تحديد المستوى غير متاح حاليًا: لا توجد أسئلة تقييم مفعّلة للمستويات");

            var attempt = new QuizAttempt
            {
                QuizId = quizId,
                UserId = userId,
                // Grows as stages are served. It must be > 0 at insert
                // (CK_QuizAttempts_TotalQuestionsPositive), which the first stage guarantees.
                TotalQuestionsAtAttempt = 0,
                QuestionsAnsweredCount = 0,
                CorrectAnswersCount = 0,
                ScorePercentage = 0m,
                Status = QuizAttemptStatuses.InProgress,
                StartedAt = _clock.UtcNow
            };

            var firstMove = PlacementSearch.Next(
                levels.Count, probes.ProbeableRanks, new Dictionary<int, bool>(),
                questionsAsked: 0,
                questionsPerStage: StageSize(levels.Count),
                maxQuestions: _settings.EffectivePlacementMaxQuestions);

            // Nothing can be asked at all — the probe map said otherwise a moment ago,
            // so this is a race with an admin deactivating the last quiz. Placing at
            // the first level is the honest answer.
            if (firstMove.ProbeRank is not int firstRank)
                throw new BusinessRuleException(
                    "اختبار تحديد المستوى غير متاح حاليًا: لا توجد أسئلة تقييم مفعّلة للمستويات");

            _db.QuizAttempts.Add(attempt);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolationOf("UQ_QuizAttempts_OneInProgressPerUserQuiz"))
            {
                // Two Starts arrived together; the database allows one live attempt per
                // (learner, quiz), so serve the winner's.
                _db.ChangeTracker.Clear();

                var winner = await FindOpenAttemptAsync(userId, quizId, CancellationToken.None)
                    ?? throw new ConflictException(
                        "تعذّر بدء اختبار تحديد المستوى بسبب طلب متزامن، برجاء إعادة المحاولة", ex);

                return await DescribeCurrentStageAsync(
                    winner, enrollment.TrackId, resolved, CancellationToken.None);
            }

            await ServeStageAsync(attempt, levels, probes, firstRank, stageNumber: 1, cancellationToken);

            return await DescribeCurrentStageAsync(attempt, enrollment.TrackId, resolved, cancellationToken);
        }

        // ───────────────────────────── answer a stage ─────────────────────────────

        public async Task<PlacementStageDto> AnswerStageAsync(
            Guid userId,
            long attemptId,
            short stageNumber,
            AnswerPlacementStageDto request,
            string? language = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var resolved = ContentLanguages.Normalize(language);

            var enrollment = await _enrollment.GetCurrentAsync(userId, cancellationToken);

            // Filtered on the owner: another learner's attempt is reported exactly like
            // one that does not exist, so a 404 never confirms that an id is real. Filtered
            // on the quiz type as well: a lesson or level quiz attempt has no placement
            // stages, and a COMPLETED one would otherwise fall into the "already finished"
            // branch below and come back as 200 with an empty stage list.
            var attempt = await _db.QuizAttempts
                .FirstOrDefaultAsync(a => a.Id == attemptId
                    && a.UserId == userId
                    && a.Quiz.QuizType == QuizTypes.Placement, cancellationToken)
                ?? throw new KeyNotFoundException($"المحاولة رقم {attemptId} غير موجودة");

            if (attempt.Status == QuizAttemptStatuses.Completed)
                return await DescribeCompletedAsync(attempt, enrollment?.TrackId, resolved, cancellationToken);

            if (attempt.Status == QuizAttemptStatuses.Abandoned || IsExpired(attempt.StartedAt))
            {
                await MarkAbandonedAsync(attemptId, cancellationToken);
                throw new GoneException(
                    $"اختبار تحديد المستوى رقم {attemptId} انتهت صلاحيته، برجاء بدء اختبار جديد");
            }

            var stage = await CurrentStageAsync(attemptId, cancellationToken)
                ?? throw new ConflictException(
                    $"المحاولة رقم {attemptId} ليس فيها مرحلة في انتظار إجابة");

            // A repeat of a stage already graded is a double-tapped Send, not an error:
            // answer it with the stage that is actually waiting.
            if (stageNumber < stage.StageNumber)
            {
                _logger.LogInformation(
                    "Placement stage {Stage} of attempt {AttemptId} was already graded; serving stage {Current}.",
                    stageNumber, attemptId, stage.StageNumber);

                return await DescribeCurrentStageAsync(
                    attempt, enrollment?.TrackId, resolved, cancellationToken);
            }

            if (stageNumber > stage.StageNumber)
                throw new ConflictException(
                    $"المرحلة رقم {stageNumber} لم تبدأ بعد؛ المرحلة الحالية هي رقم {stage.StageNumber}");

            var levels = await _placement.GetLevelsAsync(enrollment?.TrackId, cancellationToken);

            if (levels.Count == 0)
                throw new BusinessRuleException("لا توجد مستويات متاحة لتحديد مستوى الطالب");

            var graded = await GradeStageAsync(attempt, stage, request, cancellationToken);

            var probes = await _placement.BuildProbeMapAsync(levels, cancellationToken);
            var outcomes = await OutcomesAsync(attemptId, cancellationToken);
            var asked = await CountAskedAsync(attemptId, cancellationToken);

            var move = PlacementSearch.Next(
                levels.Count, probes.ProbeableRanks, outcomes, asked,
                questionsPerStage: StageSize(levels.Count),
                maxQuestions: _settings.EffectivePlacementMaxQuestions);

            if (move.ProbeRank is int nextRank)
            {
                await ServeStageAsync(
                    attempt, levels, probes, nextRank, (short)(stage.StageNumber + 1), cancellationToken);

                return await DescribeCurrentStageAsync(
                    attempt, enrollment?.TrackId, resolved, cancellationToken);
            }

            await CompleteAsync(
                attempt, levels, move, enrollment?.TrackId, graded.StageCorrect, cancellationToken);

            return await DescribeCompletedAsync(attempt, enrollment?.TrackId, resolved, cancellationToken);
        }

        // ───────────────────────────── serving a stage ─────────────────────────────

        /// <summary>
        /// Adds a stage and its questions to the attempt, freezing each question's
        /// topic, type, answer key and Points exactly as a normal attempt does — so a
        /// later edit to a question cannot change how an in-flight placement scored it.
        /// </summary>
        private async Task ServeStageAsync(
            QuizAttempt attempt,
            IReadOnlyList<LevelSummary> levels,
            PlacementProbeMap probes,
            int rank,
            short stageNumber,
            CancellationToken cancellationToken)
        {
            var level = levels[rank];

            if (!probes.AssessmentQuizByLevelId.TryGetValue(level.Id, out var quizId))
                throw new BusinessRuleException(
                    $"المستوى رقم {level.Id} لا يحتوي على أسئلة تقييم مفعّلة");

            // Rotated by the stage number so a retake after a reset is not the identical
            // three questions, and rotated rather than randomised so a resumed attempt
            // stays consistent with the one that was started.
            var questionIds = await _placement.SelectLevelQuestionIdsAsync(
                quizId, StageSize(levels.Count), skip: stageNumber - 1, cancellationToken);

            if (questionIds.Count == 0)
                throw new BusinessRuleException(
                    $"المستوى رقم {level.Id} لا يحتوي على أسئلة تقييم مفعّلة");

            var snapshots = await _db.Questions
                .AsNoTracking()
                .Where(q => questionIds.Contains(q.Id))
                .Select(q => new
                {
                    q.Id,
                    q.TopicId,
                    q.Difficulty,
                    q.QuestionType,
                    q.Points,
                    CorrectOptionId = q.QuestionOptions
                        .Where(o => o.IsCorrect)
                        .Select(o => (int?)o.Id)
                        .FirstOrDefault()
                })
                .ToListAsync(cancellationToken);

            // A question whose correct option vanished between the probe map and now
            // cannot be graded, so it is dropped rather than allowed to fail the
            // snapshot's CK_QuizAttemptQuestions_EssayHasNoKey.
            var usable = snapshots.Where(s => s.CorrectOptionId is not null).ToList();

            if (usable.Count == 0)
                throw new BusinessRuleException(
                    $"المستوى رقم {level.Id} لا يحتوي على أسئلة تقييم قابلة للتصحيح");

            foreach (var snapshot in usable)
            {
                _db.QuizAttemptQuestions.Add(new QuizAttemptQuestion
                {
                    QuizAttemptId = attempt.Id,
                    QuestionId = snapshot.Id,
                    TopicId = snapshot.TopicId,
                    Difficulty = snapshot.Difficulty,
                    QuestionType = snapshot.QuestionType,
                    CorrectOptionId = snapshot.CorrectOptionId,
                    Points = snapshot.Points
                });
            }

            _db.UserPlacementStages.Add(new UserPlacementStage
            {
                QuizAttemptId = attempt.Id,
                StageNumber = stageNumber,
                LevelId = level.Id,
                LevelRank = (short)rank,
                QuestionsAsked = (short)usable.Count,
                TotalPoints = (short)usable.Sum(s => (int)s.Points),
                CreatedAt = _clock.UtcNow
            });

            attempt.TotalQuestionsAtAttempt = (short)(attempt.TotalQuestionsAtAttempt + usable.Count);

            await _db.SaveChangesAsync(cancellationToken);
        }

        // ───────────────────────────── grading a stage ─────────────────────────────

        private async Task<(short StageCorrect, bool Mastered)> GradeStageAsync(
            QuizAttempt attempt,
            UserPlacementStage stage,
            AnswerPlacementStageDto request,
            CancellationToken cancellationToken)
        {
            // The stage's questions, with the key frozen when it was served. Identified
            // by the level they belong to, because a stage probes exactly one level and
            // a level is probed at most once per attempt.
            var stageQuestions = await _db.QuizAttemptQuestions
                .AsNoTracking()
                .Where(aq => aq.QuizAttemptId == attempt.Id
                          && aq.Question.Quiz.LevelId == stage.LevelId)
                .Select(aq => new { aq.QuestionId, aq.CorrectOptionId, aq.Points })
                .ToListAsync(cancellationToken);

            var keyByQuestion = stageQuestions.ToDictionary(q => q.QuestionId, q => q.CorrectOptionId!.Value);
            var pointsByQuestion = stageQuestions.ToDictionary(q => q.QuestionId, q => (int)q.Points);

            var answers = ValidateStageAnswers(request, keyByQuestion.Keys.ToHashSet());

            var selectedIds = answers.Select(a => a.SelectedOptionId).ToList();

            var options = await _db.QuestionOptions
                .AsNoTracking()
                .Where(o => selectedIds.Contains(o.Id))
                .Select(o => new { o.Id, o.QuestionId })
                .ToDictionaryAsync(o => o.Id, o => o.QuestionId, cancellationToken);

            var wrong = new List<QuizAttemptAnswerDto>();

            foreach (var answer in answers)
            {
                if (!options.TryGetValue(answer.SelectedOptionId, out var ownerQuestionId))
                    throw new ArgumentException(
                        $"الاختيار رقم {answer.SelectedOptionId} غير موجود", nameof(request));

                if (ownerQuestionId != answer.QuestionId)
                    throw new ArgumentException(
                        $"الاختيار رقم {answer.SelectedOptionId} لا يخص السؤال رقم {answer.QuestionId}",
                        nameof(request));

                if (answer.SelectedOptionId != keyByQuestion[answer.QuestionId])
                    wrong.Add(answer);
            }

            var wrongQuestionIds = wrong.Select(w => w.QuestionId).ToHashSet();

            // The rule that decides where the learner starts, in one tested place.
            var score = PlacementStageScoring.Grade(
                pointsByQuestion, wrongQuestionIds, _settings.EffectivePlacementPassPercentage);

            foreach (var answer in wrong)
            {
                _db.QuizAttemptMistakes.Add(new QuizAttemptMistake
                {
                    QuizAttemptId = attempt.Id,
                    QuestionId = answer.QuestionId,
                    SelectedOptionId = answer.SelectedOptionId
                });
            }

            var tracked = await _db.UserPlacementStages
                .FirstAsync(s => s.Id == stage.Id, cancellationToken);

            tracked.CorrectAnswers = (short)score.CorrectAnswers;
            tracked.EarnedPoints = (short)score.EarnedPoints;
            tracked.ScorePercentage = score.ScorePercentage;
            tracked.Mastered = score.Mastered;
            tracked.GradedAt = _clock.UtcNow;

            attempt.QuestionsAnsweredCount = (short)(attempt.QuestionsAnsweredCount + stageQuestions.Count);
            attempt.CorrectAnswersCount = (short)(attempt.CorrectAnswersCount + score.CorrectAnswers);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (
                ex.IsUniqueViolationOf("UQ_QuizAttemptMistakes_AttemptId_QuestionId"))
            {
                // A concurrent answer for the same stage got there first. Nothing of ours
                // was saved, and the stage is already graded, so a retry reads it back.
                _db.ChangeTracker.Clear();

                throw new ConflictException(
                    $"تم تسجيل إجابات المرحلة رقم {stage.StageNumber} بالفعل، برجاء إعادة تحميل الاختبار", ex);
            }

            return ((short)score.CorrectAnswers, score.Mastered);
        }

        /// <summary>
        /// Every question of the stage must be answered, exactly once, and nothing else.
        ///
        /// A placement decision made from a partial stage would be wrong in a way the
        /// learner cannot see, which is why a missing answer is a 400 naming the gaps
        /// rather than a silently lower score.
        /// </summary>
        private static List<QuizAttemptAnswerDto> ValidateStageAnswers(
            AnswerPlacementStageDto request, IReadOnlySet<int> stageQuestionIds)
        {
            var answers = request.Answers ?? [];
            var seen = new HashSet<int>(answers.Count);

            foreach (var answer in answers)
            {
                if (answer is null)
                    throw new ArgumentException("قائمة الإجابات تحتوي على عنصر فارغ", nameof(request));

                if (!seen.Add(answer.QuestionId))
                    throw new ArgumentException(
                        $"السؤال رقم {answer.QuestionId} مكرر في قائمة الإجابات", nameof(request));

                if (!stageQuestionIds.Contains(answer.QuestionId))
                    throw new ArgumentException(
                        $"السؤال رقم {answer.QuestionId} لا يخص هذه المرحلة", nameof(request));
            }

            var missing = stageQuestionIds.Where(id => !seen.Contains(id)).OrderBy(id => id).ToList();

            if (missing.Count > 0)
                throw new ArgumentException(
                    $"يجب الإجابة على كل أسئلة المرحلة؛ الأسئلة بدون إجابة: {string.Join(", ", missing)}",
                    nameof(request));

            return answers.ToList();
        }

        // ───────────────────────────── completing ─────────────────────────────

        /// <summary>
        /// Closes the attempt and writes the placement, its statistics, the lessons it
        /// credits and the reward — in that order, and with the placement itself in the
        /// same transaction as the score, because they are equally final.
        /// </summary>
        private async Task CompleteAsync(
            QuizAttempt attempt,
            IReadOnlyList<LevelSummary> levels,
            PlacementMove move,
            int? trackId,
            short lastStageCorrect,
            CancellationToken cancellationToken)
        {
            var placedRank = Math.Clamp(move.PlacedRank ?? 0, 0, levels.Count - 1);
            var placedLevel = levels[placedRank];

            var scored = await _db.QuizAttemptQuestions
                .AsNoTracking()
                .Where(aq => aq.QuizAttemptId == attempt.Id)
                .Select(aq => new ScoredQuestion(aq.QuestionId, aq.QuestionType, aq.Points))
                .ToListAsync(cancellationToken);

            var wrongQuestionIds = (await _db.QuizAttemptMistakes
                    .AsNoTracking()
                    .Where(m => m.QuizAttemptId == attempt.Id)
                    .Select(m => m.QuestionId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            var asked = await CountAskedAsync(attempt.Id, cancellationToken);

            await using var transaction = await _db.Database.BeginTransactionAsync(CancellationToken.None);

            attempt.ScorePercentage = AttemptScoring.ScorePercentage(scored, wrongQuestionIds);
            attempt.Status = QuizAttemptStatuses.Completed;
            attempt.CompletedAt = _clock.UtcNow;
            // CK_QuizAttempts_CompletedRequiresAllAnswered: a completed attempt has
            // answered everything it asked. Adaptive placement asks only what it served,
            // so the two are equal by construction — asserted here rather than assumed.
            attempt.QuestionsAnsweredCount = attempt.TotalQuestionsAtAttempt;

            _db.UserPlacements.Add(new UserPlacement
            {
                UserId = attempt.UserId,
                QuizAttemptId = attempt.Id,
                PlacedLevelId = placedLevel.Id,
                TrackId = trackId,
                ScorePercentage = attempt.ScorePercentage,
                PassPercentage = (byte)_settings.EffectivePlacementPassPercentage,
                QuestionsAsked = (short)asked,
                StoppedAtQuestionLimit = move.OutOfBudget,
                PlacedAt = attempt.CompletedAt.Value
            });

            try
            {
                await _db.SaveChangesAsync(CancellationToken.None);
                await _stats.UpdateAfterQuizAttemptAsync(attempt.Id, attempt.UserId, CancellationToken.None);
                await transaction.CommitAsync(CancellationToken.None);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolationOf("UQ_UserPlacements_UserId_TrackId"))
            {
                _db.ChangeTracker.Clear();
                throw new ConflictException(AlreadyPlacedMessage, ex);
            }

            if (move.OutOfBudget)
                _logger.LogInformation(
                    "Placement attempt {AttemptId} stopped at the {Cap}-question cap and placed the learner at "
                  + "level {LevelId}, the conservative end of what was still in doubt.",
                    attempt.Id, _settings.EffectivePlacementMaxQuestions, placedLevel.Id);

            // After the commit and outside the transaction: both write through other
            // modules' contexts, and neither is worth failing a saved placement over.
            await CreditMasteredLessonsAsync(attempt.UserId, attempt.Id, placedRank, cancellationToken);
            await AwardAsync(attempt.UserId, attempt.Id);
        }

        /// <summary>
        /// Credits the lessons of every level the learner was SHOWN to have mastered.
        ///
        /// "Shown", not "assumed": only levels the bisection actually probed and passed
        /// are credited. A level it skipped over is one nobody checked, and marking its
        /// lessons complete would tell the child they had finished work they never saw.
        /// That is the one place the monotonicity assumption is deliberately not
        /// extended — it is good enough to choose a starting level, not good enough to
        /// write off lessons.
        /// </summary>
        private async Task CreditMasteredLessonsAsync(
            Guid userId, long attemptId, int placedRank, CancellationToken cancellationToken)
        {
            try
            {
                var masteredLevelIds = await _db.UserPlacementStages
                    .AsNoTracking()
                    .Where(s => s.QuizAttemptId == attemptId
                             && s.Mastered == true
                             && s.LevelRank < placedRank)
                    .Select(s => s.LevelId)
                    .ToListAsync(cancellationToken);

                if (masteredLevelIds.Count == 0)
                    return;

                var levelIds = masteredLevelIds.ToHashSet();
                var lessons = await _lessons.GetPublishedLessonsAsync(userId, cancellationToken);

                var lessonIds = lessons
                    .Where(l => levelIds.Contains(l.LevelId))
                    .Select(l => l.Id)
                    .ToList();

                // The chapter rows come first: on a university track they are what unlocks
                // the next chapter, and a learner who has just been placed should not see a
                // locked course while the lesson credits are still being written.
                await CreditMasteredChaptersAsync(userId, masteredLevelIds, cancellationToken);

                if (lessonIds.Count == 0)
                    return;

                await _lessonProgress.MarkLessonsCompletedAsync(userId, lessonIds, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "The lessons proven by placement attempt {AttemptId} could not be credited to user {UserId}; "
                  + "the placement itself is saved.",
                    attemptId, userId);
            }
        }

        /// <summary>
        /// Records every mastered level as a completed chapter.
        ///
        /// A no-op on a track without chapters — the row is harmless there, but nothing
        /// reads it, and writing one per level on a child's placement would fill the
        /// table with facts about a concept that does not apply to them. So the rows are
        /// written unconditionally and the ONE thing that makes them meaningful is the
        /// track's UsesChapters flag, which the chapter map and the lesson gate both
        /// check before believing them.
        ///
        /// <c>placement</c> rather than a source name, because that is the truth: nobody
        /// read the book, the section or the lecture. The chapter map shows it, so a
        /// student can tell a chapter they were placed above from one they worked
        /// through.
        /// </summary>
        private async Task CreditMasteredChaptersAsync(
            Guid userId, IReadOnlyCollection<int> masteredLevelIds, CancellationToken cancellationToken)
        {
            foreach (var levelId in masteredLevelIds)
            {
                try
                {
                    await _chapters.RecordChapterCompletionAsync(
                        userId, levelId, ChapterCompletionReasons.Placement, cancellationToken);
                }
                catch (Exception ex)
                {
                    // One chapter failing must not cost the learner the rest of them. The
                    // placement itself is already saved either way.
                    _logger.LogWarning(ex,
                        "Chapter {LevelId} could not be credited to user {UserId} after placement.",
                        levelId, userId);
                }
            }
        }

        private async Task AwardAsync(Guid userId, long attemptId)
        {
            try
            {
                await _rewards.RecordActivityAsync(
                    new LearningActivity(
                        userId, LearningActivityKind.PlacementCompleted, RewardKeys.Attempt(attemptId)),
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _db.ChangeTracker.Clear();
                _logger.LogError(ex,
                    "Placement attempt {AttemptId} was saved, but its reward could not be granted.", attemptId);
            }
        }

        // ───────────────────────────── describing ─────────────────────────────

        private async Task<PlacementStageDto> DescribeCurrentStageAsync(
            QuizAttempt attempt, int? trackId, string language, CancellationToken cancellationToken)
        {
            var stage = await CurrentStageAsync(attempt.Id, cancellationToken);

            if (stage is null)
                return await DescribeCompletedAsync(attempt, trackId, language, cancellationToken);

            var rows = await LocalizedQuestionQuery.Project(
                    _db.QuizAttemptQuestions
                        .AsNoTracking()
                        .Where(aq => aq.QuizAttemptId == attempt.Id
                                  && aq.Question.Quiz.LevelId == stage.LevelId)
                        .Select(aq => aq.Question),
                    language)
                .ToListAsync(cancellationToken);

            // The weight each question carries in THIS attempt, frozen when the stage was
            // served — never the live Points.
            var frozenPoints = await _db.QuizAttemptQuestions
                .AsNoTracking()
                .Where(aq => aq.QuizAttemptId == attempt.Id)
                .Select(aq => new { aq.QuestionId, aq.Points })
                .ToDictionaryAsync(aq => aq.QuestionId, aq => aq.Points, cancellationToken);

            for (var i = 0; i < rows.Count; i++)
            {
                rows[i].DisplayOrder = (short)(i + 1);

                if (frozenPoints.TryGetValue(rows[i].QuestionId, out var points))
                    rows[i].Points = points;
            }

            var levels = await _placement.GetLevelsAsync(trackId, cancellationToken);
            var asked = await CountAskedAsync(attempt.Id, cancellationToken);

            return new PlacementStageDto
            {
                AttemptId = attempt.Id,
                QuizId = attempt.QuizId,
                TrackId = trackId,
                StageNumber = stage.StageNumber,
                LevelId = stage.LevelId,
                LevelTitle = levels.FirstOrDefault(l => l.Id == stage.LevelId)?.Title,
                QuestionsAsked = asked,
                MaxQuestions = _settings.EffectivePlacementMaxQuestions,
                EstimatedStagesRemaining = EstimateStagesRemaining(levels.Count, asked),
                IsComplete = false,
                Language = language,
                LanguageFallbackApplied = rows.Any(r => r.UsedFallback),
                Questions = rows.Select(r => r.ToDto()).ToList()
            };
        }

        private async Task<PlacementStageDto> DescribeCompletedAsync(
            QuizAttempt attempt, int? trackId, string language, CancellationToken cancellationToken) =>
            new()
            {
                AttemptId = attempt.Id,
                QuizId = attempt.QuizId,
                TrackId = trackId,
                StageNumber = (short)await _db.UserPlacementStages
                    .AsNoTracking()
                    .CountAsync(s => s.QuizAttemptId == attempt.Id, cancellationToken),
                QuestionsAsked = await CountAskedAsync(attempt.Id, cancellationToken),
                MaxQuestions = _settings.EffectivePlacementMaxQuestions,
                EstimatedStagesRemaining = 0,
                IsComplete = true,
                Result = await DescribeAsync(attempt.Id, cancellationToken),
                Language = language
            };

        /// <summary>
        /// A stored placement, as the app renders it: the placed level, and the levels
        /// the test actually probed with what each one showed.
        ///
        /// Unlike the exhaustive test's breakdown this lists only PROBED levels plus the
        /// placed one. Listing all forty with zeros would suggest the learner failed
        /// thirty-nine levels, when the truth is that the search never asked.
        /// </summary>
        public async Task<PlacementResultDto?> DescribeAsync(
            long attemptId, CancellationToken cancellationToken = default)
        {
            var stored = await _db.UserPlacements
                .AsNoTracking()
                .Where(p => p.QuizAttemptId == attemptId)
                .Select(p => new
                {
                    p.UserId, p.PlacedLevelId, p.TrackId, p.ScorePercentage, p.PassPercentage,
                    p.PlacedAt, p.QuestionsAsked, p.StoppedAtQuestionLimit
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (stored is null)
                return null;

            var levels = await _placement.GetLevelsAsync(stored.TrackId, cancellationToken);
            var placedLevel = levels.FirstOrDefault(l => l.Id == stored.PlacedLevelId);

            var stages = await _db.UserPlacementStages
                .AsNoTracking()
                .Where(s => s.QuizAttemptId == attemptId)
                .OrderBy(s => s.LevelRank)
                .Select(s => new
                {
                    s.LevelId, s.QuestionsAsked, s.CorrectAnswers,
                    s.TotalPoints, s.EarnedPoints, s.ScorePercentage, s.Mastered
                })
                .ToListAsync(cancellationToken);

            var breakdown = stages
                .Select(s => new PlacementLevelResultDto
                {
                    LevelId = s.LevelId,
                    LevelTitle = levels.FirstOrDefault(l => l.Id == s.LevelId)?.Title ?? string.Empty,
                    QuestionsAsked = s.QuestionsAsked,
                    CorrectAnswers = s.CorrectAnswers ?? 0,
                    TotalPoints = s.TotalPoints,
                    EarnedPoints = s.EarnedPoints ?? 0,
                    ScorePercentage = s.ScorePercentage ?? 0m,
                    Mastered = s.Mastered == true,
                    Assessed = s.Mastered is not null,
                    Probed = true
                })
                .ToList();

            // The placed level belongs in the list even when the search never probed it
            // — it is the one the app is about to open, and its absence would read as an
            // omission rather than as "we did not need to ask".
            if (breakdown.All(b => b.LevelId != stored.PlacedLevelId) && placedLevel is not null)
                breakdown.Add(new PlacementLevelResultDto
                {
                    LevelId = placedLevel.Id,
                    LevelTitle = placedLevel.Title,
                    Assessed = false,
                    Probed = false
                });

            var lessonsCompleted = await CountCreditedLessonsAsync(
                attemptId, stored.UserId, stored.PlacedLevelId, levels, cancellationToken);

            return new PlacementResultDto
            {
                LevelId = stored.PlacedLevelId,
                LevelTitle = placedLevel?.Title,
                LevelOrder = placedLevel?.Order,
                TrackId = stored.TrackId,
                ScorePercentage = stored.ScorePercentage,
                PassPercentage = stored.PassPercentage,
                PlacedAt = stored.PlacedAt,
                QuestionsAsked = stored.QuestionsAsked,
                StoppedAtQuestionLimit = stored.StoppedAtQuestionLimit,
                LessonsCompleted = lessonsCompleted,
                Levels = breakdown
            };
        }

        private async Task<int> CountCreditedLessonsAsync(
            long attemptId,
            Guid userId,
            int placedLevelId,
            IReadOnlyList<LevelSummary> levels,
            CancellationToken cancellationToken)
        {
            var placedRank = levels
                .Select((l, index) => (l.Id, index))
                .Where(x => x.Id == placedLevelId)
                .Select(x => x.index)
                .DefaultIfEmpty(0)
                .First();

            var masteredLevelIds = (await _db.UserPlacementStages
                    .AsNoTracking()
                    .Where(s => s.QuizAttemptId == attemptId
                             && s.Mastered == true
                             && s.LevelRank < placedRank)
                    .Select(s => s.LevelId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            if (masteredLevelIds.Count == 0)
                return 0;

            var lessons = await _lessons.GetPublishedLessonsAsync(userId, cancellationToken);

            return lessons.Count(l => masteredLevelIds.Contains(l.LevelId));
        }

        // ───────────────────────────── plumbing ─────────────────────────────

        /// <summary>
        /// Questions the next stage will ask.
        ///
        /// One rule for every curriculum size. Keeping a second, exhaustive path for
        /// small ladders was tempting — it makes no monotonicity assumption — but
        /// bisection is CHEAPER there too (three levels resolve in two stages, not
        /// three), and one placement implementation that is always exercised beats two
        /// where the rare one rots.
        /// </summary>
        private int StageSize(int levelCount) =>
            PlacementSearch.StageSize(
                levelCount,
                _settings.EffectivePlacementQuestionsPerStage,
                _settings.EffectivePlacementMaxQuestions);

        /// <summary>
        /// Worst case from what is left of the budget and how much bisecting remains.
        /// An estimate on purpose: it can finish sooner, never later, which is the
        /// direction a progress indicator should err in.
        /// </summary>
        private int EstimateStagesRemaining(int levelCount, int asked)
        {
            var stageSize = Math.Max(StageSize(levelCount), 1);
            var budgetLeft = Math.Max(_settings.EffectivePlacementMaxQuestions - asked, 0) / stageSize;
            var bisectionLeft = levelCount <= 1 ? 0 : (int)Math.Ceiling(Math.Log2(levelCount + 1));

            return Math.Max(Math.Min(budgetLeft, bisectionLeft), 0);
        }

        private Task<QuizAttempt?> FindOpenAttemptAsync(
            Guid userId, int quizId, CancellationToken cancellationToken)
        {
            var cutoff = _settings.AbandonCutoff(_clock.UtcNow);

            return _db.QuizAttempts
                .FirstOrDefaultAsync(
                    a => a.UserId == userId
                      && a.QuizId == quizId
                      && a.Status == QuizAttemptStatuses.InProgress
                      && a.StartedAt > cutoff,
                    cancellationToken);
        }

        /// <summary>The stage awaiting an answer: the one that has not been graded.</summary>
        private Task<UserPlacementStage?> CurrentStageAsync(long attemptId, CancellationToken cancellationToken) =>
            _db.UserPlacementStages
                .AsNoTracking()
                .Where(s => s.QuizAttemptId == attemptId && s.Mastered == null)
                .OrderBy(s => s.StageNumber)
                .FirstOrDefaultAsync(cancellationToken);

        /// <summary>What each probed level showed — the bisection's whole state.</summary>
        private async Task<Dictionary<int, bool>> OutcomesAsync(
            long attemptId, CancellationToken cancellationToken) =>
            (await _db.UserPlacementStages
                .AsNoTracking()
                .Where(s => s.QuizAttemptId == attemptId && s.Mastered != null)
                .Select(s => new { s.LevelRank, s.Mastered })
                .ToListAsync(cancellationToken))
            .ToDictionary(s => (int)s.LevelRank, s => s.Mastered!.Value);

        private Task<int> CountAskedAsync(long attemptId, CancellationToken cancellationToken) =>
            _db.QuizAttemptQuestions.AsNoTracking().CountAsync(aq => aq.QuizAttemptId == attemptId, cancellationToken);

        private bool IsExpired(DateTime startedAt) => startedAt <= _settings.AbandonCutoff(_clock.UtcNow);

        private Task<int> MarkAbandonedAsync(long attemptId, CancellationToken cancellationToken) =>
            _db.QuizAttempts
                .Where(a => a.Id == attemptId && a.Status == QuizAttemptStatuses.InProgress)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.Status, QuizAttemptStatuses.Abandoned), cancellationToken);
    }
}
