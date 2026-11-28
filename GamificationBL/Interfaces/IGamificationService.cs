using GamificationBL.DTOs;

namespace GamificationBL.Interfaces;

public interface IGamificationService
{
    /// <summary>
    /// The child's wallet, streak, inventory and running boosts — everything the
    /// reward bar draws. Creates nothing: a learner who has earned nothing yet
    /// reads as an empty wallet.
    /// </summary>
    Task<LearnerGamificationDto> GetMineAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The shop, priced for this child: what each item costs, how many they own,
    /// and whether they can buy it right now.
    /// </summary>
    Task<IReadOnlyList<ShopItemDto>> GetShopAsync(
        Guid userId, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Buys one item. Fails with 400 when the child cannot afford it or is at the
    /// ownership cap, and with 409 when a concurrent purchase spent the same
    /// Sparks first — never by letting a balance go negative.
    /// </summary>
    Task<PurchaseResultDto> PurchaseAsync(
        Guid userId, int itemId, string? language = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts on an owned cosmetic (and takes off whatever was worn before).
    /// </summary>
    Task<LearnerGamificationDto> EquipAsync(
        Guid userId, int itemId, string? language = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Games: started, finished, and remembered — the history the AI recommendations read,
/// and the Sparks a finished game pays.
/// </summary>
public interface IGameSessionService
{
    /// <summary>
    /// Starts a session. Any session the learner left open is abandoned first: one game
    /// at a time, so a history never fills with half-played games.
    /// </summary>
    Task<GameSessionDto> StartAsync(
        Guid userId, StartGameSessionRequestDto request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finishes a session and pays for it, within the daily cap and above the minimum
    /// play time. Idempotent: finishing a finished session returns it unchanged and pays
    /// nothing more. 404 for a session that is not the learner's; 410 once it has expired.
    /// </summary>
    Task<GameSessionResultDto> FinishAsync(
        Guid userId, long sessionId, FinishGameSessionRequestDto request, CancellationToken cancellationToken = default);

    /// <summary>The learner's recent sessions, newest first.</summary>
    Task<IReadOnlyList<GameSessionDto>> GetHistoryAsync(
        Guid userId, int limit = 20, CancellationToken cancellationToken = default);
}
