using Microsoft.EntityFrameworkCore;
using Shared.Common.Abstractions;
using Shared.Common.Results;
using Shared.Tutoring;
using TutoringBL.DTOs;
using TutoringDA.Context;
using TutoringDA.Entities;

namespace TutoringBL.Services.CircuitLab;

/// <summary>
/// The Platform admin's view of the circuit catalogue: list, read, add, edit, retire.
///
/// Every successful write invalidates <see cref="CircuitCatalogueCache"/> on this instance,
/// so the next hint and the next <c>GET /api/tutoring/circuit-errors</c> see it at once
/// (other instances within <c>Tutoring:CircuitCatalogueCacheSeconds</c>).
///
/// <b>Retire, don't delete.</b> A code that recorded faults reference is deactivated
/// instead of deleted: the attempts that hit it keep meaning what they meant, and the FK
/// from <c>CircuitAttemptErrors</c> would refuse the delete anyway. A code nothing
/// references — a typo caught early — is deleted outright.
/// </summary>
public sealed class CircuitCatalogueAdminService
{
    private const int MaxDescriptionLength = 500;
    private const int MaxLabelLength = 200;
    private const int MaxConceptLength = 100;

    private readonly TutoringDbContext _db;
    private readonly CircuitCatalogueCache _cache;
    private readonly IDateTimeProvider _clock;

    public CircuitCatalogueAdminService(TutoringDbContext db, CircuitCatalogueCache cache, IDateTimeProvider clock)
    {
        _db = db;
        _cache = cache;
        _clock = clock;
    }

    public async Task<Result<CircuitCatalogueAdminDto>> ListAsync(CancellationToken cancellationToken)
    {
        var rows = await _db.CircuitErrorTypes.AsNoTracking().OrderBy(t => t.Code).ToListAsync(cancellationToken);
        var usage = await UsageAsync(null, cancellationToken);
        var live = await _cache.GetAsync(cancellationToken);

        return Result<CircuitCatalogueAdminDto>.Success(new CircuitCatalogueAdminDto
        {
            Version = live.Version,
            Items = rows.Select(r => ToDto(r, usage.GetValueOrDefault(r.Code))).ToList()
        });
    }

    public async Task<Result<CircuitErrorTypeAdminDto>> GetAsync(string code, CancellationToken cancellationToken)
    {
        var row = await FindAsync(code, tracked: false, cancellationToken);

        if (row is null)
            return NotFound<CircuitErrorTypeAdminDto>(code);

        var usage = await UsageAsync(row.Code, cancellationToken);
        return Result<CircuitErrorTypeAdminDto>.Success(ToDto(row, usage.GetValueOrDefault(row.Code)));
    }

    public async Task<Result<CircuitErrorTypeAdminDto>> CreateAsync(CircuitErrorTypeWriteDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var code = ValidCode(request.Code, out var codeError);

        if (code is null)
            return Result<CircuitErrorTypeAdminDto>.Failure(codeError!);

        var fields = Validate(request);

        if (!fields.IsSuccess)
            return Result<CircuitErrorTypeAdminDto>.Failure(fields.Error!);

        if (await _db.CircuitErrorTypes.AnyAsync(t => t.Code == code, cancellationToken))
            return Result<CircuitErrorTypeAdminDto>.Failure(
                $"كود الخطأ {code} موجود بالفعل (لو متقفل، فعّله بالتعديل)", ResultCodes.Conflict);

        var now = _clock.UtcNow;
        var row = new CircuitErrorType { Code = code, CreatedAt = now, UpdatedAt = now };
        Apply(row, fields.Value!, request.IsActive ?? true);

        _db.CircuitErrorTypes.Add(row);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two admins adding the same code at once: the primary key decided.
            _db.ChangeTracker.Clear();
            return Result<CircuitErrorTypeAdminDto>.Failure($"كود الخطأ {code} موجود بالفعل", ResultCodes.Conflict);
        }

