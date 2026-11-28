using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using TutoringBL.DTOs;
using TutoringBL.Interfaces;
using TutoringBL.Services;

namespace ElectroWorld.Controllers.Tutoring;

// Admin: the health of the AI tutoring integration.
[ApiController]
[Route("api/tutoring/admin")]
[Authorize(Roles = "Admin")]
public class TutoringAdminController : ControllerBase
{
    private readonly IAiServiceStatusService _status;
    private readonly AiSpendStore _spend;

    public TutoringAdminController(IAiServiceStatusService status, AiSpendStore spend)
    {
        _status = status;
        _spend = spend;
    }

    /// <summary>Admin: is the AI service configured and answering?</summary>
    /// <remarks>
    /// Calls the service's `GET /health` live, so it is a real probe rather than a
    /// cached opinion — treat it as a diagnostic, not something to poll on a timer.
    ///
    /// `isConfigured: false` means NO path can answer: no usable `Ai:TutorBaseUrl`, no
    /// Gemini key and no `Ai:Direct:ApiKey`. Check the logs, which say why if one was set
    /// but rejected (a base URL must be absolute, and https unless loopback).
    ///
    /// **`circuitState` is the field to watch.** The top-level fields describe the
    /// children's tutoring route: its first path (`provider`, FastApi by default) and the
    /// one it falls back to (`failoverProvider`, Gemini). `Open` means that first path
    /// has failed repeatedly and every call is going straight to the next one right now.
    /// Learners are still getting answers — that is what the failover is for — so nothing
    /// else in the product will tell you. `HalfOpen` means the window has elapsed and the
    /// next request will probe it again.
    ///
    /// `isHealthy` is true when **any** path is answering, and the probe stops at the
    /// first yes. The model paths (Gemini, Claude) have no free health endpoint — the only
    /// way to learn that one is answering is a billable request — so for them "healthy"
    /// means "configured", and the honest liveness signal is `circuitState`.
    ///
    /// The service's URL is deliberately **not** in the response. An admin endpoint
    /// that echoes internal hostnames is a map of the internal network, one
    /// authorization slip away from leaking; an admin who needs it can read the
    /// configuration they set it in.
    ///
    /// The quota values are here so an admin can explain a child's "you've asked
    /// enough for now" message without reading the deployment config.
    ///
    /// **`seams`** has one row per seam, audience and path, each with its own breaker:
    /// `seam` is `{tutoring|assessment-hints|assessment-essays}:{child|university_student}`.
    /// They fail independently, so one can be `Open` while the others are `Closed` — in the
    /// example, the FastAPI hint endpoint is down and children's hints are being written by
    /// Gemini while tutoring and grading run normally. University students' routes never
    /// list FastApi. A learner's own key (Pro mode) has a breaker of its own and is not listed.
    /// </remarks>
    [HttpGet("status")]
    [ProducesResponseType(typeof(AiServiceStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [SwaggerExample(200, @"{
      ""isConfigured"": true,
      ""isHealthy"": true,
      ""checkedAt"": ""2026-09-28T09:15:00.0000000Z"",
      ""callsPerMinute"": 6,
      ""callsPerDay"": 200,
      ""maxConversationTurns"": 10,
      ""provider"": ""FastApi"",
      ""failoverProvider"": ""Gemini"",
      ""circuitState"": ""Closed"",
      ""consecutiveFailures"": 0,
      ""seams"": [
        { ""seam"": ""tutoring:child"", ""provider"": ""FastApi"", ""failoverProvider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 },
        { ""seam"": ""tutoring:child"", ""provider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 },
        { ""seam"": ""tutoring:university_student"", ""provider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 },
        { ""seam"": ""assessment-hints:child"", ""provider"": ""FastApi"", ""failoverProvider"": ""Gemini"", ""circuitState"": ""Open"", ""consecutiveFailures"": 3 },
        { ""seam"": ""assessment-hints:child"", ""provider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 },
        { ""seam"": ""assessment-hints:university_student"", ""provider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 },
        { ""seam"": ""assessment-essays:child"", ""provider"": ""FastApi"", ""failoverProvider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 },
        { ""seam"": ""assessment-essays:child"", ""provider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 },
        { ""seam"": ""assessment-essays:university_student"", ""provider"": ""Gemini"", ""circuitState"": ""Closed"", ""consecutiveFailures"": 0 }
      ]
    }")]
    [SwaggerExample(403, ApiResponseExamples.Forbidden)]
    public async Task<ActionResult<AiServiceStatusDto>> Status(CancellationToken ct) =>
        Ok(await _status.GetStatusAsync(ct));

    /// <summary>Admin: what the AI cost, per day, provider, feature and model.</summary>
    /// <remarks>
    /// `from` and `to` are UTC days, inclusive (`yyyy-MM-dd`). Default: the last seven
    /// days. At most 92 days per request.
    ///
    /// **Tokens are exact; dollars are an estimate.** Every model call (Gemini, Claude, a
    /// learner's own key) reports its own token usage, which is what is summed here. The cost is computed from
    /// `Tutoring:AiPrices` — keep it in step with the provider's price list. A model with
    /// no configured price shows its tokens and no `estimatedCostUsd` rather than a guess.
    ///
    /// **`FastApi` rows count calls only.** The external service does not report its model
    /// or tokens. They are still worth reading: `byProvider` is the traffic split across
    /// the paths, and a failover quietly moving everything onto a paid one shows up
    /// here first. The free paths (FastApi, the Gemini models) and learners' own keys
    /// (`UserKey`) are priced at exactly $0.
    ///
    /// Spend is aggregated in memory and written every `Tutoring:AiSpendFlushSeconds` (60
    /// by default), so the last minute may not be in the report yet.
    ///
    /// There is no learner in this report, by design: the direct clients only ever see a
    /// pseudonym, and a per-child cost table would be a profile of how much help each
    /// child needed.
    /// </remarks>
    [HttpGet("ai-spend")]
    [ProducesResponseType(typeof(AiSpendReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [SwaggerExample(200, @"{
      ""from"": ""2026-09-28"",
      ""to"": ""2026-10-04"",
      ""currency"": ""USD"",
      ""rows"": [
        { ""date"": ""2026-10-04"", ""provider"": ""Direct"", ""feature"": ""tutor"", ""model"": ""claude-opus-5-5"", ""calls"": 412, ""refusals"": 3, ""inputTokens"": 801200, ""outputTokens"": 96400, ""cacheReadTokens"": 1650000, ""cacheWriteTokens"": 41000, ""estimatedCostUsd"": 5.6858 },
        { ""date"": ""2026-10-04"", ""provider"": ""FastApi"", ""feature"": ""Hints"", ""model"": ""FastApi"", ""calls"": 930, ""refusals"": 0, ""inputTokens"": 0, ""outputTokens"": 0, ""cacheReadTokens"": 0, ""cacheWriteTokens"": 0, ""estimatedCostUsd"": 0 }
      ],
      ""byFeature"": [ { ""key"": ""tutor"", ""calls"": 412, ""refusals"": 3, ""inputTokens"": 801200, ""outputTokens"": 96400, ""cacheReadTokens"": 1650000, ""cacheWriteTokens"": 41000, ""estimatedCostUsd"": 5.6858, ""unpricedCalls"": 0 }, { ""key"": ""Hints"", ""calls"": 930, ""refusals"": 0, ""inputTokens"": 0, ""outputTokens"": 0, ""cacheReadTokens"": 0, ""cacheWriteTokens"": 0, ""estimatedCostUsd"": 0, ""unpricedCalls"": 0 } ],
      ""byProvider"": [ { ""key"": ""Direct"", ""calls"": 412, ""refusals"": 3, ""inputTokens"": 801200, ""outputTokens"": 96400, ""cacheReadTokens"": 1650000, ""cacheWriteTokens"": 41000, ""estimatedCostUsd"": 5.6858, ""unpricedCalls"": 0 }, { ""key"": ""FastApi"", ""calls"": 930, ""refusals"": 0, ""inputTokens"": 0, ""outputTokens"": 0, ""cacheReadTokens"": 0, ""cacheWriteTokens"": 0, ""estimatedCostUsd"": 0, ""unpricedCalls"": 0 } ],
      ""total"": { ""key"": ""total"", ""calls"": 1342, ""refusals"": 3, ""inputTokens"": 801200, ""outputTokens"": 96400, ""cacheReadTokens"": 1650000, ""cacheWriteTokens"": 41000, ""estimatedCostUsd"": 5.6858, ""unpricedCalls"": 0 }
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""أقصى مدة للتقرير 92 يوم"",""data"":null,""code"":""Validation""}")]
    [SwaggerExample(403, ApiResponseExamples.Forbidden)]
    public async Task<ActionResult<AiSpendReportDto>> AiSpend(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await _spend.GetReportAsync(from, to, ct));

    /// <summary>AI spend per month: the long-term history.</summary>
    /// <remarks>
    /// `from` and `to` are any day in the first and last month (default: the last twelve
    /// months; at most 60). Daily rows older than `Tutoring:AiSpendDailyRetentionMonths`
    /// (6 by default) are rolled up into monthly rows by the retention worker and then
    /// deleted, so for old months this report is the only place the spend still exists.
    /// `unpricedCalls` on a summary counts calls whose model has no configured price: when
    /// it is not 0, `estimatedCostUsd` covers only the priced calls.
    /// </remarks>
    [HttpGet("ai-spend/monthly")]
    [ProducesResponseType(typeof(AiSpendMonthlyReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [SwaggerExample(400, @"{""success"":false,""message"":""أقصى مدة للتقرير الشهري 60 شهر"",""data"":null,""code"":""Validation""}")]
    [SwaggerExample(403, ApiResponseExamples.Forbidden)]
    public async Task<ActionResult<AiSpendMonthlyReportDto>> AiSpendMonthly(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await _spend.GetMonthlyReportAsync(from, to, ct));
}
