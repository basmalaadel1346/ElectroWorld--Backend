namespace ContentBL.Services;

/// <summary>
/// إيه الدرس اللي لازم يتعدّى قبل كل درس - القاعدة نفسها، من غير قاعدة بيانات.
///
/// على المسار العادي الترتيب واحد: الدرس الأول مفتوح، وكل درس بعده مربوط باللي
/// قبله في نفس المستوى.
///
/// على مسار الشابترات المستوى مش خط واحد؛ هو نفس المادة مشروحة تلات مرات - من
/// الكتاب، ومن السكشن، ومن المحاضرة. فالترتيب بيبقى جوه المصدر: درس رقم ٣ في
/// الكتاب مربوط بدرس رقم ٢ في الكتاب، مش بآخر درس اتسجّل في المستوى. لو ربطناهم
/// كلهم في خط واحد، طالب بيقرا من المحاضرة كان لازم يفتح دروس الكتاب والسكشن
/// الأول - وده بالظبط عكس فكرة إن المصادر التلاتة بدائل لبعضها.
///
/// الدروس اللي مالهاش مصدر (ChapterSource = null) بتتعامل كمجموعة رابعة بتغطي
/// الشابتر كله، وبتفضل مرتبة جوه نفسها.
/// </summary>
public static class ChapterOrdering
{
    /// <summary>
    /// قاموس: لكل درس، الدرس اللي بيقفله - أو null لو مفتوح من البداية.
    ///
    /// الترتيب بالـ SortOrder وبعدين بالـ Id، نفس ترتيب الـ Content في كل حاجة تانية،
    /// عشان ترتيبين متساويين مايقلبوش على بعض من نداء للتاني.
    /// </summary>
    public static IReadOnlyDictionary<int, LessonOrder?> Predecessors(
        IReadOnlyList<LessonOrder> lessons, bool usesChapters)
    {
        var predecessors = new Dictionary<int, LessonOrder?>(lessons.Count);

        // مفتاح المجموعة: المسار (المرجع، أو المصدر للدروس القديمة) لو المسار بيستخدم
        // شابترات، وحاجة ثابتة لو مش بيستخدم - وكده الحالتين بيمشوا في نفس الكود بدل فرعين
        // بيفرقوا مع الوقت.
        var groups = lessons
            .GroupBy(l => usesChapters ? PathKey(l) : string.Empty);

        foreach (var group in groups)
        {
            var ordered = group.OrderBy(l => l.SortOrder).ThenBy(l => l.Id).ToList();

            for (var i = 0; i < ordered.Count; i++)
                predecessors[ordered[i].Id] = i == 0 ? null : ordered[i - 1];
        }

        return predecessors;
    }

    /// <summary>
    /// المصادر اللي الشابتر ده بيتقدّم بيها فعلًا، بالترتيب المعروف: كتاب، سكشن،
    /// محاضرة. المصدر اللي مالوش دروس منشورة مش موجود، فالفلاتر مابتعرضش تاب فاضي.
    /// </summary>
    public static IReadOnlyList<string> SourcesOf(IReadOnlyList<LessonOrder> lessons) =>
        ContentDA.Entities.ChapterCompletionSources.Sources
            .Where(source => lessons.Any(l =>
                string.Equals(Normalize(l.ChapterSource), source, StringComparison.Ordinal)))
            .ToList();

    /// <summary>
    /// المصدر اللي المتعلم خلّصه بالكامل، أو null. أول مصدر كامل بالترتيب المعروف،
    /// وده اللي بيكمّل الشابتر كله.
    ///
    /// مصدر من غير دروس مش مصدر مكتمل: مجموعة فاضية "كلها اتخلصت" منطقيًا، وده كان
    /// بيكمّل شابتر لسه محدش فتحه.
    /// </summary>
    public static string? FirstCompletedSource(
        IReadOnlyList<LessonOrder> lessons, IReadOnlySet<int> completedLessonIds)
    {
        foreach (var source in SourcesOf(lessons))
        {
            var inSource = lessons
                .Where(l => string.Equals(Normalize(l.ChapterSource), source, StringComparison.Ordinal))
                .ToList();

            if (inSource.Count > 0 && inSource.All(l => completedLessonIds.Contains(l.Id)))
                return source;
        }

        return null;
    }

