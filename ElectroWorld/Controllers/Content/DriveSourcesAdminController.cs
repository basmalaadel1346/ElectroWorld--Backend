using ContentBL.Drive;
using ContentBL.DTOs;
using ContentBL.Services;
using ElectroWorld.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.Api;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

/// <summary>
/// "Import from Drive": connect a Google Drive course folder, check it, and import its new
/// and changed files — the upload pipeline with Drive as the source.
///
/// Setup, once per folder:
/// 1. `GET …/setup` gives the platform's service-account address.
/// 2. The admin shares the folder with that address as **Viewer** (read-only, that folder only).
/// 3. The admin presses "Sign in with Google" on the dashboard and posts the ID token with
///    the folder link to `POST /api/admin/drive-sources`. The folder's permissions must name
///    that Google account as owner or editor — that is what ties the folder to the admin's
///    university. A folder can be connected by one university at a time.
///
/// Then: `POST …/{id}/check` (structure check and change list, nothing downloaded) →
/// `POST …/{id}/import` (files fetched in the background with progress, then the usual
/// preview and approval). Per folder: `updateMode` AddDrafts (default) | Overwrite, and
/// `syncMode` Manual (default, optional `dailyNotification`) | Automatic (needs the standing
/// rights declaration). Scope as for imports: a University admin sees only their own
/// university's folders (404 otherwise); the kids track is the Platform admin's.
/// </summary>
[ApiController]
[Route("api/admin/drive-sources")]
[Authorize(Roles = AppRoles.AnyAdmin)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
public class DriveSourcesAdminController : ControllerBase
{
    private readonly DriveSourceService _drive;
    private readonly IConfiguration _configuration;
    private readonly DriveSettings _settings;

    public DriveSourcesAdminController(DriveSourceService drive, IConfiguration configuration, IOptions<DriveSettings> settings)
    {
        _drive = drive;
        _configuration = configuration;
        _settings = settings.Value;
    }

    private ContentActor Actor => ContentActor.From(User, User.GetUserId());

    /// <summary>Whether Drive import is available, and the address to share folders with.</summary>
    [HttpGet("setup")]
    [ProducesResponseType(typeof(ApiResponse<DriveSetupResponse>), StatusCodes.Status200OK)]
    public IActionResult Setup()
    {
        var signIn = !string.IsNullOrWhiteSpace(_settings.SignInClientId) || !string.IsNullOrWhiteSpace(_configuration["Google:ClientId"]);
        return Ok(ApiResponse<DriveSetupResponse>.Ok(_drive.Setup(signIn)));
    }

    /// <summary>Connect a Drive folder that is shared with the service account.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<DriveSourceResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DriveSourceResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<DriveSourceResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Connect([FromBody] ConnectDriveSourceRequest request, CancellationToken ct) =>
        this.From(await _drive.ConnectAsync(request, Actor, ct), "تم توصيل الفولدر");

    /// <summary>Connected folders in the admin's scope.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<List<DriveSourceResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) => this.From(await _drive.ListAsync(Actor, ct));

    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<DriveSourceResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<DriveSourceResponse>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(int id, CancellationToken ct) => this.From(await _drive.GetAsync(id, Actor, ct));

    /// <summary>Change the update mode, the sync mode, or the daily notification.</summary>
    [HttpPatch("{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<DriveSourceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateDriveSourceRequest request, CancellationToken ct) =>
        this.From(await _drive.UpdateAsync(id, request, Actor, ct), "تم الحفظ");

    /// <summary>"Check for changes": the structure check and the list of new, changed and removed files.</summary>
    [HttpPost("{id:int}/check")]
    [ProducesResponseType(typeof(ApiResponse<DriveCheckResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Check(int id, CancellationToken ct) => this.From(await _drive.CheckAsync(id, Actor, ct));

    /// <summary>Import the folder's new and changed files (or all of them): a normal import, fetched in the background.</summary>
    [HttpPost("{id:int}/import")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Import(int id, [FromBody] DriveImportRequest request, CancellationToken ct) =>
        this.From(await _drive.ImportAsync(id, request, Actor, ct), "جاري تحميل الملفات من Drive");

    /// <summary>"Disconnect Drive": stop using the folder. Imported content stays; remove the service account from the folder's sharing too.</summary>
    [HttpDelete("{id:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Disconnect(int id, CancellationToken ct) =>
        this.From(await _drive.DisconnectAsync(id, Actor, ct), "تم فصل الفولدر — شيل مشاركة المنصة من الفولدر في Drive كمان");
}
