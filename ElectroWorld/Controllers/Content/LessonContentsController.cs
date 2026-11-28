using ElectroWorld.Api;
using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentBL.Services;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

[ApiController]
[Route("api/content")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class LessonContentsController : ControllerBase
{
    private readonly ILessonContentService _service;
    public LessonContentsController(ILessonContentService service) => _service = service;

    /// <summary>Automatically assigns a SortOrder value equal to the last SortOrder in the same lesson + 1.
    /// Do not include SortOrder in the request body.
    /// </summary>  
    [HttpPost("lessons/{lessonId:int}/contents")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LessonContentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonContentResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم إضافة المحتوى بنجاح","data":{"id":12,"lessonId":5,"contentTypeId":1,"contentTypeName":"Text","content":"معلومة إضافية عن المقاومة الكهربية","mediaUrl":null,"sortOrder":3}}""")]
    [SwaggerExample(404, """{"success":false,"message":"الدرس غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> Create(int lessonId, [FromBody] CreateLessonContentRequest request, CancellationToken ct)
    {
        var result = await _service.CreateAsync(lessonId, request, Actor(), ct);
        return result.IsSuccess
            ? Ok(ApiResponse<LessonContentResponse>.Ok(result.Value!, "تم إضافة المحتوى بنجاح"))
            : this.Failure<LessonContentResponse>(result);
    }

    /// <summary>Updates a content block by <c>contentId</c> alone — <c>lessonId</c> is not required.</summary>
    /// <remarks>Sort order is unchanged here; use <c>PUT /api/content/lessons/{lessonId}/contents/order</c> to reorder.</remarks>
    [HttpPut("contents/{contentId:int}")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse<LessonContentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonContentResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم تعديل المحتوى بنجاح","data":{"id":12,"lessonId":5,"contentTypeId":2,"contentTypeName":"Image","content":null,"mediaUrl":"/uploads/lessons/8f1c2b3a.png","sortOrder":3}}""")]
    [SwaggerExample(404, """{"success":false,"message":"عنصر المحتوى غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> Update(int contentId, [FromBody] UpdateLessonContentRequest request, CancellationToken ct)
    {
        var result = await _service.UpdateAsync(contentId, request, Actor(), ct);
        return result.IsSuccess
            ? Ok(ApiResponse<LessonContentResponse>.Ok(result.Value!, "تم تعديل المحتوى بنجاح"))
            : this.Failure<LessonContentResponse>(result);
    }

    /// <summary>Deletes the content block by <c>contentId</c> alone — <c>lessonId</c> is not required.</summary>
    [HttpDelete("contents/{contentId:int}")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تم مسح المحتوى بنجاح"}""")]
    [SwaggerExample(404, """{"success":false,"message":"عنصر المحتوى غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> Delete(int contentId, CancellationToken ct)
    {
        var result = await _service.DeleteAsync(contentId, Actor(), ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok("تم مسح المحتوى بنجاح"))
            : this.Failure(result);
    }

    /// <summary>Orders lesson content elements according to a provided list of IDs.</summary>
    /// <remarks>
    /// Submit all lesson element IDs—each exactly once—in the desired order.
    ///   An incomplete list or one containing duplicates will be rejected with a 400 error.
    /// </remarks>
    [HttpPut("lessons/{lessonId:int}/contents/order")]
    [Authorize(Roles = AppRoles.AnyAdmin)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reorder(
        int lessonId, [FromBody] ReorderLessonContentsRequest request, CancellationToken ct)
    {
        var result = await _service.ReorderAsync(lessonId, request, Actor(), ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok("تم تعديل الترتيب بنجاح"))
            : this.Failure(result);
    }

    // A University admin may edit only their own university's lessons; another
    // university's content block reads as missing (ContentAccess).
    private ContentActor Actor() => ContentActor.From(User, User.GetUserId());
}
