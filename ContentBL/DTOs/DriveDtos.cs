namespace ContentBL.DTOs;

/// <summary>GET /api/admin/drive-sources/setup — what the dashboard needs to show the "connect a folder" steps.</summary>
/// <param name="ServiceAccountEmail">The address to share the folder with (Viewer).</param>
/// <param name="SignInConfigured">Whether "Sign in with Google" (the identity check) is set up.</param>
public sealed record DriveSetupResponse(bool Configured, string? ServiceAccountEmail, bool SignInConfigured);

/// <summary>POST /api/admin/drive-sources — connect a Drive folder.</summary>
/// <param name="Folder">The folder's link or id.</param>
/// <param name="GoogleIdToken">From "Sign in with Google" on the dashboard: proves the admin owns or edits the folder.</param>
/// <param name="UpdateMode">AddDrafts (default) | Overwrite.</param>
/// <param name="SyncMode">Manual (default) | Automatic.</param>
/// <param name="AcknowledgeStandingRights">Required for Automatic: covers every future automatic import from this folder.</param>
public sealed record ConnectDriveSourceRequest(
    string Folder,
    string GoogleIdToken,
    int? UniversityId = null,
    int? FacultyId = null,
    int? StudyYearId = null,
    int? DepartmentId = null,
    int? TrackId = null,
    string? UpdateMode = null,
    string? SyncMode = null,
    bool DailyNotification = false,
    bool AcknowledgeStandingRights = false);

/// <summary>PATCH /api/admin/drive-sources/{id}. Every field optional.</summary>
public sealed record UpdateDriveSourceRequest(
    string? UpdateMode = null,
    string? SyncMode = null,
    bool? DailyNotification = null,
    bool AcknowledgeStandingRights = false);

public sealed record DriveSourceResponse(
    int Id,
    string FolderId,
    string FolderName,
    string OwnerEmail,
    int? UniversityId,
    int? FacultyId,
    int? StudyYearId,
    int? DepartmentId,
    int? TrackId,
    string UpdateMode,
    string SyncMode,
    bool DailyNotification,
    DateTime? StandingRightsAt,
    string Status,
    DateTime? LastCheckedAt,
    DateTime? LastSyncedAt,
    int PendingChanges,
    string? LastError,
    int KnownFiles,
    DateTime CreatedAt);

/// <summary>
/// POST /api/admin/drive-sources/{id}/check — the structure check and the change list,
/// before anything is downloaded.
/// </summary>
/// <param name="Truncated">The folder holds more than GoogleDrive:MaxFilesPerFolder files; only the first were read.</param>
public sealed record DriveCheckResponse(
    int SourceId,
    string FolderName,
    int NewFiles,
    int ChangedFiles,
    int UnchangedFiles,
    int RemovedFiles,
    int UnsupportedFiles,
    bool Truncated,
    List<string> Warnings,
    List<DriveCheckFile> Files);

/// <param name="Change">New | Changed | Unchanged | Removed | Unsupported.</param>
/// <param name="Kind">Pdf | GoogleDoc | GoogleSlides | Shortcut | Unsupported.</param>
/// <param name="SubjectTitle">Where the import would place it, read from the path (Subject / Type / Reference / file).</param>
/// <param name="Problem">Why it will not be imported, or what does not fit the folder structure.</param>
public sealed record DriveCheckFile(
    string DriveFileId,
    string RelativePath,
    string Change,
    string Kind,
    long? SizeBytes,
    string? SubjectTitle,
    string? SourceType,
    string? ReferenceTitle,
    string? Problem);

/// <summary>POST /api/admin/drive-sources/{id}/import — fetch and import the folder's new and changed files.</summary>
/// <param name="AcknowledgeRights">Required: the same declaration as every upload.</param>
/// <param name="OnlyChanges">True (default): new and changed files only. False: every importable file again.</param>
public sealed record DriveImportRequest(
    bool AcknowledgeRights,
    bool OnlyChanges = true,
    int? ChapterCount = null,
    int? LessonPages = null,
    bool ExtractImages = true,
    bool GenerateQuestions = false,
    string? SubjectTitle = null,
    string? SourceType = null);
