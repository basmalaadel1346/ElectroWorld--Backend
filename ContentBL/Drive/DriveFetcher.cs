using System.Security.Cryptography;
using ContentBL.Import;
using ContentBL.Services;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Realtime;

namespace ContentBL.Drive;

/// <summary>
/// The "Fetching" stage of a Drive import, in the background: copies each file from
/// Drive into the private media root — a PDF as-is, a Google Doc or Slides file exported
/// to PDF — then hands the import to the normal reading (status Queued).
///
/// * <b>Progress</b>: files and bytes are saved after every file, so the preview shows
///   them and the admin is not waiting on a screen.
/// * <b>Resumable</b>: a file already copied is skipped, so a restart (or a stuck-fetch
///   requeue) picks up where it stopped instead of downloading everything again.
/// * <b>Untrusted</b>: Drive's declared size and type are not believed. The copy stops at
///   <c>Import:MaxUploadMegabytes</c>, and a file is a PDF only if its bytes say so.
/// * <b>Quotas</b>: rate limits are retried with backoff inside the client; a transient
///   outage leaves the import Fetching for the next tick rather than failing its files.
/// </summary>
public sealed class DriveFetcher
{
    private readonly ContentDbContext _db;
    private readonly MediaStorage _storage;
    private readonly IDriveClient _drive;
    private readonly ImportSettings _settings;
    private readonly ILearnerNotifier _notifier;
    private readonly ILogger<DriveFetcher> _logger;

    public DriveFetcher(
        ContentDbContext db,
        MediaStorage storage,
        IDriveClient drive,
        IOptions<ImportSettings> settings,
        ILearnerNotifier notifier,
        ILogger<DriveFetcher> logger)
    {
        _db = db;
        _storage = storage;
        _drive = drive;
        _settings = settings.Value;
        _notifier = notifier;
        _logger = logger;
    }

