using ContentBL.DTOs;
using ContentBL.Services;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Results;

namespace ContentBL.Import;

/// <summary>
/// Resumable uploads for very large imports (a scanned book, a whole course folder as a
/// ZIP). The multipart endpoint makes ASP.NET buffer the entire body to a temp file before
/// anything checks it; here the client instead:
///
/// 1. opens an upload with the file name and total size (refused at once if too large);
/// 2. sends it in chunks, each streamed straight to the private media root at its offset
///    — a dropped connection costs one chunk, and GET tells the client where to resume;
/// 3. completes it with the import's form fields, which hands the finished file to
///    <see cref="ImportService.CreateAsync"/> — so every existing check (type from content,
///    ZIP safety, limits, SHA-256, rights acknowledgement) runs exactly as for a normal
///    upload.
///
/// An upload belongs to the admin who opened it (anyone else gets 404) and is deleted if
/// not completed within <c>Import:UploadSessionHours</c>.
/// </summary>
public sealed class ImportUploadService
{
    private const string Folder = MediaStorage.OriginalsFolder + "/uploads";

    private readonly ContentDbContext _db;
    private readonly MediaStorage _storage;
    private readonly ImportService _imports;
    private readonly ImportSettings _settings;
    private readonly ILogger<ImportUploadService> _logger;

    public ImportUploadService(
        ContentDbContext db,
        MediaStorage storage,
        ImportService imports,
        IOptions<ImportSettings> settings,
        ILogger<ImportUploadService> logger)
    {
        _db = db;
        _storage = storage;
        _imports = imports;
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task<Result<ImportUploadResponse>> OpenAsync(OpenImportUploadRequest request, ContentActor actor, CancellationToken ct)
    {
        if (!actor.IsAdmin)
            return Result<ImportUploadResponse>.Failure("غير مسموح", ResultCodes.Forbidden);

        var name = UploadInspector.SafeRelativePath(request.FileName);
        if (name is null)
            return Result<ImportUploadResponse>.Failure("اسم الملف غير صالح");

        if (request.TotalBytes <= 0)
            return Result<ImportUploadResponse>.Failure("حجم الملف لازم يكون أكبر من صفر");

        // Refused before a single byte arrives — the point of declaring the size up front.
        if (request.TotalBytes > _settings.MaxUploadBytes)
            return Result<ImportUploadResponse>.Failure($"حجم الرفع أكبر من المسموح ({_settings.MaxUploadMegabytes} ميجا)");

        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var stored = $"{Folder}/{id:N}.part";

        _storage.EnsureFolder(Folder);

        _db.ImportUploads.Add(new ImportUpload
        {
            Id = id,
            CreatedByUserId = actor.UserId,
            FileName = Path.GetFileName(name),
            TotalBytes = request.TotalBytes,
            ReceivedBytes = 0,
            Status = ImportUploadStatuses.Open,
            StoredPath = stored,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now + _settings.UploadSessionLifetime
        });

        await _db.SaveChangesAsync(ct);
        return Result<ImportUploadResponse>.Success(await DescribeAsync(id, ct));
    }

    public async Task<Result<ImportUploadResponse>> GetAsync(Guid id, ContentActor actor, CancellationToken ct) =>
        await OwnedAsync(id, actor, ct) is null
            ? NotFound()
            : Result<ImportUploadResponse>.Success(await DescribeAsync(id, ct));

    /// <summary>
    /// Writes one chunk at <paramref name="offset"/>, which must be exactly the bytes
    /// received so far — the client resumes from GET's <c>receivedBytes</c>. A chunk at any
    /// other offset — including one sent twice, a retry after a lost response — is refused
    /// with 409 and the offset expected, so nothing is ever written twice or out of order.
    /// </summary>
    public async Task<Result<ImportUploadResponse>> WriteChunkAsync(
        Guid id, long offset, Stream body, long? declaredLength, ContentActor actor, CancellationToken ct)
    {
        var upload = await OwnedAsync(id, actor, ct);
        if (upload is null)
            return NotFound();

        if (upload.Status != ImportUploadStatuses.Open)
            return Result<ImportUploadResponse>.Failure("الرفع ده اتقفل", ResultCodes.Conflict);

        if (offset != upload.ReceivedBytes)
            return Result<ImportUploadResponse>.Failure(
                $"الجزء لازم يبدأ من {upload.ReceivedBytes} — كمّل من آخر جزء اتسجل", ResultCodes.Conflict);

        if (declaredLength is long length && (length <= 0 || length > _settings.UploadChunkBytes))
            return Result<ImportUploadResponse>.Failure($"حجم الجزء لازم يكون أقل من {_settings.UploadChunkMegabytes} ميجا");

        var path = _storage.Resolve(upload.StoredPath) ?? throw new InvalidOperationException("Invalid upload path.");
        var limit = Math.Min(_settings.UploadChunkBytes, upload.TotalBytes - offset);
        long written = 0;

        await using (var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            file.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[81920];
            int n;

            while ((n = await body.ReadAsync(buffer, ct)) > 0)
            {
                written += n;

                if (written > limit)
                    return Result<ImportUploadResponse>.Failure("الجزء أكبر من المسموح أو أكبر من باقي الملف");

                await file.WriteAsync(buffer.AsMemory(0, n), ct);
            }

            // A partly written longer file (an earlier attempt) must not leave bytes past the end.
            file.SetLength(offset + written);
        }

        if (written == 0)
            return Result<ImportUploadResponse>.Failure("الجزء فاضي");

        // Conditional on the offset this chunk was written at: of two concurrent chunks for
        // the same offset only one moves the counter.
        var moved = await _db.ImportUploads
            .Where(u => u.Id == id && u.ReceivedBytes == offset && u.Status == ImportUploadStatuses.Open)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.ReceivedBytes, offset + written)
                .SetProperty(u => u.UpdatedAt, DateTime.UtcNow), ct);

