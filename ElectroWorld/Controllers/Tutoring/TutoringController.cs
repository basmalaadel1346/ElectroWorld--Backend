using ElectroWorld.Api;
using ElectroWorld.Api.Controllers;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Shared.Common.Api;
using Shared.Common.Results;
using Shared.Tutoring.Contracts;
using Shared.Users;
using TutoringBL.DTOs;
using TutoringBL.Interfaces;
using TutoringBL.Services;
using TutoringBL.Services.CircuitLab;

namespace ElectroWorld.Controllers.Tutoring;

/// <summary>
/// The AI tutor: a question answered, and a dialogue held.
///
/// **Read this before integrating.** Every endpoint here answers **200 with an
/// `outcome`**, not an HTTP error, when the AI cannot help:
///
/// | `outcome` | What it means | What the app should do |
/// |---|---|---|
/// | `Answered` | A real answer. | Show it. |
/// | `Refused` | The question was unsafe or not about electronics. The text explains itself. | Show it as the tutor speaking, not as an error. |
/// | `Unavailable` | The model or the service failed. | Show the text; offer "ask again". |
/// | `QuotaExceeded` | The child has asked enough for now. `retryAfterSeconds` says how long. | Show the text; disable asking until then. |
/// | `NotConfigured` | The tutor is not set up in this deployment. | Hide the entry point. |
///
/// A 4xx here means the REQUEST was wrong (a blank question, someone else's
/// conversation), never that the AI was.
///
/// **What the app does NOT send.** The AI service's own schema also accepts the
/// child's age, learning level, history, mistakes, XP and streak. Those are filled
/// from the server's own data, keyed by the access token, and are deliberately
/// absent from every request DTO below: a client that could set them could rewrite
/// who the model thinks it is talking to.
/// </summary>
[ApiController]
[Route("api/tutoring")]
[Authorize]
public class TutoringController : ControllerBase
{
    private const string QuotaExample =
        @"{""answer"":""بتسأل أسرع مما أقدر أفكر! استنى دقيقة وجرّب تاني."",""outcome"":""QuotaExceeded"",""language"":""ar"",""retryAfterSeconds"":42,""callsLeftToday"":0}";

    private readonly ITutorService _tutor;
    private readonly IPracticeHelpService _help;
    private readonly IRecommendationService _recommendations;
    private readonly CircuitCatalogueCache _circuitCatalogue;
    private readonly TutoringHistoryService _history;

    public TutoringController(
        ITutorService tutor,
        IPracticeHelpService help,
        IRecommendationService recommendations,
        CircuitCatalogueCache circuitCatalogue,
        TutoringHistoryService history)
    {
        _tutor = tutor;
        _help = help;
        _recommendations = recommendations;
        _circuitCatalogue = circuitCatalogue;
        _history = history;
    }

