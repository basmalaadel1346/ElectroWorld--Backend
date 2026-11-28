using System.ComponentModel.DataAnnotations;

namespace GamificationDA.Entities;

/// <summary>
/// One game a learner played: started, then finished (or abandoned).
///
/// It exists for two readers. The AI recommendations read it as
/// <c>game_history</c> / <c>practice_history</c> — before it, "don't offer the game they
/// just played" was a rule in the prompt with nothing to apply it to. And the wallet
/// reads it: a finished game pays Sparks, which is why it lives in Gamification rather
/// than in a module of its own.
///
/// The score is the CLIENT'S report — the game runs on the device and the server cannot
/// replay it. So nothing of value hangs on the score: Sparks are paid for finishing,
/// under a daily cap and a minimum play time measured by the SERVER's own clock
/// (<see cref="StartedAt"/> to <see cref="FinishedAt"/>), never on a claimed number.
/// </summary>
public class GameSession
{
    public long Id { get; set; }

    /// <summary>Cross-module, no FK — the convention every user reference here follows.</summary>
    public Guid UserId { get; set; }

    /// <summary>One of the AI's game types: matching, memory, sort, find_mistake …</summary>
    public string GameType { get; set; } = null!;

    /// <summary>game | practice — whether it was offered as play or as practice.</summary>
    public string Mode { get; set; } = null!;

    /// <summary>The concept it drilled, as the recommendation named it. Optional, max 100.</summary>
    public string? Concept { get; set; }

    /// <summary>InProgress | Finished | Abandoned.</summary>
    public string Status { get; set; } = null!;

    public DateTime StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    /// <summary>0–100, as reported by the app. Set when Finished.</summary>
    public byte? ScorePercentage { get; set; }

    public short? CorrectAnswers { get; set; }

    public short? TotalQuestions { get; set; }

    /// <summary>Server-measured: FinishedAt − StartedAt, in seconds.</summary>
    public int? DurationSeconds { get; set; }

    /// <summary>What finishing it paid. 0 when it fell under the daily cap or the minimum play time.</summary>
    public int SparksEarned { get; set; }

    /// <summary>Makes "finish" happen once: a double-tapped Finish cannot pay twice.</summary>
    [Timestamp] public byte[] RowVersion { get; set; } = null!;
}
