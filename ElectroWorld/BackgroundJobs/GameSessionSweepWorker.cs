using GamificationBL;
using GamificationBL.Services;
using Microsoft.Extensions.Options;

namespace ElectroWorld.BackgroundJobs;

/// <summary>
/// Runs <see cref="GameSessionMaintenanceService.SweepAsync"/> at start-up and then every
/// <c>Gamification:GameSessionSweepIntervalMinutes</c>: closes game sessions left
/// InProgress past <c>Gamification:GameSessionMaxMinutes</c>, and purges sessions older
/// than <c>Gamification:GameSessionRetentionDays</c>. The rules live in the service; this
/// class only schedules them, the same split as <see cref="TutoringRetentionWorker"/>.
/// </summary>
public sealed class GameSessionSweepWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly GamificationSettings _settings;
    private readonly ILogger<GameSessionSweepWorker> _logger;

    public GameSessionSweepWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<GamificationSettings> settings,
        ILogger<GameSessionSweepWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        if (_settings.EffectiveGameSessionRetentionDays == 0)
            _logger.LogInformation("Gamification:GameSessionRetentionDays is 0, so game sessions are kept indefinitely.");

        using var timer = new PeriodicTimer(_settings.GameSessionSweepInterval);

        do
        {
            await SweepOnceAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SweepOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var maintenance = scope.ServiceProvider.GetRequiredService<GameSessionMaintenanceService>();

            var result = await maintenance.SweepAsync(stoppingToken);

            if (result.DidAnything)
                _logger.LogInformation(
                    "Game sessions: closed {Abandoned} stale session(s) and purged {Purged} old one(s).",
                    result.AbandonedSessions, result.PurgedSessions);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
        catch (Exception ex)
        {
            // Never let one failed run stop the host. The next tick retries.
            _logger.LogError(ex, "Game session sweep failed; it will run again at the next interval.");
        }
    }
}
