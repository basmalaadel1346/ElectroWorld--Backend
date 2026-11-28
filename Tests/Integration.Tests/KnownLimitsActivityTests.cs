using System.Net;
using GamificationBL.DTOs;
using GamificationBL.Interfaces;
using GamificationBL.Services;
using GamificationBL.Services.Constants;
using GamificationDA.Context;
using GamificationDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Users;
using TutoringBL.Services.Constants;
using TutoringDA.Context;
using TutoringDA.Entities;

namespace Integration.Tests;

/// <summary>
/// The 2026-10-06 known-limits fixes on the activity side, against the migrated database:
///
///   * game sessions — the stale-session sweep, the retention purge, and a daily cap that
///     two games finished at the same moment cannot overshoot;
///   * tutoring — a learner deletes one of their dialogues, or all their tutoring history,
///     and nobody else's.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class KnownLimitsActivityTests
{
    private readonly TestDatabase _db;

    public KnownLimitsActivityTests(TestDatabase db) => _db = db;

    // ======================================================================= 3a + 3c. sweep and purge

    [SqlFact]
    public async Task TheSweepClosesStaleSessions_AndPurgesOnlyThoseOlderThanTheRetentionPeriod()
    {
        var now = new DateTime(2026, 10, 6, 12, 0, 0);
        _db.Clock.Set(now);
        await using var provider = _db.Services();

        var (stale, fresh, ancient, recent) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        long staleId, freshId, ancientId, recentId;

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamificationDbContext>();

            var a = Session(stale, GameSessionStatuses.InProgress, now.AddHours(-3));          // past the 120-minute maximum
            var b = Session(fresh, GameSessionStatuses.InProgress, now.AddMinutes(-10));       // still being played
            var c = Finished(ancient, now.AddDays(-400));                                     // past the 365-day retention
            var d = Finished(recent, now.AddDays(-300));

            db.GameSessions.AddRange(a, b, c, d);
            await db.SaveChangesAsync();
            (staleId, freshId, ancientId, recentId) = (a.Id, b.Id, c.Id, d.Id);
        }

        GameSessionSweepResult result;

        await using (var scope = provider.CreateAsyncScope())
            result = await scope.ServiceProvider.GetRequiredService<GameSessionMaintenanceService>().SweepAsync(default);

        Assert.True(result.AbandonedSessions >= 1);
        Assert.True(result.PurgedSessions >= 1);

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamificationDbContext>();

            Assert.Equal(GameSessionStatuses.Abandoned, (await db.GameSessions.SingleAsync(s => s.Id == staleId)).Status);
            Assert.Equal(GameSessionStatuses.InProgress, (await db.GameSessions.SingleAsync(s => s.Id == freshId)).Status);
            Assert.False(await db.GameSessions.AnyAsync(s => s.Id == ancientId));
            Assert.True(await db.GameSessions.AnyAsync(s => s.Id == recentId));
        }

        // The swept session shows as Abandoned in the learner's own history.
        await using (var scope = provider.CreateAsyncScope())
        {
            var history = await scope.ServiceProvider.GetRequiredService<IGameSessionService>().GetHistoryAsync(stale);
            Assert.Equal(GameSessionStatuses.Abandoned, Assert.Single(history).Status);
        }
    }

    [SqlFact]
    public async Task ARetentionOfZeroKeepsEverySession()
    {
        var now = new DateTime(2026, 10, 6, 13, 0, 0);
        _db.Clock.Set(now);
        await using var provider = _db.Services(settings: new Dictionary<string, string?>
        {
            ["Gamification:GameSessionRetentionDays"] = "0"
        });

        long ancientId;

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamificationDbContext>();
            var old = Finished(Guid.NewGuid(), now.AddYears(-5));
            db.GameSessions.Add(old);
            await db.SaveChangesAsync();
            ancientId = old.Id;
        }

        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<GameSessionMaintenanceService>().SweepAsync(default);

        await using (var scope = provider.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<GamificationDbContext>().GameSessions.AnyAsync(s => s.Id == ancientId));
    }

    // ======================================================================= 3b. the cap under concurrency

    [SqlFact]
    public async Task TwoGamesFinishedAtTheSameMomentCannotBothTakeTheLastPaidSlot()
    {
        var now = new DateTime(2026, 10, 6, 15, 0, 0);
        _db.Clock.Set(now);
        await using var provider = _db.Services(settings: new Dictionary<string, string?>
        {
            ["Gamification:MaxRewardedGamesPerDay"] = "1"
        });

        // Several learners, each racing two open sessions to the one paid slot of the day.
        // (Two open sessions at once happen when two starts race; seeded directly here.)
        for (var round = 0; round < 6; round++)
        {
            var user = Guid.NewGuid();
            long first, second;

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GamificationDbContext>();
                var a = Session(user, GameSessionStatuses.InProgress, now.AddMinutes(-2));
                var b = Session(user, GameSessionStatuses.InProgress, now.AddMinutes(-2));
                db.GameSessions.AddRange(a, b);
                await db.SaveChangesAsync();
                (first, second) = (a.Id, b.Id);
            }

            async Task<GameSessionResultDto> FinishAsync(long id)
            {
                await using var scope = provider.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<IGameSessionService>()
                    .FinishAsync(user, id, new FinishGameSessionRequestDto { ScorePercentage = 80 });
            }

            var results = await Task.WhenAll(Task.Run(() => FinishAsync(first)), Task.Run(() => FinishAsync(second)));

            Assert.Single(results, r => r.NoRewardReason is null && r.Rewards.SparksEarned > 0);
            Assert.Single(results, r => r.NoRewardReason == GameSessionService.RewardDailyCapReached);

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GamificationDbContext>();
                var sessions = await db.GameSessions.AsNoTracking().Where(s => s.UserId == user).ToListAsync();

                // Both recorded as played; exactly one paid — and the paid one's SparksEarned is
                // what the wallet really got, not the reservation.
                Assert.All(sessions, s => Assert.Equal(GameSessionStatuses.Finished, s.Status));
                var paid = Assert.Single(sessions, s => s.SparksEarned > 0);
                Assert.Equal(results.Single(r => r.NoRewardReason is null).Rewards.SparksEarned, paid.SparksEarned);
            }
        }
    }

    private static GameSession Session(Guid user, string status, DateTime startedAt) => new()
    {
        UserId = user,
        GameType = "matching",
        Mode = "game",
        Status = status,
        StartedAt = startedAt
    };

    private static GameSession Finished(Guid user, DateTime startedAt) => new()
    {
        UserId = user,
        GameType = "memory",
        Mode = "game",
        Status = GameSessionStatuses.Finished,
        StartedAt = startedAt,
        FinishedAt = startedAt.AddMinutes(2),
        ScorePercentage = 70,
        DurationSeconds = 120
    };

    // ======================================================================= 6. tutoring self-service

    [SqlFact]
    public async Task ALearnerDeletesTheirOwnDialogue_OrAllTheirTutoringHistory_AndNobodyElses()
    {
        using var app = new VoltApp(_db.ConnectionString);
        var learner = await app.SignInAsync(AppRoles.Child, "Child", age: 11);
        var other = await app.SignInAsync(AppRoles.Child, "Child", age: 12);
        var now = DateTime.UtcNow;

        long kept, deletedFirst, activeOne, othersDialogue;

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();

            var a = Dialogue(learner.UserId, ConversationStatuses.Finished, now.AddDays(-3));
            a.Turns.Add(new TutorConversationTurn { TurnNumber = 1, AiQuestion = "?", ChildAnswer = "my own words", CreatedAt = now.AddDays(-3) });
            var b = Dialogue(learner.UserId, ConversationStatuses.Finished, now.AddDays(-2));
            var c = Dialogue(learner.UserId, ConversationStatuses.Active, now.AddMinutes(-5));
            var d = Dialogue(other.UserId, ConversationStatuses.Finished, now.AddDays(-1));

            db.TutorConversations.AddRange(a, b, c, d);
            db.CircuitAttempts.Add(SchemaAndAiPhaseTests.Attempt(learner.UserId, "LED", now.AddDays(-1), "open_circuit"));
            db.CircuitAttempts.Add(SchemaAndAiPhaseTests.Attempt(learner.UserId, "LED", now.AddHours(-1), "open_circuit"));
            db.CircuitAttempts.Add(SchemaAndAiPhaseTests.Attempt(other.UserId, "LED", now.AddHours(-1), "open_circuit"));
            await db.SaveChangesAsync();

            (deletedFirst, kept, activeOne, othersDialogue) = (a.Id, b.Id, c.Id, d.Id);
        }

        // Someone else's dialogue: 404, exactly like a missing one — and it is still there.
        Assert.Equal(HttpStatusCode.NotFound, (await learner.DeleteAsync($"/api/tutoring/conversations/{othersDialogue}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/tutoring/conversations/{othersDialogue}")).Status);

        // Their own: gone with its turns, at once; a second delete is a 404.
        var (deleted, one) = await learner.DeleteAsync($"/api/tutoring/conversations/{deletedFirst}");
        Assert.Equal(HttpStatusCode.OK, deleted);
        Assert.Equal(1, one.GetProperty("conversationsDeleted").GetInt32());
        Assert.Equal(0, one.GetProperty("circuitAttemptsDeleted").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync($"/api/tutoring/conversations/{deletedFirst}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await learner.DeleteAsync($"/api/tutoring/conversations/{deletedFirst}")).Status);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();
            Assert.False(await db.TutorConversationTurns.AnyAsync(t => t.TutorConversationId == deletedFirst));
            Assert.True(await db.TutorConversations.AnyAsync(c => c.Id == kept));
        }

        // Everything: the rest of their dialogues (the Active one too) and their circuit attempts.
        var (all, everything) = await learner.DeleteAsync("/api/tutoring/history");
        Assert.Equal(HttpStatusCode.OK, all);
        Assert.Equal(2, everything.GetProperty("conversationsDeleted").GetInt32());
        Assert.Equal(2, everything.GetProperty("circuitAttemptsDeleted").GetInt32());

        Assert.Equal(0, (await learner.GetAsync("/api/tutoring/conversations")).Data.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await learner.GetAsync($"/api/tutoring/conversations/{activeOne}")).Status);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();

            Assert.False(await db.CircuitAttempts.AnyAsync(a => a.UserId == learner.UserId));
            Assert.False(await db.CircuitAttemptErrors.AnyAsync(e => e.UserId == learner.UserId));

            // The other learner's dialogue and attempt are untouched.
            Assert.True(await db.TutorConversations.AnyAsync(c => c.Id == othersDialogue));
            Assert.True(await db.CircuitAttempts.AnyAsync(a => a.UserId == other.UserId));
        }

        // Nothing left: still 200, with zero counts.
        var (again, nothing) = await learner.DeleteAsync("/api/tutoring/history");
        Assert.Equal(HttpStatusCode.OK, again);
        Assert.Equal(0, nothing.GetProperty("conversationsDeleted").GetInt32());
    }

    private static TutorConversation Dialogue(Guid user, string status, DateTime started) => new()
    {
        UserId = user,
        LessonTitle = "الدائرة الكهربية",
        Topic = "المقاومة",
        LanguageCode = "ar",
        LearningLevel = 1,
        Status = status,
        StartedAt = started,
        UpdatedAt = started,
        CompletedAt = status == ConversationStatuses.Active ? null : started.AddMinutes(5)
    };
}
