using ContentBL.Services;
using ContentDA.Entities;

namespace Content.Tests;

/// <summary>
/// The rule that makes a university chapter work: a level is not one queue of
/// lessons, it is the same material told three ways — from the book, from the
/// section, and from the lecture.
///
/// Get this wrong in the obvious way and the bug is silent and expensive: a student
/// reading the lecture notes is made to work through the book's lessons and the
/// section's lessons first, because they sort earlier. Three parallel paths become
/// one long queue through the same material three times, and it looks like the
/// course was simply designed that way.
/// </summary>
public class ChapterOrderingTests
{
    private static LessonOrder Lesson(int id, int order, string? source = null) =>
        new(id, $"Lesson {id}", order, source);

    // The three sources of one chapter, interleaved by SortOrder exactly as an author
    // would number them within each source.
    private static List<LessonOrder> ThreeSources() =>
    [
        Lesson(1, 1, ChapterCompletionSources.Book),
        Lesson(2, 2, ChapterCompletionSources.Book),
        Lesson(3, 3, ChapterCompletionSources.Book),
        Lesson(10, 1, ChapterCompletionSources.Section),
        Lesson(11, 2, ChapterCompletionSources.Section),
        Lesson(20, 1, ChapterCompletionSources.Lecture),
        Lesson(21, 2, ChapterCompletionSources.Lecture),
        Lesson(22, 3, ChapterCompletionSources.Lecture)
    ];

    [Fact]
    public void OnAChapterTrackEachSourceStartsOpen()
    {
        var predecessors = ChapterOrdering.Predecessors(ThreeSources(), usesChapters: true);

        // The first lesson of every source is open from the start. This is the whole
        // point: a student may begin from any of the three.
        Assert.Null(predecessors[1]);
        Assert.Null(predecessors[10]);
        Assert.Null(predecessors[20]);
    }

    [Fact]
    public void OnAChapterTrackALessonIsGatedByThePreviousOneInItsOwnSource()
    {
        var predecessors = ChapterOrdering.Predecessors(ThreeSources(), usesChapters: true);

        Assert.Equal(1, predecessors[2]!.Id);
        Assert.Equal(2, predecessors[3]!.Id);
        Assert.Equal(10, predecessors[11]!.Id);
        Assert.Equal(21, predecessors[22]!.Id);
    }

    [Fact]
    public void ALessonIsNeverGatedByALessonFromAnotherSource()
    {
        var lessons = ThreeSources();
        var predecessors = ChapterOrdering.Predecessors(lessons, usesChapters: true);
        var sourceOf = lessons.ToDictionary(l => l.Id, l => l.ChapterSource);

        // The bug this exists to catch. Sorting the level as one list would gate the
        // lecture's first lesson behind the section's last one, because it sorts later.
        foreach (var (lessonId, predecessor) in predecessors)
        {
            if (predecessor is null)
                continue;

            Assert.Equal(sourceOf[lessonId], predecessor.ChapterSource);
        }
    }

    [Fact]
    public void OnAnOrdinaryTrackTheWholeLevelIsOneQueue()
    {
        var lessons = new List<LessonOrder>
        {
            Lesson(1, 1),
            Lesson(2, 2),
            Lesson(3, 3)
        };

        var predecessors = ChapterOrdering.Predecessors(lessons, usesChapters: false);

        Assert.Null(predecessors[1]);
        Assert.Equal(1, predecessors[2]!.Id);
        Assert.Equal(2, predecessors[3]!.Id);
    }

    [Fact]
    public void OnAnOrdinaryTrackASourceColumnIsIgnored()
    {
        // Defence against a mis-authored row: a lesson on the kids track that somehow
        // carries a source must not split that level into parallel paths.
        var predecessors = ChapterOrdering.Predecessors(ThreeSources(), usesChapters: false);

        Assert.Null(predecessors[1]);
        Assert.Equal(1, predecessors[10]!.Id);
    }

