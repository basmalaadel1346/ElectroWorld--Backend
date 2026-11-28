using AssessmentBL.Services.Constants;
using AssessmentDA.Context;
using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Shared.Common.Exceptions;
using Shared.Content;

namespace AssessmentBL.Services
{
    /// <summary>
    /// Which quizzes an admin may author: the one place the admin quiz, question and
    /// option services ask before they read or write anything.
    ///
    /// The Platform admin may author every quiz, exactly as before. A University admin
    /// may author the quizzes that belong to content — a lesson's quiz or review, a
    /// level's assessment or skip challenge — when the Content module says that lesson
    /// or level is theirs (<see cref="IContentScope"/>). So a University admin who
    /// imports a book can review and activate the quizzes the import created, and
    /// nothing of another university's.
    ///
    /// Two different refusals, on purpose:
    /// * another university's quiz (or the kids track's) is reported exactly like a
    ///   missing row — 404 with the same message — because saying 403 would confirm the
    ///   id exists;
    /// * a Standalone or Placement quiz belongs to no lesson or level, only to the
    ///   platform, so it stays the Platform admin's alone and a University admin gets the
    ///   403 their role always got for it.
    /// </summary>
    public sealed class QuizAuthoringScope
    {
        private const string PlatformOnlyMessage =
            "اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس";

        private readonly AssessmentDbContext _db;
        private readonly IContentScope _content;

        public QuizAuthoringScope(AssessmentDbContext db, IContentScope content)
        {
            _db = db;
            _content = content;
        }

        /// <summary>What a quiz of this type is bound to, and so who owns it.</summary>
        public static QuizBinding BindingOf(string quizType) => quizType switch
        {
            QuizTypes.LessonQuiz or QuizTypes.LessonReview => QuizBinding.Lesson,
            QuizTypes.LevelAssessment or QuizTypes.LevelSkip => QuizBinding.Level,
            // Standalone, Placement — and, secure by default, any type added later until
            // someone decides where it belongs.
            _ => QuizBinding.Platform
        };

        /// <summary>
        /// Creating a quiz: its type, and the lesson or level it will be bound to, must be
        /// the caller's. Checked against the TARGET the request names.
        /// </summary>
        public async Task EnsureCanCreateAsync(
            ContentScopeActor actor, string quizType, int? levelId, int? lessonId, CancellationToken cancellationToken = default)
        {
            if (actor.IsPlatformAdmin)
                return;

            await EnsureCoversAsync(actor, quizType, levelId, lessonId, notFound: null, cancellationToken);
        }

        public async Task EnsureCanManageQuizAsync(ContentScopeActor actor, int quizId, CancellationToken cancellationToken = default)
        {
            if (actor.IsPlatformAdmin)
                return;

            var notFound = $"الاختبار رقم {quizId} غير موجود";

            var quiz = await _db.Quizzes.AsNoTracking()
                .Where(q => q.Id == quizId)
                .Select(q => new { q.QuizType, q.LevelId, q.LessonId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new KeyNotFoundException(notFound);

            await EnsureCoversAsync(actor, quiz.QuizType, quiz.LevelId, quiz.LessonId, notFound, cancellationToken);
        }

        public async Task EnsureCanManageQuestionAsync(ContentScopeActor actor, int questionId, CancellationToken cancellationToken = default)
        {
            if (actor.IsPlatformAdmin)
                return;

            var notFound = $"السؤال رقم {questionId} غير موجود";

            var quiz = await _db.Questions.AsNoTracking()
                .Where(q => q.Id == questionId)
                .Select(q => new { q.Quiz.QuizType, q.Quiz.LevelId, q.Quiz.LessonId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new KeyNotFoundException(notFound);

            await EnsureCoversAsync(actor, quiz.QuizType, quiz.LevelId, quiz.LessonId, notFound, cancellationToken);
        }

        public async Task EnsureCanManageOptionAsync(ContentScopeActor actor, int optionId, CancellationToken cancellationToken = default)
        {
            if (actor.IsPlatformAdmin)
                return;

            var notFound = $"الاختيار رقم {optionId} غير موجود";

            var quiz = await _db.QuestionOptions.AsNoTracking()
                .Where(o => o.Id == optionId)
                .Select(o => new { o.Question.Quiz.QuizType, o.Question.Quiz.LevelId, o.Question.Quiz.LessonId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new KeyNotFoundException(notFound);

            await EnsureCoversAsync(actor, quiz.QuizType, quiz.LevelId, quiz.LessonId, notFound, cancellationToken);
        }

        /// <summary>
        /// Narrows an admin quiz list to what the caller may author. Unchanged for the
        /// Platform admin. A University admin sees only the lesson and level quizzes of
        /// their own university; asking for a Platform-only type by name is a 403, not an
        /// empty page that would read as "there are none".
        /// </summary>
        public async Task<IQueryable<Quiz>> RestrictAsync(
            IQueryable<Quiz> quizzes, ContentScopeActor actor, string? quizTypeFilter, CancellationToken cancellationToken = default)
        {
            if (actor.IsPlatformAdmin)
                return quizzes;

            if (QuizTypes.Normalize(quizTypeFilter) is string type && BindingOf(type) == QuizBinding.Platform)
                throw new ForbiddenException(PlatformOnlyMessage);

            var managed = await _content.GetManagedContentAsync(actor, cancellationToken);

            if (managed.IsEverything)
                return quizzes;

            // Lists, not the sets: EF Core translates List.Contains into one parameter.
            var lessonIds = managed.LessonIds.ToList();
            var levelIds = managed.LevelIds.ToList();

            // A Standalone or Placement quiz has neither id, so it never matches.
            return quizzes.Where(q =>
                (q.LessonId != null && lessonIds.Contains(q.LessonId.Value))
             || (q.LevelId != null && levelIds.Contains(q.LevelId.Value)));
        }

        /// <param name="notFound">
        /// The message of the row the caller named (quiz, question, option), so an
        /// out-of-scope id reads exactly like a missing one. Null on creation, where the
        /// named row is the lesson or level itself.
        /// </param>
        private async Task EnsureCoversAsync(
            ContentScopeActor actor,
            string quizType,
            int? levelId,
            int? lessonId,
            string? notFound,
            CancellationToken cancellationToken)
        {
            switch (BindingOf(quizType))
            {
                case QuizBinding.Lesson:
                    if (lessonId is not int lesson || !await _content.CanManageLessonAsync(actor, lesson, cancellationToken))
                        throw new KeyNotFoundException(notFound ?? $"الدرس رقم {lessonId} غير موجود");
                    break;

                case QuizBinding.Level:
                    if (levelId is not int level || !await _content.CanManageLevelAsync(actor, level, cancellationToken))
                        throw new KeyNotFoundException(notFound ?? $"المستوى رقم {levelId} غير موجود");
                    break;

                default:
                    throw new ForbiddenException(PlatformOnlyMessage);
            }
        }
    }

    /// <summary>What a quiz type is bound to — which decides who may author it.</summary>
    public enum QuizBinding
    {
        /// <summary>Standalone, Placement: no lesson or level. Platform admin only.</summary>
        Platform,

        /// <summary>LessonQuiz, LessonReview: whoever manages the lesson.</summary>
        Lesson,

        /// <summary>LevelAssessment, LevelSkip: whoever manages the level.</summary>
        Level
    }
}
