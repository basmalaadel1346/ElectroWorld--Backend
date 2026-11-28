using ContentBL.DTOs;
using ContentBL.Interfaces;
using ElectroWorld.Api;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

/// <summary>
/// Chapters: levels on the university learning track.
///
/// In a course like Circuits 1, each level is a chapter offered through three sources —
/// book, section, and lecture slides. **All three cover the same material**, so completing
/// any one completes the chapter, while the other two remain open for review without being
/// required.
///
/// This is also where a university student can self-declare completing a chapter without
/// taking a placement/skip test (for material already covered in university lectures).
/// Recorded as unverified (`isSelfDeclared: true`) and can be revoked at any time.
///
/// Client flow:
///   GET    /api/content/chapters                        → Chapter map
///   POST   /api/content/chapters/{levelId}/complete     → Declare chapter completed
///   DELETE /api/content/chapters/{levelId}/complete     → Revoke self-declared completion
/// </summary>
[ApiController]
[Route("api/content/chapters")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class ChaptersController : ControllerBase
{
    private readonly IChapterService _service;
    public ChaptersController(IChapterService service) => _service = service;

    /// <summary>Track chapter map: completed progress and available sources per chapter.</summary>
    /// <remarks>
    /// A single call renders the entire course screen.
    ///
    /// `trackId` is optional — when omitted, returns the map for the learner's current track.
    ///
    /// `usesChapters = false` indicates a standard track (such as the kids' track), and
    /// `sources` will be empty so the client renders a standard level list. Returns 200 instead
    /// of 400 so clients do not need to check the track type beforehand.
    ///
    /// `allowsSelfDeclaredSkip` tells the client whether to display the "Mark as completed" button.
    ///
    /// Per chapter: `isUnlocked` means the previous chapter is completed, and `sources` tracks
    /// each source independently (`3/5`). Sources with no published lessons are omitted to avoid
    /// empty tabs.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ChapterMapResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ChapterMapResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"trackId":4,"trackCode":"circuits-1","trackTitle":"دوائر كهربية 1","usesChapters":true,"allowsSelfDeclaredSkip":true,"chapters":[{"levelId":11,"title":"قوانين كيرشوف","order":1,"isCompleted":true,"completedVia":"slides","isSelfDeclared":false,"completedAt":"2026-09-20T10:15:00Z","isUnlocked":true,"sources":[{"source":"book","lessonCount":5,"completedLessonCount":0,"isComplete":false},{"source":"section","lessonCount":3,"completedLessonCount":0,"isComplete":false},{"source":"slides","lessonCount":4,"completedLessonCount":4,"isComplete":true}],"references":[]},{"levelId":12,"title":"العابرات من الدرجة الأولى","order":2,"isCompleted":true,"completedVia":"self","isSelfDeclared":true,"completedAt":"2026-09-21T08:00:00Z","isUnlocked":true,"sources":[{"source":"book","lessonCount":6,"completedLessonCount":0,"isComplete":false},{"source":"slides","lessonCount":5,"completedLessonCount":0,"isComplete":false}],"references":[]},{"levelId":13,"title":"العابرات من الدرجة التانية","order":3,"isCompleted":false,"isSelfDeclared":false,"isUnlocked":true,"sources":[{"source":"book","lessonCount":7,"completedLessonCount":2,"isComplete":false},{"source":"slides","lessonCount":6,"completedLessonCount":0,"isComplete":false}],"references":[]}]}}""")]
    [SwaggerExample(400, """{"success":false,"message":"لازم تختار المسار الأول من PUT /api/content/learner-type","code":"Validation"}""")]
    public async Task<IActionResult> GetMap([FromQuery] int? trackId, CancellationToken ct)
    {
        var result = await _service.GetMapAsync(User.GetUserId(), trackId, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<ChapterMapResponse>.Ok(result.Value!))
            : this.Failure<ChapterMapResponse>(result);
    }

    /// <summary>Self-declare a chapter as completed without a test or lessons.</summary>
    /// <remarks>
    /// **Intentional self-declared skip.** No test or verification is required: designed for
    /// university students who already studied the chapter in lectures before using the app.
    ///
    /// Recorded with `completedVia: "self"` and `isSelfDeclared: true` so progress reports can
    /// distinguish unverified self-declarations from earned completions.
    ///
    /// Unlocks the next chapter while keeping this chapter's lessons accessible for review.
    ///
    /// **Idempotent**: calling again on an already-completed chapter creates no duplicate record
    /// and returns the existing state.
    ///
    /// Returns `400` if the track does not allow self-declared skips (disabled on kids' tracks)
    /// or if the learner is not enrolled in the track.
    ///
    /// For **verified** skipping, use the level-skip test:
    /// `POST /api/level-skip/{levelId}/start`
    /// </remarks>
    [HttpPost("{levelId:int}/complete")]
    [ProducesResponseType(typeof(ApiResponse<ChapterCompletionResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ChapterCompletionResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"levelId":12,"isCompleted":true,"completedVia":"self","isSelfDeclared":true,"completedAt":"2026-09-28T09:00:00Z","message":"تمام، سجّلنا إنك خلصت الشابتر ده. تقدر تلغي ده في أي وقت."}}""")]
    [SwaggerExample(400, """{"success":false,"message":"المسار ده مابيسمحش بتخطي المستويات بقرار المتعلم","code":"Validation"}""")]
    public async Task<IActionResult> DeclareComplete(int levelId, CancellationToken ct)
    {
        var result = await _service.DeclareCompleteAsync(User.GetUserId(), levelId, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<ChapterCompletionResponse>.Ok(result.Value!))
            : this.Failure<ChapterCompletionResponse>(result);
    }

    /// <summary>Revoke a self-declared chapter completion and reset the chapter to open.</summary>
    /// <remarks>
    /// Self-declared completions can be revoked at any time if the student decides to study
    /// the chapter after all.
    ///
    /// Verified completions earned through lessons, a level-skip test, or placement **cannot
    /// be revoked here** (returns `400`) to prevent accidentally wiping real progress.
    ///
    /// **Idempotent**: calling on a chapter that is not completed returns `200` with
    /// `isCompleted: false`.
    /// </remarks>
    [HttpDelete("{levelId:int}/complete")]
    [ProducesResponseType(typeof(ApiResponse<ChapterCompletionResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ChapterCompletionResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"levelId":12,"isCompleted":false,"isSelfDeclared":false,"message":"لغينا التخطي. الشابتر رجع مفتوح من أوله."}}""")]
    [SwaggerExample(400, """{"success":false,"message":"الشابتر ده خلصته فعلًا، مش تخطي - مش بيتلغى","code":"Validation"}""")]
    public async Task<IActionResult> RevokeSelfDeclared(int levelId, CancellationToken ct)
    {
        var result = await _service.RevokeSelfDeclaredAsync(User.GetUserId(), levelId, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<ChapterCompletionResponse>.Ok(result.Value!))
            : this.Failure<ChapterCompletionResponse>(result);
    }
}
