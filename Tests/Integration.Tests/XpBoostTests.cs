using System.Net;
using GamificationDA.Context;
using GamificationDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shared.Common.Abstractions;
using static Integration.Tests.GateFixtures;

namespace Integration.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class XpBoostTests : IDisposable
{
    private readonly VoltApp? _app;
    private readonly TestClock _clock = new();

    public XpBoostTests(TestDatabase db)
    {
        _clock.Set(DateTime.UtcNow);

        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString, null, services =>
            {
                services.RemoveAll<IDateTimeProvider>();
                services.AddSingleton<IDateTimeProvider>(_clock);
            });
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    private async Task AddBoostAsync(Guid userId, DateTime startedAt, DateTime expiresAt)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamificationDbContext>();

        if (!await db.LearnerWallets.AnyAsync(w => w.UserId == userId))
            db.LearnerWallets.Add(new LearnerWallet { UserId = userId, CreatedAt = startedAt, UpdatedAt = startedAt });

        var item = await db.ShopItems.SingleAsync(s => s.Code == "double_xp_15");

        db.LearnerBoosts.Add(new LearnerBoost
        {
            UserId = userId,
            ShopItemId = item.Id,
            Multiplier = item.BoostMultiplier!.Value,
            StartedAt = startedAt,
            ExpiresAt = expiresAt
        });

        await db.SaveChangesAsync();
    }

    [SqlFact]
    public async Task AnAttemptKeepsItsBoostThroughTheGraceWindow_AndABoostBoughtMidQuizCounts()
    {
        var platform = await App.SignInAsync(Shared.Users.AppRoles.Admin);
        var campus = await CampusAsync(platform, Guid.NewGuid().ToString("N")[..8]);

        var (quiz, questions) = await LessonQuizAsync(platform, campus.Lesson, 2);

        var inside = await StudentOfAsync(App, campus);
        await AddBoostAsync(inside.UserId, _clock.UtcNow.AddMinutes(-5), _clock.UtcNow.AddMinutes(5));
        var insideAttempt = await StartAsync(inside, quiz);
        _clock.Advance(TimeSpan.FromMinutes(10));
        await SubmitAsync(inside, insideAttempt, questions);

        var tooLate = await StudentOfAsync(App, campus);
        await AddBoostAsync(tooLate.UserId, _clock.UtcNow.AddMinutes(-5), _clock.UtcNow.AddMinutes(5));
        var tooLateAttempt = await StartAsync(tooLate, quiz);
        _clock.Advance(TimeSpan.FromMinutes(120));
        await SubmitAsync(tooLate, tooLateAttempt, questions);

        var midQuiz = await StudentOfAsync(App, campus);
        var midQuizAttempt = await StartAsync(midQuiz, quiz);
        await AddBoostAsync(midQuiz.UserId, _clock.UtcNow.AddMinutes(1), _clock.UtcNow.AddMinutes(16));
        _clock.Advance(TimeSpan.FromMinutes(5));
        await SubmitAsync(midQuiz, midQuizAttempt, questions);

        var none = await StudentOfAsync(App, campus);
        var noneAttempt = await StartAsync(none, quiz);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await SubmitAsync(none, noneAttempt, questions);

        Assert.Equal(4, await TotalXpAsync(inside));
        Assert.Equal(2, await TotalXpAsync(tooLate));
        Assert.Equal(4, await TotalXpAsync(midQuiz));
        Assert.Equal(2, await TotalXpAsync(none));
    }
}
