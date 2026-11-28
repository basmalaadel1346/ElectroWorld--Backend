using ContentDA.Context;
using Microsoft.EntityFrameworkCore;
using Shared.Content;

namespace ContentBL.Services;

/// <summary>
/// <see cref="IContentScope"/> for other modules: the same answers ContentAccess gives the
/// Content module's own endpoints, so a lesson quiz is in a University admin's hands
/// exactly when its lesson is.
/// </summary>
public sealed class ContentScopeService : IContentScope
{
    private readonly ContentAccess _access;
    private readonly ContentDbContext _db;

    public ContentScopeService(ContentAccess access, ContentDbContext db)
    {
        _access = access;
        _db = db;
    }

    public async Task<bool> CanManageLessonAsync(ContentScopeActor actor, int lessonId, CancellationToken cancellationToken = default)
    {
        var scope = await _access.ScopeAsync(ToContentActor(actor), cancellationToken);
        return await _access.CanManageLessonAsync(scope, lessonId, cancellationToken);
    }

    public async Task<bool> CanManageLevelAsync(ContentScopeActor actor, int levelId, CancellationToken cancellationToken = default)
    {
        var scope = await _access.ScopeAsync(ToContentActor(actor), cancellationToken);
        return await _access.CanManageLevelAsync(scope, levelId, cancellationToken);
    }

    public async Task<ManagedContent> GetManagedContentAsync(ContentScopeActor actor, CancellationToken cancellationToken = default)
    {
        var scope = await _access.ScopeAsync(ToContentActor(actor), cancellationToken);

        if (scope.IsPlatformAdmin)
            return ManagedContent.Everything;

        if (!scope.IsAdmin)
            return ManagedContent.Nothing;

        // AdminScope.Covers in SQL, for a University admin: a level or lesson whose
        // subject belongs to one of their universities. Content of no university (the
        // kids track, the original courses) has a null UniversityId and never matches.
        var universityIds = scope.UniversityIds.ToList();

        var levelIds = await _db.Levels.AsNoTracking()
            .Where(l => l.Track != null
                     && l.Track.UniversityId != null
                     && universityIds.Contains(l.Track.UniversityId.Value))
            .Select(l => l.Id)
            .ToListAsync(cancellationToken);

        var lessonIds = await _db.Lessons.AsNoTracking()
            .Where(l => l.Level.Track != null
                     && l.Level.Track.UniversityId != null
                     && universityIds.Contains(l.Level.Track.UniversityId.Value))
            .Select(l => l.Id)
            .ToListAsync(cancellationToken);

        return new ManagedContent(false, lessonIds.ToHashSet(), levelIds.ToHashSet());
    }

    private static ContentActor ToContentActor(ContentScopeActor actor) =>
        new(actor.UserId, actor.IsPlatformAdmin, actor.IsUniversityAdmin);
}
