using AssessmentBL.Services.Constants;
using AssessmentDA.Context;
using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Shared.Assessment;

namespace AssessmentBL.Services
{
    /// <summary>
    /// The Assessment side of <see cref="IImportedQuestionWriter"/>: questions printed in an
    /// imported PDF become an inactive lesson quiz of inactive questions — drafts in every
    /// sense the admin dashboard already understands. Activation goes through the existing
    /// endpoints and their checks; nothing here can make a question visible to a student.
    /// </summary>
    public sealed class ImportedQuestionWriter : IImportedQuestionWriter
    {
        private const int MaxQuestionLength = 2000;
        private const int MaxOptionLength = 500;

        // Mirrors Quizzes.ImportKey NVARCHAR(100) (migration 014).
        private const int MaxImportKeyLength = 100;

        private readonly AssessmentDbContext _db;

        public ImportedQuestionWriter(AssessmentDbContext db) => _db = db;

        public async Task<ImportedQuizResult> CreateDraftLessonQuizAsync(
            int lessonId,
            string title,
            IReadOnlyList<ImportedQuestion> questions,
            string? importKey = null,
            CancellationToken cancellationToken = default)
        {
            var key = NormalizeImportKey(importKey);

            // A retried import step: the quiz is already there, so hand back what the
            // earlier run created instead of a second copy.
            if (key is not null && await FindByImportKeyAsync(key, lessonId, cancellationToken) is { } existing)
                return existing;

            var now = DateTime.UtcNow;

            var quiz = new Quiz
            {
                Title = Clip(string.IsNullOrWhiteSpace(title) ? "Imported questions" : title.Trim(), 200),
                Description = "Imported from the source PDF — review each question before activating it.",
                QuizType = QuizTypes.LessonQuiz,
                // A lesson quiz names its lesson and nothing else (CK_Quizzes_TypeMatchesReference).
                LessonId = lessonId,
                // Drafts: the quiz and every question stay out of every attempt until an
                // admin activates them.
                IsActive = false,
                CreatedAt = now,
                ImportKey = key
            };

            short order = 0;

            foreach (var source in questions)
            {
                var isTrueFalse = source.Kind == QuestionTypes.TrueFalse;
                var options = source.Options.Take(isTrueFalse ? 2 : 6).ToList();

                var question = new Question
                {
                    QuestionText = Clip(source.Text.Trim(), MaxQuestionLength),
                    QuestionType = isTrueFalse ? QuestionTypes.TrueFalse : QuestionTypes.MultipleChoice,
                    Difficulty = QuestionDifficulties.Medium,
                    DisplayOrder = ++order,
                    Points = 1,
                    IsActive = false,
                    CreatedAt = now
                };

                for (var i = 0; i < options.Count; i++)
                    question.QuestionOptions.Add(new QuestionOption
                    {
                        OptionText = Clip(options[i].Trim(), MaxOptionLength),
                        IsCorrect = source.CorrectIndex == i,
                        DisplayOrder = (short)(i + 1),
                        CreatedAt = now
                    });

                quiz.Questions.Add(question);
            }

            _db.Quizzes.Add(quiz);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (key is not null && ex.IsUniqueViolationOf("UQ_Quizzes_ImportKey"))
            {
                // Two retries raced past the lookup and the other one committed first:
                // UQ_Quizzes_ImportKey kept this one out. Nothing of ours was saved (one
                // SaveChanges, one transaction), so forget it and return the winner's.
                Forget(quiz);

                var winner = await FindByImportKeyAsync(key, lessonId, cancellationToken);
                if (winner is null)
                    throw;

                return winner;
            }

            return new ImportedQuizResult(quiz.Id, quiz.Questions.OrderBy(q => q.DisplayOrder).Select(q => q.Id).ToList());
        }

        /// <summary>
        /// The quiz an earlier call created under this key, with its question ids in display
        /// order — the order they were handed in, which is what the caller maps back onto
        /// its own question list.
        /// </summary>
        private async Task<ImportedQuizResult?> FindByImportKeyAsync(string key, int lessonId, CancellationToken cancellationToken)
        {
            var existing = await _db.Quizzes.AsNoTracking()
                .Where(q => q.ImportKey == key)
                .Select(q => new
                {
                    q.Id,
                    q.LessonId,
                    QuestionIds = q.Questions.OrderBy(question => question.DisplayOrder).Select(question => question.Id).ToList()
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (existing is null)
                return null;

            // The key names its lesson. The same key for another lesson is a caller bug, and
            // answering with this quiz would file one lesson's questions under another.
            if (existing.LessonId != lessonId)
                throw new InvalidOperationException(
                    $"Import key '{key}' already belongs to the quiz of lesson {existing.LessonId}, not lesson {lessonId}.");

            return new ImportedQuizResult(existing.Id, existing.QuestionIds);
        }

        private static string? NormalizeImportKey(string? importKey)
        {
            if (string.IsNullOrWhiteSpace(importKey))
                return null;

            var key = importKey.Trim();

            if (key.Length > MaxImportKeyLength)
                throw new ArgumentException(
                    $"An import key is at most {MaxImportKeyLength} characters.", nameof(importKey));

            return key;
        }

        private void Forget(Quiz quiz)
        {
            // Snapshots: detaching an entity makes EF's fix-up take it out of its parent's
            // collection, and changing a collection mid-loop throws — which turned losing the
            // race into a failure instead of the winner's quiz.
            foreach (var question in quiz.Questions.ToList())
            {
                foreach (var option in question.QuestionOptions.ToList())
                    _db.Entry(option).State = EntityState.Detached;

                _db.Entry(question).State = EntityState.Detached;
            }

            _db.Entry(quiz).State = EntityState.Detached;
        }

        private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
    }
}
