using System.ComponentModel.DataAnnotations;

namespace ContentDA.Entities;

/// <summary>
/// A Google Drive folder connected to a university (or, for the Platform admin, the kids
/// track) — see migration 017. The folder is shared read-only with the platform's
/// service account; nothing here is a user credential.
/// </summary>
public class DriveSource
{
    public int Id { get; set; }

    public int? UniversityId { get; set; }

    public int? FacultyId { get; set; }

    public int? StudyYearId { get; set; }

    public int? DepartmentId { get; set; }

    public int? TrackId { get; set; }

    public string FolderId { get; set; } = null!;

    public string FolderName { get; set; } = null!;

    /// <summary>The Google account that proved it can edit the folder when it was connected.</summary>
    public string OwnerEmail { get; set; } = null!;

    public Guid ConnectedByUserId { get; set; }

    /// <summary>AddDrafts | Overwrite — see <see cref="DriveUpdateModes"/>.</summary>
    public string UpdateMode { get; set; } = DriveUpdateModes.AddDrafts;

    /// <summary>Manual | Automatic — see <see cref="DriveSyncModes"/>.</summary>
    public string SyncMode { get; set; } = DriveSyncModes.Manual;

    public bool DailyNotification { get; set; }

    /// <summary>When the standing rights declaration that automatic sync needs was made.</summary>
    public DateTime? StandingRightsAt { get; set; }

    public Guid? StandingRightsByUserId { get; set; }

    /// <summary>Active | Disconnected | Error.</summary>
    public string Status { get; set; } = DriveSourceStatuses.Active;

    public DateTime? LastCheckedAt { get; set; }

    public DateTime? LastSyncedAt { get; set; }

    public DateTime? LastNotifiedAt { get; set; }

    /// <summary>New or changed files found by the last check and not imported yet.</summary>
    public int PendingChanges { get; set; }

    public string? LastError { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    [Timestamp] public byte[] RowVersion { get; set; } = null!;

    public virtual ICollection<DriveSourceFile> Files { get; set; } = new List<DriveSourceFile>();
}

/// <summary>One file seen in a connected folder, with the revision last imported — what makes "only new or changed files" possible.</summary>
public class DriveSourceFile
{
    public int Id { get; set; }

    public int DriveSourceId { get; set; }

    public string DriveFileId { get; set; } = null!;

    public string RelativePath { get; set; } = null!;

    public string MimeType { get; set; } = null!;

    /// <summary>md5 for a binary file, version for a Google Doc/Slides file.</summary>
    public string Revision { get; set; } = null!;

    public long? SizeBytes { get; set; }

    public int? LastImportJobId { get; set; }

    public int? LastImportFileId { get; set; }

    /// <summary>When the current <see cref="Revision"/> was imported; null = seen but not imported yet.</summary>
    public DateTime? ImportedAt { get; set; }

    public DateTime SeenAt { get; set; }

    /// <summary>No longer in the folder. Nothing on our side is deleted because of it.</summary>
    public DateTime? RemovedAt { get; set; }

    public virtual DriveSource Source { get; set; } = null!;
}

/// <summary>A resumable upload in progress (migration 017).</summary>
public class ImportUpload
{
    public Guid Id { get; set; }

    public Guid CreatedByUserId { get; set; }

    public string FileName { get; set; } = null!;

    public long TotalBytes { get; set; }

    public long ReceivedBytes { get; set; }

    /// <summary>Open | Complete | Expired.</summary>
    public string Status { get; set; } = ImportUploadStatuses.Open;

    /// <summary>Under the private media root.</summary>
    public string StoredPath { get; set; } = null!;

    public int? ImportJobId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }
}

public static class DriveUpdateModes
{
    /// <summary>A changed file's lessons are added as new Drafts next to the old ones. The default.</summary>
    public const string AddDrafts = "AddDrafts";

    /// <summary>A changed file updates the lessons it produced last time, in place.</summary>
    public const string Overwrite = "Overwrite";

    public static readonly IReadOnlyList<string> All = [AddDrafts, Overwrite];
}

public static class DriveSyncModes
{
    /// <summary>The admin presses "Check for changes" (and may get a daily notification). The default.</summary>
    public const string Manual = "Manual";

    /// <summary>Changes are fetched, read and approved without anyone pressing anything.</summary>
    public const string Automatic = "Automatic";

    public static readonly IReadOnlyList<string> All = [Manual, Automatic];
}

public static class DriveSourceStatuses
{
    public const string Active = "Active";
    public const string Disconnected = "Disconnected";
    public const string Error = "Error";
}

public static class ImportUploadStatuses
{
    public const string Open = "Open";
    public const string Complete = "Complete";
    public const string Expired = "Expired";
}
