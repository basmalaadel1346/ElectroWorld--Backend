using System.Reflection;
using AssessmentBL.Services;
using AssessmentBL.Services.Constants;
using AssessmentDA.Context;
using AssessmentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Shared.Common.Exceptions;
using Shared.Content;

namespace Assessment.Tests;

/// <summary>
/// Who may author which quiz. University admins were let into the quiz endpoints so they
/// can activate what their imports created; these pin the decision itself, with the
/// Content module's answer faked: content-bound quizzes follow their lesson or level, a
/// Standalone or Placement quiz stays the Platform admin's (403), and anything out of
/// scope reads as missing (404). The database-backed lookups are covered end to end in
/// Integration.Tests/UniversityAdminQuizTests.
/// </summary>
public class QuizAuthoringScopeTests
{
    private static readonly ContentScopeActor Platform = new(Guid.NewGuid(), IsPlatformAdmin: true, IsUniversityAdmin: false);
    private static readonly ContentScopeActor UniversityAdmin = new(Guid.NewGuid(), IsPlatformAdmin: false, IsUniversityAdmin: true);

    private const int OwnLesson = 10, OtherLesson = 20, OwnLevel = 1, OtherLevel = 2;

    /// <summary>The Content module's answer: the University admin owns lesson 10 and level 1.</summary>
    private sealed class FakeContentScope : IContentScope
    {
        public int Calls { get; private set; }

        public Task<bool> CanManageLessonAsync(ContentScopeActor actor, int lessonId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(actor.IsPlatformAdmin || lessonId == OwnLesson);
        }

        public Task<bool> CanManageLevelAsync(ContentScopeActor actor, int levelId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(actor.IsPlatformAdmin || levelId == OwnLevel);
        }

        public Task<ManagedContent> GetManagedContentAsync(ContentScopeActor actor, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(actor.IsPlatformAdmin
                ? ManagedContent.Everything
                : new ManagedContent(false, new HashSet<int> { OwnLesson }, new HashSet<int> { OwnLevel }));
        }
    }

    // Never opened: creation and list filtering do not touch the database.
    private static AssessmentDbContext Context() =>
        new(new DbContextOptionsBuilder<AssessmentDbContext>()
            .UseSqlServer("Server=none;Database=VoltDB;Trusted_Connection=True;")
            .Options);

    private static (QuizAuthoringScope Scope, FakeContentScope Content) Create()
    {
        var content = new FakeContentScope();
        return (new QuizAuthoringScope(Context(), content), content);
    }

    // ------------------------------------------------------------------ binding

    [Theory]
    [InlineData(QuizTypes.LessonQuiz, QuizBinding.Lesson)]
    [InlineData(QuizTypes.LessonReview, QuizBinding.Lesson)]
    [InlineData(QuizTypes.LevelAssessment, QuizBinding.Level)]
    [InlineData(QuizTypes.LevelSkip, QuizBinding.Level)]
    [InlineData(QuizTypes.Standalone, QuizBinding.Platform)]
    [InlineData(QuizTypes.Placement, QuizBinding.Platform)]
    public void EachQuizTypeBelongsToItsLessonItsLevelOrThePlatform(string quizType, QuizBinding expected)
        => Assert.Equal(expected, QuizAuthoringScope.BindingOf(quizType));

    [Fact]
    public void EveryKnownQuizTypeIsDecided_AndAnUnknownOneIsPlatformOnly()
    {
        // A new quiz type must be placed on purpose; until then it is closed to
        // University admins rather than silently open.
        Assert.Equal(6, QuizTypes.All.Length);
        Assert.Equal(QuizBinding.Platform, QuizAuthoringScope.BindingOf("SomethingNew"));
    }

    // ------------------------------------------------------------------ creating

    [Theory]
    [InlineData(QuizTypes.Standalone, null, null)]
    [InlineData(QuizTypes.Placement, null, null)]
    [InlineData(QuizTypes.LessonQuiz, null, OtherLesson)]
    [InlineData(QuizTypes.LevelSkip, OtherLevel, null)]
    public async Task ThePlatformAdminCreatesAnyQuiz_WithoutAskingContent(string quizType, int? levelId, int? lessonId)
    {
        var (scope, content) = Create();

        await scope.EnsureCanCreateAsync(Platform, quizType, levelId, lessonId);

        Assert.Equal(0, content.Calls);
    }

    [Theory]
    [InlineData(QuizTypes.Standalone)]
    [InlineData(QuizTypes.Placement)]
    public async Task AUniversityAdminCannotCreateAStandaloneOrPlacementQuiz(string quizType)
    {
        var (scope, _) = Create();

        await Assert.ThrowsAsync<ForbiddenException>(() => scope.EnsureCanCreateAsync(UniversityAdmin, quizType, null, null));
    }

