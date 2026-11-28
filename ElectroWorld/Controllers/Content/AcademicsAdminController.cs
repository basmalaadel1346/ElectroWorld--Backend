using ContentBL.DTOs;
using ContentBL.Services;
using ElectroWorld.Api;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

/// <summary>
/// The university structure, for admins: University → Faculty → Year → Department →
/// Subject → Reference.
///
/// | | Platform admin | University admin |
/// |---|---|---|
/// | Create a university, assign its admin, change its status | yes | — (403) |
/// | Faculties, years, departments, subjects, references | every university | own university only |
///
/// Something in another university is a **404**, never a 403: telling a University admin
/// it exists would already be seeing outside their university. Nothing with students
/// under it is deleted — the delete endpoints answer **409** and say to archive instead.
///
/// Chapters (levels) and lessons of a subject are managed through the existing
/// `api/content/levels` and `api/content/lessons` endpoints, now open to University
/// admins for their own subjects (create a level with `trackId` = the subject id; a
/// lesson with `referenceId`).
/// </summary>
[ApiController]
[Route("api/admin/academics")]
[Authorize(Roles = AppRoles.AnyAdmin)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
public class AcademicsAdminController : ControllerBase
{
    private readonly AcademicAdminService _service;

    public AcademicsAdminController(AcademicAdminService service) => _service = service;

    private ContentActor Actor => ContentActor.From(User, User.GetUserId());

    // ------------------------------------------------------------------ universities

    /// <summary>Universities: every one for the Platform admin, their own for a University admin.</summary>
    [HttpGet("universities")]
    [ProducesResponseType(typeof(ApiResponse<List<UniversityResponse>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"id":1,"code":"cairo-university","name":"جامعة القاهرة","nameEn":"Cairo University","status":"Active","sortOrder":0,"facultyCount":3,"subjectCount":24}]}""")]
    public async Task<IActionResult> GetUniversities(CancellationToken ct) =>
        this.From(await _service.GetUniversitiesAsync(Actor, ct));

    /// <summary>Platform admin: create a university.</summary>
    /// <remarks>`code` is a stable machine name: 3–40 lower-case letters, digits or `-`.</remarks>
    [HttpPost("universities")]
    [ProducesResponseType(typeof(ApiResponse<UniversityResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UniversityResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateUniversity([FromBody] CreateUniversityRequest request, CancellationToken ct) =>
        this.From(await _service.CreateUniversityAsync(request, Actor, ct), "تم إنشاء الجامعة");

    [HttpPut("universities/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<UniversityResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateUniversity(int id, [FromBody] UpdateUniversityRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateUniversityAsync(id, request, Actor, ct), "تم تعديل الجامعة");

    /// <summary>Platform admin: Active | Suspended | Archived.</summary>
    /// <remarks>
    /// Suspended or Archived hides every subject of the university from its students at
    /// once. Their progress is untouched and is there again when the university is Active.
    /// </remarks>
    [HttpPatch("universities/{id:int}/status")]
    [ProducesResponseType(typeof(ApiResponse<UniversityResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetUniversityStatus(int id, [FromBody] SetStatusRequest request, CancellationToken ct) =>
        this.From(await _service.SetUniversityStatusAsync(id, request.Status, Actor, ct), "تم تغيير حالة الجامعة");

    /// <summary>Platform admin: delete a university that has no faculties, subjects or students.</summary>
    [HttpDelete("universities/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteUniversity(int id, CancellationToken ct) =>
        this.From(await _service.DeleteUniversityAsync(id, Actor, ct), "تم مسح الجامعة");

    /// <summary>Platform admin: the university's admins.</summary>
    [HttpGet("universities/{id:int}/admins")]
    [ProducesResponseType(typeof(ApiResponse<List<UniversityAdminResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUniversityAdmins(int id, CancellationToken ct) =>
        this.From(await _service.GetUniversityAdminsAsync(id, Actor, ct));

    /// <summary>Platform admin: make an existing account this university's admin.</summary>
    /// <remarks>
    /// The account must already exist (by email). It becomes a University admin of this
    /// university only — one university per admin — and the role applies from its next
    /// sign-in. A Platform admin cannot be demoted this way.
    /// </remarks>
    [HttpPost("universities/{id:int}/admins")]
    [ProducesResponseType(typeof(ApiResponse<UniversityAdminResponse>), StatusCodes.Status200OK)]
    [SwaggerExample(400, """{"success":false,"message":"الحساب ده أدمن لجامعة تانية بالفعل. كل أدمن لجامعة واحدة.","code":"Validation"}""")]
    public async Task<IActionResult> AssignUniversityAdmin(int id, [FromBody] AssignUniversityAdminRequest request, CancellationToken ct) =>
        this.From(await _service.AssignUniversityAdminAsync(id, request, Actor, ct), "تم تعيين أدمن الجامعة");

    /// <summary>Platform admin: remove a University admin. The account becomes a Parent account again.</summary>
    [HttpDelete("universities/{id:int}/admins/{userId:guid}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveUniversityAdmin(int id, Guid userId, CancellationToken ct) =>
        this.From(await _service.RemoveUniversityAdminAsync(id, userId, Actor, ct), "تم إلغاء تعيين الأدمن");

    // ------------------------------------------------------------------ faculties

    [HttpGet("universities/{id:int}/faculties")]
    [ProducesResponseType(typeof(ApiResponse<List<FacultyResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFaculties(int id, CancellationToken ct) =>
        this.From(await _service.GetFacultiesAsync(id, Actor, ct));

    /// <summary>Add a faculty. Its name is unique within the university.</summary>
    [HttpPost("universities/{id:int}/faculties")]
    [ProducesResponseType(typeof(ApiResponse<FacultyResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<FacultyResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateFaculty(int id, [FromBody] SaveFacultyRequest request, CancellationToken ct) =>
        this.From(await _service.CreateFacultyAsync(id, request, Actor, ct), "تم إضافة الكلية");

    [HttpPut("faculties/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<FacultyResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateFaculty(int id, [FromBody] SaveFacultyRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateFacultyAsync(id, request, Actor, ct), "تم تعديل الكلية");

    /// <summary>Active | Archived.</summary>
    [HttpPatch("faculties/{id:int}/status")]
    public async Task<IActionResult> SetFacultyStatus(int id, [FromBody] SetStatusRequest request, CancellationToken ct) =>
        this.From(await _service.SetFacultyStatusAsync(id, request.Status, Actor, ct), "تم تغيير حالة الكلية");

    [HttpDelete("faculties/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteFaculty(int id, CancellationToken ct) =>
        this.From(await _service.DeleteFacultyAsync(id, Actor, ct), "تم مسح الكلية");

    // ------------------------------------------------------------------ years

    [HttpGet("faculties/{id:int}/years")]
    [ProducesResponseType(typeof(ApiResponse<List<StudyYearResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetYears(int id, CancellationToken ct) =>
        this.From(await _service.GetYearsAsync(id, Actor, ct));

    /// <summary>Add a year of study.</summary>
    /// <remarks>
    /// `kind`: Preparatory | First | Second | Third | Fourth | Fifth | Sixth | Seventh — once
    /// each per faculty. `hasDepartments`: whether its students choose a department; a
    /// Preparatory year usually does not, and its subjects are then shared by every student.
    /// </remarks>
    [HttpPost("faculties/{id:int}/years")]
    [ProducesResponseType(typeof(ApiResponse<StudyYearResponse>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تم إضافة السنة","data":{"id":7,"facultyId":2,"kind":"Preparatory","displayName":"الإعدادي","hasDepartments":false,"status":"Active","sortOrder":0,"departmentCount":0,"subjectCount":0}}""")]
    public async Task<IActionResult> CreateYear(int id, [FromBody] SaveStudyYearRequest request, CancellationToken ct) =>
        this.From(await _service.CreateYearAsync(id, request, Actor, ct), "تم إضافة السنة");

    [HttpPut("years/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<StudyYearResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateYear(int id, [FromBody] SaveStudyYearRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateYearAsync(id, request, Actor, ct), "تم تعديل السنة");

    [HttpPatch("years/{id:int}/status")]
    public async Task<IActionResult> SetYearStatus(int id, [FromBody] SetStatusRequest request, CancellationToken ct) =>
        this.From(await _service.SetYearStatusAsync(id, request.Status, Actor, ct), "تم تغيير حالة السنة");

    [HttpDelete("years/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteYear(int id, CancellationToken ct) =>
        this.From(await _service.DeleteYearAsync(id, Actor, ct), "تم مسح السنة");

    // ------------------------------------------------------------------ departments

    [HttpGet("years/{id:int}/departments")]
    [ProducesResponseType(typeof(ApiResponse<List<DepartmentResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDepartments(int id, CancellationToken ct) =>
        this.From(await _service.GetDepartmentsAsync(id, Actor, ct));

    /// <summary>Add a department — only to a year that has departments.</summary>
    [HttpPost("years/{id:int}/departments")]
    [ProducesResponseType(typeof(ApiResponse<DepartmentResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateDepartment(int id, [FromBody] SaveDepartmentRequest request, CancellationToken ct) =>
        this.From(await _service.CreateDepartmentAsync(id, request, Actor, ct), "تم إضافة القسم");

    [HttpPut("departments/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<DepartmentResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateDepartment(int id, [FromBody] SaveDepartmentRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateDepartmentAsync(id, request, Actor, ct), "تم تعديل القسم");

    [HttpPatch("departments/{id:int}/status")]
    public async Task<IActionResult> SetDepartmentStatus(int id, [FromBody] SetStatusRequest request, CancellationToken ct) =>
        this.From(await _service.SetDepartmentStatusAsync(id, request.Status, Actor, ct), "تم تغيير حالة القسم");

    [HttpDelete("departments/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteDepartment(int id, CancellationToken ct) =>
        this.From(await _service.DeleteDepartmentAsync(id, Actor, ct), "تم مسح القسم");

    // ------------------------------------------------------------------ subjects

    /// <summary>A year's subjects (optionally one department's), every status.</summary>
    /// <remarks>
    /// `isVisibleToStudents` is what a student's list actually checks: Published, in an
    /// active university, with a published reference that has a published lesson.
    /// </remarks>
    [HttpGet("years/{id:int}/subjects")]
    [ProducesResponseType(typeof(ApiResponse<List<SubjectResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSubjects(int id, [FromQuery] int? departmentId, CancellationToken ct) =>
        this.From(await _service.GetSubjectsAsync(id, departmentId, Actor, ct));

    /// <summary>Add a subject to a year (and optionally a department). Created as a Draft.</summary>
    /// <remarks>
    /// A subject's title is unique within its year and department — the import's matching
    /// key. Leave `departmentId` empty for a subject the whole year shares.
    /// </remarks>
    [HttpPost("years/{id:int}/subjects")]
    [ProducesResponseType(typeof(ApiResponse<SubjectResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<SubjectResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateSubject(int id, [FromBody] CreateSubjectRequest request, CancellationToken ct) =>
        this.From(await _service.CreateSubjectAsync(id, request, Actor, ct), "تم إضافة المادة");

    [HttpPut("subjects/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<SubjectResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateSubject(int id, [FromBody] UpdateSubjectRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateSubjectAsync(id, request, Actor, ct), "تم تعديل المادة");

    /// <summary>Draft | Published | Archived.</summary>
    /// <remarks>
    /// Archived hides the subject from new students; those who started continue. A subject
    /// with students cannot go back to Draft (409) — that would hide it from them.
    /// </remarks>
    [HttpPatch("subjects/{id:int}/status")]
    [ProducesResponseType(typeof(ApiResponse<SubjectResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetSubjectStatus(int id, [FromBody] SetStatusRequest request, CancellationToken ct) =>
        this.From(await _service.SetSubjectStatusAsync(id, request.Status, Actor, ct), "تم تغيير حالة المادة");

    [HttpDelete("subjects/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteSubject(int id, CancellationToken ct) =>
        this.From(await _service.DeleteSubjectAsync(id, Actor, ct), "تم مسح المادة");

    // ------------------------------------------------------------------ references

    [HttpGet("subjects/{id:int}/references")]
    [ProducesResponseType(typeof(ApiResponse<List<ReferenceResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReferences(int id, CancellationToken ct) =>
        this.From(await _service.GetReferencesAsync(id, Actor, ct));

    /// <summary>Add a reference (book, slides or section) to a subject. Created as a Draft.</summary>
    /// <remarks>
    /// Unique within the subject by source type + title + academic year + instructor; a
    /// duplicate is a 409 naming the existing one.
    /// </remarks>
    [HttpPost("subjects/{id:int}/references")]
    [ProducesResponseType(typeof(ApiResponse<ReferenceResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ReferenceResponse>), StatusCodes.Status409Conflict)]
    [SwaggerExample(200, """{"success":true,"message":"تم إضافة المرجع","data":{"id":31,"sourceType":"book","title":"Engineering Circuit Analysis","academicYear":2026,"instructorName":"د. أحمد سامي","instructorRole":"Doctor","status":"Draft","lessonCount":0,"publishedLessonCount":0,"isShared":false,"ownerUniversityId":1}}""")]
    public async Task<IActionResult> CreateReference(int id, [FromBody] SaveReferenceRequest request, CancellationToken ct) =>
        this.From(await _service.CreateReferenceAsync(id, request, Actor, ct), "تم إضافة المرجع");

    /// <summary>Link an existing reference to another subject — one book, stored once, used by several.</summary>
    /// <remarks>
    /// Across universities this is the Platform admin's act, and the reference then belongs
    /// to no single university (only the Platform admin edits it). Within one university,
    /// its own admin may link it.
    /// </remarks>
    [HttpPost("subjects/{id:int}/references/{referenceId:int}")]
    [ProducesResponseType(typeof(ApiResponse<ReferenceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> LinkReference(int id, int referenceId, CancellationToken ct) =>
        this.From(await _service.LinkReferenceAsync(id, referenceId, Actor, ct), "تم ربط المرجع بالمادة");

    [HttpDelete("subjects/{id:int}/references/{referenceId:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UnlinkReference(int id, int referenceId, CancellationToken ct) =>
        this.From(await _service.UnlinkReferenceAsync(id, referenceId, Actor, ct), "تم فصل المرجع عن المادة");

    [HttpPut("references/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<ReferenceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateReference(int id, [FromBody] SaveReferenceRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateReferenceAsync(id, request, Actor, ct), "تم تعديل المرجع");

    /// <summary>Draft | Published | Archived.</summary>
    [HttpPatch("references/{id:int}/status")]
    [ProducesResponseType(typeof(ApiResponse<ReferenceResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetReferenceStatus(int id, [FromBody] SetStatusRequest request, CancellationToken ct) =>
        this.From(await _service.SetReferenceStatusAsync(id, request.Status, Actor, ct), "تم تغيير حالة المرجع");

    /// <summary>Delete a reference nobody has used. Otherwise 409 — archive it.</summary>
    [HttpDelete("references/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteReference(int id, CancellationToken ct) =>
        this.From(await _service.DeleteReferenceAsync(id, Actor, ct), "تم مسح المرجع");
}
