using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using ContentBL.Drive;
using ContentBL.Import;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shared.Users;
using Volt.TestSupport;

namespace Integration.Tests;

/// <summary>
/// "Import from Drive" end to end, against a scripted Google Drive: connect (with the
/// ownership proof), check, import (background fetch, Slides exported to PDF), approve;
/// then a sync that fetches only the changed file — once as new drafts, once in Overwrite
/// mode updating a PUBLISHED lesson in place — automatic sync, and the daily notification.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class DriveImportTests : IDisposable
{
    private const string Owner = "owner@uni.test";
    // One folder per test: a folder can be connected once, and the database is shared.
    private readonly string Root = "root-" + Guid.NewGuid().ToString("N")[..12];

    private readonly FakeDrive _drive = new();
    private readonly CapturedNotifications _notified = new();
    private readonly VoltApp? _app;

    public DriveImportTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            // appsettings.json ships GoogleDrive:Enabled = false (no service account in dev);
            // without this every connect is refused as "not configured" before any check.
            _app = new VoltApp(db.ConnectionString,
                settings: new Dictionary<string, string?> { ["GoogleDrive:Enabled"] = "true" },
                services: services =>
            {
                services.RemoveAll<IDriveClient>();
                services.AddSingleton<IDriveClient>(_drive);
                services.RemoveAll<IGoogleIdentityVerifier>();
                services.AddSingleton<IGoogleIdentityVerifier>(new TokenIsEmail());
                services.RemoveAll<ILearnerNotifierForDrive>();
                services.AddSingleton<ILearnerNotifierForDrive>(_notified);
            });
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    // ======================================================================= the folder

    private void BuildFolder()
    {
        _drive.Folder(Root, "Course", parent: null, permissions: [new DrivePermission("writer", "user", Owner)]);
        _drive.Folder("f-subject", "Circuits 1", Root);
        _drive.Folder("f-books", "Books", "f-subject");
        _drive.Folder("f-ref", "Circuit Analysis (2026, Dr A)", "f-books");
        _drive.File("file-book", "book.pdf", "f-ref", DriveMimeTypes.Pdf, Book("first edition"));
        _drive.Folder("f-slides", "Slides", "f-subject");
        _drive.Folder("f-lectures", "Lectures (2026, Eng B)", "f-slides");
        _drive.File("file-slides", "Week 1", "f-lectures", DriveMimeTypes.GoogleSlides, Slides());
        _drive.File("file-word", "notes.docx", "f-subject", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", [1, 2, 3]);
        _drive.Shortcut("file-shortcut", "elsewhere", "f-subject", target: "some-other-file");
    }

    private static byte[] Book(string marker) => TestPdf.Build(
        [
            ["Chapter 1 Basics", "1.1 Charge", $"Charge is measured in coulombs ({marker})."],
            ["1.2 Current", "Current is the flow of charge."],
            ["Chapter 2 Laws", "2.1 Ohm's law", "V equals I times R."]
        ],
        bookmarks: [("Chapter 1 Basics", 1), ("Chapter 2 Laws", 3)]);

    private static byte[] Slides() => TestPdf.Build(
    [
        ["Chapter 1 Basics", "Slide about charge."],
        ["Chapter 2 Laws", "Slide about Ohm."]
    ]);

    private async Task<(int University, int Faculty, int Year, ApiClient Admin, ApiClient Platform)> CampusAsync()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"drv-{Guid.NewGuid():N}"[..30], name = "Drive U" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "Second", hasDepartments = false });

        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@drive.test");
        var email = (await candidate.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/academics/universities/{university}/admins", new { email });

        return (university, faculty, year, App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin), platform);
    }

    /// <summary>What the two background workers do: fetch from Drive, then read.</summary>
    private async Task RunWorkersAsync()
    {
        using var scope = App.Services.CreateScope();
        var fetcher = scope.ServiceProvider.GetRequiredService<DriveFetcher>();
        var processor = scope.ServiceProvider.GetRequiredService<ImportProcessor>();

        while (await fetcher.FetchNextAsync(CancellationToken.None) | await processor.ProcessNextAsync(CancellationToken.None))
        {
        }
    }

    // ======================================================================= tests

    [SqlFact]
    public async Task AFolderIsConnectedChecked_ImportedAndSyncedFileByFile()
    {
        BuildFolder();
        var (university, faculty, year, admin, platform) = await CampusAsync();
        var elsewhere = (await CampusAsync()).Admin;

        // ---- connect: the Google account must own or edit the folder
        var connect = new { folder = $"https://drive.google.com/drive/folders/{Root}?usp=sharing", googleIdToken = "someone@else.test",
            universityId = university, facultyId = faculty, studyYearId = year };
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync("/api/admin/drive-sources", connect)).Status);

        var (status, source) = await admin.PostAsync("/api/admin/drive-sources", connect with { googleIdToken = Owner });
        Assert.True(status == HttpStatusCode.OK, source.ToString());
        var id = source.GetProperty("id").GetInt32();
        Assert.Equal("AddDrafts", source.GetProperty("updateMode").GetString());
        Assert.Equal("Manual", source.GetProperty("syncMode").GetString());

        // One university per folder; another university cannot even see it.
        Assert.Equal(HttpStatusCode.Conflict, (await platform.PostAsync("/api/admin/drive-sources", connect with { googleIdToken = Owner })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.GetAsync($"/api/admin/drive-sources/{id}")).Status);

        // ---- check: structure and changes, nothing downloaded
        var (_, check) = await admin.PostAsync($"/api/admin/drive-sources/{id}/check");
        Assert.Equal(2, check.GetProperty("newFiles").GetInt32());
        Assert.Equal(2, check.GetProperty("unsupportedFiles").GetInt32());
        Assert.Equal(0, _drive.Downloads);

        var book = check.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("driveFileId").GetString() == "file-book");
        Assert.Equal("Circuits 1/Books/Circuit Analysis (2026, Dr A)/book.pdf", book.GetProperty("relativePath").GetString());
        Assert.Equal("book", book.GetProperty("sourceType").GetString());

        // ---- import: the rights declaration is required, then the fetch runs in the background
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsync($"/api/admin/drive-sources/{id}/import", new { acknowledgeRights = false })).Status);

        var (imported, job) = await admin.PostAsync($"/api/admin/drive-sources/{id}/import", new { acknowledgeRights = true });
        Assert.True(imported == HttpStatusCode.OK, job.ToString());
        Assert.Equal("Fetching", job.GetProperty("status").GetString());
        var importId = job.GetProperty("id").GetInt32();

        // One import of a folder at a time: a second would fetch and draft the same changes again.
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsync($"/api/admin/drive-sources/{id}/import", new { acknowledgeRights = true })).Status);

        await RunWorkersAsync();

        var (_, preview) = await admin.GetAsync($"/api/admin/imports/{importId}");
        Assert.Equal("ReadyForReview", preview.GetProperty("status").GetString());
        Assert.Equal(2, preview.GetProperty("progress").GetProperty("fetchedFiles").GetInt32());
        Assert.Equal(1, _drive.Exports);   // the Slides file arrived as a PDF

        var (approved, approval) = await admin.PostAsync($"/api/admin/imports/{importId}/approve");
        Assert.True(approved == HttpStatusCode.OK, approval.ToString());
        var subjectId = approval.GetProperty("subjectsCreated")[0].GetInt32();

        // ---- a second check: nothing changed
        (_, check) = await admin.PostAsync($"/api/admin/drive-sources/{id}/check");
        Assert.Equal((0, 0, 2), (check.GetProperty("newFiles").GetInt32(), check.GetProperty("changedFiles").GetInt32(), check.GetProperty("unchangedFiles").GetInt32()));

        // ---- the book changes in Drive: only it is fetched, as new drafts beside the old lessons
        _drive.Update("file-book", Book("second edition"));
        var downloadsBefore = _drive.Downloads;

        (_, check) = await admin.PostAsync($"/api/admin/drive-sources/{id}/check");
        Assert.Equal(1, check.GetProperty("changedFiles").GetInt32());

        (_, job) = await admin.PostAsync($"/api/admin/drive-sources/{id}/import", new { acknowledgeRights = true });
        await RunWorkersAsync();
        Assert.Equal(downloadsBefore + 1, _drive.Downloads);

        int lessonsBefore;
        using (var scope = App.Services.CreateScope())
            lessonsBefore = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Lessons.CountAsync(l => l.Level.TrackId == subjectId);

        (approved, approval) = await admin.PostAsync($"/api/admin/imports/{job.GetProperty("id").GetInt32()}/approve");
        Assert.True(approved == HttpStatusCode.OK, approval.ToString());
        Assert.True(approval.GetProperty("lessonsCreated").GetInt32() > 0);

        // ---- once approved, the changed file is up to date: the next check has nothing to do
        // (it used to record the old revision again, so the file stayed "Changed" forever)
        (_, check) = await admin.PostAsync($"/api/admin/drive-sources/{id}/check");
        Assert.Equal((0, 0), (check.GetProperty("newFiles").GetInt32(), check.GetProperty("changedFiles").GetInt32()));

        // ---- Overwrite mode: the next change updates the lessons in place — a published one stays published
        await admin.OkAsync(HttpMethod.Patch, $"/api/admin/drive-sources/{id}", new { updateMode = "Overwrite" });

        int publishedLesson;
        using (var scope = App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            // The lesson of the current (second) edition that holds the changing sentence.
            publishedLesson = await db.Lessons
                .Where(l => l.Level.TrackId == subjectId
                         && l.LessonContents.Any(c => c.Content != null && c.Content.Contains("second edition")))
                .Select(l => l.Id)
                .SingleAsync();
        }

        await admin.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{publishedLesson}/publish", new { isPublished = true });

        _drive.Update("file-book", Book("third edition"));
        (_, job) = await admin.PostAsync($"/api/admin/drive-sources/{id}/import", new { acknowledgeRights = true });
        await RunWorkersAsync();
        (approved, approval) = await admin.PostAsync($"/api/admin/imports/{job.GetProperty("id").GetInt32()}/approve");

        Assert.True(approved == HttpStatusCode.OK, approval.ToString());
        Assert.True(approval.GetProperty("lessonsUpdated").GetInt32() > 0);

        using (var scope = App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            var lesson = await db.Lessons.Include(l => l.LessonContents).SingleAsync(l => l.Id == publishedLesson);

            Assert.Equal(LessonStates.Published, lesson.Status);
            Assert.Contains(lesson.LessonContents, c => c.Content != null && c.Content.Contains("third edition"));
            Assert.DoesNotContain(lesson.LessonContents, c => c.Content != null && c.Content.Contains("second edition"));
        }

        // ---- automatic sync needs the standing declaration
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PatchAsync($"/api/admin/drive-sources/{id}", new { syncMode = "Automatic" })).Status);
        await admin.OkAsync(HttpMethod.Patch, $"/api/admin/drive-sources/{id}", new { syncMode = "Automatic", acknowledgeStandingRights = true });

        _drive.Update("file-slides", Slides());   // a new version of the Slides file
        await RunScheduledSyncAsync(id);
        await RunWorkersAsync();

        using (var scope = App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            var automatic = await db.ImportJobs.Where(j => j.DriveSourceId == id).OrderByDescending(j => j.Id).FirstAsync();

            Assert.True(automatic.AutoApprove);
            Assert.Equal(ImportJobStatuses.Approved, automatic.Status);
        }

        // ---- the next scheduled sync finds nothing new: no second import of the same version
        int jobsAfterSync;
        using (var scope = App.Services.CreateScope())
            jobsAfterSync = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().ImportJobs.CountAsync(j => j.DriveSourceId == id);

        await RunScheduledSyncAsync(id);
        await RunWorkersAsync();

        using (var scope = App.Services.CreateScope())
            Assert.Equal(jobsAfterSync, await scope.ServiceProvider.GetRequiredService<ContentDbContext>().ImportJobs.CountAsync(j => j.DriveSourceId == id));

        // ---- disconnect: imported content stays
        await admin.OkAsync(HttpMethod.Delete, $"/api/admin/drive-sources/{id}");
        Assert.Equal(0, (await admin.GetAsync("/api/admin/drive-sources")).Data.GetArrayLength());

        using (var scope = App.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Lessons.CountAsync(l => l.Level.TrackId == subjectId) >= lessonsBefore);
    }

    [SqlFact]
    public async Task AManualFolderWithTheDailyNotificationTellsItsAdmin_WithoutImporting()
    {
        BuildFolder();
        var (university, faculty, year, admin, _) = await CampusAsync();

        var (_, source) = await admin.PostAsync("/api/admin/drive-sources", new
        {
            folder = Root, googleIdToken = Owner, universityId = university, facultyId = faculty, studyYearId = year,
            dailyNotification = true
        });
        var id = source.GetProperty("id").GetInt32();

        await RunScheduledSyncAsync(id);

        var notice = Assert.Single(_notified.Calls);
        Assert.Equal((id, 2), (notice.SourceId, notice.Pending));

        using var scope = App.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<ContentDbContext>().ImportJobs.AnyAsync(j => j.DriveSourceId == id));
    }

    [SqlFact]
    public async Task AFolderWhoseAdminLostTheirRightsStopsSyncing_UntilAnotherAdminTakesItOver()
    {
        BuildFolder();
        var (university, faculty, year, admin, platform) = await CampusAsync();

        var (_, source) = await admin.PostAsync("/api/admin/drive-sources", new
        {
            folder = Root, googleIdToken = Owner, universityId = university, facultyId = faculty, studyYearId = year
        });
        var id = source.GetProperty("id").GetInt32();
        await admin.OkAsync(HttpMethod.Patch, $"/api/admin/drive-sources/{id}", new { syncMode = "Automatic", acknowledgeStandingRights = true });

        // The Platform admin removes them from the university: their token may still be
        // valid, but scheduled work runs on their CURRENT rights.
        await platform.OkAsync(HttpMethod.Delete, $"/api/admin/academics/universities/{university}/admins/{admin.UserId}");

        await RunScheduledSyncAsync(id);

        using (var scope = App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
            var stopped = await db.DriveSources.AsNoTracking().SingleAsync(s => s.Id == id);

            Assert.Equal(DriveSourceStatuses.Error, stopped.Status);
            Assert.NotNull(stopped.LastError);
            Assert.False(await db.ImportJobs.AnyAsync(j => j.DriveSourceId == id));
        }

        // Another admin saves its settings and takes it over. The standing declaration was
        // the previous admin's, so it is back to Manual until the new one makes their own.
        var (status, taken) = await platform.PatchAsync($"/api/admin/drive-sources/{id}", new { dailyNotification = false });
        Assert.True(status == HttpStatusCode.OK, taken.ToString());
        Assert.Equal(("Active", "Manual"), (taken.GetProperty("status").GetString(), taken.GetProperty("syncMode").GetString()));
        // Nulls are left out of the JSON: no standingRightsAt at all.
        Assert.False(taken.TryGetProperty("standingRightsAt", out var rights) && rights.ValueKind != JsonValueKind.Null);

        using (var scope = App.Services.CreateScope())
            Assert.Equal(platform.UserId, (await scope.ServiceProvider.GetRequiredService<ContentDbContext>()
                .DriveSources.AsNoTracking().SingleAsync(s => s.Id == id)).ConnectedByUserId);
    }

    [SqlFact]
    public async Task AnArchivedUniversityTakesNoDriveFolder()
    {
        BuildFolder();
        var (university, faculty, year, admin, platform) = await CampusAsync();

        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/universities/{university}/status", new { status = "Archived" });

        var (status, body) = await admin.PostAsync("/api/admin/drive-sources", new
        {
            folder = Root, googleIdToken = Owner, universityId = university, facultyId = faculty, studyYearId = year
        });

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("مؤرشفة", body.ToString());
    }

    [SqlFact]
    public async Task AFolderThatIsNotSharedWithThePlatformSaysSo()
    {
        var (university, _, _, admin, _) = await CampusAsync();

        var (status, body) = await admin.PostAsync("/api/admin/drive-sources",
            new { folder = "not-shared-folder-99", googleIdToken = Owner, universityId = university });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(FakeDrive.ServiceAccount, body.ToString());
    }

    /// <summary>The DriveSyncWorker's step, for one folder made due.</summary>
    private async Task RunScheduledSyncAsync(int sourceId)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();

        await db.DriveSources.Where(s => s.Id == sourceId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastCheckedAt, (DateTime?)null));

        await scope.ServiceProvider.GetRequiredService<DriveSourceService>()
            .RunDueSyncsAsync(_notified, CancellationToken.None);
    }

    // ======================================================================= fakes

    private sealed class TokenIsEmail : IGoogleIdentityVerifier
    {
        public Task<string?> VerifyAsync(string idToken, CancellationToken ct) =>
            Task.FromResult<string?>(idToken.Contains('@') ? idToken : null);
    }

    private sealed class CapturedNotifications : ILearnerNotifierForDrive
    {
        public List<(Guid UserId, int SourceId, int Pending)> Calls { get; } = [];

        public Task NotifyAsync(Guid userId, int sourceId, string folderName, int pendingChanges, CancellationToken ct)
        {
            Calls.Add((userId, sourceId, pendingChanges));
            return Task.CompletedTask;
        }
    }

    /// <summary>A Drive folder tree in memory, as the service account would see it.</summary>
    private sealed class FakeDrive : IDriveClient
    {
        public const string ServiceAccount = "importer@volt-test.iam.gserviceaccount.com";

        private readonly Dictionary<string, (DriveItem Item, string? Parent, byte[]? Bytes, List<DrivePermission> Permissions)> _items = new();

        public int Downloads { get; private set; }

        public int Exports { get; private set; }

        public bool IsConfigured => true;

        public string? ServiceAccountEmail => ServiceAccount;

        public void Folder(string id, string name, string? parent, List<DrivePermission>? permissions = null) =>
            _items[id] = (new DriveItem(id, name, DriveMimeTypes.Folder, null, null, 1, DateTime.UtcNow, null), parent, null, permissions ?? []);

        public void File(string id, string name, string parent, string mime, byte[] bytes) =>
            _items[id] = (Item(id, name, mime, bytes, version: 1), parent, bytes, []);

        public void Shortcut(string id, string name, string parent, string target) =>
            _items[id] = (new DriveItem(id, name, DriveMimeTypes.Shortcut, null, null, 1, DateTime.UtcNow, target), parent, null, []);

        public void Update(string id, byte[] bytes)
        {
            var (item, parent, _, permissions) = _items[id];
            _items[id] = (Item(id, item.Name, item.MimeType, bytes, (item.Version ?? 1) + 1), parent, bytes, permissions);
        }

        private static DriveItem Item(string id, string name, string mime, byte[] bytes, long version) =>
            DriveMimeTypes.IsGoogleNative(mime)
                // Google-native files have no size and no md5: only a version.
                ? new DriveItem(id, name, mime, null, null, version, DateTime.UtcNow, null)
                : new DriveItem(id, name, mime, bytes.Length, Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant(), version, DateTime.UtcNow, null);

        public Task<DriveItem?> GetAsync(string id, CancellationToken ct) =>
            Task.FromResult(_items.TryGetValue(id, out var entry) ? entry.Item : null);

        public Task<IReadOnlyList<DriveItem>> ListChildrenAsync(string folderId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DriveItem>>(_items.Values.Where(e => e.Parent == folderId).Select(e => e.Item).ToList());

        public Task<IReadOnlyList<DrivePermission>> ListPermissionsAsync(string id, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DrivePermission>>(_items[id].Permissions);

        public async Task<long> DownloadAsync(string id, Stream destination, long maxBytes, CancellationToken ct)
        {
            Downloads++;
            var bytes = _items[id].Bytes!;
            await destination.WriteAsync(bytes, ct);
            return bytes.Length;
        }

        public async Task<long> ExportPdfAsync(string id, Stream destination, long maxBytes, CancellationToken ct)
        {
            Exports++;
            var bytes = _items[id].Bytes!;
            await destination.WriteAsync(bytes, ct);
            return bytes.Length;
        }
    }
}
