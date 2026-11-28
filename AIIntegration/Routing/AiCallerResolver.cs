using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Ai;
using Shared.Tutoring.Contracts;
using Shared.Users;

namespace AIIntegration.Routing;

/// <summary>
/// Who a call is for, as the routing needs it: the audience (from the learner's ACCOUNT
/// TYPE, which is authoritative — a university student is routed as one whatever track
/// they happen to be in) and their own key for the task, if they set one up.
///
/// Scoped, with a small cache, because one request can make several AI calls for the
/// same learner (hints, then essays) and each lookup is a database read.
/// </summary>
internal sealed class AiCallerResolver
{
    private readonly ILearnerAccount? _accounts;
    private readonly IUserAiKeyStore _keys;
    private readonly UserKeyAiSettings _settings;
    private readonly ILogger<AiCallerResolver> _logger;

    private readonly Dictionary<Guid, string?> _accountTypes = new();
    private readonly Dictionary<(Guid, string), UserAiKeyForTask?> _userKeys = new();

    public AiCallerResolver(
        IUserAiKeyStore keys,
        IOptions<AiSettings> options,
        ILogger<AiCallerResolver> logger,
        ILearnerAccount? accounts = null)
    {
        _accounts = accounts;
        _keys = keys;
        _settings = options.Value.UserKeys;
        _logger = logger;
    }

    /// <param name="requestAudience">The audience the request itself carries, used only when the caller is unknown.</param>
    /// <param name="userTask">One of <see cref="UserAiTasks"/>.</param>
    public async Task<AiCallerRoute> ResolveAsync(string? requestAudience, string userTask, CancellationToken cancellationToken)
    {
        var caller = AiCaller.Current;
        var audience = AiAudiences.Normalize(requestAudience);

        if (caller is null)
            return new AiCallerRoute(audience, null, null);

        var accountType = await AccountTypeAsync(caller.UserId, cancellationToken);

        if (accountType is not null)
            audience = AiAudiences.FromLearnerType(accountType);

        var mayUseOwnKey = _settings.Enabled
                           && (audience == AiAudiences.UniversityStudent || _settings.AllowChildAccounts);

        var key = mayUseOwnKey ? await UserKeyAsync(caller.UserId, userTask, cancellationToken) : null;

        return new AiCallerRoute(audience, caller.UserId, key);
    }

    private async Task<string?> AccountTypeAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_accounts is null)
            return null;

        if (_accountTypes.TryGetValue(userId, out var cached))
            return cached;

        string? type;

        try
        {
            type = await _accounts.GetAccountTypeAsync(userId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unknown is safe: the request's own audience decides, and a university
            // request already says "university_student".
            _logger.LogWarning(ex, "Could not read the account type for AI routing; using the request's audience.");
            type = null;
        }

        return _accountTypes[userId] = type;
    }

    private async Task<UserAiKeyForTask?> UserKeyAsync(Guid userId, string task, CancellationToken cancellationToken)
    {
        if (_userKeys.TryGetValue((userId, task), out var cached))
            return cached;

        UserAiKeyForTask? key;

        try
        {
            key = await _keys.GetForTaskAsync(userId, task, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A key that cannot be read is a key that is not used; the platform route answers.
            _logger.LogWarning(ex, "Could not read a learner's own AI key; using the platform route.");
            key = null;
        }

        return _userKeys[(userId, task)] = key;
    }
}

/// <param name="Audience">One of <see cref="AiAudiences"/>.</param>
/// <param name="UserId">The learner, when known.</param>
/// <param name="UserKey">Their own key for this task (Pro mode), or null.</param>
internal sealed record AiCallerRoute(string Audience, Guid? UserId, UserAiKeyForTask? UserKey);
