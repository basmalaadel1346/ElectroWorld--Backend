namespace ContentBL.DTOs;

// ============================================================================
// The university structure — admin side (api/admin/academics)
// ============================================================================

public record UniversityResponse(
    int Id, string Code, string Name, string? NameEn, string Status, int SortOrder,
    int FacultyCount, int SubjectCount);

public record CreateUniversityRequest(string Code, string Name, string? NameEn, int SortOrder = 0);

public record UpdateUniversityRequest(string Name, string? NameEn, int SortOrder = 0);

/// <param name="Status">Active | Suspended | Archived (universities); Active | Archived (faculties, years,
/// departments); Draft | Published | Archived (subjects, references).</param>
public record SetStatusRequest(string Status);

public record AssignUniversityAdminRequest(string Email);

public record UniversityAdminResponse(Guid UserId, string FullName, string? Email, DateTime AssignedAt);

public record FacultyResponse(int Id, int UniversityId, string Name, string? NameEn, string Status, int SortOrder, int YearCount);

public record SaveFacultyRequest(string Name, string? NameEn, int SortOrder = 0);

/// <param name="Kind">Preparatory | First | Second | Third | Fourth | Fifth | Sixth | Seventh.</param>
/// <param name="HasDepartments">Whether students of this year choose a department. Preparatory usually not.</param>
public record StudyYearResponse(
    int Id, int FacultyId, string Kind, string DisplayName, bool HasDepartments, string Status, int SortOrder,
    int DepartmentCount, int SubjectCount);

public record SaveStudyYearRequest(string Kind, string? Name, bool HasDepartments, int? SortOrder = null);

public record DepartmentResponse(int Id, int StudyYearId, string Name, string? NameEn, string Status, int SortOrder, int SubjectCount);

public record SaveDepartmentRequest(string Name, string? NameEn, int SortOrder = 0);

/// <param name="DepartmentId">Null for a subject shared by the whole year.</param>
/// <param name="Status">Draft | Published | Archived.</param>
/// <param name="IsVisibleToStudents">Published, in an active university, with at least one published reference
/// that has a published lesson — what a student's subject list actually checks.</param>
public record SubjectResponse(
    int Id, string Code, string Title, string? Description,
    int UniversityId, int StudyYearId, int? DepartmentId,
    string Status, bool IsVisibleToStudents, int ChapterCount, int ReferenceCount, int EnrolledLearners);

/// <param name="Code">Optional stable machine name; generated when omitted.</param>
public record CreateSubjectRequest(string Title, string? Description, int? DepartmentId, string? Code = null);

public record UpdateSubjectRequest(string Title, string? Description);

/// <param name="SourceType">book | slides | section.</param>
/// <param name="InstructorRole">Doctor | TA.</param>
/// <param name="IsShared">Linked to subjects in more than one university — then only the Platform admin edits it.</param>
public record ReferenceResponse(
    int Id, string SourceType, string Title, short? AcademicYear,
    string? InstructorName, string? InstructorRole, string Status,
    int LessonCount, int PublishedLessonCount, bool IsShared, int? OwnerUniversityId);

public record SaveReferenceRequest(
    string SourceType, string Title, short? AcademicYear, string? InstructorName, string? InstructorRole);

// ============================================================================
// The student's journey (api/academics)
// ============================================================================

/// <param name="SubjectCount">Subjects a new student could choose under it right now.</param>
public record CatalogItemResponse(int Id, string Name, string? NameEn, int SubjectCount);

/// <param name="Kind">Preparatory | First …</param>
/// <param name="HasDepartments">When false, skip the department step: the year's subjects are shared.</param>
public record CatalogYearResponse(int Id, string Kind, string DisplayName, bool HasDepartments, int SubjectCount);

/// <param name="IsEnrolled">The student already studies it.</param>
/// <param name="IsCurrent">It is the subject the app opens on.</param>
public record CatalogSubjectResponse(
    int Id, string Title, string? Description, int? DepartmentId, int ChapterCount,
    bool IsEnrolled, bool IsCurrent);

/// <summary>A reference a student may choose, with what it covers.</summary>
public record CatalogReferenceResponse(
    int Id, string SourceType, string Title, short? AcademicYear,
    string? InstructorName, string? InstructorRole, int ChapterCount, int LessonCount, bool IsChosen);

/// <summary>
/// GET /api/academics/subjects/{id}/references — the last three choices of the journey
/// (source type → academic year → instructor), as the references themselves plus the
/// distinct values present, so the app can show only the steps that are real choices.
/// </summary>
public record SubjectReferencesResponse(
    int SubjectId,
    string SubjectTitle,
    List<CatalogReferenceResponse> References,
    List<string> SourceTypes,
    List<short> AcademicYears,
    List<InstructorOption> Instructors);

public record InstructorOption(string Name, string? Role);

/// <param name="DepartmentId">Required when the year has departments; must be null when it has none.</param>
public record SaveAcademicProfileRequest(int UniversityId, int FacultyId, int StudyYearId, int? DepartmentId);

/// <param name="ReferenceId">The book / slides / section the student studies from. Optional at first; changeable any time.</param>
public record ChooseSubjectRequest(int? ReferenceId);

public record AcademicProfileResponse(
    int UniversityId, string UniversityName,
    int FacultyId, string FacultyName,
    int StudyYearId, string StudyYearName,
    int? DepartmentId, string? DepartmentName,
    DateTime UpdatedAt);

/// <param name="ReferenceId">The chosen reference, or null when not chosen yet.</param>
/// <param name="IsAvailable">False when the subject or its university is no longer open — the student's
/// progress is kept and shown, but the app should suggest choosing again.</param>
public record AcademicEnrollmentResponse(
    int SubjectId, string SubjectTitle, int? UniversityId,
    int? ReferenceId, string? ReferenceTitle, string? SourceType, short? AcademicYear, string? InstructorName,
    bool IsCurrent, bool IsAvailable, int ChaptersCompleted, int ChapterCount);

/// <summary>GET /api/academics/me — everything the university home screen needs to resume.</summary>
/// <param name="TrackSelectionRequired">
/// True when the learner has no current track of their account type — never chosen one,
/// or a Platform admin changed the account type and the old track stopped being current.
/// The app shows the chooser. Enrolments and progress are all still there; choosing an
/// old track again resumes it.
/// </param>
public record MyAcademicsResponse(
    string? AccountType,
    AcademicProfileResponse? Profile,
    AcademicEnrollmentResponse? Current,
    List<AcademicEnrollmentResponse> Enrollments,
    bool TrackSelectionRequired);
