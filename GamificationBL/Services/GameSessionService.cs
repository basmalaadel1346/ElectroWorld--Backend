using GamificationBL.DTOs;
using GamificationBL.Interfaces;
using GamificationBL.Services.Constants;
using GamificationDA.Context;
using GamificationDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Common.Abstractions;
using Shared.Common.Exceptions;
using Shared.Gamification;
using Shared.Tutoring.Contracts;

namespace GamificationBL.Services;

/// <summary>
/// Game sessions: the record the AI recommendations read as game and practice
/// history, and the event that pays a finished game's Sparks.
///
/// The rules that matter:
///
/// * <b>The server's clock decides, not the client's claims.</b> Play time is
///   <c>FinishedAt − StartedAt</c> as this server measured it. The score is the app's
///   report and is stored as such; nothing of value depends on it.
/// * <b>Paid within limits.</b> A finished game pays <c>GameCompletedSparks</c> only if
///   it lasted at least <c>MinGameSecondsForReward</c> and the learner has not already
///   been paid for <c>MaxRewardedGamesPerDay</c> games today. Past either limit the game
///   is still recorded — it still counts as history — it just earns nothing.
/// * <b>Paid once.</b> The reward goes through <see cref="ILearningRewards"/> keyed on
///   <c>game:{id}</c>, the same idempotency every other reward uses, and the session's
///   RowVersion stops two concurrent finishes both getting that far.
/// * <b>The cap holds under concurrency.</b> Counting today's paid games and claiming the
///   next slot happen under one per-learner application lock, in the same transaction that
///   marks the session Finished — so two different games finished at the same moment
///   cannot both take the last slot.
/// </summary>
public sealed class GameSessionService : IGameSessionService
{
    public const string RewardTooShort = "TooShort";
    public const string RewardDailyCapReached = "DailyCapReached";
    public const string RewardAlreadyFinished = "AlreadyFinished";

    private const int MaxConceptLength = 100;

    private readonly GamificationDbContext _db;
    private readonly ILearningRewards _rewards;
    private readonly IDateTimeProvider _clock;
    private readonly GamificationSettings _settings;

    public GameSessionService(
        GamificationDbContext db,
        ILearningRewards rewards,
        IDateTimeProvider clock,
        IOptions<GamificationSettings> settings)
    {
        _db = db;
        _rewards = rewards;
        _clock = clock;
        _settings = settings.Value;
    }

