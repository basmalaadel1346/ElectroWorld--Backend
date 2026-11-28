namespace ContentBL.DTOs;

/// <summary>
/// خريطة الشابترات للمسار اللي المتعلم فيه: إيه الشابترات، خلّص منها إيه، وإيه
/// المصادر المتاحة لكل واحد.
///
/// بترجع للمسارات العادية كمان، بـ <see cref="UsesChapters"/> = false ومن غير
/// مصادر - عشان الفلاتر مايحتاجوش يعرفوا نوع المسار قبل ما يسألوا.
/// </summary>
/// <param name="ChosenReferenceId">The reference the student chose for this subject (011), or null.</param>
public record ChapterMapResponse(
    int TrackId,
    string TrackCode,
    string TrackTitle,
    bool UsesChapters,
    bool AllowsSelfDeclaredSkip,
    List<ChapterResponse> Chapters,
    int? ChosenReferenceId = null);

/// <param name="LevelId">المستوى اللي هو الشابتر نفسه.</param>
/// <param name="IsCompleted">خلص الشابتر بأي طريقة - أي مصدر، أو اختبار، أو بقراره.</param>
/// <param name="CompletedVia">book | section | slides | lecture | reference | quiz | placement | self، أو null.</param>
/// <param name="IsSelfDeclared">قاله بنفسه من غير اختبار. هو الوحيد اللي بيتلغى.</param>
/// <param name="IsUnlocked">الشابتر اللي قبله خلص (أو ده أول شابتر).</param>
public record ChapterResponse(
    int LevelId,
    string Title,
    int Order,
    bool IsCompleted,
    string? CompletedVia,
    bool IsSelfDeclared,
    DateTime? CompletedAt,
    bool IsUnlocked,
    List<ChapterSourceResponse> Sources,
    List<ChapterReferenceResponse>? References = null,
    int? CompletedReferenceId = null);

/// <summary>
/// One reference's path through a chapter (011): its lessons here, how many the learner
/// finished, and whether it is the reference they chose. Finishing any one completes the
/// chapter.
/// </summary>
public record ChapterReferenceResponse(
    int ReferenceId,
    string Title,
    string SourceType,
    short? AcademicYear,
    string? InstructorName,
    string? InstructorRole,
    int LessonCount,
    int CompletedLessonCount,
    bool IsComplete,
    bool IsChosen);

/// <summary>
/// واحد من تلات طرق تقديم نفس الشابتر. المتعلم يخلّص أي واحد منهم، والشابتر يتحسب
/// خلص - فالتقدم بيتعرض لكل مصدر لوحده.
/// </summary>
public record ChapterSourceResponse(
    string Source,
    int LessonCount,
    int CompletedLessonCount,
    bool IsComplete);

/// <summary>نتيجة تسجيل أو إلغاء إكمال شابتر بقرار المتعلم.</summary>
public record ChapterCompletionResponse(
    int LevelId,
    bool IsCompleted,
    string? CompletedVia,
    bool IsSelfDeclared,
    DateTime? CompletedAt,
    string Message);
