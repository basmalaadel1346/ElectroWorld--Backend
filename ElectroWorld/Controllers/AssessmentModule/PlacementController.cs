using AssessmentBL.DTOs.Placement;
using AssessmentBL.Interfaces;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;

namespace ElectroWorld.Api.Controllers;

/// <summary>
/// The first-run placement test. Learner accounts only — a Parent or Admin has no
/// level to place.
///
/// ⚠️ **The test is adaptive now, and served in STAGES.** It used to hand over every
/// question at once: four per level, so a forty-level track meant 160 questions
/// between a new learner and the app. Nobody finishes that. Instead it probes one
/// level at a time — a few questions, graded before the next stage is served — and
/// bisects to the first level the learner has not mastered. Forty levels resolve in
/// about six stages, and `maxQuestions` is a hard cap the test cannot exceed.
///
/// App flow after register/login:
///   GET  /api/content/learner-type                       → child or university, and which course
///   GET  /api/placement                                  → Required? show the test
///   POST /api/placement/start                            → stage 1's questions
///   POST /api/placement/attempts/{id}/stages/{n}/answer   → next stage, or the result
///
/// Loop the last call on `isComplete`. When it is true, read `result`.
///
/// **Not through /api/quiz-attempts.** A placement attempt cannot be started or
/// submitted there — those endpoints answer everything at once, which is exactly what
/// this replaced. They return 400 pointing here.
/// </summary>
[ApiController]
[Route("api/placement")]
[Authorize(Roles = "Child")]
public class PlacementController : ControllerBase
{
    private readonly IAdaptivePlacementService _placement;

    public PlacementController(IAdaptivePlacementService placement)
    {
        _placement = placement;
    }

