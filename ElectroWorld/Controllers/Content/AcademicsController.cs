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
/// The university student's journey:
///
/// University → Faculty → Year → Department (only if the year has departments) → Subject →
/// Source type → Academic year → Instructor/Reference → study chapter by chapter
/// (`GET /api/content/chapters?trackId={subjectId}`).
///
/// **University Student accounts only.** A Child account is a `403`; an account that has
/// not chosen its type yet is a `409` telling it to choose first
/// (`PUT /api/users/me/account-type`). `GET me` works for everyone and reports the type.
///
/// **Every choice can change at any time without losing progress** — university, year,
/// department, subject, source type, academic year, instructor. Progress is kept per lesson
/// and per chapter of a subject, so it stays where it was (under the old university too)
/// and is there again if the student comes back.
///
/// Every list shows only what is open: an active university, published subjects with
/// published content — never a draft.
/// </summary>
[ApiController]
[Route("api/academics")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
public class AcademicsController : ControllerBase
{
    private readonly AcademicCatalogService _catalog;

    public AcademicsController(AcademicCatalogService catalog) => _catalog = catalog;

    /// <summary>Step 1: the universities. `subjectCount` is what a new student could study there now.</summary>
    [HttpGet("universities")]
    [ProducesResponseType(typeof(ApiResponse<List<CatalogItemResponse>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"id":1,"name":"جامعة القاهرة","nameEn":"Cairo University","subjectCount":24}]}""")]
    [SwaggerExample(403, """{"success":false,"message":"المسار الجامعي لحسابات الطلاب الجامعيين بس","code":"Forbidden"}""")]
    public async Task<IActionResult> GetUniversities(CancellationToken ct) =>
        this.From(await _catalog.GetUniversitiesAsync(User.GetUserId(), ct));

    /// <summary>Step 2: a university's faculties.</summary>
    [HttpGet("universities/{id:int}/faculties")]
    [ProducesResponseType(typeof(ApiResponse<List<CatalogItemResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFaculties(int id, CancellationToken ct) =>
        this.From(await _catalog.GetFacultiesAsync(User.GetUserId(), id, ct));

    /// <summary>Step 3: a faculty's years. When `hasDepartments` is false, skip step 4.</summary>
    [HttpGet("faculties/{id:int}/years")]
    [ProducesResponseType(typeof(ApiResponse<List<CatalogYearResponse>>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":[{"id":7,"kind":"Preparatory","displayName":"الإعدادي","hasDepartments":false,"subjectCount":6},{"id":8,"kind":"First","displayName":"First","hasDepartments":true,"subjectCount":9}]}""")]
    public async Task<IActionResult> GetYears(int id, CancellationToken ct) =>
        this.From(await _catalog.GetYearsAsync(User.GetUserId(), id, ct));

    /// <summary>Step 4: a year's departments — an empty list for a year without them.</summary>
    [HttpGet("years/{id:int}/departments")]
    [ProducesResponseType(typeof(ApiResponse<List<CatalogItemResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDepartments(int id, CancellationToken ct) =>
        this.From(await _catalog.GetDepartmentsAsync(User.GetUserId(), id, ct));

    /// <summary>Step 5: the subjects — the department's own plus those the whole year shares.</summary>
    /// <remarks>`departmentId` is required when the year has departments.</remarks>
    [HttpGet("years/{id:int}/subjects")]
    [ProducesResponseType(typeof(ApiResponse<List<CatalogSubjectResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSubjects(int id, [FromQuery] int? departmentId, CancellationToken ct) =>
        this.From(await _catalog.GetSubjectsAsync(User.GetUserId(), id, departmentId, ct));

    /// <summary>Steps 6–8: the subject's references, and the source types, academic years and instructors among them.</summary>
    /// <remarks>
    /// Ask only the questions with more than one answer: if `sourceTypes` has one entry,
    /// skip the source-type step, and so on. When more than one Doctor, TA or reference
    /// remains, the student picks the reference itself.
    /// </remarks>
    [HttpGet("subjects/{id:int}/references")]
    [ProducesResponseType(typeof(ApiResponse<SubjectReferencesResponse>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"subjectId":12,"subjectTitle":"Electric Circuits 1","references":[{"id":31,"sourceType":"book","title":"Engineering Circuit Analysis","academicYear":2026,"instructorName":"د. أحمد سامي","instructorRole":"Doctor","chapterCount":8,"lessonCount":42,"isChosen":true},{"id":32,"sourceType":"slides","title":"Lecture slides","academicYear":2026,"instructorName":"م. سارة علي","instructorRole":"TA","chapterCount":8,"lessonCount":30,"isChosen":false}],"sourceTypes":["book","slides"],"academicYears":[2026],"instructors":[{"name":"د. أحمد سامي","role":"Doctor"},{"name":"م. سارة علي","role":"TA"}]}}""")]
    public async Task<IActionResult> GetReferences(int id, CancellationToken ct) =>
        this.From(await _catalog.GetReferencesAsync(User.GetUserId(), id, ct));

    /// <summary>Where the student is: account type, university/faculty/year/department, and their subjects.</summary>
    /// <remarks>
    /// `isAvailable: false` on an enrolment means its subject or university is no longer open
    /// (archived, or the university suspended). The progress is kept and shown; the app
    /// should offer to choose again.
    ///
    /// `trackSelectionRequired: true` means the learner has no current track of their
    /// account type — never chose one, or a Platform admin changed the account type and the
    /// old track stopped being current (`current` is then absent). Show the chooser. Every
    /// enrolment and its progress are still listed; choosing one again resumes it.
    /// </remarks>
    [HttpGet("me")]
    [ProducesResponseType(typeof(ApiResponse<MyAcademicsResponse>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"accountType":"UniversityStudent","trackSelectionRequired":false,"profile":{"universityId":1,"universityName":"جامعة القاهرة","facultyId":2,"facultyName":"كلية الهندسة","studyYearId":8,"studyYearName":"First","departmentId":4,"departmentName":"كهرباء","updatedAt":"2026-10-05T09:00:00Z"},"current":{"subjectId":12,"subjectTitle":"Electric Circuits 1","universityId":1,"referenceId":31,"referenceTitle":"Engineering Circuit Analysis","sourceType":"book","academicYear":2026,"instructorName":"د. أحمد سامي","isCurrent":true,"isAvailable":true,"chaptersCompleted":3,"chapterCount":8},"enrollments":[]}}""")]
    public async Task<IActionResult> GetMe(CancellationToken ct) =>
        this.From(await _catalog.GetMeAsync(User.GetUserId(), ct));

    /// <summary>Save (or change) where the student studies.</summary>
    /// <remarks>
    /// The faculty must belong to the university and the year to the faculty. `departmentId`
    /// is required exactly when the year has departments. Changing it later keeps every
    /// enrolment and all progress.
    /// </remarks>
    [HttpPut("me/profile")]
    [ProducesResponseType(typeof(ApiResponse<AcademicProfileResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AcademicProfileResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(400, """{"success":false,"message":"السنة دي فيها أقسام، فلازم تختار قسم تابع لها","code":"Validation"}""")]
    public async Task<IActionResult> SaveProfile([FromBody] SaveAcademicProfileRequest request, CancellationToken ct) =>
        this.From(await _catalog.SaveProfileAsync(User.GetUserId(), request, ct), "تم حفظ اختيارك");

    /// <summary>Study a subject, from a reference. Also how the student switches subject or reference.</summary>
    /// <remarks>
    /// Makes the subject current and records the reference (which fixes the source type,
    /// academic year and instructor). Sending another `referenceId` later switches reference;
    /// calling it for another subject switches subject. Neither touches progress — finishing
    /// a chapter from ANY reference completes it.
    /// </remarks>
    [HttpPut("me/subjects/{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<AcademicEnrollmentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AcademicEnrollmentResponse>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ChooseSubject(int id, [FromBody] ChooseSubjectRequest request, CancellationToken ct) =>
        this.From(await _catalog.ChooseSubjectAsync(User.GetUserId(), id, request, ct), "تم حفظ اختيارك");
}
