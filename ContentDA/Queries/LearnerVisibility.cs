using ContentDA.Entities;

namespace ContentDA.Queries;

/// <summary>
/// What a learner may see — ONE definition, applied by every student-facing read.
///
/// It exists because "lesson reading does not filter drafts" was a leak with many
/// doors: the lesson list, opening a lesson by id, the progress write, the access
/// check, the chapter map's counts, the home feed, the AI's lesson material. Each had
/// its own idea of "published", and some had none. The approved rule is that a draft
/// is visible only to the admins responsible for it and, to a student, behaves as if
/// it does not exist — in lists, when opened, in counters, in lesson locking and in
/// progress. So the rule lives here, and those readers call it.
///
/// A lesson's CONTENT is published (<see cref="PublishedContent"/>) when:
/// * it is published (<c>IsPublished</c> — kept equal to <c>Status = 'Published'</c>);
/// * its subject is not a Draft (an Archived subject stays visible: "those who started
///   continue");
/// * its university, if it has one, is Active (a suspended university's content is
///   hidden, its students' progress kept);
/// * its reference, if it has one, is not a Draft.
///
/// Then the chapter's archive state (<see cref="Level.IsArchived"/>): an archived chapter
/// disappears for anyone who has not started it and stays for everyone who has. So there
/// are two learner views:
/// * <see cref="VisibleToLearners(IQueryable{Lesson})"/> — what ANY learner sees, archived
///   chapters excluded. For reads shared by every learner (the publicly cached level list)
///   and for anyone with no history;
/// * <see cref="VisibleToLearner(IQueryable{Lesson}, Guid)"/> — what ONE learner sees: the
///   same, plus the archived chapters that learner started (any lesson progress in the
///   chapter, or a chapter completion). Every read that knows who is asking uses this one.
///
/// A chapter (level) is visible when it has at least one published lesson, its subject and
/// university allow it, and the same archive rule holds — "a chapter is shown if it has a
/// published lesson".
/// </summary>
public static class LearnerVisibility
{
    /// <summary>
    /// The lesson's own publication, ignoring whether its chapter is archived. Only for
    /// existence checks and for reads that are shared by every learner and decided again
    /// per learner later (the cached lesson-quiz header: starting the quiz is checked with
    /// <see cref="VisibleToLearner(IQueryable{Lesson}, Guid)"/>). Never the final gate on a
    /// learner's own action.
    /// </summary>
    public static IQueryable<Lesson> PublishedContent(this IQueryable<Lesson> lessons) =>
        lessons.Where(l =>
            l.IsPublished
            && (l.Level.Track == null
                || (l.Level.Track.Status != ContentStatuses.Draft
                    && (l.Level.Track.UniversityId == null
                        || l.Level.Track.University!.Status == UniversityStatuses.Active)))
            && (l.ReferenceId == null || l.Reference!.Status != ContentStatuses.Draft));

    /// <summary>What any learner sees: published content in a chapter that is not archived.</summary>
    public static IQueryable<Lesson> VisibleToLearners(this IQueryable<Lesson> lessons) =>
        lessons.PublishedContent().Where(l => !l.Level.IsArchived);

