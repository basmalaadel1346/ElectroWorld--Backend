using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Microsoft.EntityFrameworkCore;
using Shared.Common.Results;

namespace ContentBL.Services;

/// <summary>
/// Levels — the kids ladder's worlds, and a university subject's chapters.
///
/// Two audiences, kept apart on purpose:
/// * the LEARNER reads (<see cref="GetAllAsync"/>, <see cref="GetByIdAsync"/>) are
///   publicly cached, so they return exactly what any learner may see — a chapter is
///   shown if it has a published lesson — and never depend on the caller;
/// * the ADMIN reads and writes are scoped by <see cref="ContentAccess"/> and never
///   cached.
/// </summary>
public class LevelService : ILevelService
{
    /// <summary>The track a level created without one joins — what every level used to belong to.</summary>
    private const string KidsTrackCode = "kids";

    private readonly ILevelRepository _levelRepository;
    private readonly ITrackRepository _tracks;
    private readonly ContentAccess _access;
    private readonly IUnitOfWork _unitOfWork;

    public LevelService(
        ILevelRepository levelRepository,
        ITrackRepository tracks,
        ContentAccess access,
        IUnitOfWork unitOfWork)
    {
        _levelRepository = levelRepository;
        _tracks = tracks;
        _access = access;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<List<LevelResponse>>> GetAllAsync(CancellationToken ct = default)
    {
        // Shared by every learner (output-cached), so it cannot depend on who asks: the view of
        // a learner with no history, archived chapters left out. A learner who started an
        // archived chapter keeps it on their chapter map (GET /api/content/chapters).
        var levels = await _levelRepository.GetVisibleAsync(learnerId: null, ct);
        return Result<List<LevelResponse>>.Success(levels.Select(ToResponse).ToList());
    }

    public async Task<Result<LevelResponse>> GetByIdAsync(int id, CancellationToken ct = default)
    {
        var level = await _levelRepository.GetVisibleByIdAsync(id, learnerId: null, ct);
        return level is null
            ? Result<LevelResponse>.Failure("المستوى غير موجود", ResultCodes.NotFound)
            : Result<LevelResponse>.Success(ToResponse(level));
    }

    public async Task<Result<List<LevelResponse>>> GetForAdminAsync(
        int trackId, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageTrackAsync(scope, trackId, ct))
            return Result<List<LevelResponse>>.Failure("المادة غير موجودة", ResultCodes.NotFound);

        var levels = await _levelRepository.GetByTrackIdAsync(trackId, ct);
        var result = new List<LevelResponse>(levels.Count);

        foreach (var level in levels)
            result.Add(ToAdminResponse(level, await _levelRepository.CountLearnersAsync(level.Id, ct)));

        return Result<List<LevelResponse>>.Success(result);
    }

