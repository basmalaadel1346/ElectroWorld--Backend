using ContentBL.Import;
using Microsoft.Extensions.Options;

namespace ElectroWorld.BackgroundJobs;

/// <summary>
/// Runs queued content imports (<see cref="ImportProcessor"/>) one after another, then
/// sleeps until the next tick. Reading a book is seconds to minutes of CPU, so it never
/// happens on a request thread: the upload returns at once and the admin is told over
/// SignalR (<c>importStatusChanged</c>) when the preview is ready.
/// </summary>
public sealed class ImportProcessingWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ImportSettings _settings;
    private readonly ILogger<ImportProcessingWorker> _logger;

    public ImportProcessingWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<ImportSettings> settings,
        ILogger<ImportProcessingWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.ProcessInBackground)
            return;

        // Don't hold up application startup with the first run.
        await Task.Yield();

        using var timer = new PeriodicTimer(_settings.ProcessingInterval);

        do
        {
            await DrainAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task DrainAsync(CancellationToken stoppingToken)
    {
        try
        {
            bool processed;

            do
            {
                // A fresh scope per import: each gets its own DbContext and change tracker.
                // Drive imports fetch their files first; then everything is read the same way.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var fetched = await scope.ServiceProvider.GetRequiredService<ContentBL.Drive.DriveFetcher>().FetchNextAsync(stoppingToken);
                processed = await scope.ServiceProvider.GetRequiredService<ImportProcessor>().ProcessNextAsync(stoppingToken) || fetched;
            }
            while (processed && !stoppingToken.IsCancellationRequested);

            // Approved imports whose quiz step failed: retried here, a few at a time. And
            // resumable uploads abandoned past their lifetime: deleted.
            await using (var scope = _scopeFactory.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<ImportProcessor>().RetryFailedQuizzesAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<ImportUploadService>().ExpireAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down; the import is requeued once it goes stale.
        }
        catch (Exception ex)
        {
            // Never let one failed run stop the host; the next tick retries.
            _logger.LogError(ex, "Import processing run failed; it will run again at the next interval.");
        }
    }
}