    /// <summary>
    /// What this learner sees: published content in a chapter that is not archived, or that
    /// they started. "Started" is the admin's "students started it" test
    /// (<c>LevelRepository.CountLearnersAsync</c>): any lesson progress in the chapter, or a
    /// chapter completion — so a learner who has the chapter on their map can also open its
    /// lessons, and nobody else can.
    /// </summary>
    public static IQueryable<Lesson> VisibleToLearner(this IQueryable<Lesson> lessons, Guid learnerId) =>
        lessons.PublishedContent().Where(l =>
            // The learner's own path: a track they are enrolled in, with the enrolment's
            // learner type agreeing with the track's. PublishedContent says the lesson is
            // ready for learners; this says it is ready for THIS learner. Without it a child
            // account could open a published university lesson by id, because nothing here
            // knew which track the lesson belonged to.
            //
            // Enrollment is the truth, not the account type on the token: it carries the
            // TrackId and the ReferenceId together, and it keeps a university student on the
            // subjects they actually chose. The write path already refuses a track of the
            // other type (PUT /api/academics/me/subjects/{id} answers 403 for a Child); the
            // type check here is the second line, for a row that reached the table anyway.
            //
            // The progress clause keeps a lesson open to anyone who already started it, so a
            // lost enrolment never hides work. It costs one index seek per row:
            // UQ_LearningProgress_UserId_LessonId covers (UserId, LessonId).
            (l.Level.Track != null
                && (l.Level.Track.Enrollments.Any(e =>
                        e.UserId == learnerId && e.LearnerType == l.Level.Track.LearnerType)
                    || l.Level.Lessons.Any(x => x.LearningProgresses.Any(p => p.UserId == learnerId))))
            && (!l.Level.IsArchived
                || l.Level.ChapterCompletions.Any(c => c.UserId == learnerId)
                || l.Level.Lessons.Any(x => x.LearningProgresses.Any(p => p.UserId == learnerId))));

    /// <summary>
    /// <see cref="VisibleToLearner(IQueryable{Lesson}, Guid)"/> when the learner is known,
    /// <see cref="VisibleToLearners(IQueryable{Lesson})"/> when not.
    /// </summary>
    public static IQueryable<Lesson> VisibleTo(this IQueryable<Lesson> lessons, Guid? learnerId) =>
        learnerId is Guid id ? lessons.VisibleToLearner(id) : lessons.VisibleToLearners();

    /// <summary>What any learner sees: a chapter that is not archived and has a published lesson.</summary>
    public static IQueryable<Level> VisibleToLearners(this IQueryable<Level> levels) =>
        levels.WithPublishedContent().Where(level => !level.IsArchived);

    /// <summary>What this learner sees: the same, plus the archived chapters they started.</summary>
    public static IQueryable<Level> VisibleToLearner(this IQueryable<Level> levels, Guid learnerId) =>
        levels.WithPublishedContent().Where(level =>
            !level.IsArchived
            || level.ChapterCompletions.Any(c => c.UserId == learnerId)
            || level.Lessons.Any(x => x.LearningProgresses.Any(p => p.UserId == learnerId)));

    /// <summary>Per learner when known, the shared view when not.</summary>
    public static IQueryable<Level> VisibleTo(this IQueryable<Level> levels, Guid? learnerId) =>
        learnerId is Guid id ? levels.VisibleToLearner(id) : levels.VisibleToLearners();

    private static IQueryable<Level> WithPublishedContent(this IQueryable<Level> levels) =>
        levels.Where(level =>
            level.Lessons.Any(l =>
                l.IsPublished
                && (l.ReferenceId == null || l.Reference!.Status != ContentStatuses.Draft))
            && (level.Track == null
                || (level.Track.Status != ContentStatuses.Draft
                    && (level.Track.UniversityId == null
                        || level.Track.University!.Status == UniversityStatuses.Active))));

    /// <summary>
    /// A subject a NEW student may choose: Published, its university Active, and at least
    /// one reference that is Published with a visible lesson in this subject.
    /// Archived subjects are excluded here (new students) but stay readable by students
    /// already enrolled.
    /// </summary>
    public static IQueryable<Track> OpenToNewLearners(this IQueryable<Track> tracks) =>
        tracks.Where(t =>
            t.Status == ContentStatuses.Published
            && t.IsActive
            && (t.UniversityId == null || t.University!.Status == UniversityStatuses.Active)
            && (t.UniversityId == null
                || t.References.Any(sr =>
                    sr.Reference.Status == ContentStatuses.Published
                    && sr.Reference.Lessons.Any(l =>
                        l.IsPublished && !l.Level.IsArchived && l.Level.TrackId == t.Id))));
}
