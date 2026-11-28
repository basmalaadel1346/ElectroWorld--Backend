using ContentBL.DTOs;
using ContentBL.Services;
using Shared.Common.Results;

namespace ContentBL.Interfaces;

public interface ILevelService
{
    /// <summary>The levels a LEARNER may see. Publicly cached, so it never depends on who asks.</summary>
    Task<Result<List<LevelResponse>>> GetAllAsync(CancellationToken ct = default);

    /// <summary>One level a learner may see; NotFound otherwise.</summary>
    Task<Result<LevelResponse>> GetByIdAsync(int id, CancellationToken ct = default);

    /// <summary>Admin: every level of one track (drafts, empty and archived ones included), with learner counts.</summary>
    Task<Result<List<LevelResponse>>> GetForAdminAsync(int trackId, ContentActor actor, CancellationToken ct = default);

    Task<Result<LevelResponse>> CreateAsync(CreateLevelRequest request, ContentActor actor, CancellationToken ct = default);

    Task<Result<LevelResponse>> UpdateAsync(int id, UpdateLevelRequest request, ContentActor actor, CancellationToken ct = default);

    /// <summary>Only a level nobody has started; otherwise Conflict — archive it instead.</summary>
    Task<Result> DeleteAsync(int id, ContentActor actor, CancellationToken ct = default);

    Task<Result<LevelResponse>> SetArchivedAsync(int id, bool isArchived, ContentActor actor, CancellationToken ct = default);

    Task<Result> SwapOrderAsync(SwapLevelsOrderRequest request, ContentActor actor, CancellationToken ct = default);

    /// <summary>بترتّب المستويات حسب قايمة IDs مطلقة (Idempotent).</summary>
    Task<Result<List<LevelResponse>>> ReorderAsync(ReorderLevelsRequest request, ContentActor actor, CancellationToken ct = default);
}
