namespace Shared.Users;

/// <summary>
/// A learner's own AI keys (Pro mode), as the AI routing needs them: the key for a task,
/// decrypted, at the moment of the call. Implemented by the Users module, which owns the
/// encrypted table; nothing else ever sees a key in clear.
/// </summary>
public interface IUserAiKeyStore
{
    /// <summary>The active key this learner mapped to the task, or null.</summary>
    Task<UserAiKeyForTask?> GetForTaskAsync(Guid userId, string task, CancellationToken cancellationToken = default);

    /// <summary>
    /// Remembers how the key did — the profile shows "last used" and "last error" so the
    /// learner can see their key stopped working. Never throws.
    /// </summary>
    Task RecordOutcomeAsync(long keyId, bool succeeded, string? error, CancellationToken cancellationToken = default);
}

/// <param name="Provider">One of <see cref="UserAiKeyProviders"/>.</param>
/// <param name="Model">The learner's chosen model, or null for the configured default.</param>
public sealed record UserAiKeyForTask(long KeyId, string Provider, string ApiKey, string? Model);

/// <summary>The tasks a learner can route to their own key.</summary>
public static class UserAiTasks
{
    /// <summary>Hints for wrong answers, and the Hint button.</summary>
    public const string Hints = "hints";

    /// <summary>AI grading of essay answers.</summary>
    public const string EssayGrading = "essay_grading";

    /// <summary>The tutor, the guided dialogue, circuit hints, project help and game choice.</summary>
    public const string Tutor = "tutor";

    public static readonly IReadOnlyList<string> All = [Hints, EssayGrading, Tutor];

    public static string? Normalize(string? task) =>
        All.FirstOrDefault(t => string.Equals(t, task?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Providers a learner may bring a key for.</summary>
public static class UserAiKeyProviders
{
    public const string Claude = "Claude";
    public const string OpenAI = "OpenAI";
    public const string Gemini = "Gemini";

    public static readonly IReadOnlyList<string> All = [Claude, OpenAI, Gemini];

    public static string? Normalize(string? provider) =>
        All.FirstOrDefault(p => string.Equals(p, provider?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>No keys anywhere — used when the Users module is not registered (tests, tools).</summary>
public sealed class NullUserAiKeyStore : IUserAiKeyStore
{
    public static readonly NullUserAiKeyStore Instance = new();

    public Task<UserAiKeyForTask?> GetForTaskAsync(Guid userId, string task, CancellationToken cancellationToken = default) =>
        Task.FromResult<UserAiKeyForTask?>(null);

    public Task RecordOutcomeAsync(long keyId, bool succeeded, string? error, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
