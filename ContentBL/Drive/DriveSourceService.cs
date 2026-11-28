using ContentBL.DTOs;
using ContentBL.Import;
using ContentBL.Services;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Results;

namespace ContentBL.Drive;

/// <summary>
/// Google Drive folders as an import source (the "Import from Drive" feature).
///
/// <b>Access.</b> The admin shares the course folder, read-only, with the platform's
/// service account. There is no Google login token to store and no Google app
/// verification: the service account sees exactly the folders shared with it, nothing
/// else, and "disconnect" is un-sharing. Files are copied into our own private storage;
/// students never touch Drive.
///
/// <b>University binding.</b> The service account sees every folder any university shared
/// with it, so connecting one takes proof: the admin signs in with Google on the
/// dashboard, and the folder's permissions must name that account as owner or editor. A
/// folder can be connected by one university at a time.
///
/// <b>The flow</b> is the upload flow with a different first step: check (structure and
/// changes, nothing downloaded) → import (files fetched in the background, with
/// progress) → the usual reading, preview and approval. A sync fetches only new and
/// changed files.
///
/// <b>Per folder:</b> UpdateMode — a changed file's lessons become new Drafts beside the
/// old ones (AddDrafts, default) or update the old ones in place (Overwrite); SyncMode —
/// the admin presses "Check for changes" (Manual, default, with an optional daily
/// notification) or changes are fetched, read and approved automatically (Automatic,
/// which requires a standing rights declaration).
/// </summary>
public sealed class DriveSourceService
{
    private readonly ContentDbContext _db;
    private readonly ContentAccess _access;
    private readonly ImportService _imports;
    private readonly IDriveClient _drive;
    private readonly IGoogleIdentityVerifier _identity;
    private readonly DriveSettings _settings;
    private readonly ImportSettings _importSettings;
    private readonly ILogger<DriveSourceService> _logger;

    public DriveSourceService(
        ContentDbContext db,
        ContentAccess access,
        ImportService imports,
        IDriveClient drive,
        IGoogleIdentityVerifier identity,
        IOptions<DriveSettings> settings,
        IOptions<ImportSettings> importSettings,
        ILogger<DriveSourceService> logger)
    {
        _db = db;
        _access = access;
        _imports = imports;
        _drive = drive;
        _identity = identity;
        _settings = settings.Value;
        _importSettings = importSettings.Value;
        _logger = logger;
    }

    public DriveSetupResponse Setup(bool signInConfigured) =>
        new(_settings.Enabled && _drive.IsConfigured, _drive.ServiceAccountEmail, signInConfigured);

    // ================================================================== connect / manage

