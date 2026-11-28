using AssessmentDA.Context;
using ContentDA.Context;
using GamificationBL.DTOs;
using GamificationBL.Interfaces;
using GamificationBL.Services;
using GamificationDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Common.Exceptions;
using Shared.Gamification;
using TutoringBL.Interfaces;
using TutoringBL.Services;
using TutoringBL.Services.Constants;
using TutoringDA.Context;
using TutoringDA.Entities;
using UsersDA.Context;

namespace Integration.Tests;

/// <summary>
/// Against a real SQL Server built from the repository's own scripts: the schema the
/// migrations create matches every EF model, and the database-bound halves of the AI
/// phases — the spend MERGE, the retention purge, conversation history and game
/// sessions — behave as documented.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class SchemaAndAiPhaseTests
{
    private readonly TestDatabase _db;

    public SchemaAndAiPhaseTests(TestDatabase db) => _db = db;

    // -------------------------------------------------------------------- schema

    [SqlFact]
    public async Task EveryEntityOfEveryModuleMapsOntoTheMigratedSchema()
    {
        await using var provider = _db.Services();
        await using var scope = provider.CreateAsyncScope();

        var contexts = new DbContext[]
        {
            scope.ServiceProvider.GetRequiredService<UsersDbContext>(),
            scope.ServiceProvider.GetRequiredService<ContentDbContext>(),
            scope.ServiceProvider.GetRequiredService<AssessmentDbContext>(),
            scope.ServiceProvider.GetRequiredService<GamificationDbContext>(),
            scope.ServiceProvider.GetRequiredService<TutoringDbContext>()
        };

        var failures = new List<string>();

        foreach (var context in contexts)
        {
            foreach (var entity in context.Model.GetEntityTypes().Where(e => !e.IsOwned() && e.GetTableName() is not null))
            {
                // Selecting every mapped column of one row is exactly the check: a column
                // the model has and the table lacks (or a wrong table name) fails here.
                var query = (IQueryable<object>)typeof(DbContext)
                    .GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!
                    .MakeGenericMethod(entity.ClrType)
                    .Invoke(context, null)!;

                try
                {
                    await query.Take(1).ToListAsync();
                }
                catch (Exception ex)
                {
                    failures.Add($"{context.GetType().Name}.{entity.ClrType.Name}: {ex.GetBaseException().Message}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // -------------------------------------------------------------------- Phase C

    [SqlFact]
    public async Task SpendFlushesAddUpInPlace_OneRowPerKey()
    {
        _db.Clock.Set(new DateTime(2026, 10, 5, 9, 0, 0));
        await using var provider = _db.Services();

        var recorder = provider.GetRequiredService<AiSpendRecorder>();
        var feature = $"it-{Guid.NewGuid():N}"[..20];

        for (var flush = 0; flush < 2; flush++)
        {
            recorder.Record(new Shared.Common.Ai.AiSpendSample("Direct", feature, "claude-opus-5-5", InputTokens: 1_000, OutputTokens: 100));

            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AiSpendStore>().AddAsync(recorder.Drain(), default);
        }

        await using var read = provider.CreateAsyncScope();
        var report = await read.ServiceProvider.GetRequiredService<AiSpendStore>()
            .GetReportAsync(new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 5), default);

        var row = Assert.Single(report.Rows, r => r.Feature == feature);
        Assert.Equal(2, row.Calls);
        Assert.Equal(2_000, row.InputTokens);
        Assert.Equal(200, row.OutputTokens);
        // 2000 × $4/M + 200 × $20/M = 0.008 + 0.004
        Assert.Equal(0.012m, row.EstimatedCostUsd);
    }

    [SqlFact]
    public async Task RetentionPurgesOldTranscriptsWithTheirTurns_RetiresIdleOnes_AndNeverTouchesActive()
    {
        var now = new DateTime(2026, 10, 5, 9, 0, 0);
        _db.Clock.Set(now);
        await using var provider = _db.Services();

        var user = Guid.NewGuid();
        long oldFinished, recentFinished, idleActive;

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();

            var a = Conversation(user, ConversationStatuses.Finished, started: now.AddDays(-120), completed: now.AddDays(-100));
            a.Turns.Add(new TutorConversationTurn { TurnNumber = 1, ChildAnswer = "a child's words", CreatedAt = now.AddDays(-100) });
            var b = Conversation(user, ConversationStatuses.Finished, started: now.AddDays(-10), completed: now.AddDays(-9));
            var c = Conversation(Guid.NewGuid(), ConversationStatuses.Active, started: now.AddDays(-200), completed: null);
            c.UpdatedAt = now.AddDays(-200);

            db.TutorConversations.AddRange(a, b, c);
            db.CircuitAttempts.Add(Attempt(user, "LED", now.AddDays(-400), "open_circuit"));
            await db.SaveChangesAsync();

            (oldFinished, recentFinished, idleActive) = (a.Id, b.Id, c.Id);
        }

        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TutoringRetentionService>().SweepAsync(default);

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();

            Assert.False(await db.TutorConversations.AnyAsync(x => x.Id == oldFinished));
            Assert.False(await db.TutorConversationTurns.AnyAsync(t => t.TutorConversationId == oldFinished));
            Assert.True(await db.TutorConversations.AnyAsync(x => x.Id == recentFinished));

            // The forgotten Active one is retired now (and purged only after ITS retention).
            var retired = await db.TutorConversations.SingleAsync(x => x.Id == idleActive);
            Assert.Equal(ConversationStatuses.Abandoned, retired.Status);

            Assert.False(await db.CircuitAttempts.AnyAsync(x => x.UserId == user));
        }
    }

    [SqlFact]
    public async Task HistoryListsOnlyTheLearnersOwnDialogues_AndATranscriptIsOwnerOnly()
    {
        var now = new DateTime(2026, 10, 5, 9, 0, 0);
        _db.Clock.Set(now);
        await using var provider = _db.Services();

        var me = Guid.NewGuid();
        var someoneElse = Guid.NewGuid();
        long mine, theirs;

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();
            var a = Conversation(me, ConversationStatuses.Finished, now.AddHours(-3), now.AddHours(-2));
            a.Turns.Add(new TutorConversationTurn { TurnNumber = 1, NextQuestion = "q1", CreatedAt = now.AddHours(-3) });
            a.Turns.Add(new TutorConversationTurn { TurnNumber = 2, AiQuestion = "q1", ChildAnswer = "ans", Feedback = "good", CreatedAt = now.AddHours(-2) });
            var b = Conversation(someoneElse, ConversationStatuses.Finished, now.AddHours(-1), now);
            db.TutorConversations.AddRange(a, b);
            await db.SaveChangesAsync();
            (mine, theirs) = (a.Id, b.Id);
        }

        await using var read = provider.CreateAsyncScope();
        var tutor = read.ServiceProvider.GetRequiredService<ITutorService>();

        var page = await tutor.ListConversationsAsync(me);
        var only = Assert.Single(page.Items);
        Assert.Equal(mine, only.ConversationId);
        Assert.Equal(now.AddHours(-2).AddDays(90), only.DeletesAt);

        var transcript = await tutor.GetConversationAsync(me, mine);
        Assert.Equal(new[] { 1, 2 }, transcript.Turns.Select(t => t.TurnNumber));
        Assert.Equal("ans", transcript.Turns[1].Answer);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => tutor.GetConversationAsync(me, theirs));
    }

    // -------------------------------------------------------------------- Phase B

    [SqlFact]
    public async Task AFinishedGamePaysOnce_ATooShortGamePaysNothing_AndTheHistoryFeedsTheRecommendations()
    {
        var start = new DateTime(2026, 10, 5, 10, 0, 0);
        _db.Clock.Set(start);
        await using var provider = _db.Services();
        var user = Guid.NewGuid();

        await using var scope = provider.CreateAsyncScope();
        var games = scope.ServiceProvider.GetRequiredService<IGameSessionService>();

        // Too short: recorded, unpaid.
        var quick = await games.StartAsync(user, new StartGameSessionRequestDto { GameType = "matching" });
        _db.Clock.Advance(TimeSpan.FromSeconds(5));
        var quickResult = await games.FinishAsync(user, quick.SessionId, new FinishGameSessionRequestDto { ScorePercentage = 100 });
        Assert.Equal(GameSessionService.RewardTooShort, quickResult.NoRewardReason);
        Assert.Equal(0, quickResult.Session.SparksEarned);

        // A real game: paid.
        var real = await games.StartAsync(user, new StartGameSessionRequestDto { GameType = "find_mistake", Mode = "practice", Concept = "المقاومة" });
        _db.Clock.Advance(TimeSpan.FromMinutes(2));
        var paid = await games.FinishAsync(user, real.SessionId, new FinishGameSessionRequestDto { CorrectAnswers = 8, TotalQuestions = 10 });
        Assert.Null(paid.NoRewardReason);
        Assert.Equal(80, paid.Session.ScorePercentage);
        Assert.Equal(3, paid.Rewards.SparksEarned);
        Assert.Equal(120, paid.Session.DurationSeconds);

        // Replayed finish: no second payment.
        var replay = await games.FinishAsync(user, real.SessionId, new FinishGameSessionRequestDto { ScorePercentage = 10 });
        Assert.Equal(GameSessionService.RewardAlreadyFinished, replay.NoRewardReason);
        Assert.Equal(80, replay.Session.ScorePercentage);

        var history = scope.ServiceProvider.GetRequiredService<ILearnerGameHistory>();
        var played = await history.GetRecentAsync(user, 10);
        Assert.Equal("find_mistake", played[0].GameType);
        Assert.Equal("practice", played[0].Mode);
    }

    [SqlFact]
    public async Task StartingAGameAbandonsTheOpenOne_WhichCanThenNeverPay()
    {
        _db.Clock.Set(new DateTime(2026, 10, 5, 11, 0, 0));
        await using var provider = _db.Services();
        var user = Guid.NewGuid();

        await using var scope = provider.CreateAsyncScope();
        var games = scope.ServiceProvider.GetRequiredService<IGameSessionService>();

        var first = await games.StartAsync(user, new StartGameSessionRequestDto { GameType = "memory" });
        await games.StartAsync(user, new StartGameSessionRequestDto { GameType = "sort" });
        _db.Clock.Advance(TimeSpan.FromMinutes(1));

        await Assert.ThrowsAsync<GoneException>(() =>
            games.FinishAsync(user, first.SessionId, new FinishGameSessionRequestDto { ScorePercentage = 90 }));
    }

    [SqlFact]
    public async Task TheDailyCapStopsPaying_ButKeepsRecording()
    {
        _db.Clock.Set(new DateTime(2026, 10, 5, 12, 0, 0));
        await using var provider = _db.Services(settings: new Dictionary<string, string?>
        {
            ["Gamification:MaxRewardedGamesPerDay"] = "1"
        });
        var user = Guid.NewGuid();

        await using var scope = provider.CreateAsyncScope();
        var games = scope.ServiceProvider.GetRequiredService<IGameSessionService>();

        async Task<GameSessionResultDto> PlayAsync()
        {
            var s = await games.StartAsync(user, new StartGameSessionRequestDto { GameType = "matching" });
            _db.Clock.Advance(TimeSpan.FromMinutes(1));
            return await games.FinishAsync(user, s.SessionId, new FinishGameSessionRequestDto { ScorePercentage = 50 });
        }

        Assert.Null((await PlayAsync()).NoRewardReason);
        Assert.Equal(GameSessionService.RewardDailyCapReached, (await PlayAsync()).NoRewardReason);
        Assert.Equal(2, (await games.GetHistoryAsync(user)).Count(g => g.Status == "Finished"));
    }

    [SqlFact]
    public async Task LabErrorsFromTheCircuitLogReachTheLearnerEvidence_WithinTheWindowOnly()
    {
        var now = new DateTime(2026, 10, 5, 13, 0, 0);
        _db.Clock.Set(now);
        await using var provider = _db.Services();
        var user = Guid.NewGuid();

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();
            db.CircuitAttempts.AddRange(
                Attempt(user, "LED", now.AddDays(-1), "reversed_polarity", "missing_resistor"),
                Attempt(user, "LED", now.AddDays(-30), "short_circuit"));
            await db.SaveChangesAsync();
        }

        await using var read = provider.CreateAsyncScope();
        var codes = await read.ServiceProvider.GetRequiredService<CircuitAttemptLog>().GetRecentCodesAsync(user, default);

        Assert.Equal(new[] { "reversed_polarity", "missing_resistor" }, codes);
    }

    /// <summary>A circuit attempt with one fault row per code (CircuitAttemptErrors, migration 015).</summary>
    internal static CircuitAttempt Attempt(Guid user, string concept, DateTime at, params string[] codes)
    {
        var attempt = new CircuitAttempt { UserId = user, Concept = concept, CreatedAt = at };

        for (var i = 0; i < codes.Length; i++)
            attempt.Errors.Add(new CircuitAttemptError
            {
                UserId = user, Code = codes[i], Position = (short)(i + 1), CreatedAt = at
            });

        return attempt;
    }

    private TutorConversation Conversation(Guid user, string status, DateTime started, DateTime? completed) => new()
    {
        UserId = user,
        LessonTitle = "الدائرة الكهربية",
        Topic = "المقاومة",
        LanguageCode = "ar",
        LearningLevel = 1,
        Status = status,
        StartedAt = started,
        UpdatedAt = completed ?? started,
        CompletedAt = completed
    };
}
