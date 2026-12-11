using System.Security.Claims;
using Shared.Users;

namespace Shared.Content;

/// <summary>
/// The lesson padlock, asked of the Content module by a module that is about to serve or
/// start something bound to a lesson — Assessment's quiz header and quiz attempt.
///
/// The rule is not restated here: it is the Content module's own, the one
/// <c>GET /api/content/levels/{levelId}/access</c> reports per lesson and
/// <c>GET /api/content/lessons/{id}</c> already enforces with a 403. Without it on the quiz
/// side the padlock existed only on the reading screen: a learner could start, submit and be
/// paid for the quiz of a lesson they had never opened, and the completion that records would
/// open the next lesson for them.
/// </summary>
public interface ILessonUnlockGate
{
    /// <summary>
    /// Whether this caller may work on this lesson now, and the sentence to show when not.
    ///
    /// <see cref="LessonLock.Open"/> for a lesson the caller may see and that is unlocked;
    /// for a caller the ladder does not apply to (a parent, an admin); and for a lesson they
    /// may not see at all — that one is their own 404 to report, and answering "locked" here
    /// would confirm that a draft exists.
    /// </summary>
    Task<LessonLock> CheckAsync(
        LessonGateActor actor, int lessonId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Who is asking, as far as the padlock goes. Built by the controller from the token, never
/// from a request body — the same shape as <see cref="ContentScopeActor"/>.
/// </summary>
/// <param name="UserId">The caller.</param>
/// <param name="IsLearner">
/// Role Child — a child or a university student. The ladder is a learner's: a parent
/// monitoring progress and an admin reviewing content have no progress of their own to gate,
/// which is the scope <c>GET /api/content/lessons/{id}</c> already applies.
/// </param>
public sealed record LessonGateActor(Guid UserId, bool IsLearner, bool IsAdmin = false)
{
    public static LessonGateActor From(ClaimsPrincipal user, Guid userId) =>
        new(userId, user.IsInRole(AppRoles.Child), user.IsInRole(AppRoles.AnyAdmin));

    /// <summary>
    /// For a flow that has already applied its own access rule and is not the lesson's
    /// ladder — the level-skip challenge, whose own rules decide who may try.
    /// </summary>
    public static LessonGateActor Internal(Guid userId) => new(userId, IsLearner: false);
}

/// <summary>
/// The answer: go ahead, or locked with the sentence the reading screen already shows.
/// </summary>
/// <param name="Message">The learner-facing reason. Empty when unlocked.</param>
public sealed record LessonLock(bool IsUnlocked, string Message)
{
    /// <summary>Nothing stands in the way.</summary>
    public static LessonLock Open { get; } = new(true, string.Empty);

    /// <summary>Locked, for the reason the access endpoint gave.</summary>
    public static LessonLock Locked(string message) => new(false, message);
}
