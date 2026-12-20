namespace Shared.Content;

public interface ILevelUnlockGate
{
    Task<LevelGate> CheckAsync(
        LessonGateActor actor, int levelId, CancellationToken cancellationToken = default);

    Task<LevelGate> CheckSkipAsync(
        LessonGateActor actor, int levelId, CancellationToken cancellationToken = default);
}

public sealed record LevelGate(bool IsVisible, bool IsUnlocked, string Message)
{
    public static LevelGate Open { get; } = new(true, true, string.Empty);

    public static LevelGate Hidden { get; } = new(false, false, string.Empty);

    public static LevelGate Locked(string message) => new(true, false, message);
}
