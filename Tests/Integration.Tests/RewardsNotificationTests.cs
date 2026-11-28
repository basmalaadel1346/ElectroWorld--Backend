using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shared.Common.Realtime;
using Shared.Gamification;
using Shared.Users;

namespace Integration.Tests;

/// <summary>
/// The <c>rewardsChanged</c> push: declared on the hub and documented for the app, and
/// until now never sent. A reward announces itself once — to the learner's other screens,
/// and for rewards granted by background work — and a replay that pays nothing is silent.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RewardsNotificationTests : IDisposable
{
    private readonly CapturingNotifier _pushed = new();
    private readonly VoltApp? _app;

    public RewardsNotificationTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString, services: services =>
            {
                services.RemoveAll<ILearnerNotifier>();
                services.AddSingleton<ILearnerNotifier>(_pushed);
            });
    }

    public void Dispose() => _app?.Dispose();

    [SqlFact]
    public async Task ARewardIsAnnouncedOnce_AndAReplayThatPaysNothingIsSilent()
    {
        var child = await _app!.SignInAsync(AppRoles.Child, "Child", age: 9);
        var activity = new LearningActivity(child.UserId, LearningActivityKind.LessonCompleted, $"lesson:notify-{Guid.NewGuid():N}");

        RewardOutcome first;
        using (var scope = _app.Services.CreateScope())
            first = await scope.ServiceProvider.GetRequiredService<ILearningRewards>().RecordActivityAsync(activity);

        var pushed = Assert.Single(_pushed.Rewards);
        Assert.Equal(child.UserId, pushed.UserId);
        Assert.Equal(first.SparksBalance, pushed.Notification.SparksBalance);
        Assert.True(pushed.Notification.SparksEarned > 0);

        // The same lesson reported again pays nothing — and says nothing.
        using (var scope = _app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ILearningRewards>().RecordActivityAsync(activity);

        Assert.Single(_pushed.Rewards);
    }

    private sealed class CapturingNotifier : ILearnerNotifier
    {
        public List<(Guid UserId, RewardsChangedNotification Notification)> Rewards { get; } = [];

        public Task RewardsChangedAsync(Guid userId, RewardsChangedNotification notification, CancellationToken cancellationToken = default)
        {
            lock (Rewards)
                Rewards.Add((userId, notification));
            return Task.CompletedTask;
        }

        public Task HintsReadyAsync(Guid userId, long attemptId, string hintsStatus, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EssaysGradedAsync(Guid userId, long attemptId, int gradedCount, int pendingCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ImportStatusChangedAsync(Guid userId, int importId, string status, string? error, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DriveChangesDetectedAsync(Guid userId, int sourceId, string folderName, int pendingChanges, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