        if (moved == 0)
            return Result<ImportUploadResponse>.Failure("الجزء ده اتسجل قبل كده", ResultCodes.Conflict);

        return Result<ImportUploadResponse>.Success(await DescribeAsync(id, ct));
    }

    /// <summary>The finished file becomes an import, through exactly the checks a normal upload gets.</summary>
    public async Task<Result<ImportJobResponse>> CompleteAsync(
        Guid id, CreateImportRequest request, ContentActor actor, CancellationToken ct)
    {
        var upload = await OwnedAsync(id, actor, ct);
        if (upload is null)
            return Result<ImportJobResponse>.Failure("الرفع غير موجود", ResultCodes.NotFound);

        if (upload.Status != ImportUploadStatuses.Open)
            return Result<ImportJobResponse>.Failure("الرفع ده اتقفل", ResultCodes.Conflict);

        if (upload.ReceivedBytes != upload.TotalBytes)
            return Result<ImportJobResponse>.Failure(
                $"الملف لسه ما اكتملش ({upload.ReceivedBytes} من {upload.TotalBytes})", ResultCodes.Conflict);

        var path = _storage.Resolve(upload.StoredPath)!;

        // Claimed by closing it first, in one conditional update: of two "complete" calls
        // racing (a double tap, a retried request), one wins and the other gets 409 —
        // never two imports of the same file. Reopened if the import cannot be created,
        // so the admin can fix the request and complete again.
        var claimed = await _db.ImportUploads
            .Where(u => u.Id == id && u.Status == ImportUploadStatuses.Open && u.ReceivedBytes == u.TotalBytes)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.Status, ImportUploadStatuses.Complete)
                .SetProperty(u => u.UpdatedAt, DateTime.UtcNow), ct);

        if (claimed == 0)
            return Result<ImportJobResponse>.Failure("الرفع ده اتقفل", ResultCodes.Conflict);

        Result<ImportJobResponse> result;

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            result = await _imports.CreateAsync(request, [new UploadedFile(upload.FileName, stream, upload.TotalBytes)], actor, ct);
        }
        catch
        {
            await ReopenAsync(id);
            throw;
        }

        if (!result.IsSuccess)
        {
            await ReopenAsync(id);
            return result;
        }

        await _db.ImportUploads.Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.ImportJobId, result.Value!.Id)
                .SetProperty(u => u.UpdatedAt, DateTime.UtcNow), CancellationToken.None);

        // The import keeps its own copy of the original; the chunked file is done.
        TryDelete(path);
        return result;
    }

    private Task ReopenAsync(Guid id) =>
        _db.ImportUploads.Where(u => u.Id == id && u.ImportJobId == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.Status, ImportUploadStatuses.Open)
                .SetProperty(u => u.UpdatedAt, DateTime.UtcNow), CancellationToken.None);

    public async Task<Result> AbortAsync(Guid id, ContentActor actor, CancellationToken ct)
    {
        var upload = await OwnedAsync(id, actor, ct);
        if (upload is null)
            return Result.Failure("الرفع غير موجود", ResultCodes.NotFound);

        await _db.ImportUploads.Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, ImportUploadStatuses.Expired), ct);

        if (_storage.Resolve(upload.StoredPath) is { } path)
            TryDelete(path);

        return Result.Success();
    }

    /// <summary>Deletes unfinished uploads past their lifetime. Called by the import worker.</summary>
    public async Task<int> ExpireAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        var expired = await _db.ImportUploads
            .Where(u => u.Status == ImportUploadStatuses.Open && u.ExpiresAt < now)
            .Take(100)
            .ToListAsync(ct);

        foreach (var upload in expired)
        {
            upload.Status = ImportUploadStatuses.Expired;

            if (_storage.Resolve(upload.StoredPath) is { } path)
                TryDelete(path);
        }

        await _db.SaveChangesAsync(ct);
        return expired.Count;
    }

    private Task<ImportUpload?> OwnedAsync(Guid id, ContentActor actor, CancellationToken ct) =>
        actor.IsAdmin
            ? _db.ImportUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && u.CreatedByUserId == actor.UserId, ct)
            : Task.FromResult<ImportUpload?>(null);

    private async Task<ImportUploadResponse> DescribeAsync(Guid id, CancellationToken ct)
    {
        var u = await _db.ImportUploads.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        return new ImportUploadResponse(u.Id, u.FileName, u.TotalBytes, u.ReceivedBytes, _settings.UploadChunkBytes,
            u.Status, u.ExpiresAt, u.ImportJobId);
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
            _logger.LogWarning(ex, "Could not delete an upload file.");
        }
    }

    private static Result<ImportUploadResponse> NotFound() =>
        Result<ImportUploadResponse>.Failure("الرفع غير موجود", ResultCodes.NotFound);
}