        _cache.Invalidate();
        return Result<CircuitErrorTypeAdminDto>.Success(ToDto(row, 0));
    }

    public async Task<Result<CircuitErrorTypeAdminDto>> UpdateAsync(
        string code, CircuitErrorTypeWriteDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var row = await FindAsync(code, tracked: true, cancellationToken);

        if (row is null)
            return NotFound<CircuitErrorTypeAdminDto>(code);

        var fields = Validate(request);

        if (!fields.IsSuccess)
            return Result<CircuitErrorTypeAdminDto>.Failure(fields.Error!);

        Apply(row, fields.Value!, request.IsActive ?? row.IsActive);
        row.UpdatedAt = _clock.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);
        _cache.Invalidate();

        var usage = await UsageAsync(row.Code, cancellationToken);
        return Result<CircuitErrorTypeAdminDto>.Success(ToDto(row, usage.GetValueOrDefault(row.Code)));
    }

    public async Task<Result<CircuitErrorTypeDeleteResultDto>> DeleteAsync(string code, CancellationToken cancellationToken)
    {
        var row = await FindAsync(code, tracked: true, cancellationToken);

        if (row is null)
            return NotFound<CircuitErrorTypeDeleteResultDto>(code);

        var referenced = await _db.CircuitAttemptErrors.AnyAsync(e => e.Code == row.Code, cancellationToken);

        if (referenced)
        {
            row.IsActive = false;
            row.UpdatedAt = _clock.UtcNow;
        }
        else
        {
            _db.CircuitErrorTypes.Remove(row);
        }

        await _db.SaveChangesAsync(cancellationToken);
        _cache.Invalidate();

        return Result<CircuitErrorTypeDeleteResultDto>.Success(new CircuitErrorTypeDeleteResultDto
        {
            Code = row.Code,
            Deleted = !referenced,
            Deactivated = referenced
        });
    }

    // ---------------------------------------------------------------- helpers

    private async Task<CircuitErrorType?> FindAsync(string? code, bool tracked, CancellationToken cancellationToken)
    {
        if (CircuitErrorCatalogue.Normalize(code) is not { } normalized)
            return null;

        var query = tracked ? _db.CircuitErrorTypes : _db.CircuitErrorTypes.AsNoTracking();
        return await query.SingleOrDefaultAsync(t => t.Code == normalized, cancellationToken);
    }

    /// <summary>Recorded faults per code — one code, or all of them.</summary>
    private async Task<Dictionary<string, int>> UsageAsync(string? code, CancellationToken cancellationToken)
    {
        var query = _db.CircuitAttemptErrors.AsNoTracking();

        if (code is not null)
            query = query.Where(e => e.Code == code);

        return await query
            .GroupBy(e => e.Code)
            .Select(g => new { Code = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Code, x => x.Count, StringComparer.OrdinalIgnoreCase, cancellationToken);
    }

    /// <summary>
    /// The code as it will be stored. It must ALREADY be in canonical form (after trimming and
    /// lower-casing): silently turning "LED too bright!" into "led_too_bright" would store a
    /// code the admin never typed and the simulator may never send.
    /// </summary>
    private static string? ValidCode(string? code, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(code))
        {
            error = "كود الخطأ مطلوب";
            return null;
        }

        var candidate = code.Trim().ToLowerInvariant();

        if (candidate.Length > CircuitErrorCatalogue.MaxCodeLength
            || CircuitErrorCatalogue.Normalize(candidate) != candidate)
        {
            error = $"كود الخطأ لازم يكون حروف إنجليزي صغيرة وأرقام و _ بس، ولا يبدأ أو ينتهي بـ _، ولا يتجاوز {CircuitErrorCatalogue.MaxCodeLength} حرف";
            return null;
        }

        return candidate;
    }

    private static Result<ValidFields> Validate(CircuitErrorTypeWriteDto request)
    {
        var description = Text(request.ModelDescription, MaxDescriptionLength, "وصف الخطأ للنموذج", out var error);
        if (error is not null) return Result<ValidFields>.Failure(error);

        var labelAr = Text(request.LabelAr, MaxLabelLength, "الوصف بالعربي", out error);
        if (error is not null) return Result<ValidFields>.Failure(error);

        var labelEn = Text(request.LabelEn, MaxLabelLength, "الوصف بالإنجليزي", out error);
        if (error is not null) return Result<ValidFields>.Failure(error);

        var concept = Text(request.Concept, MaxConceptLength, "المفهوم", out error);
        if (error is not null) return Result<ValidFields>.Failure(error);

        var severity = CircuitErrorSeverities.Normalize(request.Severity);

        if (severity is null)
            return Result<ValidFields>.Failure("درجة الخطورة لازم تكون Low أو Medium أو High");

        return Result<ValidFields>.Success(new ValidFields(description!, labelAr!, labelEn!, concept!, severity));
    }

    private static string? Text(string? value, int maxLength, string label, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"{label} مطلوب";
            return null;
        }

        var trimmed = value.Trim();

        if (trimmed.Length > maxLength)
        {
            error = $"{label} لا يتجاوز {maxLength} حرف";
            return null;
        }

        return trimmed;
    }

    private static void Apply(CircuitErrorType row, ValidFields fields, bool isActive)
    {
        row.ModelDescription = fields.ModelDescription;
        row.LabelAr = fields.LabelAr;
        row.LabelEn = fields.LabelEn;
        row.Concept = fields.Concept;
        row.Severity = fields.Severity;
        row.IsActive = isActive;
    }

    private static Result<T> NotFound<T>(string? code) =>
        Result<T>.Failure($"كود الخطأ {CircuitErrorCatalogue.Normalize(code) ?? code} غير موجود", ResultCodes.NotFound);

    private static CircuitErrorTypeAdminDto ToDto(CircuitErrorType row, int occurrences) => new()
    {
        Code = row.Code,
        ModelDescription = row.ModelDescription,
        LabelAr = row.LabelAr,
        LabelEn = row.LabelEn,
        Concept = row.Concept,
        Severity = row.Severity,
        IsActive = row.IsActive,
        Occurrences = occurrences,
        CreatedAt = row.CreatedAt,
        UpdatedAt = row.UpdatedAt
    };

    private sealed record ValidFields(string ModelDescription, string LabelAr, string LabelEn, string Concept, string Severity);
}