    [Theory]
    [InlineData(QuizTypes.LessonQuiz)]
    [InlineData(QuizTypes.LessonReview)]
    public async Task AUniversityAdminCreatesALessonQuiz_OnlyOnTheirOwnLesson(string quizType)
    {
        var (scope, _) = Create();

        await scope.EnsureCanCreateAsync(UniversityAdmin, quizType, null, OwnLesson);

        // Another university's lesson reads exactly like a missing one.
        var error = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => scope.EnsureCanCreateAsync(UniversityAdmin, quizType, null, OtherLesson));
        Assert.Equal($"الدرس رقم {OtherLesson} غير موجود", error.Message);
    }

    [Theory]
    [InlineData(QuizTypes.LevelAssessment)]
    [InlineData(QuizTypes.LevelSkip)]
    public async Task AUniversityAdminCreatesALevelQuiz_OnlyOnTheirOwnLevel(string quizType)
    {
        var (scope, _) = Create();

        await scope.EnsureCanCreateAsync(UniversityAdmin, quizType, OwnLevel, null);

        var error = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => scope.EnsureCanCreateAsync(UniversityAdmin, quizType, OtherLevel, null));
        Assert.Equal($"المستوى رقم {OtherLevel} غير موجود", error.Message);
    }

    // ------------------------------------------------------------------ lists

    private static readonly Quiz[] AllQuizzes =
    [
        new() { Id = 1, QuizType = QuizTypes.LessonQuiz, LessonId = OwnLesson },
        new() { Id = 2, QuizType = QuizTypes.LessonQuiz, LessonId = OtherLesson },
        new() { Id = 3, QuizType = QuizTypes.LevelSkip, LevelId = OwnLevel },
        new() { Id = 4, QuizType = QuizTypes.LevelAssessment, LevelId = OtherLevel },
        new() { Id = 5, QuizType = QuizTypes.Standalone },
        new() { Id = 6, QuizType = QuizTypes.Placement }
    ];

    [Fact]
    public async Task AUniversityAdminsListHoldsOnlyTheirOwnLessonAndLevelQuizzes()
    {
        var (scope, _) = Create();

        var visible = await scope.RestrictAsync(AllQuizzes.AsQueryable(), UniversityAdmin, quizTypeFilter: null);

        Assert.Equal([1, 3], visible.Select(q => q.Id).OrderBy(id => id));
    }

    [Fact]
    public async Task ThePlatformAdminsListIsNotFiltered()
    {
        var (scope, content) = Create();

        var visible = await scope.RestrictAsync(AllQuizzes.AsQueryable(), Platform, quizTypeFilter: "placement");

        Assert.Equal(6, visible.Count());
        Assert.Equal(0, content.Calls);
    }

    [Theory]
    [InlineData("Standalone")]
    [InlineData("placement")]
    public async Task AUniversityAdminAskingForAPlatformOnlyTypeIsForbidden_NotShownAnEmptyPage(string filter)
    {
        var (scope, _) = Create();

        await Assert.ThrowsAsync<ForbiddenException>(
            () => scope.RestrictAsync(AllQuizzes.AsQueryable(), UniversityAdmin, filter));
    }
}

/// <summary>
/// An imported quiz is created once per import key (migration 014): the EF model must
/// declare the same column and filtered unique index, and the key is validated before
/// it reaches the database.
/// </summary>
public class ImportedQuizKeyTests
{
    [Fact]
    public void Model_Quizzes_DeclareAFilteredUniqueImportKey()
    {
        using var db = new AssessmentDbContext(new DbContextOptionsBuilder<AssessmentDbContext>()
            .UseSqlServer("Server=none;Database=VoltDB;Trusted_Connection=True;")
            .Options);

        var quiz = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Quiz))!;

        Assert.Equal(100, quiz.FindProperty(nameof(Quiz.ImportKey))!.GetMaxLength());

        var index = Assert.Single(quiz.GetIndexes(), i => i.GetDatabaseName() == "UQ_Quizzes_ImportKey");
        Assert.True(index.IsUnique);
        Assert.Equal("([ImportKey] IS NOT NULL)", index.GetFilter());
    }

    private static string? Normalize(string? key)
    {
        try
        {
            return (string?)typeof(ImportedQuestionWriter)
                .GetMethod("NormalizeImportKey", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [key]);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoKey_MeansNoIdempotency(string? key) => Assert.Null(Normalize(key));

    [Fact]
    public void AKeyIsTrimmed_AndLimitedToItsColumn()
    {
        Assert.Equal("import:7:lesson:42", Normalize("  import:7:lesson:42 "));
        Assert.Throws<ArgumentException>(() => Normalize(new string('k', 101)));
    }
}
