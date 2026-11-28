using ElectroWorld.Api;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;
using UsersBL.DTOs;
using UsersBL.Interfaces;

namespace ElectroWorld.Controllers.Users;

/// <summary>
/// Platform admin: finding accounts, and account changes a learner cannot make
/// themselves — today the account type, which is fixed after the first-login choice and
/// changed only on Support's request, with its full history.
///
/// Platform admins only: a University admin, a parent or a learner gets `403`. These
/// endpoints span every account on the platform, not one university.
/// </summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = AppRoles.Admin)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
public class AdminUsersController : ControllerBase
{
    private readonly IUserService _users;
    private readonly IAdminUserService _admin;

    public AdminUsersController(IUserService users, IAdminUserService admin)
    {
        _users = users;
        _admin = admin;
    }

    /// <summary>Platform admin: list accounts, filtered and paged, newest first.</summary>
    /// <remarks>
    /// Every filter is optional and they combine:
    ///
    /// * `accountType` — `Child`, `UniversityStudent`, or `none` (no type: learners who have
    ///   not chosen yet, and every parent and admin). Any letter case.
    /// * `role` — `Parent`, `Child` (a learner of either type), `Admin`, `UniversityAdmin`.
    ///   `role=Child&amp;accountType=none` is "learners who still have to choose".
    /// * `search` — part of the name or the email, case-insensitive, up to 100 characters.
    /// * `isActive` — `true` or `false`.
    /// * `page` from 1, `pageSize` 1–100 (default 20); out-of-range values are clamped.
    ///
    /// `totalCount` is the number of matching accounts across all pages. An unknown
    /// `accountType` or `role` is a `400`, not an empty page.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<AdminUserPage>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AdminUserPage>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"items":[{"id":"3fa85f64-5717-4562-b3fc-2c963f66afa6","email":"sara@example.com","fullName":"Sara Ali","role":"Child","accountType":"UniversityStudent","accountTypeChosenAt":"2026-10-01T09:00:00Z","age":19,"isActive":true,"createdAt":"2026-09-28T10:00:00Z"}],"page":1,"pageSize":20,"totalCount":1}}""")]
    [SwaggerExample(400, """{"success":false,"message":"نوع الحساب غير صالح (Child | UniversityStudent | none)","code":"Validation"}""")]
    [SwaggerExample(403, ApiResponseExamples.Forbidden)]
    public async Task<IActionResult> List([FromQuery] AdminUserQuery query, CancellationToken ct) =>
        this.From(await _admin.ListAsync(query, ct));

    /// <summary>Platform admin: change a learner's account type.</summary>
    /// <remarks>
    /// The only way an account type changes after the learner's first choice. `reason` is
    /// required (up to 500 characters) and is stored in the account's history with who
    /// changed what (`GET /api/admin/users/{userId}/account-type/history`). The learner's
    /// age, when known, must fit the new type.
    ///
    /// **Enrolments.** The learner's current track of the OLD type stops being current, so
    /// the app shows the track chooser (`trackSelectionRequired: true` on
    /// `GET /api/content/learner-type` and `GET /api/academics/me`). Nothing is deleted:
    /// every enrolment, completion and lesson progress stays, and choosing an old track
    /// again (after a switch back) resumes it.
    ///
    /// Sending the type the account already has changes nothing and adds no history row.
    /// `409` when another request changed the type at the same moment — reload and retry.
    /// </remarks>
    [HttpPut("{userId:guid}/account-type")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status409Conflict)]
    [SwaggerExample(400, """{"success":false,"message":"سبب التغيير مطلوب","code":"Validation"}""")]
    [SwaggerExample(403, ApiResponseExamples.Forbidden)]
    [SwaggerExample(409, """{"success":false,"message":"نوع الحساب اتغيّر في نفس اللحظة من طلب تاني. حدّث البيانات وحاول تاني.","code":"Conflict"}""")]
    public async Task<IActionResult> SetAccountType(
        Guid userId, [FromBody] AdminSetAccountTypeRequest request, CancellationToken ct) =>
        this.From(await _users.AdminSetAccountTypeAsync(User.GetUserId(), userId, request, ct), "تم تغيير نوع الحساب");

    /// <summary>Platform admin: every change of an account's type, newest first.</summary>
    /// <remarks>
    /// One row per change: the learner's own first choice (`SelfChoice`, no previous type,
    /// no reason) and each override by a Platform admin (`AdminOverride`, with the reason).
    /// Each row is written in the same transaction as the change it records.
    /// </remarks>
    [HttpGet("{userId:guid}/account-type/history")]
    [ProducesResponseType(typeof(ApiResponse<List<AccountTypeChangeResponse>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<List<AccountTypeChangeResponse>>), StatusCodes.Status404NotFound)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"id":42,"previousType":"Child","newType":"UniversityStudent","source":"AdminOverride","reason":"الطالبة في أولى هندسة، اتأكدنا من ولي الأمر","changedByUserId":"9b2d7c1e-4f3a-4c55-9d0e-1a2b3c4d5e6f","changedByName":"Support Admin","changedAt":"2026-10-05T11:20:00Z"},{"id":17,"newType":"Child","source":"SelfChoice","changedByUserId":"3fa85f64-5717-4562-b3fc-2c963f66afa6","changedByName":"Sara Ali","changedAt":"2026-09-28T10:02:00Z"}]}""")]
    [SwaggerExample(404, """{"success":false,"message":"المستخدم غير موجود","code":"NotFound"}""")]
    [SwaggerExample(403, ApiResponseExamples.Forbidden)]
    public async Task<IActionResult> GetAccountTypeHistory(Guid userId, CancellationToken ct) =>
        this.From(await _admin.GetAccountTypeHistoryAsync(userId, ct));
}
