namespace ContentBL.Drive;

/// <param name="Kind">Pdf | GoogleDoc | GoogleSlides | Shortcut | Unsupported.</param>
/// <param name="Revision">md5 for a binary file, "v{version}" for a Google Doc/Slides file.</param>
public sealed record DriveScanEntry(
    string DriveFileId, string RelativePath, string MimeType, long? Size, string Revision, string Kind, string? Problem)
{
    public bool Importable => Kind is DriveFileKinds.Pdf or DriveFileKinds.GoogleDoc or DriveFileKinds.GoogleSlides;
}

public sealed record DriveScan(IReadOnlyList<DriveScanEntry> Files, IReadOnlyList<string> Warnings, bool Truncated);

public static class DriveFileKinds
{
    public const string Pdf = "Pdf";
    public const string GoogleDoc = "GoogleDoc";
    public const string GoogleSlides = "GoogleSlides";
    public const string Shortcut = "Shortcut";
    public const string Unsupported = "Unsupported";
}

/// <summary>
/// Reads a connected folder's tree — names, types, sizes, revisions — without
/// downloading a byte, so the admin sees the structure check and the change list first.
///
/// Rules that keep it inside the folder the admin shared:
/// * the walk starts at the folder and only goes DOWN, through real sub-folders;
/// * a shortcut is listed, never followed — it may point anywhere in the owner's Drive;
/// * depth and file count are capped (<c>GoogleDrive:MaxDepth</c>, <c>MaxFilesPerFolder</c>).
///
/// Paths are built from names with "/" made safe (Drive allows it in a name) and use the
/// import's own structure: [University/Faculty/Year/Department/] Subject / Type / Reference / file.
/// </summary>
public static class DriveScanner
{
    public static async Task<DriveScan> ScanAsync(
        IDriveClient drive, string rootFolderId, int maxFiles, int maxDepth, CancellationToken ct)
    {
        var files = new List<DriveScanEntry>();
        var warnings = new List<string>();
        var truncated = false;

        var queue = new Queue<(string Id, string Path, int Depth)>();
        queue.Enqueue((rootFolderId, "", 0));

        var visited = new HashSet<string>(StringComparer.Ordinal) { rootFolderId };

        while (queue.Count > 0 && !truncated)
        {
            var (folderId, prefix, depth) = queue.Dequeue();

            foreach (var item in (await drive.ListChildrenAsync(folderId, ct)).OrderBy(i => i.Name, StringComparer.Ordinal))
            {
                var path = prefix.Length == 0 ? DriveIds.Segment(item.Name) : $"{prefix}/{DriveIds.Segment(item.Name)}";

                if (item.MimeType == DriveMimeTypes.Folder)
                {
                    if (depth + 1 > maxDepth)
                        warnings.Add($"الفولدر \"{path}\" أعمق من المسموح ({maxDepth} مستويات) فماتقراش");
                    else if (visited.Add(item.Id))
                        queue.Enqueue((item.Id, path, depth + 1));

                    continue;
                }

                if (files.Count >= maxFiles)
                {
                    truncated = true;
                    warnings.Add($"الفولدر فيه أكتر من {maxFiles} ملف؛ اتقرا أول {maxFiles} بس");
                    break;
                }

                files.Add(Entry(item, path));
            }
        }

        return new DriveScan(files, warnings, truncated);
    }

    private static DriveScanEntry Entry(DriveItem item, string path)
    {
        if (item.MimeType == DriveMimeTypes.Shortcut || item.ShortcutTargetId is not null)
            return new DriveScanEntry(item.Id, path, item.MimeType, null, "-", DriveFileKinds.Shortcut,
                "اختصار (shortcut) — مش بيتقرا؛ حط الملف نفسه في الفولدر");

        var kind = item.MimeType switch
        {
            DriveMimeTypes.Pdf => DriveFileKinds.Pdf,
            DriveMimeTypes.GoogleDoc => DriveFileKinds.GoogleDoc,
            DriveMimeTypes.GoogleSlides => DriveFileKinds.GoogleSlides,
            _ => DriveFileKinds.Unsupported
        };

        var revision = item.Md5 ?? (item.Version is long v ? $"v{v}" : item.ModifiedTime?.Ticks.ToString() ?? "-");

        return new DriveScanEntry(item.Id, path, item.MimeType, item.Size, revision, kind,
            kind == DriveFileKinds.Unsupported
                ? $"النوع ده مش مدعوم ({Short(item.MimeType)}) — PDF أو Google Docs / Slides بس"
                : null);
    }

    private static string Short(string mime) => mime.Length <= 60 ? mime : mime[..60];
}
