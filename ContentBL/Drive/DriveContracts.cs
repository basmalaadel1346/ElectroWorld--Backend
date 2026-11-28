using System.Text.RegularExpressions;

namespace ContentBL.Drive;

/// <summary>Bound from "GoogleDrive". Every limit has a floor and a ceiling.</summary>
public sealed class DriveSettings
{
    public const string SectionName = "GoogleDrive";

    /// <summary>Off = the Drive endpoints answer "not configured" and no worker touches Drive.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The service account's JSON key, inline. Keep it in user-secrets or an environment
    /// variable (<c>GoogleDrive__ServiceAccountKeyJson</c>) — never in appsettings.json.
    /// </summary>
    public string ServiceAccountKeyJson { get; set; } = string.Empty;

    /// <summary>Or a path to the key file (outside the web root, readable by the app only).</summary>
    public string ServiceAccountKeyPath { get; set; } = string.Empty;

    /// <summary>
    /// The OAuth client id of the dashboard's "Sign in with Google" button — the audience
    /// of the ID token that proves which Google account the admin is. Blank = <c>Google:ClientId</c>.
    /// </summary>
    public string SignInClientId { get; set; } = string.Empty;

    /// <summary>Most files one folder may hold (all levels).</summary>
    public int MaxFilesPerFolder { get; set; } = 500;

    /// <summary>Deepest folder level read (University/Faculty/Year/Department/Subject/Type/Reference = 7).</summary>
    public int MaxDepth { get; set; } = 8;

    /// <summary>How often a connected folder is checked for changes (daily notification, automatic sync), in hours.</summary>
    public int SyncIntervalHours { get; set; } = 24;

    /// <summary>Retries of one Drive call after a rate limit (403/429) or a 5xx, with exponential backoff.</summary>
    public int MaxRetries { get; set; } = 4;

    public int EffectiveMaxFiles => Math.Clamp(MaxFilesPerFolder, 1, 5000);

    public int EffectiveMaxDepth => Math.Clamp(MaxDepth, 1, 12);

    public TimeSpan SyncInterval => TimeSpan.FromHours(Math.Clamp(SyncIntervalHours, 1, 168));

    public int EffectiveMaxRetries => Math.Clamp(MaxRetries, 0, 8);
}

/// <summary>A file or folder as Drive describes it.</summary>
/// <param name="Md5">md5Checksum — binary files only.</param>
/// <param name="Version">Increases on every change — what a Google Doc/Slides file is compared on.</param>
/// <param name="ShortcutTargetId">Set for a shortcut. Shortcuts are never followed.</param>
public sealed record DriveItem(
    string Id, string Name, string MimeType, long? Size, string? Md5, long? Version, DateTime? ModifiedTime, string? ShortcutTargetId);

public sealed record DrivePermission(string Role, string Type, string? EmailAddress);

/// <summary>
/// What the import needs from Google Drive — read-only, through the platform's service
/// account. An interface so the whole Drive flow is tested with a scripted folder.
/// </summary>
public interface IDriveClient
{
    bool IsConfigured { get; }

    /// <summary>The address admins share their folders with (Viewer).</summary>
    string? ServiceAccountEmail { get; }

    /// <summary>The item, or null when it does not exist or is not shared with the service account.</summary>
    Task<DriveItem?> GetAsync(string id, CancellationToken ct);

    Task<IReadOnlyList<DriveItem>> ListChildrenAsync(string folderId, CancellationToken ct);

    Task<IReadOnlyList<DrivePermission>> ListPermissionsAsync(string id, CancellationToken ct);

    /// <summary>The file's bytes into <paramref name="destination"/>; throws past <paramref name="maxBytes"/>.</summary>
    Task<long> DownloadAsync(string id, Stream destination, long maxBytes, CancellationToken ct);

    /// <summary>A Google Doc/Slides file exported as PDF; throws past <paramref name="maxBytes"/>.</summary>
    Task<long> ExportPdfAsync(string id, Stream destination, long maxBytes, CancellationToken ct);
}

/// <summary>"Sign in with Google" on the dashboard proves which Google account the admin is.</summary>
public interface IGoogleIdentityVerifier
{
    /// <summary>The verified email of the ID token, or null when the token is invalid.</summary>
    Task<string?> VerifyAsync(string idToken, CancellationToken ct);
}

/// <summary>Drive's answer was a refusal we can explain (too large, not exportable …), not an outage.</summary>
public sealed class DriveFileException : Exception
{
    public DriveFileException(string message) : base(message)
    {
    }
}

public static class DriveMimeTypes
{
    public const string Folder = "application/vnd.google-apps.folder";
    public const string Shortcut = "application/vnd.google-apps.shortcut";
    public const string GoogleDoc = "application/vnd.google-apps.document";
    public const string GoogleSlides = "application/vnd.google-apps.presentation";
    public const string Pdf = "application/pdf";

    /// <summary>Imported as-is (PDF) or exported to PDF on the way in (Docs, Slides).</summary>
    public static bool IsImportable(string mimeType) => mimeType is Pdf or GoogleDoc or GoogleSlides;

    public static bool IsGoogleNative(string mimeType) => mimeType is GoogleDoc or GoogleSlides;
}

public static class DriveIds
{
    private static readonly Regex FromUrl = new(@"(?:/folders/|[?&]id=)(?<id>[A-Za-z0-9_\-]{10,})", RegexOptions.Compiled);

    private static readonly Regex Bare = new(@"^[A-Za-z0-9_\-]{10,128}$", RegexOptions.Compiled);

    /// <summary>The folder id from a Drive link (…/folders/{id}, …?id={id}) or a bare id; null otherwise.</summary>
    public static string? FolderId(string? linkOrId)
    {
        var value = linkOrId?.Trim();

        if (string.IsNullOrEmpty(value))
            return null;

        if (Bare.IsMatch(value))
            return value;

        var match = FromUrl.Match(value);
        return match.Success ? match.Groups["id"].Value : null;
    }

    /// <summary>
    /// A Drive name made safe as one path segment: Drive allows "/" in names, which would
    /// otherwise split one folder into two levels of the import's structure.
    /// </summary>
    public static string Segment(string name)
    {
        var cleaned = name.Replace('/', '∕').Replace('\\', '∕').Trim();
        return cleaned is "" or "." or ".." ? "_" : cleaned;
    }
}
