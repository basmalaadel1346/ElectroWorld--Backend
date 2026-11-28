namespace UsersBL.DTOs;

/// <summary>
/// POST /api/users/me/ai-keys — add a learner's own AI key (Pro mode).
/// </summary>
/// <param name="Provider">Claude | OpenAI | Gemini.</param>
/// <param name="ApiKey">The key. Stored encrypted; never returned.</param>
/// <param name="Model">Optional model id; blank = the configured default (required for OpenAI when no default is configured).</param>
/// <param name="Tasks">What this key answers: hints | essay_grading | tutor. A task already mapped to another key moves to this one.</param>
public sealed record CreateUserAiKeyRequest(string Provider, string ApiKey, string? Model, List<string> Tasks);

/// <summary>PATCH /api/users/me/ai-keys/{id}. Every field optional.</summary>
/// <param name="ApiKey">A replacement key (rotation).</param>
/// <param name="Model">A new model; an empty string clears it back to the default.</param>
/// <param name="Tasks">The full set of tasks for this key.</param>
/// <param name="IsActive">False pauses the key without deleting it.</param>
public sealed record UpdateUserAiKeyRequest(string? ApiKey = null, string? Model = null, List<string>? Tasks = null, bool? IsActive = null);

/// <summary>A key as the profile screen shows it — never the key itself.</summary>
public sealed record UserAiKeyResponse(
    long Id,
    string Provider,
    string KeyHint,
    string? Model,
    List<string> Tasks,
    bool IsActive,
    DateTime CreatedAt,
    DateTime? LastUsedAt,
    DateTime? LastErrorAt,
    string? LastError);

/// <summary>GET /api/users/me/ai-keys/options — what the Pro-mode screen can offer this learner.</summary>
/// <param name="Allowed">False for accounts that may not use their own keys (Child accounts by default).</param>
public sealed record UserAiKeyOptionsResponse(
    bool Allowed,
    List<string> Providers,
    List<string> Tasks,
    Dictionary<string, string?> DefaultModels,
    int MaxKeys);