    /// <summary>How long an import may wait on a Drive that keeps failing before it is closed.</summary>
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);

    /// <summary>Fetches the files of one Drive import that is waiting for them. True when one was worked on.</summary>
    public async Task<bool> FetchNextAsync(CancellationToken ct)
    {
        if (!_drive.IsConfigured)
            return false;

        var now = DateTime.UtcNow;
        var staleBefore = now - _settings.StuckProcessingAfter;

        var candidate = await _db.ImportJobs.AsNoTracking()
            .Where(j => j.Status == ImportJobStatuses.Fetching
                     && (j.ProcessingStartedAt == null || j.ProcessingStartedAt < staleBefore))
            .OrderBy(j => j.CreatedAt)
            .Select(j => (int?)j.Id)
            .FirstOrDefaultAsync(ct);

        if (candidate is not int id)
            return false;

        // Claimed by stamping ProcessingStartedAt: another instance sees it as taken until it goes stale.
        var claimed = await _db.ImportJobs
            .Where(j => j.Id == id && j.Status == ImportJobStatuses.Fetching
                     && (j.ProcessingStartedAt == null || j.ProcessingStartedAt < staleBefore))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.ProcessingStartedAt, now), ct);

        if (claimed == 0)
            return true;

        await FetchAsync(id, ct);
        return true;
    }

    /// <summary>Fetches one claimed import's files. Public for tests.</summary>
    public async Task FetchAsync(int id, CancellationToken ct)
    {
        _db.ChangeTracker.Clear();

        var job = await _db.ImportJobs.Include(j => j.Files).FirstAsync(j => j.Id == id, ct);
        var folder = $"{MediaStorage.OriginalsFolder}/drive-{job.Id}";

        foreach (var file in job.Files.Where(f => f.Status == ImportFileStatuses.Pending && f.StoredPath is null && f.DriveFileId is not null))
        {
            // Cancelled while fetching: stop at once; Cancel already removed the originals.
            if (await _db.ImportJobs.AsNoTracking().Where(j => j.Id == id).Select(j => j.Status).FirstAsync(ct)
                != ImportJobStatuses.Fetching)
                return;

            try
            {
                await FetchFileAsync(job, file, folder, ct);
            }
            catch (DriveFileException ex)
            {
                file.Status = ImportFileStatuses.Failed;
                file.Error = ex.Message;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not DbUpdateException)
            {
                // A Drive outage beyond the client's retries. The claim stays stamped, so the
                // import is picked up again only once it goes stale (Import:StuckProcessingMinutes)
                // — not on the very next tick, where it would keep the worker from its other
                // work. Nothing fetched so far is lost. After a day of this, the import ends.
                if (job.CreatedAt < DateTime.UtcNow - GiveUpAfter)
                {
                    _logger.LogWarning(ex, "Fetching from Drive for import {ImportId} failed for a day; the import is closed.", id);

                    const string error = "Drive ما ردّش على المنصة لمدة يوم — جرّب تستورد تاني";
                    await _db.ImportJobs.Where(j => j.Id == id && j.Status == ImportJobStatuses.Fetching)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(j => j.Status, ImportJobStatuses.Failed)
                            .SetProperty(j => j.Error, error)
                            .SetProperty(j => j.ProcessingStartedAt, (DateTime?)null)
                            .SetProperty(j => j.CompletedAt, DateTime.UtcNow)
                            .SetProperty(j => j.UpdatedAt, DateTime.UtcNow), CancellationToken.None);

                    await _notifier.ImportStatusChangedAsync(job.CreatedByUserId, job.Id, ImportJobStatuses.Failed, error, CancellationToken.None);
                    return;
                }

                _logger.LogWarning(ex, "Fetching from Drive for import {ImportId} stopped; it will resume later.", id);

                await _db.ImportJobs.Where(j => j.Id == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.ProcessingStartedAt, DateTime.UtcNow), CancellationToken.None);
                return;
            }

            job.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        var fetched = job.Files.Count(f => f.StoredPath is not null && f.Status == ImportFileStatuses.Pending);

        job.Status = fetched > 0 ? ImportJobStatuses.Queued : ImportJobStatuses.Failed;
        job.Error = fetched > 0 ? null : "مفيش ملف اتحمّل من Drive — شوف سبب كل ملف";
        job.ProcessingStartedAt = null;
        job.UpdatedAt = DateTime.UtcNow;

        if (fetched == 0)
            job.CompletedAt = DateTime.UtcNow;

        try
        {
            await _db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            return; // Cancelled meanwhile: the cancellation stands.
        }

        _logger.LogInformation("Drive import {ImportId}: {Fetched} of {Total} file(s) fetched; now {Status}.",
            id, fetched, job.Files.Count, job.Status);

        await _notifier.ImportStatusChangedAsync(job.CreatedByUserId, job.Id, job.Status, job.Error, CancellationToken.None);
    }

    private async Task FetchFileAsync(ImportJob job, ImportFile file, string folder, CancellationToken ct)
    {
        var stored = $"{folder}/{Guid.NewGuid():N}.pdf";
        var target = _storage.Resolve(stored) ?? throw new InvalidOperationException("Invalid media path.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        long size;

        try
        {
            await using (var output = new FileStream(target, FileMode.CreateNew))
            {
                size = DriveMimeTypes.IsGoogleNative(file.DriveMimeType ?? "")
                    ? await _drive.ExportPdfAsync(file.DriveFileId!, output, _settings.MaxUploadBytes, ct)
                    : await _drive.DownloadAsync(file.DriveFileId!, output, _settings.MaxUploadBytes, ct);
            }

            // The type from the bytes, as for an upload: Drive's mimeType is the uploader's claim.
            var head = new byte[8];
            int read;

            await using (var input = File.OpenRead(target))
                read = await input.ReadAsync(head, ct);

            if (UploadInspector.Sniff(head.AsSpan(0, read)) != UploadInspector.PdfType)
                throw new DriveFileException("الملف مش PDF (النوع اتحدد من محتوى الملف)");

            string sha;

            await using (var input = File.OpenRead(target))
                sha = Convert.ToHexString(await SHA256.HashDataAsync(input, ct)).ToLowerInvariant();

            file.StoredPath = stored;
            file.SizeBytes = size;
            file.Sha256 = sha;
            file.MediaType = UploadInspector.PdfType;

            job.FetchedFiles++;
            job.FetchedBytes += size;
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete a partial Drive download.");
        }
    }
}