    public async Task<Result<DriveSourceResponse>> ConnectAsync(ConnectDriveSourceRequest request, ContentActor actor, CancellationToken ct)
    {
        if (NotConfigured() is { } unavailable)
            return Result<DriveSourceResponse>.Failure(unavailable, ResultCodes.Conflict);

        var scope = await _access.ScopeAsync(actor, ct);

        var target = new CreateImportRequest(true, request.UniversityId, request.FacultyId, request.StudyYearId,
            request.DepartmentId, request.TrackId);

        var (targetError, universityId) = await _imports.ValidateTargetAsync(target, scope, ct);
        if (targetError is not null)
            return Result<DriveSourceResponse>.Failure(targetError, ResultCodes.NotFound);

        if (await UniversityArchivedAsync(universityId, ct))
            return Result<DriveSourceResponse>.Failure("الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول", ResultCodes.Conflict);

        // Absent = the default; present but unknown = refused, exactly as PATCH does — a
        // typo must not quietly connect a folder in a mode nobody chose.
        var updateMode = request.UpdateMode is null ? DriveUpdateModes.AddDrafts : Normalize(request.UpdateMode, DriveUpdateModes.All);
        if (updateMode is null)
            return Result<DriveSourceResponse>.Failure("طريقة التحديث لازم تكون AddDrafts أو Overwrite");

        var syncMode = request.SyncMode is null ? DriveSyncModes.Manual : Normalize(request.SyncMode, DriveSyncModes.All);
        if (syncMode is null)
            return Result<DriveSourceResponse>.Failure("طريقة المزامنة لازم تكون Manual أو Automatic");

        if (syncMode == DriveSyncModes.Automatic && !request.AcknowledgeStandingRights)
            return Result<DriveSourceResponse>.Failure(
                "المزامنة التلقائية محتاجة إقرار دائم إن عندك حق استخدام محتوى الفولدر (acknowledgeStandingRights)");

        var folderId = DriveIds.FolderId(request.Folder);
        if (folderId is null)
            return Result<DriveSourceResponse>.Failure("لينك أو رقم الفولدر غير صحيح");

        // Who is this admin on Google? The ID token from "Sign in with Google".
        var email = await _identity.VerifyAsync(request.GoogleIdToken, ct);
        if (email is null)
            return Result<DriveSourceResponse>.Failure("سجّل الدخول بحساب جوجل الأول (التوكن غير صالح أو منتهي)");

        DriveItem? folder;
        IReadOnlyList<DrivePermission> permissions;

        try
        {
            folder = await _drive.GetAsync(folderId, ct);
            if (folder is null || folder.MimeType != DriveMimeTypes.Folder)
                return Result<DriveSourceResponse>.Failure(
                    $"الفولدر مش ظاهر للمنصة. شاركه (Viewer) مع {_drive.ServiceAccountEmail} وجرّب تاني");

            // The binding to a university: the folder must be this admin's to give.
            permissions = await _drive.ListPermissionsAsync(folderId, ct);
        }
        catch (Google.GoogleApiException ex)
        {
            // Google said no for a reason that is not ours to fix by retrying (access, quota):
            // the admin's to act on, not a server error.
            _logger.LogWarning(ex, "Google Drive refused the connect check of folder {FolderId} ({Status}).", folderId, (int)ex.HttpStatusCode);
            return Result<DriveSourceResponse>.Failure(
                $"Google Drive رفض قراءة الفولدر ({(int)ex.HttpStatusCode}). اتأكد إنه متشارك مع {_drive.ServiceAccountEmail} وجرّب تاني");
        }

        var owns = permissions.Any(p =>
            p.Type == "user"
            && string.Equals(p.EmailAddress, email, StringComparison.OrdinalIgnoreCase)
            && p.Role is "owner" or "organizer" or "fileOrganizer" or "writer");

        if (!owns)
            return Result<DriveSourceResponse>.Failure(
                "حساب جوجل اللي سجلت بيه مش مالك أو محرر للفولدر ده — سجّل بالحساب اللي عنده الفولدر", ResultCodes.Forbidden);

        if (await _db.DriveSources.AnyAsync(s => s.FolderId == folderId && s.Status != DriveSourceStatuses.Disconnected, ct))
            return Result<DriveSourceResponse>.Failure("الفولدر ده متوصّل بالفعل", ResultCodes.Conflict);

        var now = DateTime.UtcNow;

        var source = new DriveSource
        {
            UniversityId = universityId,
            FacultyId = request.FacultyId,
            StudyYearId = request.StudyYearId,
            DepartmentId = request.DepartmentId,
            TrackId = request.TrackId,
            FolderId = folderId,
            FolderName = Clip(folder.Name, 300),
            OwnerEmail = Clip(email, 256),
            ConnectedByUserId = actor.UserId,
            UpdateMode = updateMode,
            SyncMode = syncMode,
            DailyNotification = request.DailyNotification,
            StandingRightsAt = request.AcknowledgeStandingRights ? now : null,
            StandingRightsByUserId = request.AcknowledgeStandingRights ? actor.UserId : null,
            Status = DriveSourceStatuses.Active,
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.DriveSources.Add(source);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two admins connecting the same folder at once: the filtered unique index decides.
            return Result<DriveSourceResponse>.Failure("الفولدر ده متوصّل بالفعل", ResultCodes.Conflict);
        }

        _logger.LogInformation("Drive folder connected as source {SourceId} by {UserId} ({Mode}, {Sync}).",
            source.Id, actor.UserId, updateMode, syncMode);

        return Result<DriveSourceResponse>.Success(await DescribeAsync(source.Id, ct));
    }

