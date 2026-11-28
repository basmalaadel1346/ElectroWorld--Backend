using ContentDA.Interfaces;

namespace ContentBL.Services;

/// <summary>
/// Who may fetch an uploaded image (<c>GET /uploads/...</c>), decided per lesson.
///
/// Every image used to be readable by any signed-in user, so a student who learned a
/// DRAFT lesson's image URL could fetch it — the one door the draft rule
/// (<c>Queries.LearnerVisibility</c>) did not cover. Now an image that a lesson's content
/// shows is served exactly to the people who may open that lesson:
///
/// * a learner (or parent) who may see one of the lessons showing it — published, in a
///   subject, university and reference that allow it, in a chapter that is not archived or
///   that they started;
/// * the admins responsible for one of those lessons, drafts included (they are authoring it);
/// * nobody else — reported as a 404, exactly like a file that does not exist.
///
/// An image no lesson shows (a question or option image, an orphan) keeps the old rule: any
/// signed-in user. Question images are gated by the quiz that serves them, not here.
///
/// Cheap by design: one indexed query (<c>IX_LessonContents_MediaUrl</c>, migration 018)
/// answers "which lessons show it, and may this caller see each". The admin scope is read
/// only when that says no and the caller is an admin.
/// </summary>
public sealed class LessonMediaAccess
{
    private readonly ILessonRepository _lessons;
    private readonly ContentAccess _access;

    public LessonMediaAccess(ILessonRepository lessons, ContentAccess access)
    {
        _lessons = lessons;
        _access = access;
    }

    /// <param name="mediaUrl">The CANONICAL stored URL (<see cref="MediaStorage.UrlForPath"/>), not the raw request path.</param>
    public async Task<bool> CanReadAsync(string mediaUrl, ContentActor actor, CancellationToken ct)
    {
        var showing = await _lessons.GetLessonsShowingMediaAsync(mediaUrl, actor.UserId, ct);

        // Not a lesson image: the rule it always had — any signed-in user.
        if (showing.Count == 0)
            return true;

        if (showing.Any(s => s.Visible))
            return true;

        if (!actor.IsAdmin)
            return false;

        // A draft's image, for the admins who manage that lesson. Another university's
        // admin gets the learner answer above, like for the lesson itself.
        var scope = await _access.ScopeAsync(actor, ct);

        foreach (var (lessonId, _) in showing)
            if (await _access.CanManageLessonAsync(scope, lessonId, ct))
                return true;

        return false;
    }
}
