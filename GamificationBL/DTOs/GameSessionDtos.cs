using Shared.Gamification;

namespace GamificationBL.DTOs;

/// <summary>POST /api/games/sessions — start a game.</summary>
public class StartGameSessionRequestDto
{
    /// <summary>
    /// One of: matching, memory, sort, find_mistake, component_catch, circuit_builder,
    /// drag_drop — the same list <c>GET /api/tutoring/game</c> recommends from. Required.
    /// </summary>
    public string GameType { get; set; } = null!;

    /// <summary>
    /// game | practice. Send what the recommendation said: <c>nextAction: "practice"</c>
    /// → practice, otherwise game. Defaults to game.
    /// </summary>
    public string? Mode { get; set; }

    /// <summary>The concept being drilled — the recommendation's <c>targetConcept</c>. Optional, max 100 characters.</summary>
    public string? Concept { get; set; }
}

/// <summary>POST /api/games/sessions/{id}/finish — report how it went.</summary>
public class FinishGameSessionRequestDto
{
    /// <summary>
    /// 0–100. Optional when <see cref="CorrectAnswers"/> and <see cref="TotalQuestions"/>
    /// are both sent — it is then computed from them.
    /// </summary>
    public int? ScorePercentage { get; set; }

    /// <summary>Optional; must not exceed <see cref="TotalQuestions"/>.</summary>
    public int? CorrectAnswers { get; set; }

    /// <summary>Optional, 1–500.</summary>
    public int? TotalQuestions { get; set; }
}

/// <summary>One game session.</summary>
public class GameSessionDto
{
    public long SessionId { get; set; }

    public string GameType { get; set; } = null!;

    /// <summary>game | practice.</summary>
    public string Mode { get; set; } = null!;

    public string? Concept { get; set; }

    /// <summary>InProgress | Finished | Abandoned.</summary>
    public string Status { get; set; } = null!;

    public DateTime StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    public int? ScorePercentage { get; set; }

    public int? CorrectAnswers { get; set; }

    public int? TotalQuestions { get; set; }

    /// <summary>Server-measured play time, in seconds.</summary>
    public int? DurationSeconds { get; set; }

    public int SparksEarned { get; set; }
}

/// <summary>A finished game and what it paid — the same <c>rewards</c> shape lessons and quizzes return.</summary>
public class GameSessionResultDto
{
    public GameSessionDto Session { get; set; } = null!;

    public RewardOutcome Rewards { get; set; } = RewardOutcome.None;

    /// <summary>
    /// Why this game earned nothing, when it did not: <c>DailyCapReached</c>,
    /// <c>TooShort</c>, or <c>AlreadyFinished</c> for a replayed finish. Absent when it paid.
    /// </summary>
    public string? NoRewardReason { get; set; }
}