    /// <summary>Whether to show the placement test, and the result once placed.</summary>
    /// <remarks>
    /// `status` tells the app what to do:
    ///
    /// | Status | Meaning |
    /// |---|---|
    /// | `TrackNotChosen` | ⚠️ **New.** No curriculum chosen yet — send them to `GET /api/content/learner-type` first. There is nothing to place them *within* until they have. |
    /// | `Required` | New learner: show the test now. |
    /// | `Optional` | They already have quiz history (they joined before placement existed). You may offer it. |
    /// | `InProgress` | A test is open. `POST /api/placement/start` resumes it at `currentStageNumber`. |
    /// | `Completed` | Placed. `result` is included. |
    /// | `Unavailable` | Nothing to place against — no active placement quiz, or no level in the track has assessment questions. Skip. |
    ///
    /// `maxQuestions` is worth showing before the child starts: "about 20 questions" is
    /// a promise this test keeps, and the old one could not.
    ///
    /// Placement is **per track**, so a university student taking Circuits 1 and Logic 1
    /// is placed separately in each, and this reports the one they are currently in.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PlacementStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, @"{
      ""status"": ""Required"",
      ""placementQuizId"": 7,
      ""trackId"": 4,
      ""trackTitle"": ""دوائر كهربية 1"",
      ""maxQuestions"": 20,
      ""questionsAsked"": 0
    }")]
    public async Task<ActionResult<PlacementStatusDto>> GetStatus(CancellationToken ct) =>
        Ok(await _placement.GetStatusAsync(User.GetUserId(), ct));

    /// <summary>Starts the placement test, or resumes an open one, and returns the first stage.</summary>
    /// <remarks>
    /// Returns a `PlacementStageDto`: the questions of ONE stage, plus `stageNumber`,
    /// `questionsAsked`, `maxQuestions` and `estimatedStagesRemaining` for a progress
    /// bar the child can trust.
    ///
    /// **Safe to press twice.** A second call resumes the open test at the stage
    /// awaiting an answer — it never discards the stages already answered.
    ///
    /// 400 when no track has been chosen yet (`GET /api/content/learner-type` first),
    /// or when the track has no level with active assessment questions.
    /// 409 once the learner is already placed in this track.
    /// </remarks>
    [HttpPost("start")]
    [ProducesResponseType(typeof(PlacementStageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [SwaggerExample(200, @"{
      ""attemptId"": 58,
      ""quizId"": 7,
      ""trackId"": 4,
      ""stageNumber"": 1,
      ""levelId"": 12,
      ""levelTitle"": ""تحليل الدوائر"",
      ""questionsAsked"": 3,
      ""maxQuestions"": 20,
      ""estimatedStagesRemaining"": 5,
      ""isComplete"": false,
      ""language"": ""ar"",
      ""languageFallbackApplied"": false,
      ""questions"": [
        {
          ""questionId"": 301,
          ""questionText"": ""ما قانون أوم؟"",
          ""questionType"": ""MultipleChoice"",
          ""difficulty"": ""Medium"",
          ""displayOrder"": 1,
          ""points"": 1,
          ""options"": [
            { ""optionId"": 3001, ""optionText"": ""V = I × R"", ""displayOrder"": 1 },
            { ""optionId"": 3002, ""optionText"": ""V = I ÷ R"", ""displayOrder"": 2 }
          ]
        }
      ]
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""اختر إن كنت طفلًا أو طالبًا جامعيًا أولًا من شاشة البداية"",""data"":null,""code"":""Validation""}")]
    [SwaggerExample(404, @"{""success"":false,""message"":""لا يوجد اختبار تحديد مستوى متاح حاليًا"",""data"":null,""code"":""NotFound""}")]
    [SwaggerExample(409, @"{""success"":false,""message"":""تم تحديد مستواك بالفعل في هذا المسار، لا يمكن إعادة اختبار تحديد المستوى"",""data"":null,""code"":""Conflict""}")]
    public async Task<ActionResult<PlacementStageDto>> Start(
        [FromQuery] string? language, CancellationToken ct)
    {
        var stage = await _placement.StartAsync(
            User.GetUserId(), Request.ResolveContentLanguage(language), ct);

        return Ok(stage);
    }

    /// <summary>Answers one stage and returns the next stage, or the final placement.</summary>
    /// <remarks>
    /// Send an answer for **every** question of the stage, right or wrong — the backend
    /// grades each against the key frozen when the stage was served. A missing answer is
    /// a 400 naming the gaps: a placement decision made from a partial stage would be
    /// wrong in a way the learner could not see.
    ///
    /// Then check `isComplete`:
    /// * `false` — `questions` holds the next stage. Post its answers to
    ///   `.../stages/{stageNumber + 1}/answer`.
    /// * `true` — `result` holds the placement: the level to start at, the levels the
    ///   test actually probed, and how many lessons it completed.
    ///
    /// **The levels below the placed one are marked complete** when the test showed the
    /// learner had mastered them, so the map reads as done rather than as homework they
    /// never did — and the lesson gate lets them straight in. Only levels the test
    /// actually PROBED are credited: a level the bisection skipped is one nobody
    /// checked, and writing off its lessons would tell the child they had finished work
    /// they never saw.
    ///
    /// `result.stoppedAtQuestionLimit` is true in the rare case the search ran out of
    /// questions before it converged; the placement is then the conservative end of what
    /// was still in doubt.
    ///
    /// **Safe to send twice.** Answering a stage that was already graded returns the
    /// stage actually waiting, rather than grading anything twice.
    ///
    /// 404 when the attempt is not one of YOURS — another learner's is reported exactly
    /// like one that does not exist. 409 when the stage has not started yet. 410 once the
    /// test has expired.
    /// </remarks>
    [HttpPost("attempts/{attemptId:long}/stages/{stageNumber:int}/answer")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(PlacementStageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status410Gone)]
    [SwaggerExample(200, @"{
      ""attemptId"": 58,
      ""quizId"": 7,
      ""trackId"": 4,
      ""stageNumber"": 6,
      ""questionsAsked"": 18,
      ""maxQuestions"": 20,
      ""estimatedStagesRemaining"": 0,
      ""isComplete"": true,
      ""result"": {
        ""levelId"": 9,
        ""levelTitle"": ""الدوائر المتسلسلة"",
        ""levelOrder"": 9,
        ""trackId"": 4,
        ""scorePercentage"": 66.67,
        ""passPercentage"": 75,
        ""placedAt"": ""2026-09-28T09:20:11.4210000Z"",
        ""questionsAsked"": 18,
        ""stoppedAtQuestionLimit"": false,
        ""lessonsCompleted"": 22,
        ""levels"": [
          { ""levelId"": 4, ""levelTitle"": ""أساسيات"", ""questionsAsked"": 3, ""correctAnswers"": 3, ""totalPoints"": 3, ""earnedPoints"": 3, ""scorePercentage"": 100, ""mastered"": true, ""assessed"": true, ""probed"": true },
          { ""levelId"": 9, ""levelTitle"": ""الدوائر المتسلسلة"", ""questionsAsked"": 3, ""correctAnswers"": 1, ""totalPoints"": 3, ""earnedPoints"": 1, ""scorePercentage"": 33.33, ""mastered"": false, ""assessed"": true, ""probed"": true }
        ]
      },
      ""language"": ""ar""
    }")]
    [SwaggerExample(400, @"{""success"":false,""message"":""يجب الإجابة على كل أسئلة المرحلة؛ الأسئلة بدون إجابة: 302"",""data"":null,""code"":""Validation""}")]
    [SwaggerExample(409, @"{""success"":false,""message"":""المرحلة رقم 3 لم تبدأ بعد؛ المرحلة الحالية هي رقم 2"",""data"":null,""code"":""Conflict""}")]
    [SwaggerExample(410, @"{""success"":false,""message"":""اختبار تحديد المستوى رقم 58 انتهت صلاحيته، برجاء بدء اختبار جديد"",""data"":null,""code"":""Gone""}")]
    public async Task<ActionResult<PlacementStageDto>> AnswerStage(
        long attemptId,
        int stageNumber,
        [FromBody] AnswerPlacementStageDto request,
        [FromQuery] string? language,
        CancellationToken ct)
    {
        var stage = await _placement.AnswerStageAsync(
            User.GetUserId(), attemptId, (short)stageNumber, request,
            Request.ResolveContentLanguage(language), ct);

        return Ok(stage);
    }
}