    /// <summary>Ask the tutor one question about electronics.</summary>
    /// <remarks>
    /// Send the child's words and, when you have them, the lesson they are on and
    /// the concept on screen. The lesson's own text is loaded server-side and sent
    /// to the model as material — it is the single biggest lever on answer quality,
    /// so send `lessonId` whenever you have it.
    ///
    /// Sending `topic` unlocks the service's follow-up exception, which is what lets
    /// a bare "explain that again" be answered instead of refused as out of scope.
    ///
    /// Costs one call from the child's daily tutor allowance; `callsLeftToday` lets
    /// you warn them before the wall.
    /// </remarks>
    [HttpPost("ask")]
    [ProducesResponseType(typeof(TutorAnswerDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{
      ""answer"": ""المقاومة بتقلّل التيار اللي بيمشي في الدايرة، زي حنفية بتظبط المية."",
      ""outcome"": ""Answered"",
      ""confidence"": 0.8,
      ""language"": ""ar"",
      ""callsLeftToday"": 187
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""السؤال مطلوب"",""data"":null,""code"":""Validation""}")]
    [SwaggerExample(401, ApiResponseExamples.Unauthorized)]
    public async Task<ActionResult<TutorAnswerDto>> Ask(
        [FromBody] AskTutorRequestDto request,
        [FromQuery] string? language,
        CancellationToken ct)
    {
        var answer = await _tutor.AskAsync(
            User.GetUserId(), request, Request.ResolveContentLanguage(language), ct);

        return Ok(answer);
    }

    /// <summary>Open a tutoring dialogue and get its first question.</summary>
    /// <remarks>
    /// A child may have **one open dialogue at a time**. Calling this again while
    /// one is open returns that one rather than replacing it — so a double-tapped
    /// "Start" is harmless and never throws away the thread the child is in.
    ///
    /// A dialogue left untouched past the idle timeout is retired automatically, so
    /// yesterday's half-finished thread does not lock a child out today.
    ///
    /// Send `lessonId`, or `topic` when there is no lesson. The AI requires a topic
    /// and checks it against its electronics scope, so one of the two is mandatory.
    ///
    /// The dialogue is conducted in the language it was STARTED in; a later turn
    /// cannot switch it, because that would hand the model a half-translated thread.
    /// </remarks>
    [HttpPost("conversations")]
    [ProducesResponseType(typeof(ConversationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [SwaggerExample(200, @"{
      ""conversationId"": 51,
      ""status"": ""Active"",
      ""lessonId"": 5,
      ""topic"": ""المقاومة"",
      ""turnsTaken"": 1,
      ""maxTurns"": 10,
      ""question"": ""لو زوّدنا المقاومة في الدايرة، التيار هيزيد ولا هيقل؟"",
      ""conceptUnderstood"": false,
      ""outcome"": ""Answered"",
      ""language"": ""ar"",
      ""callsLeftToday"": 199
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""موضوع الحوار مطلوب (أو أرسل رقم الدرس)"",""data"":null,""code"":""Validation""}")]
    public async Task<ActionResult<ConversationDto>> StartConversation(
        [FromBody] StartConversationRequestDto request,
        [FromQuery] string? language,
        CancellationToken ct)
    {
        var conversation = await _tutor.StartConversationAsync(
            User.GetUserId(), request, Request.ResolveContentLanguage(language), ct);

        return Ok(conversation);
    }

    /// <summary>Answer the question a dialogue is waiting on.</summary>
    /// <remarks>
    /// Returns the AI's feedback and the next question, or a finished dialogue.
    /// Check `status`: `Active` means there is another `question` to answer,
    /// anything else means the dialogue is over.
    ///
    /// `nextAction` is the AI's *suggestion*; `status` is what actually decides.
    /// They differ when the dialogue hits the turn cap — the AI would have carried
    /// on, and we stop, because the service has no stop of its own and each turn is
    /// a model call.
    ///
    /// **Safe to send twice.** A double-tapped Send reports the turn that was saved
    /// instead of spending a second call. A failed turn leaves the dialogue open
    /// with its question intact, so the child can simply try again — an outage never
    /// costs them a turn.
    ///
    /// 404 when the dialogue is not one of YOURS — another child's is reported
    /// exactly like one that does not exist. 409 once it has finished. 410 once it
    /// has gone idle.
    /// </remarks>
    [HttpPost("conversations/{conversationId:long}/answer")]
    [ProducesResponseType(typeof(ConversationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status410Gone)]
    [SwaggerExample(200, @"{
      ""conversationId"": 51,
      ""status"": ""Active"",
      ""topic"": ""المقاومة"",
      ""turnsTaken"": 2,
      ""maxTurns"": 10,
      ""question"": ""وايه اللي بيحصل لو شلنا المقاومة خالص؟"",
      ""feedback"": ""بالظبط! المقاومة الأكبر معناها تيار أقل."",
      ""answerEvaluation"": ""correct"",
      ""nextAction"": ""follow_up"",
      ""conceptUnderstood"": true,
      ""outcome"": ""Answered"",
      ""language"": ""ar"",
      ""callsLeftToday"": 198
    }")]
    [SwaggerExample(404, @"{""success"":false,""message"":""الحوار رقم 51 غير موجود"",""data"":null,""code"":""NotFound""}")]
    [SwaggerExample(409, @"{""success"":false,""message"":""الحوار رقم 51 انتهى بالفعل"",""data"":null,""code"":""Conflict""}")]
    [SwaggerExample(410, @"{""success"":false,""message"":""الحوار رقم 51 انتهت صلاحيته، برجاء بدء حوار جديد"",""data"":null,""code"":""Gone""}")]
    public async Task<ActionResult<ConversationDto>> Answer(
        long conversationId,
        [FromBody] AnswerConversationRequestDto request,
        [FromQuery] string? language,
        CancellationToken ct)
    {
        var conversation = await _tutor.AnswerAsync(
            User.GetUserId(), conversationId, request, Request.ResolveContentLanguage(language), ct);

        return Ok(conversation);
    }

    /// <summary>Your open dialogue, if you have one.</summary>
    /// <remarks>
    /// Call it when the app resumes, to redraw a dialogue the child left mid-thread.
    /// 204 when they have none — that is the normal state, not an error.
    /// </remarks>
    [HttpGet("conversations/active")]
    [ProducesResponseType(typeof(ConversationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ConversationDto>> GetActiveConversation(
        [FromQuery] string? language, CancellationToken ct)
    {
        var conversation = await _tutor.GetActiveConversationAsync(
            User.GetUserId(), Request.ResolveContentLanguage(language), ct);

        return conversation is null ? NoContent() : Ok(conversation);
    }

    /// <summary>Your past dialogues, newest first.</summary>
    /// <remarks>
    /// Paged (`page` from 1, `pageSize` 1–50, default 20). Costs no AI call.
    ///
    /// Finished and abandoned dialogues are **deleted `retentionDays` after they end** —
    /// they hold the child's own words, and nothing needs them for long. Each item says
    /// when it will go (`deletesAt`). An `Active` dialogue is never deleted.
    /// </remarks>
    [HttpGet("conversations")]
    [ProducesResponseType(typeof(ConversationHistoryPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{
      ""items"": [
        {
          ""conversationId"": 51,
          ""status"": ""Finished"",
          ""lessonId"": 5,
          ""lessonTitle"": ""الدائرة الكهربية"",
          ""topic"": ""المقاومة"",
          ""turnsTaken"": 4,
          ""conceptUnderstood"": true,
          ""language"": ""ar"",
          ""startedAt"": ""2026-10-01T16:02:11.000Z"",
          ""completedAt"": ""2026-10-01T16:09:40.000Z"",
          ""deletesAt"": ""2026-12-30T16:09:40.000Z""
        }
      ],
      ""page"": 1,
      ""pageSize"": 20,
      ""totalCount"": 1,
      ""retentionDays"": 90
    }")]
    public async Task<ActionResult<ConversationHistoryPageDto>> ListConversations(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await _tutor.ListConversationsAsync(User.GetUserId(), page, pageSize, ct));

    /// <summary>One of your dialogues, turn by turn.</summary>
    /// <remarks>
    /// Re-read a past dialogue: every question, your answer, and the tutor's feedback.
    /// Costs no AI call. 404 when the dialogue is not yours — reported exactly like one
    /// that does not exist — or has already been deleted by the retention policy.
    /// </remarks>
    [HttpGet("conversations/{conversationId:long}")]
    [ProducesResponseType(typeof(ConversationTranscriptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, @"{
      ""conversation"": { ""conversationId"": 51, ""status"": ""Finished"", ""lessonTitle"": ""الدائرة الكهربية"", ""topic"": ""المقاومة"", ""turnsTaken"": 1, ""conceptUnderstood"": true, ""language"": ""ar"", ""startedAt"": ""2026-10-01T16:02:11.000Z"", ""completedAt"": ""2026-10-01T16:09:40.000Z"", ""deletesAt"": ""2026-12-30T16:09:40.000Z"" },
      ""turns"": [
        { ""turnNumber"": 1, ""nextQuestion"": ""لو زوّدنا المقاومة، التيار هيزيد ولا هيقل؟"", ""conceptUnderstood"": false, ""isFallback"": false, ""createdAt"": ""2026-10-01T16:02:12.000Z"" },
        { ""turnNumber"": 2, ""question"": ""لو زوّدنا المقاومة، التيار هيزيد ولا هيقل؟"", ""answer"": ""هيقل"", ""feedback"": ""بالظبط!"", ""answerEvaluation"": ""correct"", ""conceptUnderstood"": true, ""isFallback"": false, ""createdAt"": ""2026-10-01T16:03:40.000Z"" }
      ]
    }")]
    [SwaggerExample(404, @"{""success"":false,""message"":""الحوار رقم 51 غير موجود"",""data"":null,""code"":""NotFound""}")]
    public async Task<ActionResult<ConversationTranscriptDto>> GetConversation(long conversationId, CancellationToken ct) =>
        Ok(await _tutor.GetConversationAsync(User.GetUserId(), conversationId, ct));

    /// <summary>Delete one of your dialogues, now.</summary>
    /// <remarks>
    /// Removes the dialogue and every turn of it — your answers included — at once, instead
    /// of waiting for the retention period. An `Active` dialogue can be deleted too; the next
    /// `POST /conversations` simply starts a new one. Cannot be undone.
    ///
    /// 404 when the dialogue is not yours, does not exist, or was already deleted — the same
    /// answer for all three.
    /// </remarks>
    [HttpDelete("conversations/{conversationId:long}")]
    [ProducesResponseType(typeof(TutoringHistoryDeletedDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, @"{ ""conversationsDeleted"": 1, ""circuitAttemptsDeleted"": 0 }")]
    [SwaggerExample(404, @"{""success"":false,""message"":""الحوار رقم 51 غير موجود"",""data"":null,""code"":""NotFound""}")]
    public async Task<ActionResult<TutoringHistoryDeletedDto>> DeleteConversation(long conversationId, CancellationToken ct) =>
        Ok(await _history.DeleteConversationAsync(User.GetUserId(), conversationId, ct));

    /// <summary>Delete all of your tutoring history, now.</summary>
    /// <remarks>
    /// Removes every dialogue you had with the tutor (with all their turns) and every circuit-lab
    /// attempt you sent for hints (with the faults recorded on it). Only your own; nobody else's
    /// is touched. The tutor and the home cards then know nothing of your past dialogues or lab
    /// mistakes. Your daily AI allowance is not reset. Cannot be undone.
    ///
    /// Always 200: with nothing to delete, both counts are 0.
    /// </remarks>
    [HttpDelete("history")]
    [ProducesResponseType(typeof(TutoringHistoryDeletedDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{ ""conversationsDeleted"": 12, ""circuitAttemptsDeleted"": 30 }")]
    public async Task<ActionResult<TutoringHistoryDeletedDto>> DeleteHistory(CancellationToken ct) =>
        Ok(await _history.DeleteAllAsync(User.GetUserId(), ct));

    /// <summary>End a dialogue early. Costs no AI call.</summary>
    /// <remarks>Idempotent: ending a finished dialogue returns it unchanged.</remarks>
    [HttpPost("conversations/{conversationId:long}/end")]
    [ProducesResponseType(typeof(ConversationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConversationDto>> EndConversation(
        long conversationId, [FromQuery] string? language, CancellationToken ct)
    {
        var conversation = await _tutor.EndConversationAsync(
            User.GetUserId(), conversationId, Request.ResolveContentLanguage(language), ct);

        return Ok(conversation);
    }

    /// <summary>Hints for a circuit the child could not get working.</summary>
    /// <remarks>
    /// Send what the simulator found (`errors`, **required**: hints with nothing to explain
    /// are generic advice) and, optionally, what they were building (`concept`) and your
    /// build (`clientVersion`).
    ///
    /// When `hints` is empty, show `message` — it is always populated.
    ///
    /// **Codes.** `errors[].code` must come from `GET /api/tutoring/circuit-errors`. Codes the
    /// catalogue does not know are listed back in `unknownCodes` and counted for the admin;
    /// the hints cover the known ones. A request with NO known code is a 400 whose
    /// `data.unknownCodes` lists them — and so is any unknown code when the deployment runs
    /// with `Tutoring:RejectUnknownCircuitCodes` on. `message` is accepted and ignored: the
    /// model reads the catalogue's description, never client text.
    ///
    /// **Concept.** Send a catalogue `concept` (from the same list) or the title of the
    /// lesson the learner is on. Anything else, or nothing, is replaced by the concept of the
    /// most severe fault — client text never reaches the prompt as fact. `concept` and
    /// `conceptSource` (`catalogue` | `lesson` | `derived`) in the response say what was used.
    ///
    /// **Every call is recorded** (codes and concept only) as a circuit attempt, `attemptId`.
    /// It is what lets the hint say "this one has caught you before" — or "this is still not
    /// fixed", which gets a different explanation — and what the home screen's lab mission
    /// targets. When the learner fixes a fault, report it to
    /// `POST /api/tutoring/circuit-attempts/{attemptId}/outcome`. A later attempt on the same
    /// concept without the fault also counts as fixed.
    ///
    /// Note there is no `learnerId` field. The AI schema has one; we fill it with a
    /// per-purpose pseudonym derived from the token, so the third party never
    /// receives a real user id and cannot join this child's circuit attempts to
    /// their recommendations.
    /// </remarks>
    [HttpPost("circuit-hints")]
    [ProducesResponseType(typeof(CircuitHintsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<CircuitUnknownCodesDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{
      ""hints"": [""بصّ على رجل اللمبة الأطول — دي الموجب.""],
      ""message"": """",
      ""outcome"": ""Answered"",
      ""confidence"": 1,
      ""language"": ""ar"",
      ""callsLeftToday"": 195,
      ""attemptId"": 4012,
      ""concept"": ""polarity"",
      ""conceptSource"": ""catalogue"",
      ""unknownCodes"": [""led_too_bright""]
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""ولا كود من أكواد الأخطاء دي معروف (led_too_bright). القائمة المتاحة في GET /api/tutoring/circuit-errors"",""data"":{""unknownCodes"":[""led_too_bright""]},""code"":""Validation""}")]
    public async Task<ActionResult<CircuitHintsDto>> CircuitHints(
        [FromBody] CircuitHintRequestDto request,
        [FromQuery] string? language,
        CancellationToken ct)
    {
        try
        {
            var hints = await _help.GetCircuitHintsAsync(
                User.GetUserId(), request, Request.ResolveContentLanguage(language), ct);

            return Ok(hints);
        }
        catch (UnknownCircuitCodesException ex)
        {
            // The usual 400 envelope, with the codes as data so the app does not have to
            // parse the Arabic sentence to learn which ones to drop.
            return BadRequest(new ApiResponse<CircuitUnknownCodesDto>
            {
                Success = false,
                Message = ex.Message,
                Data = new CircuitUnknownCodesDto { UnknownCodes = ex.Codes.ToList() },
                Code = ResultCodes.Validation
            });
        }
    }

    /// <summary>Report which faults of a circuit attempt the learner fixed.</summary>
    /// <remarks>
    /// `attemptId` is the one `POST /circuit-hints` returned (or a lab card's
    /// `targetAttemptId`). Send the codes of THAT attempt that now work; a code that is not
    /// part of it is a 400. Fixed faults stop counting as unresolved, so the next hint will
    /// not treat them as "still stuck" and the lab mission stops targeting them.
    ///
    /// Safe to send twice: a fault already fixed keeps its first resolution. 404 when the
    /// attempt is not yours — reported exactly like one that does not exist.
    /// </remarks>
    [HttpPost("circuit-attempts/{attemptId:long}/outcome")]
    [ProducesResponseType(typeof(ApiResponse<CircuitAttemptOutcomeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, @"{
      ""success"": true,
      ""message"": ""تم تسجيل الأخطاء اللي اتصلّحت"",
      ""data"": {
        ""attemptId"": 4012,
        ""concept"": ""polarity"",
        ""errors"": [
          { ""code"": ""reversed_polarity"", ""position"": 1, ""resolved"": true, ""resolvedAt"": ""2026-10-05T10:02:11.000Z"", ""resolvedBy"": ""Learner"", ""hintGiven"": true },
          { ""code"": ""missing_resistor"", ""position"": 2, ""resolved"": false, ""hintGiven"": true }
        ]
      }
    }")]
    [SwaggerExample(404, @"{""success"":false,""message"":""محاولة الدائرة رقم 4012 غير موجودة"",""code"":""NotFound""}")]
    public async Task<IActionResult> CircuitOutcome(
        long attemptId, [FromBody] CircuitOutcomeRequestDto request, CancellationToken ct) =>
        this.From(
            await _help.RecordCircuitOutcomeAsync(User.GetUserId(), attemptId, request, ct),
            "تم تسجيل الأخطاء اللي اتصلّحت");

    /// <summary>The circuit faults the hints endpoint understands.</summary>
    /// <remarks>
    /// The live catalogue (managed by the Platform admin) that `errors[].code` is checked
    /// against in `POST /circuit-hints`: active entries only, ordered by code. `label` is a
    /// child-readable description in the requested language, safe to show next to the hint;
    /// `concept` is a value `POST /circuit-hints` accepts as its `concept`.
    ///
    /// **Sync at start-up.** Every response carries `ETag` (per language) and
    /// `X-Circuit-Catalogue-Version` (the same for both languages, and it changes exactly
    /// when the catalogue does). Send `If-None-Match` with the last ETag: `304` means your
    /// copy is current. An unknown code is not fatal — it is reported back in `unknownCodes`
    /// — but a simulator that syncs never sends one.
    /// </remarks>
    [HttpGet("circuit-errors")]
    [ProducesResponseType(typeof(List<CircuitErrorTypeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"[
      { ""code"": ""open_circuit"", ""label"": ""الدائرة مفتوحة، التيار مش لاقي طريق يكمّل فيه"", ""concept"": ""closed loop"", ""severity"": ""Medium"" },
      { ""code"": ""reversed_polarity"", ""label"": ""فيه قطعة متوصّلة بالعكس (الموجب مكان السالب)"", ""concept"": ""polarity"", ""severity"": ""Medium"" }
    ]")]
    public async Task<ActionResult<List<CircuitErrorTypeDto>>> CircuitErrors(
        [FromQuery] string? language, CancellationToken ct)
    {
        var english = AiTutorLanguages.Normalize(Request.ResolveContentLanguage(language)) == AiTutorLanguages.English;
        var catalogue = await _circuitCatalogue.GetAsync(ct);

        // Per language, because the body differs by language; the version alone is the
        // language-independent "has the catalogue changed" signal.
        var etag = new EntityTagHeaderValue($"\"{catalogue.Version}-{(english ? AiTutorLanguages.English : AiTutorLanguages.Arabic)}\"");

        Response.Headers[HeaderNames.ETag] = etag.ToString();
        Response.Headers["X-Circuit-Catalogue-Version"] = catalogue.Version;
        // Revalidate every time: the catalogue can change between two app launches, and a
        // 304 costs nothing to send.
        Response.Headers[HeaderNames.CacheControl] = "private, no-cache";
        Response.Headers[HeaderNames.Vary] = HeaderNames.AcceptLanguage;

        var ifNoneMatch = Request.GetTypedHeaders().IfNoneMatch;

        if (ifNoneMatch.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(etag, useStrongComparison: false)))
            return StatusCode(StatusCodes.Status304NotModified);

        return Ok(catalogue.Entries
            .Select(e => new CircuitErrorTypeDto
            {
                Code = e.Code,
                Label = e.Label(english),
                Concept = e.Concept,
                Severity = e.Severity
            })
            .ToList());
    }

    /// <summary>Help with a hands-on project.</summary>
    /// <remarks>
    /// Send the question, and whatever context the app has: the goal, the step they
    /// are on, the components in front of them, and what they have already tried —
    /// `previousAttempts` is what stops the answer repeating advice that did not
    /// work.
    ///
    /// The child's own history of mistakes is added server-side; do not send it.
    /// </remarks>
    [HttpPost("project-help")]
    [ProducesResponseType(typeof(ProjectHelpDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{
      ""answer"": ""ابدأ بالتأكد من اتجاه اللمبة: الرجل الأطول لازم تبقى ناحية الموجب."",
      ""outcome"": ""Answered"",
      ""confidence"": 0.75,
      ""language"": ""ar"",
      ""callsLeftToday"": 196
    }")]
    [SwaggerExample(200 + 0, QuotaExample)]
    public async Task<ActionResult<ProjectHelpDto>> ProjectHelp(
        [FromBody] ProjectHelpRequestDto request,
        [FromQuery] string? language,
        CancellationToken ct)
    {
        var help = await _help.GetProjectHelpAsync(
            User.GetUserId(), request, Request.ResolveContentLanguage(language), ct);

        return Ok(help);
    }

    /// <summary>The two home-screen cards: continue learning, and today's mission.</summary>
    /// <remarks>
    /// Takes nothing but the token: the whole learner picture is assembled
    /// server-side.
    ///
    /// **It always returns cards.** If the AI service is unreachable, unconfigured
    /// or out of quota, the cards come from our own implementation of the same rules
    /// and `isFallback` is true — the home screen of a learning app must never be
    /// empty, and a child who simply opened the app has done nothing to deserve an
    /// error.
    ///
    /// `title` and `reason` are written by us, in the child's language: the AI
    /// service's home endpoint has no language field and returns hard-coded English.
    /// Its machine-readable decision — `targetConcept`, `activityType`,
    /// `nextAction` — is what we keep.
    ///
    /// `lessonId` is resolved by us too, and is present only when the card opens a
    /// lesson; the AI service deals in concept names and knows nothing of our ids.
    ///
    /// `nextAction` always matches `activityType`: lesson → `continue`, practice →
    /// `practice`, challenge → `start_challenge`, game → `play_game`, lab → `start_lab`.
    ///
    /// **Lab missions.** The daily mission becomes `lab` only when a recent circuit fault is
    /// relevant enough (frequency, recency, severity, still unresolved, closeness to the
    /// current lesson — `Tutoring:LabErrorRelevanceThreshold`). A lab card names the fault:
    /// `targetErrorCode`, `targetErrorTitle` (localized), `targetErrorSeverity`,
    /// `targetAttemptId` (the latest attempt with it), and `targetConcept` is the fault's
    /// concept.
    /// </remarks>
    [HttpGet("home")]
    [ProducesResponseType(typeof(HomeRecommendationsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{
      ""continueLearning"": {
        ""action"": ""continue_learning"",
        ""title"": ""الدائرة الكهربية"",
        ""targetConcept"": ""المقاومة"",
        ""activityType"": ""lesson"",
        ""reason"": ""كمّل من حيث توقفت: 3/5."",
        ""nextAction"": ""continue"",
        ""lessonId"": 6
      },
      ""dailyMission"": {
        ""action"": ""daily_mission"",
        ""title"": ""مهمة النهارده: المقاومة"",
        ""targetConcept"": ""المقاومة"",
        ""activityType"": ""game"",
        ""reason"": ""دي بتشتغل على حاجة كنت بتغلط فيها."",
        ""nextAction"": ""play_game""
      },
      ""isFallback"": false,
      ""language"": ""ar""
    }")]
    public async Task<ActionResult<HomeRecommendationsDto>> Home(
        [FromQuery] string? language, CancellationToken ct)
    {
        var home = await _recommendations.GetHomeAsync(
            User.GetUserId(), Request.ResolveContentLanguage(language), ct);

        return Ok(home);
    }

    /// <summary>Which game to offer the child next.</summary>
    /// <remarks>
    /// `gameType` is validated against the known list before it reaches you: the AI
    /// service's selection logic is undocumented, so an unrecognised value falls
    /// back to our own choice rather than arriving as a game the app has no screen
    /// for. Like the home cards, this always returns something.
    /// </remarks>
    [HttpGet("game")]
    [ProducesResponseType(typeof(GameRecommendationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{
      ""gameType"": ""find_mistake"",
      ""targetConcept"": ""المقاومة"",
      ""reason"": ""لعبة سريعة تتدرب بيها على المقاومة."",
      ""nextAction"": ""play_game"",
      ""isFallback"": false,
      ""language"": ""ar""
    }")]
    public async Task<ActionResult<GameRecommendationDto>> Game(
        [FromQuery] string? language, CancellationToken ct)
    {
        var game = await _recommendations.GetGameAsync(
            User.GetUserId(), Request.ResolveContentLanguage(language), ct);

        return Ok(game);
    }
}
