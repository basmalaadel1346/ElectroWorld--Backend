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
[Route("api/content/levels")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class LevelsController : ControllerBase
{
    private readonly ILevelService _service;
    public LevelsController(ILevelService service) => _service = service;

    /// <summary>Get all levels available to learners in order.</summary>
    /// <remarks>
    /// Shared content that doesn't change often is cached on the server for one minute.
    /// Any edits /// made by an admin will appear within that minute.
    /// 
    /// **Only what a learner may see** — a chapter is shown if it has a published lesson,
    /// in a subject that is not a draft and a university that is active. Because it is
    /// cached for everyone, it never depends on who asks. Admins list every level of a
    /// subject (drafts, empty and archived ones included) with
    /// `GET /api/content/levels/admin?trackId=`.
    /// </remarks>
    [HttpGet]
    [OutputCache(PolicyName = ResponseCachingPolicies.PublicContent)]
    [ProducesResponseType(typeof(ApiResponse<List<LevelResponse>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"id":1,"title":"مقدمة في الكهرباء","description":"مفاهيم أساسية","order":1},{"id":2,"title":"الدوائر البسيطة","description":null,"order":2}]}""")]
    public async Task<IActionResult> GetAll(CancellationToken ct)
    {
        var result = await _service.GetAllAsync(ct);
        return Ok(ApiResponse<List<LevelResponse>>.Ok(result.Value!));
    }

    [HttpGet("{id:int}")]
    [OutputCache(PolicyName = ResponseCachingPolicies.PublicContent)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"id":1,"title":"مقدمة في الكهرباء","description":"مفاهيم أساسية","order":1}}""")]
    [SwaggerExample(404, """{"success":false,"message":"المستوى غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        var result = await _service.GetByIdAsync(id, ct);
        return result.IsSuccess
            ? Ok(ApiResponse<LevelResponse>.Ok(result.Value!))
            : NotFound(ApiResponse<LevelResponse>.Fail(result.Error!, ResultCodes.NotFound));
    }

    /// <summary>Admin: every level of one subject (track), with its state and learner count.</summary>
    /// <remarks>
    /// For the admins responsible for the subject only — another university's subject is a
    /// 404. Includes levels with no published lesson and archived ones, which the learner
    /// endpoints never show. Not cached.
    /// </remarks>
    [HttpGet("admin")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<List<LevelResponse>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<List<LevelResponse>>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"id":41,"title":"Chapter 1: Basic Laws","description":null,"order":1,"trackId":12,"isArchived":false,"learnerCount":37}]}""")]
    public async Task<IActionResult> GetForAdmin([FromQuery] int trackId, CancellationToken ct) =>
        this.From(await _service.GetForAdminAsync(trackId, Actor(), ct));

    /// <summary>It will be assigned an automatic order value:
    /// the last order value in the same path + 1. Do not include 'Order' in the request body.
    /// </summary>   
    /// <remarks>
    /// Send `trackId` — the subject (or the kids track) the level belongs to. Omitted, the
    /// level joins the kids track, as every level did before (Platform admin only). A
    /// University admin may create levels only in their own university's subjects.
    /// </remarks>
    [HttpPost]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم إنشاء المستوى بنجاح","data":{"id":3,"title":"المستشعرات","description":null,"order":3,"trackId":1,"isArchived":false,"learnerCount":0}}""")]
    [SwaggerExample(404, """{"success":false,"message":"المادة المحددة غير موجودة","code":"NotFound"}""")]
    public async Task<IActionResult> Create([FromBody] CreateLevelRequest request, CancellationToken ct) =>
        this.From(await _service.CreateAsync(request, Actor(), ct), "تم إنشاء المستوى بنجاح");

    /// <summary>Only the level data is modified—the order does not change here; use Reorder instead.</summary>
    [HttpPut("{id:int}")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم تعديل المستوى بنجاح","data":{"id":1,"title":"مقدمة في الكهرباء - محدّث","description":"وصف جديد","order":1}}""")]
    [SwaggerExample(404, """{"success":false,"message":"المستوى غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateLevelRequest request, CancellationToken ct)
    {
        return this.From(await _service.UpdateAsync(id, request, Actor(), ct), "تم تعديل المستوى بنجاح");
    }

    /// <summary>Delete a level — only one no learner has started.</summary>
    /// <remarks>
    /// A level with any learner progress or completion is a `409` with `code: "HasLearners"`:
    /// archive it instead (`PATCH .../archive`). Completed progress never regresses, and
    /// deleting the chapter would delete it.
    /// </remarks>
    [HttpDelete("{id:int}")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [SwaggerExample(200, """{"success":true,"message":"تم مسح المستوى بنجاح"}""")]
    [SwaggerExample(400, """{"success":false,"message":"مينفعش تمسح المستوى ده لأن فيه دروس مرتبطة بيه، امسح الدروس الأول","code":"Validation"}""")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        return this.From(await _service.DeleteAsync(id, Actor(), ct), "تم مسح المستوى بنجاح");
    }
    
    /// <summary>Archive a level (or bring it back).</summary>
    /// <remarks>
    /// Archived: gone from the chapter map of every learner who had not started it; still
    /// there, with their progress, for everyone who had. The way to retire a chapter
    /// students have used.
    /// </remarks>
    [HttpPatch("{id:int}/archive")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LevelResponse>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetArchived(int id, [FromBody] SetArchivedRequest request, CancellationToken ct) =>
        this.From(await _service.SetArchivedAsync(id, request.IsArchived, Actor(), ct),
            request.IsArchived ? "تم أرشفة المستوى" : "تم إرجاع المستوى من الأرشيف");
    /// <summary>Reorders levels based on a provided list of unique IDs.</summary>
    /// <remarks>
    /// Provide all level IDs for a single path (subject) — each ID exactly once — in the desired
    /// order. This operation is idempotent; an incomplete list or one containing duplicates returns
    /// a `400` error.
    /// A list from a single track reorders that track only (any admin responsible for it). A list
    /// mixing tracks is restricted to the Platform admin.
    /// </remarks>
    [HttpPut("order")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<List<LevelResponse>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<List<LevelResponse>>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [SwaggerExample(400, """{"success":false,"message":"لازم تبعت الترتيب كامل؛ العناصر الناقصة: 3","code":"Validation"}""")]
    public async Task<IActionResult> Reorder([FromBody] ReorderLevelsRequest request, CancellationToken ct)
    {
        return this.From(await _service.ReorderAsync(request, Actor(), ct), "تم تعديل الترتيب بنجاح");
    }
    private ContentActor Actor() => ContentActor.From(User, User.GetUserId());
}
