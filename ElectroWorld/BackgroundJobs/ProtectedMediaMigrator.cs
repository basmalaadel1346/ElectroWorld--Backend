using ContentBL.Services;

namespace ElectroWorld.BackgroundJobs;

/// <summary>
/// One-time, at start-up: moves every file under <c>wwwroot/uploads</c> into the private
/// media root, keeping its relative path — so <c>/uploads/lessons/x.png</c> keeps working,
/// now behind a token.
///
/// It runs before the server accepts requests (a hosted service registered ahead of the
/// web host starts first), is idempotent (a file already moved is skipped), and never
/// overwrites: a name that exists on both sides is left where it is and logged, for a
/// person to look at.
/// </summary>
public sealed class ProtectedMediaMigrator : IHostedService
{
    private readonly MediaStorage _storage;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<ProtectedMediaMigrator> _logger;

    public ProtectedMediaMigrator(MediaStorage storage, IWebHostEnvironment environment, ILogger<ProtectedMediaMigrator> logger)
    {
        _storage = storage;
        _environment = environment;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var webRoot = _environment.WebRootPath;

        if (string.IsNullOrWhiteSpace(webRoot))
            return Task.CompletedTask;

        var publicUploads = Path.Combine(webRoot, "uploads");

        if (!Directory.Exists(publicUploads))
            return Task.CompletedTask;

        var moved = 0;

        foreach (var source in Directory.EnumerateFiles(publicUploads, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(webRoot, source);
            var target = _storage.Resolve(relative.Replace(Path.DirectorySeparatorChar, '/'));

            if (target is null)
                continue;

            if (File.Exists(target))
            {
                _logger.LogWarning("Media file {File} exists both publicly and privately; the public copy was left in place.", relative);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(source, target);
            moved++;
        }

        if (moved > 0)
            _logger.LogInformation(
                "Moved {Count} uploaded file(s) from wwwroot/uploads to the private media root; they are now served only with a token.",
                moved);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
