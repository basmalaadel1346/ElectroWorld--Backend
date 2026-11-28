namespace Shared.Common.Ai;

/// <summary>
/// Who an AI call is being made for, carried with the async flow rather than through
/// every request object.
///
/// The AI routing needs the learner — their account type decides the route (a
/// university student never reaches the FastAPI service) and their own API key, if
/// they configured one, goes first — but the AI request contracts only carry a
/// pseudonym, on purpose. So the identity travels beside the request: the API sets it
/// for every authenticated HTTP request (<c>AiCallerMiddleware</c>), and background
/// work that calls the AI on a learner's behalf sets it around that work
/// (<see cref="Begin"/>). Nothing here is ever sent to a model.
/// </summary>
public static class AiCaller
{
    private static readonly AsyncLocal<AiCallerInfo?> CurrentCaller = new();

    /// <summary>The learner the current AI work is for, or null when unknown (then the request's own audience decides).</summary>
    public static AiCallerInfo? Current => CurrentCaller.Value;

    /// <summary>Sets the caller until the returned scope is disposed, restoring the previous one.</summary>
    public static IDisposable Begin(Guid userId)
    {
        var previous = CurrentCaller.Value;
        CurrentCaller.Value = new AiCallerInfo(userId);
        return new Restore(previous);
    }

    private sealed class Restore : IDisposable
    {
        private readonly AiCallerInfo? _previous;
        private bool _disposed;

        public Restore(AiCallerInfo? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            CurrentCaller.Value = _previous;
        }
    }
}

public sealed record AiCallerInfo(Guid UserId);

/// <summary>
/// Checks that a learner's own API key works, with one tiny call — implemented by the
/// AI integration, used by the Pro-mode settings screen before a key is saved.
/// </summary>
public interface IAiKeyVerifier
{
    Task<AiKeyCheck> VerifyAsync(string provider, string apiKey, string? model, CancellationToken cancellationToken = default);
}

/// <param name="Ok">The provider answered with this key and model.</param>
/// <param name="Model">The model that was checked (after defaults).</param>
/// <param name="Error">Why not, in words the learner can act on; null when Ok.</param>
/// <param name="Outcome">Why not, as a code (rejected | rate_limited | timeout | failed …) — what the key's LastError records.</param>
public sealed record AiKeyCheck(bool Ok, string? Model, string? Error, string? Outcome = null);