    public async Task<GameSessionDto> StartAsync(
        Guid userId, StartGameSessionRequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var gameType = AiGameTypes.All.FirstOrDefault(
            t => string.Equals(t, request.GameType?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException(
                $"نوع اللعبة غير معروف. الأنواع المتاحة: {string.Join("، ", AiGameTypes.All)}", nameof(request.GameType));

        var mode = string.IsNullOrWhiteSpace(request.Mode)
            ? GameModes.Game
            : GameModes.All.FirstOrDefault(m => string.Equals(m, request.Mode.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException("الوضع لازم يكون game أو practice", nameof(request.Mode));

        var concept = string.IsNullOrWhiteSpace(request.Concept) ? null : request.Concept.Trim();

        if (concept is { Length: > MaxConceptLength })
            throw new ArgumentException($"المفهوم لا يتجاوز {MaxConceptLength} حرف", nameof(request.Concept));

        var now = _clock.UtcNow;

        // One game at a time. A session left open is not a game that was played, and
        // keeping it InProgress would let it be "finished" hours later for a reward.
        //
        // The bulk update below bypasses the change tracker, so any of this learner's
        // sessions already tracked in this scope would keep a stale InProgress status and
        // could still be finished from memory. Detached first, they are re-read instead.
        foreach (var tracked in _db.ChangeTracker.Entries<GameSession>()
                     .Where(e => e.Entity.UserId == userId)
                     .ToList())
            tracked.State = EntityState.Detached;

        await _db.GameSessions
            .Where(s => s.UserId == userId && s.Status == GameSessionStatuses.InProgress)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, GameSessionStatuses.Abandoned), cancellationToken);

        var session = new GameSession
        {
            UserId = userId,
            GameType = gameType,
            Mode = mode,
            Concept = concept,
            Status = GameSessionStatuses.InProgress,
            StartedAt = now
        };

        _db.GameSessions.Add(session);
        await _db.SaveChangesAsync(cancellationToken);

        return Describe(session);
    }

    public async Task<GameSessionResultDto> FinishAsync(
        Guid userId, long sessionId, FinishGameSessionRequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Owner-filtered: another learner's session is reported exactly like a missing one.
        var session = await _db.GameSessions
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken)
            ?? throw new KeyNotFoundException($"جلسة اللعب رقم {sessionId} غير موجودة");

        if (session.Status == GameSessionStatuses.Finished)
            return new GameSessionResultDto { Session = Describe(session), NoRewardReason = RewardAlreadyFinished };

        var now = _clock.UtcNow;

        if (session.Status == GameSessionStatuses.Abandoned
            || now - session.StartedAt > _settings.GameSessionMaxDuration)
        {
            if (session.Status != GameSessionStatuses.Abandoned)
            {
                session.Status = GameSessionStatuses.Abandoned;
                await _db.SaveChangesAsync(cancellationToken);
            }

            throw new GoneException($"جلسة اللعب رقم {sessionId} انتهت صلاحيتها، ابدأ لعبة جديدة");
        }

        var (score, correct, total) = ResolveResult(request);

        session.Status = GameSessionStatuses.Finished;
        session.FinishedAt = now;
        session.ScorePercentage = (byte)score;
        session.CorrectAnswers = correct is int c ? (short)c : null;
        session.TotalQuestions = total is int t ? (short)t : null;
        session.DurationSeconds = (int)Math.Max(0, (now - session.StartedAt).TotalSeconds);

        string? noRewardReason;

        try
        {
            noRewardReason = await FinishAndClaimSlotAsync(userId, session, now, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent finish of the same session won. Report what it saved; the
            // reward, if any, was its to pay.
            _db.ChangeTracker.Clear();

            var saved = await _db.GameSessions.AsNoTracking()
                .FirstAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);

            return new GameSessionResultDto { Session = Describe(saved), NoRewardReason = RewardAlreadyFinished };
        }

        if (noRewardReason is not null)
            return new GameSessionResultDto { Session = Describe(session), NoRewardReason = noRewardReason };

        // After the session is committed as Finished, like every other reward: a reward
        // that could not be granted must not undo the game that earned it.
        var rewards = await _rewards.RecordActivityAsync(
            new LearningActivity(userId, LearningActivityKind.GameCompleted, $"game:{session.Id}"),
            cancellationToken);

        // The claimed slot becomes what was actually paid: more with a streak milestone, and
        // 0 when the reward could not be granted — which hands the slot back for a later game.
        // A set-based update, because the reward service may have cleared the change tracker;
        // and not cancellable, so an aborted request cannot leave a slot claimed but unpaid.
        if (rewards.SparksEarned != session.SparksEarned)
        {
            await _db.GameSessions
                .Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SparksEarned, rewards.SparksEarned), CancellationToken.None);

            session.SparksEarned = rewards.SparksEarned;
        }

