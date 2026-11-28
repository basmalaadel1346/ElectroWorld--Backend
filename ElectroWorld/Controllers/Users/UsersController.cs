using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Common.Results;
using Shared.Users;
using UsersBL.DTOs;
using UsersBL.Interfaces;

namespace ElectroWorld.Controllers.Users;

[ApiController]
[Route("api/users")]
[Authorize] 
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class UsersController : ControllerBase
{
    private readonly IUserService _userService;
    public UsersController(IUserService userService) => _userService = userService;

    [HttpGet("me")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"id":"3fa85f64-5717-4562-b3fc-2c963f66afa6","email":"ahmed@example.com","fullName":"Ahmed Ali","role":"Parent","authProvider":"Email","age":35,"isActive":true,"createdAt":"2026-08-01T10:00:00Z","accountTypeRequired":false}}""")]
    [SwaggerExample(404, """{"success":false,"message":"المستخدم غير موجود","code":"NotFound"}""")]
    public async Task<IActionResult> GetMe(CancellationToken ct)
    {
        var userId = User.GetUserId();
        var result = await _userService.GetProfileAsync(userId, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<UserProfileResponse>.Ok(result.Value!))
            : NotFound(ApiResponse<UserProfileResponse>.Fail(result.Error!, ResultCodes.NotFound));
    }

    [HttpPut("me")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تم تحديث البيانات بنجاح","data":{"id":"3fa85f64-5717-4562-b3fc-2c963f66afa6","email":"ahmed@example.com","fullName":"Ahmed Ali","role":"Parent","authProvider":"Email","age":36,"isActive":true,"createdAt":"2026-08-01T10:00:00Z","accountTypeRequired":false}}""")]
    [SwaggerExample(400, """{"success":false,"message":"المستخدم غير موجود","code":"Validation"}""")]
    public async Task<IActionResult> UpdateMe([FromBody] UpdateProfileRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var result = await _userService.UpdateProfileAsync(userId, request, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<UserProfileResponse>.Ok(result.Value!, "تم تحديث البيانات بنجاح"))
            : BadRequest(ApiResponse<UserProfileResponse>.Fail(result.Error!, ResultCodes.Validation));
    }

    /// <summary>First login: choose Child or University Student. Once.</summary>
    /// <remarks>
    /// Show the chooser whenever the login response (or `GET /api/users/me`) says
    /// `accountTypeRequired: true` — every learner account until it chooses, existing
    /// accounts included.
    ///
    /// The choice is saved and every later login enters as the same type. It **cannot be
    /// changed from the app**: sending a different type afterwards is a `409`. Support
    /// changes it through a Platform admin.
    ///
    /// The age, when known, must fit the type: a child account 6–15, a university account
    /// 16 or over (configurable, `Users:*Age`; the server refuses to start with a gap
    /// between the two). Parents and admins have no account type (`400`).
    ///
    /// A learner who already has a current track of the other type (for example from before
    /// the account type existed) is asked to choose a track again:
    /// `trackSelectionRequired: true` on `GET /api/content/learner-type`.
    /// </remarks>
    [HttpPut("me/account-type")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status409Conflict)]
    [SwaggerExample(200, """{"success":true,"message":"تم حفظ نوع الحساب","data":{"id":"3fa85f64-5717-4562-b3fc-2c963f66afa6","email":"sara@example.com","fullName":"Sara Ali","role":"Child","authProvider":"Email","age":19,"isActive":true,"createdAt":"2026-08-01T10:00:00Z","accountType":"UniversityStudent","accountTypeRequired":false}}""")]
    [SwaggerExample(409, """{"success":false,"message":"نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق. تواصل مع الدعم لو محتاج تغييره.","code":"Conflict"}""")]
    public async Task<IActionResult> ChooseAccountType([FromBody] ChooseAccountTypeRequest request, CancellationToken ct)
    {
        var result = await _userService.ChooseAccountTypeAsync(User.GetUserId(), request, ct);

        if (result.IsSuccess)
            return Ok(ApiResponse<UserProfileResponse>.Ok(result.Value!, "تم حفظ نوع الحساب"));

        var body = ApiResponse<UserProfileResponse>.Fail(result.Error!, result.Reason ?? result.Code ?? ResultCodes.Validation);

        return result.Code switch
        {
            Shared.Common.Results.ResultCodes.Conflict => Conflict(body),
            Shared.Common.Results.ResultCodes.NotFound => NotFound(body),
            _ => BadRequest(body)
        };
    }
}
