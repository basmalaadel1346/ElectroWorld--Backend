using AssessmentBL.Services.Constants;
using AssessmentDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Assessment;

namespace AssessmentBL.Services
{
    /// <summary>
    /// Describes a learner's assessment history in the vocabulary a tutor needs:
    /// the topics they keep missing, the topics they have not mastered, and their
    /// recent answers as evidence.
    ///
    /// Everything here is TOPIC-level and localized. That is a privacy decision as
    /// much as a usefulness one: the caller's purpose is to put a few words in an
    /// outbound prompt, and topic names are admin-authored curriculum text, while
    /// question text and attempt ids are the child's own record.
    /// </summary>
    public sealed class LearnerAssessmentInsightService : ILearnerAssessmentInsight
    {
        private readonly AssessmentDbContext _db;
        private readonly AssessmentSettings _settings;

        public LearnerAssessmentInsightService(AssessmentDbContext db, IOptions<AssessmentSettings> settings)
        {
            _db = db;
            _settings = settings.Value;
        }

        public async Task<IReadOnlyList<string>> GetRecentMistakeTopicsAsync(
            Guid userId,
            int maxTopics = 10,
            string? language = null,
            CancellationToken cancellationToken = default)
        {
            if (maxTopics <= 0)
                return [];

            var resolved = ContentLanguages.Normalize(language);

            // Through the attempt's frozen snapshot, not the question's live topic:
            // the point is what the child got wrong at the time, and an admin
            // re-classifying a question later does not change that.
            var rows = await _db.QuizAttemptMistakes
                .AsNoTracking()
                .Where(m => m.QuizAttempt.UserId == userId
                         && m.QuizAttemptQuestion.TopicId != null)
                .OrderByDescending(m => m.Id)
                .Select(m => new
                {
                    m.QuizAttemptQuestion.TopicId,
                    Name = LocalizedTopicName(m.QuizAttemptQuestion.Topic!, resolved)
                })
                // More than needed, because distinct topics are fewer than rows:
                // a child who missed one topic ten times must not fill the list.
                .Take(maxTopics * 10)
                .ToListAsync(cancellationToken);

            return rows
                .Where(r => !string.IsNullOrWhiteSpace(r.Name))
                .Select(r => r.Name!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(maxTopics)
                .ToList();
        }

        public async Task<IReadOnlyList<string>> GetKnowledgeGapsAsync(
            Guid userId,
            int maxTopics = 10,
            string? language = null,
            CancellationToken cancellationToken = default)
        {
            if (maxTopics <= 0)
                return [];

            var resolved = ContentLanguages.Normalize(language);

            // Only topics the child has actually attempted: a gap is something you
            // tried and did not get, not something you have not met yet. Sending
            // the whole untouched curriculum as "gaps" would make every
            // recommendation meaningless.
            var stats = await _db.UserTopicStats
                .AsNoTracking()
                .Where(s => s.UserId == userId && s.QuestionsAnsweredCount > 0)
                .GroupBy(s => s.TopicId)
                .Select(g => new
                {
                    TopicId = g.Key,
                    Answered = g.Sum(s => s.QuestionsAnsweredCount),
                    Correct = g.Sum(s => s.CorrectCount)
                })
                .ToListAsync(cancellationToken);

            if (stats.Count == 0)
                return [];

            var mastery = _settings.EffectiveTopicMasteryPercentage;

            // Judged on the same rounded accuracy the progress screen shows, so a
            // topic the child sees as mastered is never offered back as a gap.
            var weakest = stats
                .Select(s => new
                {
                    s.TopicId,
                    Accuracy = TopicProgress.AccuracyPercentage(s.Answered, s.Correct)
                })
                .Where(s => s.Accuracy < mastery)
                .OrderBy(s => s.Accuracy)
                .Take(maxTopics)
                .ToList();

            if (weakest.Count == 0)
                return [];

            var topicIds = weakest.Select(w => w.TopicId).ToList();

            var names = await _db.Topics
                .AsNoTracking()
                .Where(t => topicIds.Contains(t.Id))
                .Select(t => new { t.Id, Name = LocalizedTopicName(t, resolved) })
                .ToDictionaryAsync(t => t.Id, t => t.Name, cancellationToken);

            // Weakest first, which is the order the recommendation endpoints read:
            // they take the FIRST gap and ignore the rest.
            return weakest
                .Select(w => names.GetValueOrDefault(w.TopicId))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .ToList();
        }

        public async Task<IReadOnlyList<LearnerAnswerSignal>> GetRecentSignalsAsync(
            Guid userId,
            int maxSignals = 50,
            string? language = null,
            CancellationToken cancellationToken = default)
        {
            if (maxSignals <= 0)
                return [];

            var resolved = ContentLanguages.Normalize(language);

            // Only wrong answers are stored, so "correct" is "no mistake row" — the
            // same rule the progress map and the XP totals use.
            var rows = await _db.QuizAttemptQuestions
                .AsNoTracking()
                .Where(aq => aq.QuizAttempt.UserId == userId
                          && aq.QuizAttempt.Status == QuizAttemptStatuses.Completed
                          && aq.QuestionType != QuestionTypes.Essay
                          && aq.TopicId != null)
                .OrderByDescending(aq => aq.Id)
                .Select(aq => new
                {
                    Name = LocalizedTopicName(aq.Topic!, resolved),
                    Wrong = _db.QuizAttemptMistakes.Any(
                        m => m.QuizAttemptId == aq.QuizAttemptId && m.QuestionId == aq.QuestionId),
                    Hints = _db.QuestionHints.Count(
                        h => h.QuizAttemptId == aq.QuizAttemptId && h.QuestionId == aq.QuestionId),
                    // A retry points at the attempt it retries, so a chain's depth is
                    // the attempt number the child is really on.
                    IsRetry = aq.QuizAttempt.PreviousAttemptId != null
                })
                .Take(maxSignals)
                .ToListAsync(cancellationToken);

            // Reversed: newest-last is how the service reads a signal list.
            return rows
                .Where(r => !string.IsNullOrWhiteSpace(r.Name))
                .Reverse()
                .Select(r => new LearnerAnswerSignal(
                    r.Name!,
                    Correct: !r.Wrong,
                    HintsUsed: r.Hints,
                    AttemptNumber: r.IsRetry ? 2 : 1))
                .ToList();
        }

        /// <summary>
        /// Requested language → English → the base column, the same fallback chain
        /// every other localized read in this module uses. Written as an expression
        /// so EF translates it instead of loading translation rows.
        /// </summary>
        private static string? LocalizedTopicName(AssessmentDA.Entities.Topic topic, string language) =>
            topic.TopicTranslations
                .Where(tr => tr.LanguageCode == language)
                .Select(tr => tr.Name)
                .FirstOrDefault()
            ?? topic.TopicTranslations
                .Where(tr => tr.LanguageCode == ContentLanguages.Fallback)
                .Select(tr => tr.Name)
                .FirstOrDefault()
            ?? topic.Name;
    }
}
