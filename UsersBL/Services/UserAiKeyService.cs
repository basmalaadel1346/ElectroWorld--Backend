using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Common.Abstractions;
using Shared.Common.Results;
using Shared.Content;
using Shared.Users;
using UsersBL.DTOs;
using UsersDA.Context;
using UsersDA.Entities;

namespace UsersBL.Services;

/// <summary>
/// Learners' own AI keys ("Pro mode"): a technical learner adds a Claude, OpenAI or
/// Gemini key and maps it to tasks (hints, essay grading, tutor); those tasks then try
/// their key first — at their own expense — and fall back to the platform route.
///
/// The key is encrypted with ASP.NET Data Protection before it is stored; nothing but
/// <see cref="GetForTaskAsync"/> (called by the AI routing at the moment of a call)
/// ever decrypts it, and no endpoint ever returns it. Rotating the Data Protection key
/// ring keeps old payloads readable; LOSING the key ring makes every stored key
/// unreadable, which is reported as "no key" (the platform route answers) rather than an
/// error, and the learner re-enters it.
/// </summary>
public sealed class UserAiKeyService : IUserAiKeyStore
{
    /// <summary>Keys one learner may hold.</summary>
    public const int MaxKeysPerUser = 5;

    private static readonly Regex ModelPattern = new(@"^[A-Za-z0-9._:/\-]{1,100}$", RegexOptions.Compiled);

    private readonly UsersDbContext _db;
    private readonly IDataProtector _protector;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<UserAiKeyService> _logger;

    public UserAiKeyService(
        UsersDbContext db,
        IDataProtectionProvider protection,
        IDateTimeProvider clock,
        ILogger<UserAiKeyService> logger)
    {
        _db = db;
        // A purpose string of its own: these payloads cannot be decrypted by, or confused
        // with, anything else the application protects.
        _protector = protection.CreateProtector("Volt.UserAiKeys.v1");
        _clock = clock;
        _logger = logger;
    }

    // ================================================================== Pro-mode screen

