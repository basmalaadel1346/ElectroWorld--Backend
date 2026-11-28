using Shared.Tutoring.Contracts;

namespace TutoringBL.Services;

/// <summary>
/// The game the server picks on its own — when the AI is unreachable, unconfigured or
/// over quota (<c>RecommendationService.LocalGame</c>). Deliberately simple and
/// explainable, and pure, so the rule is pinned by tests rather than by hope.
///
/// It used to look only at the knowledge gap, so it could offer the very game the child
/// had just finished, and it ignored the lab. Now, in order:
///
/// 1. <b>A relevant lab error</b> (one that earned a lab mission, <c>CircuitLabContext.Target</c>)
///    asks for a circuit game: <c>circuit_builder</c>, then <c>find_mistake</c>, then
///    <c>drag_drop</c>. Building the circuit again is the practice that fixes a circuit fault.
/// 2. <b>A knowledge gap</b> asks for a drill: <c>find_mistake</c>, then <c>sort</c>, then
///    <c>matching</c>.
/// 3. Otherwise a keep-it-sharp game: <c>matching</c>, then <c>memory</c>, then
///    <c>component_catch</c>.
///
/// Within the chosen list, the first game that is NOT the one just played wins — the same
/// "don't offer the game they just played" rule the AI's game prompt has.
/// </summary>
public static class LocalGameRules
{
    public static readonly IReadOnlyList<string> ForLabError =
        [AiGameTypes.CircuitBuilder, AiGameTypes.FindMistake, AiGameTypes.DragDrop];

    public static readonly IReadOnlyList<string> ForGap =
        [AiGameTypes.FindMistake, AiGameTypes.Sort, AiGameTypes.Matching];

    public static readonly IReadOnlyList<string> ForPractice =
        [AiGameTypes.Matching, AiGameTypes.Memory, AiGameTypes.ComponentCatch];

    /// <param name="hasRelevantLabError">A lab error at or above the relevance threshold exists.</param>
    /// <param name="hasGap">The learner has a knowledge gap.</param>
    /// <param name="lastGameType">The game type of the most recent finished session, or null.</param>
    public static LocalGameChoice Choose(bool hasRelevantLabError, bool hasGap, string? lastGameType)
    {
        var (focus, preference) = hasRelevantLabError ? (LocalGameFocus.LabError, ForLabError)
            : hasGap ? (LocalGameFocus.Gap, ForGap)
            : (LocalGameFocus.Practice, ForPractice);

        var game = preference.FirstOrDefault(g => !string.Equals(g, lastGameType?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? preference[0];

        return new LocalGameChoice(game, focus);
    }
}

/// <summary>What drove the local choice — and so which concept and sentence go with it.</summary>
public enum LocalGameFocus
{
    LabError,
    Gap,
    Practice
}

public sealed record LocalGameChoice(string GameType, LocalGameFocus Focus);