    /// <summary>
    /// The chapter's parallel paths, in a stable order: its references first (011 — the
    /// university's general case, in the order their first lesson appears), then the
    /// 007 sources of lessons that have no reference (book, section, slides). A path with
    /// no lessons does not exist, so a screen never shows an empty tab.
    /// </summary>
    public static IReadOnlyList<ChapterPath> PathsOf(IReadOnlyList<LessonOrder> lessons)
    {
        var references = lessons
            .Where(l => l.ReferenceId is not null)
            .OrderBy(l => l.SortOrder).ThenBy(l => l.Id)
            .Select(l => l.ReferenceId!.Value)
            .Distinct()
            .Select(id => new ChapterPath(ReferenceId: id, Source: null));

        var sources = SourcesOf(lessons.Where(l => l.ReferenceId is null).ToList())
            .Select(source => new ChapterPath(ReferenceId: null, Source: source));

        return references.Concat(sources).ToList();
    }

    /// <summary>The lessons on one path.</summary>
    public static IReadOnlyList<LessonOrder> LessonsOn(IReadOnlyList<LessonOrder> lessons, ChapterPath path) =>
        lessons.Where(l => PathKey(l) == path.Key).ToList();

    /// <summary>
    /// The first path the learner has fully completed, or null. That is what completes the
    /// chapter — "finishing ANY complete reference completes the chapter". An empty path is
    /// never complete (an empty set is vacuously "all done", which once completed a
    /// chapter nobody had opened).
    /// </summary>
    public static ChapterPath? FirstCompletedPath(IReadOnlyList<LessonOrder> lessons, IReadOnlySet<int> completedLessonIds)
    {
        foreach (var path in PathsOf(lessons))
        {
            var onPath = LessonsOn(lessons, path);

            if (onPath.Count > 0 && onPath.All(l => completedLessonIds.Contains(l.Id)))
                return path;
        }

        return null;
    }

    /// <summary>
    /// The group a lesson is gated within: its reference when it has one, otherwise its
    /// 007 source ("lecture" read as slides), otherwise one fixed group for lessons that
    /// cover the whole chapter.
    /// </summary>
    private static string PathKey(LessonOrder lesson) =>
        lesson.ReferenceId is int id ? ChapterPath.ReferenceKey(id) : Normalize(lesson.ChapterSource);

    /// <summary>الدروس اللي مالهاش مصدر بتتجمّع تحت مفتاح واحد ثابت، مش تحت null.</summary>
    private static string Normalize(string? chapterSource) =>
        ContentDA.Entities.ChapterCompletionSources.NormalizeSource(chapterSource) ?? string.Empty;
}

/// <summary>درس بالقدر اللي قاعدة الترتيب محتاجاه، مش أكتر.</summary>
/// <param name="ReferenceId">The reference it was taken from (011), or null.</param>
public sealed record LessonOrder(int Id, string Title, int SortOrder, string? ChapterSource, int? ReferenceId = null);

/// <summary>
/// One parallel way through a chapter: a reference (011), or — for lessons without one —
/// a 007 source. Exactly one of the two is set.
/// </summary>
public sealed record ChapterPath(int? ReferenceId, string? Source)
{
    public string Key => ReferenceId is int id ? ReferenceKey(id) : Source ?? string.Empty;

    /// <summary>What a completion by this path records in ChapterCompletions.CompletedVia.</summary>
    public string CompletedVia => ReferenceId is not null
        ? ContentDA.Entities.ChapterCompletionSources.Reference
        : Source!;

    internal static string ReferenceKey(int referenceId) => $"ref:{referenceId}";
}
