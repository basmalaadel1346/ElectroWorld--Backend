namespace Shared.Gamification;

public interface IXpBoostReader
{
    Task<byte> GetXpMultiplierForAttemptAsync(
        Guid userId, DateTime startedAt, DateTime submittedAt, CancellationToken cancellationToken = default);
}

public sealed class NoXpBoost : IXpBoostReader
{
    public static readonly NoXpBoost Instance = new();

    public Task<byte> GetXpMultiplierForAttemptAsync(
        Guid userId, DateTime startedAt, DateTime submittedAt, CancellationToken cancellationToken = default) =>
        Task.FromResult((byte)1);
}
