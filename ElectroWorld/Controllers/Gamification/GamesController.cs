using ElectroWorld.Swagger;
using GamificationBL.DTOs;
using GamificationBL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;

namespace ElectroWorld.Controllers.Gamification;

/// <summary>
/// Games: tell the server when a game starts and how it ended.
///
/// Two things depend on it. The AI recommendations (<c>GET /api/tutoring/game</c> and
/// <c>/home</c>) read this history so they stop offering the game the child just
/// played, and know what was just practised. And a finished game pays Sparks — within
/// a daily cap and above a minimum play time, measured by the server's clock.
///
/// The flow: <c>GET /api/tutoring/game</c> recommends a game → <c>POST /api/games/sessions</c>
/// with its <c>gameType</c>, <c>targetConcept</c> and mode → the child plays →
/// <c>POST /api/games/sessions/{id}/finish</c> with the result.
/// </summary>
[ApiController]
[Route("api/games")]
[Authorize]
public class GamesController : ControllerBase
{
    private readonly IGameSessionService _games;

    public GamesController(IGameSessionService games) => _games = games;

    /// <summary>Start a game.</summary>
    /// <remarks>
    /// `gameType` must be one the recommendation endpoint uses: `matching`, `memory`,
    /// `sort`, `find_mistake`, `component_catch`, `circuit_builder`, `drag_drop`.
    ///
    /// Send `mode: "practice"` when the recommendation's `nextAction` was `practice`;
    /// otherwise leave it out (`game`).
    ///
    /// **One game at a time.** Starting a game abandons any session the child left open —
    /// an abandoned session can no longer be finished, so it can never pay.
    /// </remarks>
    [HttpPost("sessions")]
    [ProducesResponseType(typeof(GameSessionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(201, @"{
      ""sessionId"": 812,
      ""gameType"": ""find_mistake"",
      ""mode"": ""practice"",
      ""concept"": ""المقاومة"",
      ""status"": ""InProgress"",
      ""startedAt"": ""2026-10-05T09:12:03.000Z"",
      ""sparksEarned"": 0
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""نوع اللعبة غير معروف. الأنواع المتاحة: matching، memory، sort، find_mistake، component_catch، circuit_builder، drag_drop"",""data"":null,""code"":""Validation""}")]
    public async Task<ActionResult<GameSessionDto>> Start(
        [FromBody] StartGameSessionRequestDto request, CancellationToken ct)
    {
        var session = await _games.StartAsync(User.GetUserId(), request, ct);
        return StatusCode(StatusCodes.Status201Created, session);
    }

    /// <summary>Finish a game and report the result.</summary>
    /// <remarks>
    /// Send `scorePercentage` (0–100), or `correctAnswers` and `totalQuestions` and the
    /// percentage is computed. Play time is measured by the server, from start to this
    /// call.
    ///
    /// **Rewards.** A finished game pays Sparks (`Gamification:GameCompletedSparks`, 3 by
    /// default), returned in `rewards` — the same shape lessons and quizzes return. It
    /// pays nothing, with `noRewardReason` saying why, when:
    ///
    /// | `noRewardReason` | Why |
    /// |---|---|
    /// | `TooShort` | Finished sooner than `Gamification:MinGameSecondsForReward` (20 s) after it started. |
    /// | `DailyCapReached` | Already paid for `Gamification:MaxRewardedGamesPerDay` (10) games today. |
    /// | `AlreadyFinished` | This session was already finished — a replayed request. |
    ///
    /// The game is recorded either way: it still counts as history.
    ///
    /// **Safe to send twice**: a second finish returns the saved session and pays nothing.
    /// 404 when the session is not yours; 410 once it has been abandoned (another game
    /// was started) or has been open longer than `Gamification:GameSessionMaxMinutes`.
    /// </remarks>
    [HttpPost("sessions/{sessionId:long}/finish")]
    [ProducesResponseType(typeof(GameSessionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status410Gone)]
    [SwaggerExample(200, @"{
      ""session"": {
        ""sessionId"": 812,
        ""gameType"": ""find_mistake"",
        ""mode"": ""practice"",
        ""concept"": ""المقاومة"",
        ""status"": ""Finished"",
        ""startedAt"": ""2026-10-05T09:12:03.000Z"",
        ""finishedAt"": ""2026-10-05T09:14:41.000Z"",
        ""scorePercentage"": 80,
        ""correctAnswers"": 8,
        ""totalQuestions"": 10,
        ""durationSeconds"": 158,
        ""sparksEarned"": 3
      },
      ""rewards"": {
        ""sparksEarned"": 3,
        ""sparksBalance"": 143,
        ""currentStreakDays"": 4,
        ""longestStreakDays"": 9,
        ""streakExtendedToday"": false,
        ""freezesSpent"": 0,
        ""freezesAvailable"": 1,
        ""lines"": [ { ""reason"": ""GameCompleted"", ""sparks"": 3, ""message"": ""‏+3 شرارة لإنهاء اللعبة"" } ]
      }
    }")]
    [SwaggerExample(410, @"{""success"":false,""message"":""جلسة اللعب رقم 812 انتهت صلاحيتها، ابدأ لعبة جديدة"",""data"":null,""code"":""Gone""}")]
    public async Task<ActionResult<GameSessionResultDto>> Finish(
        long sessionId, [FromBody] FinishGameSessionRequestDto request, CancellationToken ct) =>
        Ok(await _games.FinishAsync(User.GetUserId(), sessionId, request, ct));

    /// <summary>Your recent games, newest first.</summary>
    /// <remarks>`limit` 1–100, default 20. Includes abandoned and in-progress sessions.</remarks>
    [HttpGet("history")]
    [ProducesResponseType(typeof(List<GameSessionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<GameSessionDto>>> History(
        [FromQuery] int limit = 20, CancellationToken ct = default) =>
        Ok(await _games.GetHistoryAsync(User.GetUserId(), limit, ct));
}
