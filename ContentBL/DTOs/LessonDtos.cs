namespace ContentBL.DTOs;

/// <param name="Status">Draft | Published | Hidden. Students only ever receive Published lessons.</param>
/// <param name="ReferenceId">The reference the lesson was taken from (university subjects), or null.</param>
/// <param name="PublishedAt">When first published; a lesson that has one is hidden, never deleted.</param>
/// <param name="AffectedLearners">
/// Set on a structural edit (move, hide) of a lesson students have started: how many
/// learners have progress in it, so the admin sees the reach of the change.
/// </param>
public record LessonSummaryResponse(
    int Id, int LevelId, string Title, string? Description,
    int SortOrder, bool IsPublished, string LessonType, DateTime CreatedAt,
    string? Status = null, int? ReferenceId = null, DateTime? PublishedAt = null, int? AffectedLearners = null);

public record LessonDetailResponse(
    int Id, int LevelId, string Title, string? Description,
    int SortOrder, bool IsPublished, string LessonType, DateTime CreatedAt,
    List<LessonContentResponse> Contents,
    string? Status = null, int? ReferenceId = null);

// ReferenceId: on a university subject, the reference the lesson is taken from. It must be
// linked to the chapter's subject. Null on the kids track.
public record CreateLessonRequest(int LevelId, string Title, string? Description, string LessonType = LessonTypes.Lesson, int? ReferenceId = null);
public record UpdateLessonRequest(int LevelId, string Title, string? Description, string LessonType = LessonTypes.Lesson, int? ReferenceId = null);

public record SetPublishedRequest(bool IsPublished);

/// <summary>Publish every Draft lesson of a chapter, or only those of one reference.</summary>
/// <param name="ReferenceId">Only this reference's drafts. Omitted: every draft of the chapter.</param>
public record PublishLevelLessonsRequest(int? ReferenceId = null);

/// <param name="PublishedLessonIds">The lessons this call published, in teaching order. Empty when there was nothing to publish.</param>
/// <param name="HiddenLessonsLeft">
/// Hidden lessons in the same selection, left hidden on purpose: an admin withdrew them, and
/// a bulk publish must not undo that. Publish one of them on its own to bring it back.
/// </param>
public record PublishLevelLessonsResponse(
    int LevelId, int? ReferenceId, int PublishedCount, List<int> PublishedLessonIds, int HiddenLessonsLeft);

public record SwapLessonsOrderRequest(int FirstLessonId, int SecondLessonId);

public record LessonHomeResponse(
    int LessonId,
    string LevelName,
    string LessonName,
    bool IsFirstLevelLesson,
    string LessonType,
    string LessonStatus);

/// <summary>القيم المسموحة لـ LessonType - Class ثابتة بدل ما نكتب الـ String حرفيًا في كذا
/// مكان (وممكن نضيف نوع جديد هنا بس في المستقبل، زي "practiceLesson" مثلاً).</summary>
public static class LessonTypes
{
    public const string Lesson = "lesson";
    public const string FinalLevelQuiz = "finalLevelQuiz";

    public static readonly HashSet<string> All = new(StringComparer.OrdinalIgnoreCase) { Lesson, FinalLevelQuiz };
}

/// <summary>القيم المسموحة لـ LessonStatus - بتتحسب وقت التشغيل، مفيش عمود في الداتابيز ليها.</summary>
public static class LessonStatuses
{
    public const string Completed = "completed";
    public const string InProgress = "inProgress";
    public const string Locked = "locked";
}

/// <summary>الترتيب الجديد لدروس مستوى معيّن: قايمة الـ IDs من الأول للآخر.</summary>
public record ReorderLessonsRequest(List<int> OrderedIds);