    public async Task<Result<List<DriveSourceResponse>>> ListAsync(ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var ids = await Scoped(scope)
            .Where(s => s.Status != DriveSourceStatuses.Disconnected)
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => s.Id)
            .ToListAsync(ct);

        var result = new List<DriveSourceResponse>(ids.Count);
        foreach (var id in ids)
            result.Add(await DescribeAsync(id, ct));

        return Result<List<DriveSourceResponse>>.Success(result);
    }

    public async Task<Result<DriveSourceResponse>> GetAsync(int id, ContentActor actor, CancellationToken ct) =>
        await FindAsync(id, actor, ct) is null
            ? NotFound<DriveSourceResponse>()
            : Result<DriveSourceResponse>.Success(await DescribeAsync(id, ct));

    public async Task<Result<DriveSourceResponse>> UpdateAsync(
        int id, UpdateDriveSourceRequest request, ContentActor actor, CancellationToken ct)
    {
        if (await FindAsync(id, actor, ct) is null)
            return NotFound<DriveSourceResponse>();

        var source = await _db.DriveSources.FirstAsync(s => s.Id == id, ct);

        if (source.Status == DriveSourceStatuses.Disconnected)
            return Result<DriveSourceResponse>.Failure("الفولدر ده اتفصل", ResultCodes.Conflict);

        // A folder stopped because its connecting admin lost their rights is taken over by
        // the admin who saves its settings. The standing-rights acknowledgement was the
        // previous admin's word, not this one's: automatic sync needs it again.
        if (source.Status == DriveSourceStatuses.Error)
        {
            source.ConnectedByUserId = actor.UserId;
            source.Status = DriveSourceStatuses.Active;
            source.LastError = null;

            if (source.StandingRightsByUserId != actor.UserId)
            {
                source.StandingRightsAt = null;
                source.StandingRightsByUserId = null;
                source.SyncMode = DriveSyncModes.Manual;
            }
        }

        if (request.UpdateMode is not null)
        {
            var mode = Normalize(request.UpdateMode, DriveUpdateModes.All);
            if (mode is null)
                return Result<DriveSourceResponse>.Failure("طريقة التحديث لازم تكون AddDrafts أو Overwrite");

            source.UpdateMode = mode;
        }

        if (request.SyncMode is not null)
        {
            var sync = Normalize(request.SyncMode, DriveSyncModes.All);
            if (sync is null)
                return Result<DriveSourceResponse>.Failure("طريقة المزامنة لازم تكون Manual أو Automatic");

            if (sync == DriveSyncModes.Automatic && source.StandingRightsAt is null)
            {
                if (!request.AcknowledgeStandingRights)
                    return Result<DriveSourceResponse>.Failure(
                        "المزامنة التلقائية محتاجة إقرار دائم إن عندك حق استخدام محتوى الفولدر (acknowledgeStandingRights)");

                source.StandingRightsAt = DateTime.UtcNow;
                source.StandingRightsByUserId = actor.UserId;
            }

            source.SyncMode = sync;
        }

        if (request.DailyNotification is bool daily)
            source.DailyNotification = daily;

        source.UpdatedAt = DateTime.UtcNow;

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another admin's change, or the scheduled sync, saved this folder first.
            return Result<DriveSourceResponse>.Failure("إعدادات الفولدر اتغيرت في نفس الوقت — حدّث الصفحة وجرّب تاني", ResultCodes.Conflict);
        }

        return Result<DriveSourceResponse>.Success(await DescribeAsync(id, ct));
    }

    /// <summary>
    /// Stops using the folder. Content already imported stays — it is our copy. The admin
    /// should also remove the service account from the folder's sharing; until then it can
    /// still SEE the folder, but nothing here reads it any more.
    /// </summary>
    public async Task<Result> DisconnectAsync(int id, ContentActor actor, CancellationToken ct)
    {
        if (await FindAsync(id, actor, ct) is null)
            return Result.Failure("الفولدر غير موجود", ResultCodes.NotFound);

        await _db.DriveSources.Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, DriveSourceStatuses.Disconnected)
                .SetProperty(x => x.SyncMode, DriveSyncModes.Manual)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);

        return Result.Success();
    }

    // ================================================================== check and import

    /// <summary>The structure check and the change list. Nothing is downloaded.</summary>
    public async Task<Result<DriveCheckResponse>> CheckAsync(int id, ContentActor actor, CancellationToken ct)
    {
        if (NotConfigured() is { } unavailable)
            return Result<DriveCheckResponse>.Failure(unavailable, ResultCodes.Conflict);

        if (await FindAsync(id, actor, ct) is null)
            return Result<DriveCheckResponse>.Failure("الفولدر غير موجود", ResultCodes.NotFound);

        var source = await _db.DriveSources.FirstAsync(s => s.Id == id, ct);

        if (source.Status == DriveSourceStatuses.Disconnected)
            return Result<DriveCheckResponse>.Failure("الفولدر ده اتفصل", ResultCodes.Conflict);

        return Result<DriveCheckResponse>.Success(await CheckInternalAsync(source, ct));
    }

    /// <summary>Fetches and imports the folder's new and changed files (or all of them).</summary>
    public async Task<Result<ImportJobResponse>> ImportAsync(int id, DriveImportRequest request, ContentActor actor, CancellationToken ct)
    {
        if (NotConfigured() is { } unavailable)
            return Result<ImportJobResponse>.Failure(unavailable, ResultCodes.Conflict);

        if (!request.AcknowledgeRights)
            return Result<ImportJobResponse>.Failure("لازم تأكد إن عندك حق استخدام المحتوى ده قبل الاستيراد (acknowledgeRights)");

        if (await FindAsync(id, actor, ct) is null)
            return Result<ImportJobResponse>.Failure("الفولدر غير موجود", ResultCodes.NotFound);

        var source = await _db.DriveSources.FirstAsync(s => s.Id == id, ct);

        if (source.Status == DriveSourceStatuses.Disconnected)
            return Result<ImportJobResponse>.Failure("الفولدر ده اتفصل", ResultCodes.Conflict);

        // One import of a folder at a time, as for the scheduled sync: a second would fetch
        // and draft the same changes again.
        if (await ImportInProgressAsync(source.Id, ct))
            return Result<ImportJobResponse>.Failure(
                "فيه استيراد من الفولدر ده لسه شغال — كمّله (وافق عليه) أو الغيه الأول", ResultCodes.Conflict);

        return await ImportInternalAsync(source, request, actor.UserId, autoApprove: false, ct);
    }

    // ================================================================== used by the sync worker too

    internal Task<DriveCheckResponse> CheckInternalAsync(DriveSource source, CancellationToken ct) =>
        CheckInternalAsync(source, currentRevisions: null, ct);

    /// <param name="currentRevisions">Filled with each file's revision as this scan saw it —
    /// what an import of the file now will be recorded at.</param>
    private async Task<DriveCheckResponse> CheckInternalAsync(
        DriveSource source, Dictionary<string, string>? currentRevisions, CancellationToken ct)
    {
        var scan = await DriveScanner.ScanAsync(_drive, source.FolderId, _settings.EffectiveMaxFiles, _settings.EffectiveMaxDepth, ct);
        var now = DateTime.UtcNow;

        var known = await _db.DriveSourceFiles.Where(f => f.DriveSourceId == source.Id).ToListAsync(ct);
        var byId = known.ToDictionary(f => f.DriveFileId, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<DriveCheckFile>();
        int created = 0, changed = 0, unchanged = 0, unsupported = 0;

        foreach (var entry in scan.Files)
        {
            seen.Add(entry.DriveFileId);

            if (currentRevisions is not null)
                currentRevisions[entry.DriveFileId] = Clip(entry.Revision, 128);
            var placement = ImportPathParser.Parse(entry.RelativePath);
            var problem = entry.Problem ?? StructureProblem(entry.RelativePath, placement);

            string change;

            if (!entry.Importable)
            {
                change = "Unsupported";
                unsupported++;
            }
            else if (!byId.TryGetValue(entry.DriveFileId, out var row) || row.ImportedAt is null)
            {
                change = "New";
                created++;
            }
            else if (row.Revision != entry.Revision)
            {
                change = "Changed";
                changed++;
            }
            else
            {
                change = "Unchanged";
                unchanged++;
            }

            if (entry.Importable)
                Remember(source.Id, entry, byId, now);

            files.Add(new DriveCheckFile(entry.DriveFileId, entry.RelativePath, change, entry.Kind, entry.Size,
                placement.SubjectTitle, placement.SourceType, placement.ReferenceTitle, problem));
        }

        // Gone from the folder: noted, never acted on — nothing we imported is deleted for it.
        // A scan cut short at the file cap did not list everything, so "not seen" does not
        // mean "removed" — and nothing is marked removed on its word.
        var removed = 0;

        foreach (var row in known.Where(r => !scan.Truncated && !seen.Contains(r.DriveFileId) && r.RemovedAt is null))
        {
            row.RemovedAt = now;
            removed++;
            files.Add(new DriveCheckFile(row.DriveFileId, row.RelativePath, "Removed", "", row.SizeBytes, null, null, null,
                "اتشال من الفولدر — المحتوى اللي اتعمل منه زي ما هو"));
        }

        if (!scan.Truncated)
            foreach (var row in known.Where(r => seen.Contains(r.DriveFileId)))
                row.RemovedAt = null;

        source.LastCheckedAt = now;
        source.PendingChanges = created + changed;

        // A folder stopped for its admin's lost rights keeps saying why until it is taken
        // over (PATCH): a successful check by hand does not restore those rights.
        if (source.Status != DriveSourceStatuses.Error)
            source.LastError = null;
        source.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);

        return new DriveCheckResponse(source.Id, source.FolderName, created, changed, unchanged, removed, unsupported,
            scan.Truncated, scan.Warnings.ToList(), files);
    }

    internal async Task<Result<ImportJobResponse>> ImportInternalAsync(
        DriveSource source, DriveImportRequest request, Guid userId, bool autoApprove, CancellationToken ct)
    {
        // An Archived university is closed to new content — Drive imports included, as uploads.
        if (await UniversityArchivedAsync(source.UniversityId, ct))
            return Result<ImportJobResponse>.Failure("الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول", ResultCodes.Conflict);

        var revisions = new Dictionary<string, string>(StringComparer.Ordinal);
        var check = await CheckInternalAsync(source, revisions, ct);

        var candidates = check.Files
            .Where(f => f.Change == "New" || f.Change == "Changed" || (!request.OnlyChanges && f.Change == "Unchanged"))
            .ToList();

        if (candidates.Count == 0)
            return Result<ImportJobResponse>.Failure("مفيش ملفات جديدة أو متغيرة في الفولدر", ResultCodes.Conflict);

        var rows = await _db.DriveSourceFiles.AsNoTracking()
            .Where(f => f.DriveSourceId == source.Id)
            .ToDictionaryAsync(f => f.DriveFileId, StringComparer.Ordinal, ct);

        // One import holds what one upload may: Import:MaxFiles files and Import:MaxUploadMegabytes
        // in all. The rest stay New/Changed and come with the next import or sync — nothing is
        // dropped, and a huge folder cannot produce one unreviewable preview.
        var wanted = new List<DriveCheckFile>();
        long bytes = 0;

        foreach (var candidate in candidates.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            var size = rows[candidate.DriveFileId].SizeBytes ?? 0;

            if (wanted.Count >= _importSettings.EffectiveMaxFiles
                || (wanted.Count > 0 && bytes + size > _importSettings.MaxUploadBytes))
                break;

            wanted.Add(candidate);
            bytes += size;
        }

        if (wanted.Count < candidates.Count)
            _logger.LogInformation("Drive source {SourceId}: {Taken} of {Total} changed file(s) in this import; the rest wait for the next one.",
                source.Id, wanted.Count, candidates.Count);

        var defaults = new CreateImportRequest(true, source.UniversityId, source.FacultyId, source.StudyYearId,
            source.DepartmentId, source.TrackId, request.ChapterCount, request.LessonPages, request.ExtractImages,
            request.SubjectTitle, request.SourceType, GenerateQuestions: request.GenerateQuestions);

        var now = DateTime.UtcNow;
        var files = new List<ImportFile>();

        foreach (var wantedFile in wanted)
        {
            var row = rows[wantedFile.DriveFileId];
            var file = ImportService.PendingFile(wantedFile.RelativePath, defaults);

            file.DriveFileId = row.DriveFileId;
            // The revision this check saw — not the one recorded at the last import, or the
            // file would compare as changed forever. Should it change again before the fetch,
            // the next check sees a newer revision and imports it once more: safe side.
            file.DriveRevision = revisions.GetValueOrDefault(row.DriveFileId, row.Revision);
            file.DriveMimeType = row.MimeType;
            file.SizeBytes = row.SizeBytes ?? 0;
            file.ChangeKind = wantedFile.Change == "Changed" ? "Changed" : "New";
            file.PreviousImportFileId = wantedFile.Change == "Changed" ? row.LastImportFileId : null;

            files.Add(file);
        }

        var job = new ImportJob
        {
            Status = ImportJobStatuses.Fetching,
            SourceKind = ImportSourceKinds.Drive,
            OriginalName = Clip($"Drive: {source.FolderName}", 300),
            UniversityId = source.UniversityId,
            FacultyId = source.FacultyId,
            StudyYearId = source.StudyYearId,
            DepartmentId = source.DepartmentId,
            TrackId = source.TrackId,
            ChapterCount = request.ChapterCount is int c ? Math.Clamp(c, 1, 200) : null,
            LessonPages = Math.Clamp(request.LessonPages ?? 4, 1, 50),
            ExtractImages = request.ExtractImages,
            GenerateQuestions = request.GenerateQuestions,
            DriveSourceId = source.Id,
            UpdateMode = source.UpdateMode,
            AutoApprove = autoApprove,
            FetchTotalFiles = files.Count,
            FetchTotalBytes = files.All(f => f.SizeBytes > 0) ? files.Sum(f => f.SizeBytes) : null,
            TotalBytes = files.Sum(f => f.SizeBytes),
            FileCount = files.Count,
            // Automatic sync: the standing declaration made when it was switched on.
            RightsAcknowledgedAt = autoApprove ? source.StandingRightsAt ?? now : now,
            CreatedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now,
            Files = files
        };

        _db.ImportJobs.Add(job);
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("Drive import {ImportId} queued from source {SourceId}: {Files} file(s), automatic: {Auto}.",
            job.Id, source.Id, files.Count, autoApprove);

        // The same preview everyone else reads; it shows Fetching with progress until the files are in.
        return Result<ImportJobResponse>.Success((await _imports.GetAsync(job.Id, SystemActor(source), ct)).Value!);
    }

    // ================================================================== the periodic sync

    /// <summary>
    /// Checks every connected folder that is due (<c>GoogleDrive:SyncInterval</c> since its
    /// last check) and wants it: an Automatic folder with changes is imported and approved
    /// on its own; a Manual folder with the daily notification tells its admin. A folder
    /// whose last import is still in progress is left until it finishes. Returns how many
    /// folders were checked.
    /// </summary>
    public async Task<int> RunDueSyncsAsync(ILearnerNotifierForDrive notifier, CancellationToken ct)
    {
        if (NotConfigured() is not null)
            return 0;

        var due = DateTime.UtcNow - _settings.SyncInterval;

        var sources = await _db.DriveSources
            .Where(s => s.Status == DriveSourceStatuses.Active
                     && (s.SyncMode == DriveSyncModes.Automatic || s.DailyNotification)
                     && (s.LastCheckedAt == null || s.LastCheckedAt < due))
            .OrderBy(s => s.LastCheckedAt)
            .Take(20)
            .ToListAsync(ct);

        foreach (var source in sources)
        {
            try
            {
                // Scheduled work runs on the connecting admin's authority, read again now: an
                // admin who was removed or moved since must not keep importing into a university.
                if (!await _access.StillAdministersAsync(source.ConnectedByUserId, source.UniversityId, ct))
                {
                    _logger.LogWarning("Drive source {SourceId}: its connecting admin no longer administers it; scheduled sync stopped.", source.Id);

                    source.Status = DriveSourceStatuses.Error;
                    source.LastError = "اللي ربط الفولدر ده مبقاش أدمن عليه — المزامنة اتوقفت لحد ما أدمن تاني يحفظ إعداداته ويتولاه";
                    source.LastCheckedAt = DateTime.UtcNow;
                    source.UpdatedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync(ct);
                    continue;
                }

                var busy = await ImportInProgressAsync(source.Id, ct);

                var check = await CheckInternalAsync(source, ct);
                var pending = check.NewFiles + check.ChangedFiles;

                if (pending == 0 || busy)
                    continue;

                if (source.SyncMode == DriveSyncModes.Automatic && source.StandingRightsAt is not null)
                {
                    await ImportInternalAsync(source, new DriveImportRequest(AcknowledgeRights: true),
                        source.ConnectedByUserId, autoApprove: true, ct);
                }
                else if (source.DailyNotification
                         && (source.LastNotifiedAt is null || source.LastNotifiedAt < DateTime.UtcNow.AddHours(-20)))
                {
                    await notifier.NotifyAsync(source.ConnectedByUserId, source.Id, source.FolderName, pending, ct);
                    source.LastNotifiedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync(ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The scheduled check of Drive source {SourceId} failed.", source.Id);

                _db.ChangeTracker.Clear();
                await _db.DriveSources.Where(s => s.Id == source.Id)
                    .ExecuteUpdateAsync(x => x
                        .SetProperty(s => s.LastCheckedAt, DateTime.UtcNow)
                        .SetProperty(s => s.LastError, "تعذّر فحص الفولدر — اتأكد إنه لسه متشارك مع المنصة"), CancellationToken.None);
            }
        }

        return sources.Count;
    }

    // ================================================================== helpers

    /// <summary>An import of this folder that is not finished yet: fetching, queued, reading, or waiting for review.</summary>
    private Task<bool> ImportInProgressAsync(int sourceId, CancellationToken ct) =>
        _db.ImportJobs.AnyAsync(j => j.DriveSourceId == sourceId
            && (j.Status == ImportJobStatuses.Fetching || j.Status == ImportJobStatuses.Queued
                || j.Status == ImportJobStatuses.Processing || j.Status == ImportJobStatuses.ReadyForReview), ct);

    private Task<bool> UniversityArchivedAsync(int? universityId, CancellationToken ct) =>
        universityId is int id
            ? _db.Universities.AnyAsync(u => u.Id == id && u.Status == UniversityStatuses.Archived, ct)
            : Task.FromResult(false);

    /// <summary>Upserts what the folder holds. An imported file keeps the revision that was imported; the check compares against it.</summary>
    private void Remember(int sourceId, DriveScanEntry entry, Dictionary<string, DriveSourceFile> known, DateTime now)
    {
        if (!known.TryGetValue(entry.DriveFileId, out var row))
        {
            row = new DriveSourceFile { DriveSourceId = sourceId, DriveFileId = entry.DriveFileId };
            _db.DriveSourceFiles.Add(row);
            known[entry.DriveFileId] = row;
        }

        row.RelativePath = Clip(entry.RelativePath, 500);
        row.MimeType = Clip(entry.MimeType, 120);
        row.SizeBytes = entry.Size;
        row.SeenAt = now;

        if (row.ImportedAt is null)
            row.Revision = Clip(entry.Revision, 128);
    }

    /// <summary>The structure the import reads: a file needs at least Subject / Type / file to be placed without help.</summary>
    private static string? StructureProblem(string path, ImportPlacement placement)
    {
        if (placement.SourceType is null)
            return "مفيش فولدر نوع (Books / Slides / Sections) في المسار — هيتسجل كتاب ممكن تغيّره في المعاينة";

        if (placement.SubjectTitle is null)
            return "مفيش فولدر مادة قبل فولدر النوع — حدد المادة في المعاينة";

        return null;
    }

    private IQueryable<DriveSource> Scoped(AdminScope scope) =>
        _db.DriveSources.AsNoTracking().Where(s =>
            scope.IsPlatformAdmin || (s.UniversityId != null && scope.UniversityIds.Contains(s.UniversityId.Value)));

    private async Task<DriveSource?> FindAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);
        return scope.IsAdmin ? await Scoped(scope).FirstOrDefaultAsync(s => s.Id == id, ct) : null;
    }

    /// <summary>Reads its own imports as the Platform admin would — used for the sync worker's jobs, never for a request.</summary>
    private static ContentActor SystemActor(DriveSource source) => new(source.ConnectedByUserId, IsPlatformAdmin: true, IsUniversityAdmin: false);

    private async Task<DriveSourceResponse> DescribeAsync(int id, CancellationToken ct)
    {
        var s = await _db.DriveSources.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        var files = await _db.DriveSourceFiles.CountAsync(f => f.DriveSourceId == id && f.RemovedAt == null, ct);

        return new DriveSourceResponse(s.Id, s.FolderId, s.FolderName, s.OwnerEmail, s.UniversityId, s.FacultyId,
            s.StudyYearId, s.DepartmentId, s.TrackId, s.UpdateMode, s.SyncMode, s.DailyNotification, s.StandingRightsAt,
            s.Status, s.LastCheckedAt, s.LastSyncedAt, s.PendingChanges, s.LastError, files, s.CreatedAt);
    }

    private string? NotConfigured() =>
        !_settings.Enabled || !_drive.IsConfigured
            ? "الاستيراد من Google Drive مش متظبط على السيرفر (GoogleDrive:ServiceAccountKeyJson)"
            : null;

    private static string? Normalize(string? value, IReadOnlyList<string> all) =>
        all.FirstOrDefault(v => string.Equals(v, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private static Result<T> NotFound<T>() => Result<T>.Failure("الفولدر غير موجود", ResultCodes.NotFound);
}

/// <summary>How the periodic sync reaches the admin — the real-time notifier in the API, nothing in tests.</summary>
public interface ILearnerNotifierForDrive
{
    Task NotifyAsync(Guid userId, int sourceId, string folderName, int pendingChanges, CancellationToken ct);
}

/// <summary>The real-time notifier, through Shared's contract.</summary>
public sealed class DriveChangeNotifier : ILearnerNotifierForDrive
{
    private readonly Shared.Common.Realtime.ILearnerNotifier _notifier;

    public DriveChangeNotifier(Shared.Common.Realtime.ILearnerNotifier notifier) => _notifier = notifier;

    public Task NotifyAsync(Guid userId, int sourceId, string folderName, int pendingChanges, CancellationToken ct) =>
        _notifier.DriveChangesDetectedAsync(userId, sourceId, folderName, pendingChanges, ct);
}
