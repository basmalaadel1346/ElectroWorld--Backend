using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentBL.Services;
using ElectroWorld.Api;
using Microsoft.AspNetCore.OutputCaching;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Common.Results;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

[ApiController]
[Route("api/content")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class LessonsController : ControllerBase
{
    private readonly ILessonService _service;
    private readonly ILearningProgressService _progress;

    public LessonsController(ILessonService service, ILearningProgressService progress)
    {
        _service = service;
        _progress = progress;
    }

    /// <summary> Lessons for a specific level, sorted by SortOrder.</summary>
    /// <remarks>
    /// **Who sees what.** The admins responsible for the level (the Platform admin, or the
    /// University admin of its subject's university) get every lesson — drafts and hidden
    /// ones included, with `status`. Everyone else — learners, parents, and admins of other
    /// universities — gets only the lessons a learner may see; a level with none is an
    /// empty list, exactly like a level that does not exist.
    /// </remarks>
    [HttpGet("levels/{levelId:int}/lessons")]
    [ProducesResponseType(typeof(ApiResponse<List<LessonSummaryResponse>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"id":5,"levelId":1,"title":"مقدمة عن الدائرة الكهربية","sortOrder":1,"isPublished":true,"lessonType":"lesson","createdAt":"2026-08-05T09:00:00Z","status":"Published","publishedAt":"2026-08-06T10:12:00Z"}]}""")]
    public async Task<IActionResult> GetByLevel(int levelId, CancellationToken ct)
    {
        var result = await _service.GetByLevelIdAsync(levelId, Actor(), ct);
        return Ok(ApiResponse<List<LessonSummaryResponse>>.Ok(result.Value!));
    }

    /// <summary>Only published lessons (IsPublished = true) from all levels, sorted first by level 
    /// and then by lesson order—for use in the Home Feed filters.</summary>
    [HttpGet("lessons/published")]
    [ProducesResponseType(typeof(ApiResponse<List<LessonHomeResponse>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"lessonId":5,"levelName":"كوكب الكهرباء","lessonName":"ما هي الكهرباء","isFirstLevelLesson":true,"lessonType":"lesson","lessonStatus":"completed"},{"lessonId":6,"levelName":"كوكب الكهرباء","lessonName":"الدائرة الكهربية","isFirstLevelLesson":false,"lessonType":"lesson","lessonStatus":"inProgress"}]}""")]
    public async Task<IActionResult> GetPublished(CancellationToken ct)
    {
        var userId = User.GetUserId();

        var result = await _service.GetPublishedAsync(userId, ct);
        return Ok(ApiResponse<List<LessonHomeResponse>>.Ok(result.Value!));
    }

    /// <summary>Full lesson details along with its ordered content blocks.</summary>
    /// <remarks>
    /// A lesson remains locked until the child successfully passes the test for the preceding lesson within the same level.
    /// The first lesson of any level is always unlocked. If a lesson is locked, the system returns a 403 status code,
    /// along with a clear reason and the name of the required prerequisite lesson. You should call GET .../access
    /// first to check the status before displaying the screen.
    ///
    /// This locking mechanism applies only to children; administrators and parents can view any published lesson.
    ///
    /// **Drafts.** A draft (or hidden) lesson is a 404 for everyone except the admins
    /// responsible for it — learners, parents, and admins of other universities alike.
    /// </remarks>
    [HttpGet("lessons/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<LessonDetailResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonDetailResponse>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<LessonDetailResponse>), StatusCodes.Status404NotFound)]
    [SwaggerExample(403, """{"success":false,"message":"لازم تنجح في اختبار درس \"ما هي الكهرباء\" الأول عشان تفتح الدرس ده.","code":"Forbidden"}""")]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"id":5,"levelId":1,"title":"مقدمة عن الدائرة الكهربية","sortOrder":1,"isPublished":true,"lessonType":"lesson","createdAt":"2026-08-05T09:00:00Z","contents":[{"id":10,"lessonId":5,"contentTypeId":1,"contentTypeName":"Text","content":"الدائرة الكهربية بتتكون من...","sortOrder":1},{"id":11,"lessonId":5,"contentTypeId":2,"contentTypeName":"Image","mediaUrl":"/uploads/lessons/8f1c2b3a.png","sortOrder":2}],"status":"Published"}}""")]
    [SwaggerExample(404, """{"success":false,"message":"الدرس غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> GetDetail(int id, CancellationToken ct)
    {
        // Locking applies only to children. Admins review content and parents monitor progress; neither has learner progress tracked against them.
        if (User.IsInRole(AppRoles.Child))
        {
            var access = await _progress.GetLessonAccessAsync(User.GetUserId(), id, ct);

            if (access.IsSuccess && !access.Value!.IsUnlocked)
                return StatusCode(
                    StatusCodes.Status403Forbidden,
                    ApiResponse<LessonDetailResponse>.Fail(access.Value.Message, ResultCodes.Forbidden));
        }

        return this.From(await _service.GetDetailAsync(id, Actor(), ct));
    }

    /// <summary>Creates a new lesson, automatically assigning <c>SortOrder</c> as the last order in the level + 1.
    /// Do not include <c>SortOrder</c> in the request body.
    /// </summary> 
    [HttpPost("lessons")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LessonSummaryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonSummaryResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم إنشاء الدرس بنجاح","data":{"id":6,"levelId":1,"title":"القياسات الكهربية","sortOrder":2,"isPublished":false,"lessonType":"lesson","createdAt":"2026-09-10T10:00:00Z","status":"Draft"}}""")]
    [SwaggerExample(404, """{"success":false,"message":"المستوى المحدد غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> Create([FromBody] CreateLessonRequest request, CancellationToken ct)
    {
        return this.From(await _service.CreateAsync(request, Actor(), ct), "تم إنشاء الدرس بنجاح");
    }

    /// <summary>This only modifies the lesson data;
    /// the order does not change here,
    /// even if you alter the level (it will be determined automatically at the end of the new level).
    /// To change the order, use Reorder.
    /// </summary>
    [HttpPut("lessons/{id:int}")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LessonSummaryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonSummaryResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم تعديل الدرس بنجاح","data":{"id":6,"levelId":1,"title":"القياسات الكهربية - محدّث","description":"وصف جديد","sortOrder":2,"isPublished":false,"lessonType":"lesson","createdAt":"2026-09-10T10:00:00Z","status":"Draft"}}""")]
    [SwaggerExample(404, """{"success":false,"message":"الدرس غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateLessonRequest request, CancellationToken ct)
    {
        return this.From(await _service.UpdateAsync(id, request, Actor(), ct), "تم تعديل الدرس بنجاح");
    }

    /// <summary>Publish a lesson, or withdraw it.</summary>
    /// <remarks>
    /// `isPublished: true` → **Published** (students see it). `false` → **Draft** if it was
    /// never published, otherwise **Hidden**: hidden from students like a draft, its quiz
    /// hidden with it, and every learner's progress in it kept. The response's
    /// `affectedLearners` says how many learners have progress in a lesson you just hid.
    ///
    /// Nothing is ever published automatically: this endpoint publishes one lesson, and
    /// <c>PATCH levels/{levelId}/lessons/publish</c> publishes a chapter's drafts at once.
    /// </remarks>
    [HttpPatch("lessons/{id:int}/publish")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LessonSummaryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonSummaryResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم نشر الدرس","data":{"id":6,"levelId":1,"title":"القياسات الكهربية","sortOrder":2,"isPublished":true,"lessonType":"lesson","createdAt":"2026-09-10T10:00:00Z","status":"Published","publishedAt":"2026-09-12T08:00:00Z"}}""")]
    [SwaggerExample(404, """{"success":false,"message":"الدرس غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> SetPublished(int id, [FromBody] SetPublishedRequest request, CancellationToken ct)
    {
        return this.From(await _service.SetPublishedAsync(id, request.IsPublished, Actor(), ct),
            request.IsPublished ? "تم نشر الدرس" : "تم إخفاء الدرس");
    }
    
    /// <summary>Publish every Draft lesson of a chapter at once (optionally one reference's only).</summary>
    /// <remarks>
    /// Body `{ "referenceId": 7 }` to publish only that reference's drafts, or `{}` for the
    /// whole chapter. Each lesson goes through the same rules as
    /// `PATCH /api/content/lessons/{id}/publish`: `status` becomes `Published` and
    /// `publishedAt` is stamped. **Hidden lessons stay hidden** — they were withdrawn on
    /// purpose; `hiddenLessonsLeft` says how many were left alone. Calling it again
    /// publishes nothing new (`publishedCount: 0`).
    ///
    /// Same scope as the single publish: a chapter outside the caller's university is a
    /// `404`. A `referenceId` the chapter's subject does not use is a `400`.
    /// </remarks>
    [HttpPatch("levels/{levelId:int}/lessons/publish")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<PublishLevelLessonsResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<PublishLevelLessonsResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<PublishLevelLessonsResponse>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم نشر 3 دروس","data":{"levelId":41,"referenceId":7,"publishedCount":3,"publishedLessonIds":[101,102,104],"hiddenLessonsLeft":1}}""")]
    [SwaggerExample(404, """{"success":false,"message":"المستوى غير موجود","data":null,"code":"NotFound"}""")]
    public async Task<IActionResult> PublishLevel(
        int levelId, [FromBody] PublishLevelLessonsRequest? request, CancellationToken ct)
    {
        var result = await _service.PublishLevelAsync(levelId, request ?? new PublishLevelLessonsRequest(), Actor(), ct);

        return this.From(result, result.IsSuccess ? $"تم نشر {result.Value!.PublishedCount} دروس" : null);
    }

    /// <summary>Delete a lesson — only a draft nobody has started.</summary>
    /// <remarks>
    /// A lesson that was ever published, or that any learner has progress in, cannot be
    /// deleted (`409`): hide it instead (`PATCH .../publish` with `false`). Deleting it would
    /// delete their progress with it. The 409's `code` says which: `Published` or
    /// `HasLearners` — either way, offer "hide".
    /// </remarks>
    [HttpDelete("lessons/{id:int}")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم مسح الدرس بنجاح"}""")]
    [SwaggerExample(409, """{"success":false,"message":"مينفعش تمسح درس اتنشر قبل كده أو فيه طلاب بدأوه. اخفيه بدل ما تمسحه (PATCH .../publish بـ false).","code":"Published"}""")]
    [SwaggerExample(404, """{"success":false,"message":"الدرس غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        return this.From(await _service.DeleteAsync(id, Actor(), ct), "تم مسح الدرس بنجاح");
    }

    
    [HttpPut("levels/{levelId:int}/lessons/order")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<List<LessonSummaryResponse>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<List<LessonSummaryResponse>>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [SwaggerExample(400, """{"success":false,"message":"لازم تبعت الترتيب كامل؛ العناصر الناقصة: 7","code":"Validation"}""")]
    public async Task<IActionResult> Reorder(int levelId, [FromBody] ReorderLessonsRequest request, CancellationToken ct)
    {
        return this.From(await _service.ReorderAsync(levelId, request, Actor(), ct), "تم تعديل الترتيب بنجاح");
    }

    private ContentActor Actor() => ContentActor.From(User, User.GetUserId());
}
