using ContentBL.Drive;
using Microsoft.Extensions.Options;

namespace ElectroWorld.BackgroundJobs;

/// <summary>
/// The scheduled side of Google Drive folders: once an hour it checks every connected
/// folder that is due (<c>GoogleDrive:SyncIntervalHours</c>, 24 by default) and wants a
/// check — an Automatic folder's changes are fetched, read and approved on their own; a
/// Manual folder with the daily notification tells its admin there is something new.
/// Manual folders without the notification are only ever checked when the admin asks.
/// </summary>
public sealed class DriveSyncWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly DriveSettings _settings;
    private readonly ILogger<DriveSyncWorker> _logger;

    public DriveSyncWorker(IServiceScopeFactory scopeFactory, IOptions<DriveSettings> settings, ILogger<DriveSyncWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
            return;

        await Task.Yield();

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));

        do
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var drive = scope.ServiceProvider.GetRequiredService<DriveSourceService>();
                var notifier = scope.ServiceProvider.GetRequiredService<ILearnerNotifierForDrive>();

                var checkedFolders = await drive.RunDueSyncsAsync(notifier, stoppingToken);

                if (checkedFolders > 0)
                    _logger.LogInformation("Drive sync: checked {Count} connected folder(s).", checkedFolders);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Host is shutting down.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Drive sync run failed; it will run again at the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
