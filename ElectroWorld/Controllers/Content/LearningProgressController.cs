using ContentBL.DTOs;
using ContentBL.Interfaces;
using ElectroWorld.Api;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Common.Results;
using Shared.Content;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

[ApiController]
[Route("api/content")]
[Authorize] // Any authenticated user (Parent or Learner) can record and view their own progress.
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class LearningProgressController : ControllerBase
{
    private readonly ILearningProgressService _service;
    private readonly ILessonUnlockGate _lessonLock;

    public LearningProgressController(ILearningProgressService service, ILessonUnlockGate lessonLock)
    {
        _service = service;
        _lessonLock = lessonLock;
    }

    /// <summary>All completed lesson IDs for the current user (extracted from the token),
    ///used by clients to render checkmarks and unlocked lessons.
    ///</summary>
    [HttpGet("progress")]
    [ProducesResponseType(typeof(ApiResponse<List<int>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[5,6,9]}""")]
    public async Task<IActionResult> GetCompleted(CancellationToken ct)
    {
        var userId = User.GetUserId();
        var result = await _service.GetCompletedLessonIdsAsync(userId, ct);
        return Ok(ApiResponse<List<int>>.Ok(result.Value!));
    }

    /// <summary>Completion status of a specific lesson for the current user.</summary>
    [HttpGet("lessons/{lessonId:int}/progress")]
    [ProducesResponseType(typeof(ApiResponse<LessonProgressStatusResponse>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"lessonId":5,"isCompleted":true,"completedAt":"2026-09-10T14:00:00Z"}}""")]
    public async Task<IActionResult> GetForLesson(int lessonId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        // A draft lesson is a 404 here like everywhere else a learner looks.
        return this.From(await _service.GetLessonProgressAsync(userId, lessonId, ct));
    }

    /// <summary>Marks a lesson as completed for the current user, awarding sparks and extending the daily streak.</summary>
    /// <remarks>
    /// **Idempotent**: if the lesson is already completed, returns `200` without inserting a
    /// duplicate row (enforced by `Unique(UserId, LessonId)`) or granting duplicate rewards —
    /// a lesson pays out only once regardless of retries.
    ///
    /// The response includes `rewards` (sparks earned, updated streak, and any streak freezes
    /// spent) in the same call so the client can animate the rewards bar without an extra request.
    ///
    /// A **locked** lesson is a `403` carrying the same message `GET /api/content/lessons/{id}`
    /// returns: the next lesson opens only after the previous lesson's quiz is passed. Nothing
    /// is recorded, no Sparks are paid, and the next lesson stays shut.
    /// </remarks>
    [HttpPost("lessons/{lessonId:int}/progress")]
    [ProducesResponseType(typeof(ApiResponse<LessonProgressResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonProgressResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<LessonProgressResponse>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<LessonProgressResponse>), StatusCodes.Status404NotFound)]
    [SwaggerExample(403, """{"success":false,"message":"لازم تنجح في اختبار الدرس اللي قبله الأول عشان تفتح الدرس ده.","code":"Forbidden"}""")]
    [SwaggerExample(200, """{"success":true,"message":"تم تسجيل إكمال الدرس بنجاح","data":{"lessonId":5,"completedAt":"2026-09-10T14:00:00Z","rewards":{"sparksEarned":5,"sparksBalance":150,"currentStreakDays":4,"longestStreakDays":9,"streakExtendedToday":true,"freezesSpent":0,"freezesAvailable":1,"lines":[{"reason":"LessonCompleted","sparks":5,"message":"‏+5 شرارة لإنهاء الدرس"}]}}}""")]
    [SwaggerExample(400, """{"success":false,"message":"الدرس غير موجود","code":"Validation"}""")]
    public async Task<IActionResult> MarkComplete(int lessonId, CancellationToken ct)
    {
        var userId = User.GetUserId();

        // The padlock, before anything is recorded. This endpoint used to mark a lesson
        // complete, pay its Sparks and open the next lesson for a learner who could not even
        // open it — the 403 existed only on GET /api/content/lessons/{id}.
        var lessonLock = await _lessonLock.CheckAsync(LessonGateActor.From(User, userId), lessonId, ct);

        if (!lessonLock.IsUnlocked)
            return StatusCode(
                StatusCodes.Status403Forbidden,
                ApiResponse<LessonProgressResponse>.Fail(lessonLock.Message, ResultCodes.Forbidden));

        var result = await _service.MarkLessonCompleteAsync(userId, lessonId, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<LessonProgressResponse>.Ok(result.Value!, "تم تسجيل إكمال الدرس بنجاح"))
            : this.Failure<LessonProgressResponse>(result);
    }

    /// <summary>Checks whether a specific lesson is unlocked or locked for the learner.</summary>
    /// <remarks>
    /// A learner unlocks the next lesson only after passing the previous lesson's quiz in the
    /// same level. The first lesson in a level is always unlocked, and a lesson with no active
    /// quiz counts as passed so a missing quiz never blocks course progression.
    ///
    /// When locked, the response identifies the prerequisite lesson ID, title, and a user-facing
    /// message. `reason` is a machine-readable code suitable for client switching:
    /// `Unlocked` | `PreviousLessonQuizNotPassed` | `ChapterAlreadyComplete`. Draft or hidden
    /// lessons return `404`.
    ///
    /// **Note:** This is a read-only check; actual access enforcement happens on
    /// `GET /api/content/lessons/{id}`, which returns `403` while locked.
    /// </remarks>
    [HttpGet("lessons/{lessonId:int}/access")]
    [ProducesResponseType(typeof(ApiResponse<LessonAccessResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonAccessResponse>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"lessonId":6,"isUnlocked":false,"isCompleted":false,"requiredLessonId":5,"requiredLessonTitle":"ما هي الكهرباء","reason":"PreviousLessonQuizNotPassed","message":"لازم تنجح في اختبار درس \"ما هي الكهرباء\" الأول عشان تفتح الدرس ده."}}""")]
    [SwaggerExample(404, """{"success":false,"message":"الدرس غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> GetLessonAccess(int lessonId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var result = await _service.GetLessonAccessAsync(userId, lessonId, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<LessonAccessResponse>.Ok(result.Value!))
            : NotFound(ApiResponse<LessonAccessResponse>.Fail(result.Error!, ResultCodes.NotFound));
    }

    /// <summary>Checks lock status for all published lessons in a level at once, for rendering the level screen.</summary>
    /// <remarks>
    /// Returns the ordered lock state for every published lesson in the level in a single call
    /// instead of querying per lesson (executes only two database queries regardless of lesson count).
    /// </remarks>
    [HttpGet("levels/{levelId:int}/access")]
    [ProducesResponseType(typeof(ApiResponse<List<LessonAccessResponse>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"lessonId":5,"isUnlocked":true,"isCompleted":true,"reason":"Unlocked","message":"الدرس متاح، يلا نبدأ!"},{"lessonId":6,"isUnlocked":false,"isCompleted":false,"requiredLessonId":5,"requiredLessonTitle":"ما هي الكهرباء","reason":"PreviousLessonQuizNotPassed","message":"لازم تنجح في اختبار درس \"ما هي الكهرباء\" الأول عشان تفتح الدرس ده."}]}""")]
    public async Task<IActionResult> GetLevelAccess(int levelId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var result = await _service.GetLevelAccessAsync(userId, levelId, ct);

        return Ok(ApiResponse<List<LessonAccessResponse>>.Ok(result.Value!));
    }
}