    [Fact]
    public void TiesAreBrokenByIdSoTheOrderIsStable()
    {
        var lessons = new List<LessonOrder>
        {
            Lesson(7, 1, ChapterCompletionSources.Book),
            Lesson(4, 1, ChapterCompletionSources.Book)
        };

        var predecessors = ChapterOrdering.Predecessors(lessons, usesChapters: true);

        // Two lessons at the same SortOrder must not swap places between requests, or a
        // learner's gate would move under them.
        Assert.Null(predecessors[4]);
        Assert.Equal(4, predecessors[7]!.Id);
    }

    [Fact]
    public void LessonsWithNoSourceFormTheirOwnQueue()
    {
        var lessons = new List<LessonOrder>
        {
            Lesson(1, 1, ChapterCompletionSources.Book),
            Lesson(50, 1),
            Lesson(51, 2)
        };

        var predecessors = ChapterOrdering.Predecessors(lessons, usesChapters: true);

        // A lesson covering the whole chapter rather than one telling of it.
        Assert.Null(predecessors[50]);
        Assert.Equal(50, predecessors[51]!.Id);
        Assert.Null(predecessors[1]);
    }

    // ------------------------------------------------------- which sources exist

    [Fact]
    public void OnlySourcesWithPublishedLessonsAreListedAndAlwaysInTheSameOrder()
    {
        var lessons = new List<LessonOrder>
        {
            Lesson(20, 1, ChapterCompletionSources.Lecture),
            Lesson(1, 1, ChapterCompletionSources.Book)
        };

        // Book, section, slides — the order the course is taught in, not the order the
        // rows came back in. And no empty section tab for the app to render. 007's
        // "lecture" is read as slides (011), so old rows group with new ones.
        Assert.Equal(
            [ChapterCompletionSources.Book, ChapterCompletionSources.Slides],
            ChapterOrdering.SourcesOf(lessons));
    }

    [Fact]
    public void AChapterWithNoSourcedLessonsHasNoSources()
    {
        Assert.Empty(ChapterOrdering.SourcesOf([Lesson(1, 1)]));
        Assert.Empty(ChapterOrdering.SourcesOf([]));
    }

    // ---------------------------------------------- what completes the chapter

    [Fact]
    public void FinishingOneSourceCompletesTheChapter()
    {
        var lessons = ThreeSources();

        // Every lecture lesson, and nothing else. This is the sentence the whole
        // feature exists for. ("lecture" rows are recorded as slides since 011.)
        var completed = new HashSet<int> { 20, 21, 22 };

        Assert.Equal(
            ChapterCompletionSources.Slides,
            ChapterOrdering.FirstCompletedSource(lessons, completed));
    }

    [Fact]
    public void AlmostFinishingASourceCompletesNothing()
    {
        var lessons = ThreeSources();
        var completed = new HashSet<int> { 20, 21 };

        Assert.Null(ChapterOrdering.FirstCompletedSource(lessons, completed));
    }

    [Fact]
    public void LessonsScatteredAcrossSourcesDoNotAddUpToACompletion()
    {
        var lessons = ThreeSources();

        // Eight lessons' worth of effort spread over three sources, and not one of them
        // finished. Counting these as a completion would unlock the next chapter for a
        // student who has not covered this one from any single telling.
        var completed = new HashSet<int> { 1, 2, 10, 20, 21 };

        Assert.Null(ChapterOrdering.FirstCompletedSource(lessons, completed));
    }

    [Fact]
    public void WhenTwoSourcesAreFinishedTheFirstInTeachingOrderIsRecorded()
    {
        var lessons = ThreeSources();
        var completed = new HashSet<int> { 1, 2, 3, 20, 21, 22 };

        Assert.Equal(
            ChapterCompletionSources.Book,
            ChapterOrdering.FirstCompletedSource(lessons, completed));
    }

    [Fact]
    public void AnEmptySourceIsNotACompletedSource()
    {
        // "All of nothing is done" is true and useless: it would complete a chapter
        // nobody has opened. A source with no published lessons is not a source.
        Assert.Null(ChapterOrdering.FirstCompletedSource([], new HashSet<int>()));
        Assert.Null(ChapterOrdering.FirstCompletedSource([Lesson(1, 1)], new HashSet<int> { 1 }));
    }

