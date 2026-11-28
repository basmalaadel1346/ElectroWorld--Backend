using System.Security.Claims;
using Shared.Users;

namespace Shared.Content;

/// <summary>
/// Which lessons and levels an admin may manage, asked of the Content module by a module
/// that owns something bound to them — Assessment's lesson and level quizzes — without
/// referencing ContentBL.
///
/// The answer is the Content module's own permission rule (ContentAccess): the Platform
/// admin manages everything; a University admin manages the lessons and levels of their
/// own university's subjects only; the kids track and the original non-university courses
/// belong to no university and so to the Platform admin alone. Callers report a "no"
/// exactly like a missing row (404), never as 403 — confirming that an id exists in
/// another university is already seeing outside one's own.
/// </summary>
public interface IContentScope
{
    /// <summary>
    /// True when the lesson exists and the actor may manage it. Also false for an actor
    /// who is no admin at all.
    /// </summary>
    Task<bool> CanManageLessonAsync(ContentScopeActor actor, int lessonId, CancellationToken cancellationToken = default);

    /// <summary>True when the level (a chapter, on a university subject) exists and the actor may manage it.</summary>
    Task<bool> CanManageLevelAsync(ContentScopeActor actor, int levelId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every lesson and level the actor may manage, for filtering a list in one query
    /// instead of asking about each row. <see cref="ManagedContent.Everything"/> for the
    /// Platform admin, whose lists are not filtered at all.
    /// </summary>
    Task<ManagedContent> GetManagedContentAsync(ContentScopeActor actor, CancellationToken cancellationToken = default);
}

/// <summary>
/// Who is asking, as far as content scope goes. Built by the controller from the token,
/// never from a request body. The University admin's universities are NOT carried here:
/// the Content module reads them from the database on every check, so a revoked admin is
/// out of scope at once, even while their old token is still valid.
/// </summary>
/// <param name="UserId">The caller.</param>
/// <param name="IsPlatformAdmin">Role Admin: every lesson and level.</param>
/// <param name="IsUniversityAdmin">Role UniversityAdmin: their own university's only.</param>
public sealed record ContentScopeActor(Guid UserId, bool IsPlatformAdmin, bool IsUniversityAdmin)
{
    public static ContentScopeActor From(ClaimsPrincipal user, Guid userId) =>
        new(userId, user.IsInRole(AppRoles.Admin), user.IsInRole(AppRoles.UniversityAdmin));
}

/// <summary>What an admin may manage, as id sets. Ignore the sets when <see cref="IsEverything"/> is true.</summary>
public sealed record ManagedContent(bool IsEverything, IReadOnlySet<int> LessonIds, IReadOnlySet<int> LevelIds)
{
    public static ManagedContent Everything { get; } = new(true, new HashSet<int>(), new HashSet<int>());

    public static ManagedContent Nothing { get; } = new(false, new HashSet<int>(), new HashSet<int>());
}