        return new GameSessionResultDto { Session = Describe(session), Rewards = rewards };
    }

    /// <summary>
    /// Saves the session as Finished and, when it may pay, claims one of today's paid slots
    /// for it — atomically per learner. Returns why it will not pay, or null.
    ///
    /// The count of today's paid games used to be read before the save with no lock, and a
    /// game only counted as paid once its reward had been written afterwards. Two games
    /// finished at the same moment both saw the last free slot and both paid. Now, inside
    /// one transaction holding an exclusive application lock on this learner's game
    /// rewards, the count is taken and the slot is claimed by writing the configured reward
    /// into <c>SparksEarned</c> with the save. The next finisher waits for the lock and
    /// counts this game as paid. The lock covers only this learner, for milliseconds.
    /// </summary>
    private async Task<string?> FinishAndClaimSlotAsync(
        Guid userId, GameSession session, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        await LockLearnerGameRewardsAsync(userId, cancellationToken);

        var noRewardReason = await RewardBlockerAsync(userId, session, now, cancellationToken);

        if (noRewardReason is null)
            session.SparksEarned = _settings.EffectiveGameCompletedSparks;

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return noRewardReason;
    }

    /// <summary>
    /// An exclusive lock on one learner's game rewards, released with the transaction.
    /// sp_getapplock REPORTS a timeout or a deadlock as a negative result instead of raising
    /// an error, so the result is checked: otherwise the cap would silently run unlocked.
    /// </summary>
    private Task LockLearnerGameRewardsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var resource = $"Gamification.GameRewards:{userId:N}";

        return _db.Database.ExecuteSqlInterpolatedAsync($@"
DECLARE @result INT;
EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
IF @result < 0 THROW 50901, N'The learner''s game rewards could not be locked.', 1;", cancellationToken);
    }

    public async Task<IReadOnlyList<GameSessionDto>> GetHistoryAsync(
        Guid userId, int limit = 20, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 100);

        var rows = await _db.GameSessions
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.StartedAt)
            .ThenByDescending(s => s.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return rows.Select(Describe).ToList();
    }

    /// <summary>
    /// Null when the game should pay; otherwise why not. Counted from the sessions
    /// already PAID today (SparksEarned &gt; 0), so a run of too-short games does not use
    /// up the day's allowance.
    /// </summary>
    private async Task<string?> RewardBlockerAsync(
        Guid userId, GameSession session, DateTime now, CancellationToken cancellationToken)
    {
        if (now - session.StartedAt < _settings.MinGameDurationForReward)
            return RewardTooShort;

        var dayStart = now.Date;

        var paidToday = await _db.GameSessions
            .AsNoTracking()
            .CountAsync(s => s.UserId == userId
                          && s.Status == GameSessionStatuses.Finished
                          && s.FinishedAt >= dayStart
                          && s.SparksEarned > 0,
                cancellationToken);

        return paidToday >= _settings.EffectiveMaxRewardedGamesPerDay ? RewardDailyCapReached : null;
    }

    /// <summary>
    /// The score, from the percentage or from the counts. Validated, never clamped: a
    /// 140% score is a bug in the app worth a 400, not a number to quietly fix.
    /// </summary>
    public static (int Score, int? Correct, int? Total) ResolveResult(FinishGameSessionRequestDto request)
    {
        int? correct = request.CorrectAnswers;
        int? total = request.TotalQuestions;

        if (total is int t && (t < 1 || t > 500))
            throw new ArgumentException("عدد الأسئلة لازم يكون من 1 لـ 500", nameof(request.TotalQuestions));

        if (correct is int c && (c < 0 || (total is int max && c > max)))
            throw new ArgumentException("عدد الإجابات الصح لازم يكون بين 0 وعدد الأسئلة", nameof(request.CorrectAnswers));

        if (request.ScorePercentage is int score)
        {
            if (score is < 0 or > 100)
                throw new ArgumentException("النتيجة لازم تكون من 0 لـ 100", nameof(request.ScorePercentage));

            return (score, correct, total);
        }

        if (correct is int right && total is int all)
            return ((int)Math.Round(100.0 * right / all, MidpointRounding.AwayFromZero), right, all);

        throw new ArgumentException(
            "ابعت النتيجة (scorePercentage) أو عدد الإجابات الصح وعدد الأسئلة", nameof(request.ScorePercentage));
    }

    private static GameSessionDto Describe(GameSession session) => new()
    {
        SessionId = session.Id,
        GameType = session.GameType,
        Mode = session.Mode,
        Concept = session.Concept,
        Status = session.Status,
        StartedAt = session.StartedAt,
        FinishedAt = session.FinishedAt,
        ScorePercentage = session.ScorePercentage,
        CorrectAnswers = session.CorrectAnswers,
        TotalQuestions = session.TotalQuestions,
        DurationSeconds = session.DurationSeconds,
        SparksEarned = session.SparksEarned
    };
}

/// <summary>
/// The Gamification side of <see cref="ILearnerGameHistory"/>: finished sessions, newest
/// first, for the Tutoring module's recommendation context.
/// </summary>
public sealed class LearnerGameHistoryService : ILearnerGameHistory
{
    private readonly GamificationDbContext _db;

    public LearnerGameHistoryService(GamificationDbContext db) => _db = db;

    public async Task<IReadOnlyList<LearnerGamePlayed>> GetRecentAsync(
        Guid userId, int limit, CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
            return [];

        return await _db.GameSessions
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.Status == GameSessionStatuses.Finished)
            .OrderByDescending(s => s.FinishedAt)
            .Take(limit)
            .Select(s => new LearnerGamePlayed(
                s.GameType, s.Mode, s.Concept, s.ScorePercentage ?? 0, s.FinishedAt!.Value))
            .ToListAsync(cancellationToken);
    }
}
