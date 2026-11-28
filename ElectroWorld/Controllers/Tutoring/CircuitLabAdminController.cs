using ElectroWorld.Api;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;
using TutoringBL.DTOs;
using TutoringBL.Services.CircuitLab;

namespace ElectroWorld.Controllers.Tutoring;

/// <summary>
/// Platform admin: the circuit lab — its fault catalogue, the codes the simulator sends that
/// the catalogue does not know, the recorded attempts, and what goes wrong over time.
///
/// **Platform admin only, on every endpoint.** The catalogue is global: one entry is prompt
/// text for every learner on every track. The attempts and the analytics are platform-wide
/// learner activity — kids' track and every university together — and an attempt carries no
/// university or track to scope a University admin by, so letting one in would show them
/// other universities' learners. Out of scope is a 403 from the role check; a code or an
/// attempt that does not exist is a 404.
/// </summary>
[ApiController]
[Route("api/admin/circuit-lab")]
[Authorize(Roles = AppRoles.Admin)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
public class CircuitLabAdminController : ControllerBase
{
    private const string EntryExample = @"{
      ""success"": true,
      ""message"": ""تمت العملية بنجاح"",
      ""data"": {
        ""code"": ""led_too_bright"",
        ""modelDescription"": ""An LED is driven with more current than it is rated for, so it glows too brightly and will fail."",
        ""labelAr"": ""اللمبة منوّرة زيادة عن اللزوم — التيار فيها كبير"",
        ""labelEn"": ""The LED is too bright: too much current."",
        ""concept"": ""current limiting"",
        ""severity"": ""High"",
        ""isActive"": true,
        ""occurrences"": 0,
        ""createdAt"": ""2026-10-05T09:00:00.000Z"",
        ""updatedAt"": ""2026-10-05T09:00:00.000Z""
      }
    }";

    private readonly CircuitCatalogueAdminService _catalogue;
    private readonly CircuitLabAdminService _lab;

    public CircuitLabAdminController(CircuitCatalogueAdminService catalogue, CircuitLabAdminService lab)
    {
        _catalogue = catalogue;
        _lab = lab;
    }

    // ---------------------------------------------------------------- catalogue

    /// <summary>The whole catalogue, active and retired, with how often each code was recorded.</summary>
    /// <remarks>
    /// `version` is what learners' apps currently see (`X-Circuit-Catalogue-Version` on
    /// `GET /api/tutoring/circuit-errors`). It covers active entries only.
    /// </remarks>
    [HttpGet("catalogue")]
    [ProducesResponseType(typeof(ApiResponse<CircuitCatalogueAdminDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Catalogue(CancellationToken ct) =>
        this.From(await _catalogue.ListAsync(ct));

    /// <summary>One catalogue entry.</summary>
    [HttpGet("catalogue/{code}")]
    [ProducesResponseType(typeof(ApiResponse<CircuitErrorTypeAdminDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, EntryExample)]
    public async Task<IActionResult> CatalogueEntry(string code, CancellationToken ct) =>
        this.From(await _catalogue.GetAsync(code, ct));

    /// <summary>Add a fault to the catalogue.</summary>
    /// <remarks>
    /// `code`: lower-case letters, digits and `_`, at most 40 — exactly what the simulator will
    /// send. `modelDescription` is what the AI is told the fault is (English, at most 500):
    /// write it as a plain description, it goes into every prompt that mentions the code.
    /// `labelAr` / `labelEn` (at most 200) are shown to learners. `concept` (at most 100) is
    /// what the fault exercises; `severity` is `Low`, `Medium` or `High` and weighs the fault
    /// in the lab-mission score. 409 when the code exists (re-activate a retired one with
    /// PUT). Takes effect at once on this server, within
    /// `Tutoring:CircuitCatalogueCacheSeconds` on the others.
    /// </remarks>
    [HttpPost("catalogue")]
    [ProducesResponseType(typeof(ApiResponse<CircuitErrorTypeAdminDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [SwaggerExample(200, EntryExample)]
    [SwaggerExample(409, @"{""success"":false,""message"":""كود الخطأ open_circuit موجود بالفعل (لو متقفل، فعّله بالتعديل)"",""code"":""Conflict""}")]
    public async Task<IActionResult> CreateEntry([FromBody] CircuitErrorTypeWriteDto request, CancellationToken ct) =>
        this.From(await _catalogue.CreateAsync(request, ct), "تمت إضافة كود الخطأ");

    /// <summary>Edit a catalogue entry (not its code).</summary>
    /// <remarks>
    /// Every field but `code` is replaced; `isActive` is optional and kept when omitted.
    /// `isActive: false` retires the code: the simulator stops getting it and a request that
    /// sends it is treated like an unknown code. `true` brings it back.
    /// </remarks>
    [HttpPut("catalogue/{code}")]
    [ProducesResponseType(typeof(ApiResponse<CircuitErrorTypeAdminDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateEntry(string code, [FromBody] CircuitErrorTypeWriteDto request, CancellationToken ct) =>
        this.From(await _catalogue.UpdateAsync(code, request, ct), "تم تعديل كود الخطأ");

    /// <summary>Remove a catalogue entry — or retire it, when attempts reference it.</summary>
    /// <remarks>
    /// A code no recorded fault references is deleted (`deleted: true`). One that attempts
    /// reference is deactivated instead (`deactivated: true`), so the history keeps meaning
    /// what it meant.
    /// </remarks>
    [HttpDelete("catalogue/{code}")]
    [ProducesResponseType(typeof(ApiResponse<CircuitErrorTypeDeleteResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, @"{""success"":true,""message"":""الكود مستخدم في محاولات سابقة، فاتقفل بدل ما يتحذف"",""data"":{""code"":""reversed_polarity"",""deleted"":false,""deactivated"":true}}")]
    public async Task<IActionResult> DeleteEntry(string code, CancellationToken ct)
    {
        var result = await _catalogue.DeleteAsync(code, ct);

        var message = result.IsSuccess && result.Value!.Deactivated
            ? "الكود مستخدم في محاولات سابقة، فاتقفل بدل ما يتحذف"
            : "تم حذف كود الخطأ";

        return this.From(result, message);
    }

    // ---------------------------------------------------------------- unknown codes

    /// <summary>Codes the simulator sent that the catalogue does not know, most recently seen first.</summary>
    /// <remarks>
    /// One row per (normalized code, client version), with how often and since when.
    /// `catalogueStatus`: `Missing` (add it), `Inactive` (it was retired but is still being
    /// sent), `Active` (added since — nothing left to do). Paged (`page` from 1, `pageSize`
    /// 1–100, default 20). Rows not seen within `Tutoring:CircuitAttemptRetentionDays` are
    /// purged.
    /// </remarks>
    [HttpGet("unknown-codes")]
    [ProducesResponseType(typeof(ApiResponse<UnknownCircuitCodePageDto>), StatusCodes.Status200OK)]
    [SwaggerExample(200, @"{
      ""success"": true,
      ""message"": ""تمت العملية بنجاح"",
      ""data"": {
        ""items"": [ { ""code"": ""led_too_bright"", ""clientVersion"": ""sim-2.4.1"", ""firstSeenAt"": ""2026-10-03T08:11:00.000Z"", ""lastSeenAt"": ""2026-10-05T09:40:12.000Z"", ""seenCount"": 57, ""catalogueStatus"": ""Missing"" } ],
        ""page"": 1, ""pageSize"": 20, ""totalCount"": 1
      }
    }")]
    public async Task<IActionResult> UnknownCodes(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        this.From(await _lab.ListUnknownCodesAsync(page, pageSize, ct));

    // ---------------------------------------------------------------- attempts

    /// <summary>Recorded circuit attempts, newest first, with each fault and whether it was fixed.</summary>
    /// <remarks>
    /// Filters, all optional: `learnerId`; `code` (attempts that reported it, any spelling);
    /// `concept` (exact, case-insensitive); `from` / `to` (UTC days, inclusive, `yyyy-MM-dd`);
    /// `resolved` — `false`: at least one fault (of `code`, when given) is unresolved;
    /// `true`: all of them are resolved. Paged (`page` from 1, `pageSize` 1–100, default 20).
    /// </remarks>
    [HttpGet("attempts")]
    [ProducesResponseType(typeof(ApiResponse<CircuitAttemptPageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, @"{
      ""success"": true,
      ""message"": ""تمت العملية بنجاح"",
      ""data"": {
        ""items"": [
          {
            ""id"": 4012, ""learnerId"": ""5f0c6a3e-9a51-4d4e-9b8e-3c1f2a7d9e10"", ""concept"": ""polarity"", ""hintsGiven"": true, ""clientVersion"": ""sim-2.4.1"", ""createdAt"": ""2026-10-05T09:58:40.000Z"",
            ""errors"": [ { ""code"": ""reversed_polarity"", ""position"": 1, ""resolved"": true, ""resolvedAt"": ""2026-10-05T10:02:11.000Z"", ""resolvedBy"": ""Learner"", ""hintGiven"": true } ]
          }
        ],
        ""page"": 1, ""pageSize"": 20, ""totalCount"": 1
      }
    }")]
    public async Task<IActionResult> Attempts([FromQuery] CircuitAttemptFilterDto filter, CancellationToken ct) =>
        this.From(await _lab.ListAttemptsAsync(filter, ct));

    // ---------------------------------------------------------------- analytics

    /// <summary>What goes wrong in the lab over a date range.</summary>
    /// <remarks>
    /// `from` / `to` are UTC days, inclusive. Default: the last 30 days. At most 92 days.
    /// `top` (1–50, default 10) caps each ranked list.
    ///
    /// * `totals` — attempts, faults, learners, how many faults were fixed (by the learner or
    ///   inferred), and the resolution rate with and without hints: the hint-effectiveness
    ///   signal.
    /// * `mostCommonErrors` — codes by occurrences.
    /// * `mostProblematicConcepts` — catalogue concepts by unresolved faults.
    /// * `mostRepeated` — the same learner hitting the same code at least twice.
    /// * `perLearner` — learners by faults.
    /// * `daily` — one bucket per UTC day of the range, zeros included.
    ///
    /// Learners appear by id only.
    /// </remarks>
    [HttpGet("analytics")]
    [ProducesResponseType(typeof(ApiResponse<CircuitLabAnalyticsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, @"{
      ""success"": true,
      ""message"": ""تمت العملية بنجاح"",
      ""data"": {
        ""from"": ""2026-09-06"", ""to"": ""2026-10-05"",
        ""totals"": { ""attempts"": 812, ""errors"": 1290, ""learners"": 214, ""resolved"": 701, ""resolvedByLearner"": 388, ""resolvedInferred"": 313, ""resolutionRate"": 0.543, ""resolutionRateWithHints"": 0.611, ""resolutionRateWithoutHints"": 0.402 },
        ""mostCommonErrors"": [ { ""code"": ""reversed_polarity"", ""concept"": ""polarity"", ""severity"": ""Medium"", ""occurrences"": 301, ""learners"": 122, ""resolved"": 170, ""resolutionRate"": 0.565 } ],
        ""mostProblematicConcepts"": [ { ""concept"": ""polarity"", ""errors"": 301, ""unresolved"": 131, ""attempts"": 290, ""learners"": 122, ""unresolvedRate"": 0.435 } ],
        ""mostRepeated"": [ { ""learnerId"": ""5f0c6a3e-9a51-4d4e-9b8e-3c1f2a7d9e10"", ""code"": ""reversed_polarity"", ""occurrences"": 6, ""unresolved"": 2, ""firstSeenAt"": ""2026-09-20T15:01:00.000Z"", ""lastSeenAt"": ""2026-10-04T16:22:00.000Z"" } ],
        ""perLearner"": [ { ""learnerId"": ""5f0c6a3e-9a51-4d4e-9b8e-3c1f2a7d9e10"", ""attempts"": 14, ""errors"": 21, ""distinctCodes"": 5, ""unresolved"": 4, ""lastAttemptAt"": ""2026-10-04T16:22:00.000Z"" } ],
        ""daily"": [ { ""date"": ""2026-10-05"", ""attempts"": 31, ""errors"": 44, ""learners"": 19 } ]
      }
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""أقصى مدة للتقرير 92 يوم"",""code"":""Validation""}")]
    public async Task<IActionResult> Analytics(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int top = 10, CancellationToken ct = default) =>
        this.From(await _lab.GetAnalyticsAsync(from, to, top, ct));
}