    [Fact]
    public void SourceNamesAreMatchedWhateverTheCasing()
    {
        var lessons = new List<LessonOrder>
        {
            Lesson(1, 1, "BOOK"),
            Lesson(2, 2, "Book")
        };

        Assert.Equal([ChapterCompletionSources.Book], ChapterOrdering.SourcesOf(lessons));

        var predecessors = ChapterOrdering.Predecessors(lessons, usesChapters: true);
        Assert.Equal(1, predecessors[2]!.Id);
    }

    [Fact]
    public void AnUnrecognisedSourceIsTreatedAsNoSourceRatherThanAsAFourthOne()
    {
        // A typo in authored data must not create a silent fourth path that nothing
        // can ever complete.
        Assert.Null(ChapterCompletionSources.NormalizeSource("lectures"));
        Assert.Empty(ChapterOrdering.SourcesOf([Lesson(1, 1, "lectures")]));
    }

    [Fact]
    public void TheCompletionSourceListsAgreeWithEachOther()
    {
        // ContentDA cannot reference Shared, so the two lists are duplicated on purpose
        // and must change together. The database's check constraint is the last line of
        // defence; this is the first.
        Assert.Equal(
            Shared.Content.ChapterCompletionReasons.All.OrderBy(x => x, StringComparer.Ordinal),
            ChapterCompletionSources.All.OrderBy(x => x, StringComparer.Ordinal));

        // And only 'self' may ever be unverified — the same rule as
        // CK_ChapterCompletions_SelfDeclaredMatchesSource.
        Assert.Equal(Shared.Content.ChapterCompletionReasons.SelfDeclared, ChapterCompletionSources.SelfDeclared);
    }

    // ----------------------------------------------------- references (011)

    private static LessonOrder FromReference(int id, int order, int referenceId, string source = ReferenceSourceTypes.Book) =>
        new(id, $"Lesson {id}", order, source, referenceId);

    [Fact]
    public void TwoBooksOfTheSameSourceTypeAreTwoParallelPaths()
    {
        // The 2026 book and the 2027 book are both "book" — 007 would have queued them as
        // one path. As references they are two, each open from its first lesson.
        var lessons = new List<LessonOrder>
        {
            FromReference(1, 1, referenceId: 31),
            FromReference(2, 2, referenceId: 31),
            FromReference(3, 1, referenceId: 32),
            FromReference(4, 2, referenceId: 32)
        };

        var predecessors = ChapterOrdering.Predecessors(lessons, usesChapters: true);

        Assert.Null(predecessors[1]);
        Assert.Null(predecessors[3]);
        Assert.Equal(1, predecessors[2]!.Id);
        Assert.Equal(3, predecessors[4]!.Id);
    }

    [Fact]
    public void FinishingAnyOneReferenceCompletesTheChapter_AndSaysWhichReference()
    {
        var lessons = new List<LessonOrder>
        {
            FromReference(1, 1, referenceId: 31),
            FromReference(2, 2, referenceId: 31),
            FromReference(3, 1, referenceId: 32, ReferenceSourceTypes.Slides)
        };

        var path = ChapterOrdering.FirstCompletedPath(lessons, new HashSet<int> { 3 });

        Assert.NotNull(path);
        Assert.Equal(32, path!.ReferenceId);
        Assert.Equal(ChapterCompletionSources.Reference, path.CompletedVia);
    }

    [Fact]
    public void PathsListReferencesFirstThenLegacySources_EachOnce()
    {
        var lessons = new List<LessonOrder>
        {
            Lesson(9, 1, ChapterCompletionSources.Section),
            FromReference(1, 2, referenceId: 31),
            FromReference(2, 1, referenceId: 32),
            FromReference(3, 3, referenceId: 31)
        };

        var paths = ChapterOrdering.PathsOf(lessons);

        Assert.Equal(new int?[] { 32, 31, null }, paths.Select(p => p.ReferenceId));
        Assert.Equal(ChapterCompletionSources.Section, paths[2].Source);
    }

    [Fact]
    public void AnEmptyChapterIsNeverCompleted()
    {
        Assert.Null(ChapterOrdering.FirstCompletedPath([], new HashSet<int> { 1, 2 }));
    }
}