    /// <summary>Whether this account may use its own keys: university students, and children only when the platform allows it.</summary>
    public async Task<bool> IsAllowedAsync(Guid userId, bool allowChildAccounts, CancellationToken ct)
    {
        var user = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Role, u.AccountType })
            .FirstOrDefaultAsync(ct);

        if (user is null || user.Role != AppRoles.Child)
            return false;

        return user.AccountType == LearnerTypeNames.UniversityStudent
               || (allowChildAccounts && user.AccountType == LearnerTypeNames.Child);
    }

    public async Task<List<UserAiKeyResponse>> ListAsync(Guid userId, CancellationToken ct)
    {
        var keys = await _db.UserAiKeys.AsNoTracking()
            .Include(k => k.Routes)
            .Where(k => k.UserId == userId)
            .OrderBy(k => k.CreatedAt)
            .ToListAsync(ct);

        return keys.Select(ToResponse).ToList();
    }

    /// <summary>
    /// Everything about a new key that can be checked here — who may add one, the provider,
    /// the key's shape, the model, the tasks, the per-learner limit. Run BEFORE the key is
    /// sent to the provider: a request that would be refused anyway costs no outside call.
    /// </summary>
    public async Task<Result> CheckCanAddAsync(
        Guid userId, CreateUserAiKeyRequest request, bool allowChildAccounts, CancellationToken ct)
    {
        if (!await IsAllowedAsync(userId, allowChildAccounts, ct))
            return Result.Failure("مفاتيح الـ AI الخاصة متاحة لحسابات الطلاب الجامعيين بس", ResultCodes.Forbidden);

        if (UserAiKeyProviders.Normalize(request.Provider) is null)
            return Result.Failure($"المزوّد لازم يكون واحد من: {string.Join(", ", UserAiKeyProviders.All)}");

        if (ValidateKey(request.ApiKey) is { } keyError)
            return Result.Failure(keyError);

        if (ValidateModel(request.Model) is { } modelError)
            return Result.Failure(modelError);

        if (NormalizeTasks(request.Tasks) is null)
            return Result.Failure($"اختار مهمة واحدة على الأقل من: {string.Join(", ", UserAiTasks.All)}");

        if (await _db.UserAiKeys.CountAsync(k => k.UserId == userId, ct) >= MaxKeysPerUser)
            return Result.Failure($"أقصى عدد مفاتيح {MaxKeysPerUser}", ResultCodes.Conflict);

        return Result.Success();
    }

    /// <summary>
    /// Everything about a change that can be checked here, before a new key is sent to the
    /// provider and before anything is saved: a refused change must leave the key as it was.
    /// </summary>
    public async Task<Result> CheckCanUpdateAsync(Guid userId, long keyId, UpdateUserAiKeyRequest request, CancellationToken ct)
    {
        if (!await _db.UserAiKeys.AnyAsync(k => k.Id == keyId && k.UserId == userId, ct))
            return Result.Failure("المفتاح غير موجود", ResultCodes.NotFound);

        if (request.ApiKey is not null && ValidateKey(request.ApiKey) is { } keyError)
            return Result.Failure(keyError);

        if (request.Model is { Length: > 0 } && ValidateModel(request.Model) is { } modelError)
            return Result.Failure(modelError);

        if (request.Tasks is not null && NormalizeTasks(request.Tasks) is null)
            return Result.Failure($"اختار مهمة واحدة على الأقل من: {string.Join(", ", UserAiTasks.All)}");

        return Result.Success();
    }

    public async Task<Result<UserAiKeyResponse>> AddAsync(
        Guid userId, CreateUserAiKeyRequest request, bool allowChildAccounts, CancellationToken ct)
    {
        if (!await IsAllowedAsync(userId, allowChildAccounts, ct))
            return Result<UserAiKeyResponse>.Failure("مفاتيح الـ AI الخاصة متاحة لحسابات الطلاب الجامعيين بس", ResultCodes.Forbidden);

        var provider = UserAiKeyProviders.Normalize(request.Provider);
        if (provider is null)
            return Result<UserAiKeyResponse>.Failure($"المزوّد لازم يكون واحد من: {string.Join(", ", UserAiKeyProviders.All)}");

        if (ValidateKey(request.ApiKey) is { } keyError)
            return Result<UserAiKeyResponse>.Failure(keyError);

        if (ValidateModel(request.Model) is { } modelError)
            return Result<UserAiKeyResponse>.Failure(modelError);

        var tasks = NormalizeTasks(request.Tasks);
        if (tasks is null)
            return Result<UserAiKeyResponse>.Failure($"اختار مهمة واحدة على الأقل من: {string.Join(", ", UserAiTasks.All)}");

        if (await _db.UserAiKeys.CountAsync(k => k.UserId == userId, ct) >= MaxKeysPerUser)
            return Result<UserAiKeyResponse>.Failure($"أقصى عدد مفاتيح {MaxKeysPerUser}", ResultCodes.Conflict);

        var now = _clock.UtcNow;
        var apiKey = request.ApiKey.Trim();

        var key = new UserAiKey
        {
            UserId = userId,
            Provider = provider,
            EncryptedKey = _protector.Protect(apiKey),
            KeyHint = Hint(apiKey),
            Model = Clean(request.Model),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.UserAiKeys.Add(key);
        await _db.SaveChangesAsync(ct);

        await AssignTasksAsync(userId, key.Id, tasks, ct);

        _logger.LogInformation("Learner {UserId} added a {Provider} AI key for {Tasks}.", userId, provider, string.Join(",", tasks));
        return Result<UserAiKeyResponse>.Success(await DescribeAsync(key.Id, ct));
    }

    public async Task<Result<UserAiKeyResponse>> UpdateAsync(
        Guid userId, long keyId, UpdateUserAiKeyRequest request, CancellationToken ct)
    {
        // All or nothing: every check first, so a bad task list cannot leave a new key or
        // model saved behind a 400.
        if (await CheckCanUpdateAsync(userId, keyId, request, ct) is { IsSuccess: false } refused)
            return Result<UserAiKeyResponse>.Failure(refused.Error!, refused.Code);

        var key = await _db.UserAiKeys.FirstAsync(k => k.Id == keyId && k.UserId == userId, ct);
        var tasks = request.Tasks is null ? null : NormalizeTasks(request.Tasks);

        if (request.ApiKey is not null)
        {
            key.EncryptedKey = _protector.Protect(request.ApiKey.Trim());
            key.KeyHint = Hint(request.ApiKey.Trim());
            key.LastError = null;
            key.LastErrorAt = null;
        }

        if (request.Model is not null)
            key.Model = Clean(request.Model);

        if (request.IsActive is bool active)
            key.IsActive = active;

        key.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);

        if (tasks is not null)
            await AssignTasksAsync(userId, key.Id, tasks, ct);

        return Result<UserAiKeyResponse>.Success(await DescribeAsync(key.Id, ct));
    }

    public async Task<Result> DeleteAsync(Guid userId, long keyId, CancellationToken ct)
    {
        // The task routes go with it (ON DELETE CASCADE): those tasks fall back to the platform.
        var deleted = await _db.UserAiKeys.Where(k => k.Id == keyId && k.UserId == userId).ExecuteDeleteAsync(ct);

        return deleted == 0
            ? Result.Failure("المفتاح غير موجود", ResultCodes.NotFound)
            : Result.Success();
    }

    /// <summary>The key in clear, for the one endpoint that tests it before or after saving. Null when not found or unreadable.</summary>
    public async Task<(string Provider, string ApiKey, string? Model)?> RevealForTestAsync(Guid userId, long keyId, CancellationToken ct)
    {
        var key = await _db.UserAiKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == keyId && k.UserId == userId, ct);

        if (key is null || Unprotect(key) is not { } clear)
            return null;

        return (key.Provider, clear, key.Model);
    }

    // ================================================================== IUserAiKeyStore

    public async Task<UserAiKeyForTask?> GetForTaskAsync(Guid userId, string task, CancellationToken cancellationToken = default)
    {
        var normalized = UserAiTasks.Normalize(task);
        if (normalized is null)
            return null;

        var key = await _db.UserAiTaskRoutes.AsNoTracking()
            .Where(r => r.UserId == userId && r.Task == normalized && r.Key.IsActive)
            .Select(r => r.Key)
            .FirstOrDefaultAsync(cancellationToken);

        if (key is null || Unprotect(key) is not { } clear)
            return null;

        return new UserAiKeyForTask(key.Id, key.Provider, clear, key.Model);
    }

    public async Task RecordOutcomeAsync(long keyId, bool succeeded, string? error, CancellationToken cancellationToken = default)
    {
        try
        {
            var now = _clock.UtcNow;

            if (succeeded)
                await _db.UserAiKeys.Where(k => k.Id == keyId)
                    .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now), cancellationToken);
            else
                await _db.UserAiKeys.Where(k => k.Id == keyId)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(k => k.LastErrorAt, now)
                        .SetProperty(k => k.LastError, error == null ? "failed" : error.Length > 40 ? error.Substring(0, 40) : error),
                        cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The contract: never throws. A bookkeeping failure must not cost an answer.
            _logger.LogWarning(ex, "Could not record the outcome of AI key {KeyId}.", keyId);
        }
    }

    // ================================================================== helpers

    private string? Unprotect(UserAiKey key)
    {
        try
        {
            return _protector.Unprotect(key.EncryptedKey);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            // The key ring that encrypted it is gone (a new server without the persisted
            // keys, or a cleared App_Data). Treated as "no key": the platform route answers.
            _logger.LogWarning(ex, "AI key {KeyId} can no longer be decrypted; the learner must enter it again.", key.Id);
            return null;
        }
    }

    private async Task AssignTasksAsync(Guid userId, long keyId, IReadOnlyCollection<string> tasks, CancellationToken ct)
    {
        // One key per task: a task this key takes over is taken from whichever key had it.
        await _db.UserAiTaskRoutes
            .Where(r => r.UserId == userId && (tasks.Contains(r.Task) || r.KeyId == keyId))
            .ExecuteDeleteAsync(ct);

        foreach (var task in tasks)
            _db.UserAiTaskRoutes.Add(new UserAiTaskRoute { UserId = userId, Task = task, KeyId = keyId });

        await _db.SaveChangesAsync(ct);
    }

    private async Task<UserAiKeyResponse> DescribeAsync(long keyId, CancellationToken ct)
    {
        var key = await _db.UserAiKeys.AsNoTracking().Include(k => k.Routes).FirstAsync(k => k.Id == keyId, ct);
        return ToResponse(key);
    }

    private static UserAiKeyResponse ToResponse(UserAiKey key) => new(
        key.Id, key.Provider, key.KeyHint, key.Model,
        key.Routes.Select(r => r.Task).OrderBy(t => t).ToList(),
        key.IsActive, key.CreatedAt, key.LastUsedAt, key.LastErrorAt, key.LastError);

    private static List<string>? NormalizeTasks(IEnumerable<string>? tasks)
    {
        var normalized = (tasks ?? []).Select(UserAiTasks.Normalize).ToList();

        if (normalized.Count == 0 || normalized.Any(t => t is null))
            return null;

        return normalized.Distinct().Select(t => t!).ToList();
    }

    private static string? ValidateKey(string? apiKey)
    {
        var key = apiKey?.Trim();

        if (string.IsNullOrEmpty(key) || key.Length < 20 || key.Length > 400)
            return "المفتاح لازم يكون من 20 لـ 400 حرف";

        if (key.Any(char.IsWhiteSpace))
            return "المفتاح مينفعش يكون فيه مسافات";

        return null;
    }

    private static string? ValidateModel(string? model) =>
        string.IsNullOrWhiteSpace(model) || ModelPattern.IsMatch(model.Trim())
            ? null
            : "اسم الموديل فيه حروف غير مسموحة";

    private static string Hint(string apiKey) => "…" + apiKey[^4..];

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