    public async Task<Result<LevelResponse>> CreateAsync(
        CreateLevelRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        // A level without a track was unreachable: the old create never set one, so every
        // level made through the API belonged to no curriculum. Now it always has one —
        // the requested subject, or the kids ladder for an old client that sends none.
        var track = request.TrackId is int trackId
            ? await _tracks.GetByIdAsync(trackId, ct)
            : await _tracks.GetByCodeAsync(KidsTrackCode, ct);

        if (track is null || !await _access.CanManageTrackAsync(scope, track.Id, ct))
            return Result<LevelResponse>.Failure("المادة المحددة غير موجودة", ResultCodes.NotFound);

        var nextOrder = await _levelRepository.GetMaxOrderInTrackAsync(track.Id, ct) + 1;
        var level = new Level { Title = request.Title, Description = request.Description, Order = nextOrder, TrackId = track.Id };

        await _levelRepository.AddAsync(level, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return Result<LevelResponse>.Success(ToAdminResponse(level, 0));
    }

    public async Task<Result<LevelResponse>> UpdateAsync(
        int id, UpdateLevelRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var level = await _levelRepository.GetByIdAsync(id, ct);
        if (level is null || !await _access.CanManageLevelAsync(scope, id, ct))
            return Result<LevelResponse>.Failure("المستوى غير موجود", ResultCodes.NotFound);

        // الـ Order مايتلمسش هنا خالص - بيتغيّر بس عن طريق Reorder
        level.Title = request.Title;
        level.Description = request.Description;

        await _unitOfWork.SaveChangesAsync(ct);

        return Result<LevelResponse>.Success(ToAdminResponse(level, await _levelRepository.CountLearnersAsync(id, ct)));
    }

    public async Task<Result> DeleteAsync(int id, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var level = await _levelRepository.GetByIdAsync(id, ct);
        if (level is null || !await _access.CanManageLevelAsync(scope, id, ct))
            return Result.Failure("المستوى غير موجود", ResultCodes.NotFound);

        // A chapter with students is archived, never deleted: completed progress never
        // regresses, and deleting the chapter would delete the completion with it.
        var learners = await _levelRepository.CountLearnersAsync(id, ct);

        if (learners > 0)
            return Result.Failure(
                $"فيه {learners} طالب بدأوا الشابتر ده، فمينفعش يتمسح. اعمله أرشيف بدل كده (PATCH .../archive).",
                ResultCodes.Conflict, ResultCodes.HasLearners);

        _levelRepository.Remove(level);

        try
        {
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result.Failure("مينفعش تمسح المستوى ده لأن فيه دروس مرتبطة بيه، امسح الدروس الأول");
        }

        return Result.Success();
    }

    public async Task<Result<LevelResponse>> SetArchivedAsync(
        int id, bool isArchived, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var level = await _levelRepository.GetByIdAsync(id, ct);
        if (level is null || !await _access.CanManageLevelAsync(scope, id, ct))
            return Result<LevelResponse>.Failure("المستوى غير موجود", ResultCodes.NotFound);

        level.IsArchived = isArchived;
        level.ArchivedAt = isArchived ? level.ArchivedAt ?? DateTime.UtcNow : null;

        await _unitOfWork.SaveChangesAsync(ct);

        return Result<LevelResponse>.Success(ToAdminResponse(level, await _levelRepository.CountLearnersAsync(id, ct)));
    }

    public async Task<Result> SwapOrderAsync(SwapLevelsOrderRequest request, ContentActor actor, CancellationToken ct = default)
    {
        if (request.FirstLevelId == request.SecondLevelId)
            return Result.Failure("مينفعش تبدل ترتيب المستوى بنفسه");

        var scope = await _access.ScopeAsync(actor, ct);

        var first = await _levelRepository.GetByIdAsync(request.FirstLevelId, ct);
        var second = await _levelRepository.GetByIdAsync(request.SecondLevelId, ct);

        if (first is null || second is null
            || !await _access.CanManageLevelAsync(scope, first.Id, ct)
            || !await _access.CanManageLevelAsync(scope, second.Id, ct))
            return Result.Failure("واحد من المستويين غير موجود", ResultCodes.NotFound);

        if (first.TrackId != second.TrackId)
            return Result.Failure("مينفعش تبدل ترتيب مستويين من مسارين مختلفين");

        (first.Order, second.Order) = (second.Order, first.Order);

        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Reorders levels according to the provided sequence. Unlike <see cref="SwapOrderAsync"/>,
    /// this operation is idempotent.
    ///
    /// When all IDs belong to a single track, ordering is scoped to that track: the list must cover
    /// all of its levels, and values are reassigned across the existing <c>Order</c> slots held by
    /// that track so other tracks remain untouched. Otherwise (legacy behavior), performs a global
    /// reorder across all levels, restricted to platform administrators.
    /// </summary>
    public async Task<Result<List<LevelResponse>>> ReorderAsync(
        ReorderLevelsRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);
        var ids = request.OrderedIds ?? [];

        var all = await _levelRepository.GetAllAsync(ct);
        var requested = all.Where(l => ids.Contains(l.Id)).ToList();
        var trackIds = requested.Select(l => l.TrackId).Distinct().ToList();

        if (trackIds.Count == 1 && trackIds[0] is int trackId)
        {
            if (!await _access.CanManageTrackAsync(scope, trackId, ct))
                return Result<List<LevelResponse>>.Failure("المسار غير موجود", ResultCodes.NotFound);

            var inTrack = all.Where(l => l.TrackId == trackId).ToList();

            var validation = SortOrdering.Validate(ids, inTrack.Select(l => l.Id).ToList());
            if (!validation.IsSuccess)
                return Result<List<LevelResponse>>.Failure(validation.Error!);

            // The track keeps the Order values it already had, redistributed — so its
            // place among other tracks' levels (the global Order) does not move.
            var slots = inTrack.Select(l => l.Order).OrderBy(o => o).ToList();
            var positions = SortOrdering.Positions(ids);

            foreach (var level in inTrack)
                level.Order = slots[positions[level.Id] - 1];

            await _unitOfWork.SaveChangesAsync(ct);

            return Result<List<LevelResponse>>.Success(inTrack.OrderBy(l => l.Order).Select(ToResponse).ToList());
        }

        if (!scope.IsPlatformAdmin)
            return Result<List<LevelResponse>>.Failure("الترتيب لازم يكون لمستويات مسار واحد");

        var globalValidation = SortOrdering.Validate(ids, all.Select(l => l.Id).ToList());
        if (!globalValidation.IsSuccess)
            return Result<List<LevelResponse>>.Failure(globalValidation.Error!);

        var globalPositions = SortOrdering.Positions(ids);

        foreach (var level in all)
            level.Order = globalPositions[level.Id];

        await _unitOfWork.SaveChangesAsync(ct);

        return Result<List<LevelResponse>>.Success(all.OrderBy(l => l.Order).Select(ToResponse).ToList());
    }

    private static LevelResponse ToResponse(Level level) =>
        new(level.Id, level.Title, level.Description, level.Order, level.TrackId);

    private static LevelResponse ToAdminResponse(Level level, int learners) =>
        new(level.Id, level.Title, level.Description, level.Order, level.TrackId, level.IsArchived, learners);
}
