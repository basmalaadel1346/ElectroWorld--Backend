# Google Drive import

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-07
> **Spec:** 5.2 import pipeline with a Google Drive folder as the source (migration 017), and the three product decisions of 2026-10-06: access through a service account and a shared folder, what happens to files that change after approval, and how changes are synced.

## Why

A university's course material usually already lives in a Google Drive folder, and it keeps changing during the term. Downloading the folder and uploading it again after every change is slow, and it imports everything twice. With a Drive source, the admin connects the folder once, presses "Check for changes", and imports only the new and changed files. They go through the same pipeline as an upload: reading, preview, split-screen review, and approval as Drafts (see [Content import](content-import.md)).

### Decisions (2026-10-06)

1. **Access through a service account and a shared folder.** The platform has one Google **service account**. The admin shares the course folder with the service account's email address, as Viewer.
   - Reading users' own Drives through OAuth would need Google's app verification and a security assessment. A service account that only sees folders shared with it needs neither.
   - The service account has the `drive.readonly` scope. It sees only what was shared with it, and it never writes to Drive.
   - Nobody's own Google account grants the platform anything. An admin's "Sign in with Google" only proves which Google account they are, so the platform can check that they own the folder. No Google token is stored. Learners never touch Drive.
2. **Files that change after approval.**
   - By default (`UpdateMode = AddDrafts`), a changed file is imported as **new Drafts** next to the old lessons. Nothing students see changes until an admin publishes.
   - The admin setting "Auto-update / overwrite lessons automatically" (`UpdateMode = Overwrite`) updates the old lessons in place instead. Lessons the new version no longer has are hidden if they were published. The approval reports `lessonsUpdated` and `lessonsHidden`.
3. **Sync.**
   - By default (`SyncMode = Manual`), the admin presses "Check for changes". An optional **daily notification** (`dailyNotification`, the real-time event `driveChangesDetected`) tells them when the folder has something new.
   - The admin setting "Fully automatic sync" (`SyncMode = Automatic`) fetches, reads and approves changes with no manual step (`AutoApprove`). It requires a standing rights declaration.

## Who can do what

| | Platform admin | University admin |
|---|---|---|
| Read the setup (service-account address) | yes | yes |
| Connect a folder to a university | every university | own university only (404 otherwise) |
| Connect a folder to the kids track | yes | no (404) |
| List, read, change settings, check, import, disconnect | every folder | own university's folders (404 otherwise) |
| Review and approve the resulting import | as any import, see [Content import](content-import.md) | own university's imports |
| Students and parents | 403 on every endpoint | |

Being an admin is not enough to connect a folder. The admin must also prove, through Google Sign-In, that their Google account owns or can edit the folder. That proof is what ties a folder to one university: the service account sees every folder anyone shared with it, so without it one university could connect another's folder.

## How it works

```
share folder with the service account (Viewer)
        │
POST /api/admin/drive-sources  (Google ID token: owner/editor?)  ──► DriveSource (Active)
        │
POST …/{id}/check   ──► list of New / Changed / Unchanged / Removed / Unsupported files (nothing downloaded)
        │
POST …/{id}/import  ──► ImportJob "Fetching" ──(DriveFetcher)──► "Queued" ──► the normal import pipeline ──► approve
```

### Setting up the service account (once per platform)

1. In the Google Cloud console, create a project or reuse one.
2. Enable the **Google Drive API** for that project.
3. Create a **service account** (IAM & Admin → Service accounts). It needs no project role: everything it can read comes from the folders shared with it.
4. On the service account, add a key of type **JSON** and download it.
5. Give the key to the application, **never in `appsettings.json`**:
   - user secrets: `dotnet user-secrets set "GoogleDrive:ServiceAccountKeyJson" "$(cat key.json)" --project ElectroWorld`;
   - or the environment variable `GoogleDrive__ServiceAccountKeyJson`;
   - or `GoogleDrive:ServiceAccountKeyPath`: the path of the key file, outside the web root and readable by the app only.

   `ServiceAccountKeyJson` wins when both are set.
6. Set the OAuth client id of the dashboard's "Sign in with Google" button: `GoogleDrive:SignInClientId`, or leave it blank to use `Google:ClientId`. Without a client id no ID token can be verified, so no folder can be connected.
7. Restart the application. `GoogleDriveClient` loads the key once, at startup, with the `drive.readonly` scope.
   - The key is read as a **service-account key only** (`CredentialFactory.FromJson<ServiceAccountCredential>`). Any other credential JSON is refused, for example an "external account" file that would make the server fetch tokens from URLs written inside it.
   - A missing, broken or refused key is logged (never its content), and Drive import is then unavailable: the endpoints answer 409 and `GET …/setup` says `configured: false`.

### Connecting a folder

1. The dashboard calls `GET /api/admin/drive-sources/setup`. It returns `{ configured, serviceAccountEmail, signInConfigured }`.
2. The admin shares the folder in Drive with `serviceAccountEmail` as **Viewer**.
3. The admin presses "Sign in with Google" and posts the ID token with the folder link to `POST /api/admin/drive-sources`.

`DriveSourceService.ConnectAsync` checks, in this order:

1. Drive is configured. Otherwise 409.
2. **Target and scope**, by the same rules as an upload (`ImportService.ValidateTargetAsync`): a `universityId` (with optional faculty, year and department) or a `trackId`. A missing or out-of-scope target is 404. An Archived university is 409: `"الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول"`.
3. `updateMode` and `syncMode`: left out means the default (`AddDrafts`, `Manual`). An unknown value is 400, with the same messages as `PATCH`, so a typo never connects a folder in a mode nobody chose.
4. `syncMode = Automatic` needs `acknowledgeStandingRights = true`. Otherwise 400.
5. The folder is a Drive link (`…/folders/{id}`, `…?id={id}`) or a bare id (`DriveIds.FolderId`). Otherwise 400.
6. **Who the admin is on Google.** `GoogleIdentityVerifier` (in `ContentBL/Drive/GoogleDriveClient.cs`) validates the ID token against Google's keys, with our client id as the audience, and requires a verified email. Otherwise 400.
7. **The service account can see the folder.** Otherwise 400, with the address to share it with. A folder that is not shared looks exactly like one that does not exist, on purpose.
8. **Ownership.** The folder's permissions must contain a `user` permission for that email (letter case ignored) with role `owner`, `organizer`, `fileOrganizer` or `writer`. `organizer` and `fileOrganizer` are shared-drive roles. Viewer and commenter access, or access through a group or a domain, does not count. Otherwise 403.
9. **One live connection per folder.** Otherwise 409. Two simultaneous connects are decided by the unique index `UQ_DriveSources_FolderId_Active`, and the loser also gets 409.

In steps 7 and 8, any other Google API error while reading the folder or its permissions (after the client's retries) is a 400 the admin can act on, not a 500: `"Google Drive رفض قراءة الفولدر ({code}). اتأكد إنه متشارك مع {serviceAccountEmail} وجرّب تاني"`. Examples are an access error on the permission list, or a quota still exceeded.

The connection stores the folder's id and name, the proven Google email (`OwnerEmail`), who connected it, its target, `UpdateMode` (default `AddDrafts`), `SyncMode` (default `Manual`), `DailyNotification`, and, if given, when and by whom the standing rights declaration was made.

### Check for changes

`POST /api/admin/drive-sources/{id}/check` reads the folder tree without downloading a byte (`ContentBL/Drive/DriveScanner.cs`), then compares it with what was imported before (`DriveSourceService.CheckInternalAsync`).

The walk stays inside the shared folder:

- It starts at the folder and only goes **down**, through real sub-folders, in name order.
- A **shortcut** is listed but never followed, because it may point anywhere in the owner's Drive: `"اختصار (shortcut) — مش بيتقرا؛ حط الملف نفسه في الفولدر"`.
- Depth is capped at `GoogleDrive:MaxDepth`. A deeper folder is skipped with a warning.
- The file count is capped at `GoogleDrive:MaxFilesPerFolder`. When the cap is hit, the response has `truncated: true` and a warning. A scan cut short did not list everything, so it marks no file `Removed`.
- A `/` in a Drive name is replaced by `∕`, so one folder never becomes two levels of the structure.

The paths follow the import's own structure, `[University/Faculty/Year/Department/] Subject / Books|Slides|Sections / Reference / file`, and are read by the same `ImportPathParser` as an upload. A path with no type folder, or no subject folder before it, gets a `problem` note. It is still importable, and the placement can be fixed in the preview.

Each file gets a kind and a revision:

| Kind | Revision compared | Imported as |
|---|---|---|
| `Pdf` | `md5Checksum` | the PDF itself |
| `GoogleDoc`, `GoogleSlides` | `v{version}` | exported to PDF |
| `Shortcut`, `Unsupported` (anything else: `.docx`, `.pptx`, images …) | — | not imported: `"النوع ده مش مدعوم (…) — PDF أو Google Docs / Slides بس"` |

And a change against `DriveSourceFiles`:

- **`New`**: never imported.
- **`Changed`**: imported, and the revision differs.
- **`Unchanged`**: imported at this revision.
- **`Removed`**: no longer in the folder, according to a complete scan. It is only noted (`"اتشال من الفولدر — المحتوى اللي اتعمل منه زي ما هو"`). Nothing imported from it is changed.
- **`Unsupported`**: shortcuts and unsupported types.

The check saves what it saw, `LastCheckedAt`, and `PendingChanges` (New + Changed). The response is `{ sourceId, folderName, newFiles, changedFiles, unchangedFiles, removedFiles, unsupportedFiles, truncated, warnings, files[] }`. Each file has `driveFileId`, `relativePath`, `change`, `kind`, `sizeBytes`, the placement read from its path (`subjectTitle`, `sourceType`, `referenceTitle`) and `problem`.

### Import

`POST /api/admin/drive-sources/{id}/import` takes `{ acknowledgeRights, onlyChanges?, chapterCount?, lessonPages?, extractImages?, generateQuestions?, subjectTitle?, sourceType? }`.

- `acknowledgeRights = true` is required, the same declaration as every upload: `"لازم تأكد إن عندك حق استخدام المحتوى ده قبل الاستيراد (acknowledgeRights)"`.
- **One import of a folder at a time.** While an import of this folder is `Fetching`, `Queued`, `Processing` or `ReadyForReview`, a new one is 409: `"فيه استيراد من الفولدر ده لسه شغال — كمّله (وافق عليه) أو الغيه الأول"`. A second import would fetch and draft the same changes again.
- An Archived university is 409, for every import, manual or scheduled (`DriveSourceService.ImportInternalAsync`).
- It runs a fresh check, then takes the `New` and `Changed` files. With `onlyChanges = false` it also takes `Unchanged` ones. If there is nothing to take, it is 409: `"مفيش ملفات جديدة أو متغيرة في الفولدر"`.
- **One import holds what one upload may.** Files are taken in `RelativePath` order (ordinal) up to `Import:MaxFiles` files and `Import:MaxUploadMegabytes` in total. The first file is always taken. Google Docs and Slides have no size in Drive, so they count as 0 toward the total. The rest stay `New` or `Changed` and come with the next import or sync. Nothing is dropped, and a huge folder never becomes one preview nobody can review.
- It creates a normal import (`ImportJobs`):
  - status `Fetching`, source kind `drive`, name `Drive: {folder name}`;
  - the folder's target;
  - `DriveSourceId`, and the folder's `UpdateMode` copied onto the import;
  - one file per Drive file, with `DriveFileId`, `DriveMimeType`, its placement read from its path, `ChangeKind` (`New` or `Changed`) and, for a changed file, `PreviousImportFileId` (the file of its last import);
  - `DriveRevision`: the revision **this check saw**, which the approval later records. If the file changes again before it is fetched, the next check sees a newer revision and imports it once more.
- It returns the import as `GET /api/admin/imports/{id}` would, with `progress`. The admin who pressed import is its creator and gets its `importStatusChanged` events.

### Fetch (background)

`ContentBL/Drive/DriveFetcher.cs` runs inside `ImportProcessingWorker`, before the reading step, on every tick:

- **Claim.** It claims the oldest `Fetching` import by stamping `ProcessingStartedAt`. A claim older than `Import:StuckProcessingMinutes` is taken to be abandoned and can be claimed again.
- **Download.** Each waiting file is copied to `{Media:RootPath}/originals/drive-{importId}/{guid}.pdf`. A PDF is downloaded as-is, and a Google Doc or Slides file is exported to PDF.
- **Untrusted.** Drive's declared size and type are not believed:
  - The copy stops at `Import:MaxUploadMegabytes` per file: `"الملف أكبر من الحجم المسموح"`.
  - A file is a PDF only if its bytes start with `%PDF-`: `"الملف مش PDF (النوع اتحدد من محتوى الملف)"`.
  - Each file gets a SHA-256.
- **Progress.** `FetchedFiles` and `FetchedBytes` are saved after every file. `totalBytes` is null when a file's size is unknown (Google Docs and Slides have none).
- **A file's own failure.** These fail that file only, with its reason, and the rest of the import goes on:
  - too large, over the export limit, not a PDF, or an incomplete download;
  - **any non-transient Google error on download or export** (`GoogleDriveClient.TransferAsync`):
    - 404: `"الملف اتشال من Drive أو مبقاش متشارك مع المنصة"`;
    - 401 or 403: `"المنصة مبقاش ليها صلاحية على الملف ده في Drive"`;
    - anything else: `"Drive رفض تحميل الملف ({code})"`.
- **An outage.** A rate limit or server error that outlasts the client's retries, or a network failure, stops the fetch and leaves the import `Fetching`. The claim stays stamped, so the import is picked up again only once the claim is stale (`Import:StuckProcessingMinutes`), not on the next tick, where it would hold up the worker. It then resumes from that file, and files already copied are not downloaded again.
- **Giving up.** An outage that hits an import created more than 24 hours ago fails it with `"Drive ما ردّش على المنصة لمدة يوم — جرّب تستورد تاني"`, and the admin gets `importStatusChanged`.
- **Cancel.** A cancelled import stops before its next file.
- **End.** The import becomes `Queued` if at least one file arrived. Otherwise it becomes `Failed` with `"مفيش ملف اتحمّل من Drive — شوف سبب كل ملف"`. Either way the admin gets `importStatusChanged`.

From `Queued` on, it is an ordinary import: reading, OCR, matching, preview and approval (see [Content import](content-import.md)). Files that could not be fetched keep their reason and are not read.

### Approval, and what a changed file does

After a Drive import is approved, `ImportApprover.RecordDriveImportAsync` records each imported file in `DriveSourceFiles` (`Revision`, `ImportedAt`, `LastImportJobId`, `LastImportFileId`), sets the folder's `LastSyncedAt` and lowers `PendingChanges`. The next check compares against these rows, so a file imported at the revision the check saw reads `Unchanged` afterwards.

**`AddDrafts` (default).** Every file, new or changed, becomes new **Draft** lessons, added after the existing lessons of the matched chapters, or in new chapters. The old lessons are not touched: a published one stays published. The admin compares the two, publishes the new lessons and hides the old ones.

**`Overwrite`.** Only a **Changed** file (one with `PreviousImportFileId`) is applied in place, chapter by chapter:

- The n-th lesson the new version proposes for a chapter takes the place of the n-th lesson that the previous version of this file produced in that same chapter. The lesson keeps its id, so learners' progress stays. It also keeps its status, so **a published lesson stays published and shows the new content as soon as the import is approved.**
- On an updated lesson, the title and source pages are replaced, and the blocks that came from the previous file are replaced by the new pages' blocks. Blocks an admin added by hand stay, after the new ones. This is `lessonsUpdated`.
- Extra lessons in the new version are created as Drafts.
- Lessons of the previous version that the new version no longer has are **hidden** if they were published (`Status = Hidden`, never deleted, progress kept). Drafts are left as they are. This is `lessonsHidden`.
- The new version's questions become a new inactive quiz on the updated lesson. The lesson's old quiz is left as it is. Only one lesson quiz per lesson can be active (`UQ_Quizzes_OneActiveLessonQuizPerLesson`).

A `New` file, and every file taken with `onlyChanges = false`, becomes new Drafts in both modes.

### Sync modes and the scheduled check

`ElectroWorld/BackgroundJobs/DriveSyncWorker.cs` runs `DriveSourceService.RunDueSyncsAsync` at startup and then **every hour**, when `GoogleDrive:Enabled` is true. Each run:

1. It picks up to 20 `Active` folders that are in `Automatic` mode or have `DailyNotification`, and whose last check is older than `GoogleDrive:SyncIntervalHours`. It takes the oldest check first. Manual folders without the notification are only ever checked when the admin asks.
2. **It re-checks the connecting admin's current rights.** Scheduled work runs on the authority of the admin who connected the folder, and the token that granted it is long gone. So `ContentAccess.StillAdministersAsync` reads the roles again:
   - an active Platform admin (`IAdminDirectory.IsActivePlatformAdminAsync`) may act on any folder;
   - otherwise the account must still be an active University admin of the folder's university (`GetManagedUniversityIdsAsync`). A kids-track folder needs a Platform admin.

   If the rights are gone, the folder goes to `Status = Error` with `LastError` `"اللي ربط الفولدر ده مبقاش أدمن عليه — المزامنة اتوقفت لحد ما أدمن تاني يحفظ إعداداته ويتولاه"`. Nothing is checked, imported or notified. An `Error` folder is not picked up by later runs until an admin takes it over (see [Taking over a stopped folder](#taking-over-a-stopped-folder)).
3. It runs the check. That updates `LastCheckedAt` and `PendingChanges`, the same as the button.
4. It does nothing more when there is no new or changed file, or when an import of this folder is still `Fetching`, `Queued`, `Processing` or `ReadyForReview`.
5. **Automatic:** unless the folder's university is Archived (then nothing is imported), it imports the changes as the admin who connected the folder, with `AutoApprove = true` and the defaults (changes only, 4 pages per lesson, images on, no generated questions). The import's `RightsAcknowledgedAt` is the date of the standing declaration. When the import is ReadyForReview, `ImportProcessor` approves it within the folder's university scope (the Platform admin's scope for the kids track). If approval fails (for example a file with no subject or year), the import stays `ReadyForReview`, the admin gets `importStatusChanged` with the reason, and it waits for them.
6. **Manual with the daily notification:** it sends `driveChangesDetected` to the admin who connected the folder, at most once every 20 hours. Nothing is imported.

A failed scheduled check sets `LastError` (`"تعذّر فحص الفولدر — اتأكد إنه لسه متشارك مع المنصة"`) and `LastCheckedAt`, so it is tried again after the next interval. The folder stays `Active`: only lost admin rights set `Error`.

### Taking over a stopped folder

A folder in `Status = Error` is taken over by the in-scope admin who saves its settings (`PATCH /api/admin/drive-sources/{id}`, any field, even an unchanged one). `DriveSourceService.UpdateAsync` then:

- makes that admin `ConnectedByUserId`, sets the folder back to `Active` and clears `LastError`;
- clears the standing rights declaration if it was another admin's (`StandingRightsAt`, `StandingRightsByUserId`) and puts `SyncMode` back to `Manual`. The declaration was the previous admin's word, not the new one's. The same `PATCH` can switch back to `Automatic` with `acknowledgeStandingRights: true`.

Until then, an in-scope admin can still check and import an `Error` folder by hand. A manual check keeps the folder's `lastError`, because a successful check does not restore the lost rights. The folder stays `Error`, and the scheduled sync keeps skipping it.

If two saves of the same folder collide (two admins, or an admin and the scheduled sync), the later one is 409: `"إعدادات الفولدر اتغيرت في نفس الوقت — حدّث الصفحة وجرّب تاني"`. The folder's `RowVersion` decides.

### Disconnect

`DELETE /api/admin/drive-sources/{id}` sets `Status = Disconnected` and `SyncMode = Manual`. Content already imported stays, because it is our copy. The admin should also remove the service account from the folder's sharing. Until they do, it can still see the folder, but nothing reads it.

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). Every endpoint is in `ElectroWorld/Controllers/Content/DriveSourcesAdminController.cs`, `[Authorize(Roles = AppRoles.AnyAdmin)]`. The university scope is checked in `DriveSourceService`: a folder outside the admin's scope is 404.

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/admin/drive-sources/setup` | AnyAdmin | `{ configured, serviceAccountEmail, signInConfigured }`. |
| POST | `/api/admin/drive-sources` | AnyAdmin, in scope | Connect: `{ folder, googleIdToken, universityId?, facultyId?, studyYearId?, departmentId?, trackId?, updateMode?, syncMode?, dailyNotification?, acknowledgeStandingRights? }`. 200, 400 (including a Google API error), 403 (not owner or editor), 404 (target out of scope), 409 (not configured, Archived university, already connected). |
| GET | `/api/admin/drive-sources` | AnyAdmin | Connected folders in scope, newest first. Disconnected ones are left out. |
| GET | `/api/admin/drive-sources/{id}` | AnyAdmin, in scope | One folder, disconnected ones included. |
| PATCH | `/api/admin/drive-sources/{id}` | AnyAdmin, in scope | `{ updateMode?, syncMode?, dailyNotification?, acknowledgeStandingRights? }`. On an `Error` folder, the caller takes it over. 400 for unknown values. 409 when disconnected, or when another save landed at the same time. |
| POST | `/api/admin/drive-sources/{id}/check` | AnyAdmin, in scope | "Check for changes": the structure check and change list. Nothing is downloaded. 409 when not configured or disconnected. |
| POST | `/api/admin/drive-sources/{id}/import` | AnyAdmin, in scope | Fetch and import the new and changed files. Returns the import, `Fetching`. 400 without `acknowledgeRights`. 409 when not configured, disconnected, an import of the folder is still in progress, the university is Archived, or there is nothing to import. |
| DELETE | `/api/admin/drive-sources/{id}` | AnyAdmin, in scope | Disconnect. Imported content stays. |

A folder (`DriveSourceResponse`): `id`, `folderId`, `folderName`, `ownerEmail`, `universityId`, `facultyId`, `studyYearId`, `departmentId`, `trackId`, `updateMode`, `syncMode`, `dailyNotification`, `standingRightsAt`, `status`, `lastCheckedAt`, `lastSyncedAt`, `pendingChanges`, `lastError`, `knownFiles`, `createdAt`.

Real-time, on `/hubs/learner`:

- `driveChangesDetected` `{ sourceId, folderName, pendingChanges, endpoint: "/api/admin/drive-sources/{id}/check" }`, sent to the admin who connected the folder (daily notification).
- `importStatusChanged` for the import itself, see [Content import](content-import.md).

**Errors.** Every failure is the standard envelope `{ success: false, message, code }`, with a machine-readable `code`:

- `Validation` for 400;
- `Forbidden` for 403 (the not-owner refusal, and students or parents);
- `NotFound` for 404;
- `Conflict` for 409;
- `Unauthorized` for 401.

401 and 403 bodies use the same envelope. A client acts on `code`, never on the Arabic `message`. See [Content import](content-import.md#api).

Refusal messages, quoted from the code:

- **409, not configured:** `"الاستيراد من Google Drive مش متظبط على السيرفر (GoogleDrive:ServiceAccountKeyJson)"`
- **400, bad link:** `"لينك أو رقم الفولدر غير صحيح"`
- **400, invalid ID token:** `"سجّل الدخول بحساب جوجل الأول (التوكن غير صالح أو منتهي)"`
- **400, folder not shared:** `"الفولدر مش ظاهر للمنصة. شاركه (Viewer) مع {serviceAccountEmail} وجرّب تاني"`
- **403, not owner or editor:** `"حساب جوجل اللي سجلت بيه مش مالك أو محرر للفولدر ده — سجّل بالحساب اللي عنده الفولدر"`
- **409, already connected:** `"الفولدر ده متوصّل بالفعل"`
- **409, Archived university (connect and every import):** `"الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول"`
- **400, Google refused to read the folder or its permissions (connect):** `"Google Drive رفض قراءة الفولدر ({code}). اتأكد إنه متشارك مع {serviceAccountEmail} وجرّب تاني"`
- **409, an import of the folder still in progress:** `"فيه استيراد من الفولدر ده لسه شغال — كمّله (وافق عليه) أو الغيه الأول"`
- **409, two saves of the settings at once:** `"إعدادات الفولدر اتغيرت في نفس الوقت — حدّث الصفحة وجرّب تاني"`
- **400, automatic without the standing declaration:** `"المزامنة التلقائية محتاجة إقرار دائم إن عندك حق استخدام محتوى الفولدر (acknowledgeStandingRights)"`
- **400, unknown mode (connect and PATCH):** `"طريقة التحديث لازم تكون AddDrafts أو Overwrite"`, `"طريقة المزامنة لازم تكون Manual أو Automatic"`
- **409, disconnected:** `"الفولدر ده اتفصل"`
- **409, nothing to import:** `"مفيش ملفات جديدة أو متغيرة في الفولدر"`
- **`lastError`, the connecting admin lost their rights:** `"اللي ربط الفولدر ده مبقاش أدمن عليه — المزامنة اتوقفت لحد ما أدمن تاني يحفظ إعداداته ويتولاه"`
- **A file's reason, Google Doc or Slides over the export limit:** `"ملف Google Docs/Slides أكبر من 10 ميجا بعد التحويل لـ PDF — احفظه PDF في Drive"`
- **A file's reason, refused by Google on download or export:** `"الملف اتشال من Drive أو مبقاش متشارك مع المنصة"` (404), `"المنصة مبقاش ليها صلاحية على الملف ده في Drive"` (401/403), `"Drive رفض تحميل الملف ({code})"` (other)
- **The import's error, Drive unreachable for a day:** `"Drive ما ردّش على المنصة لمدة يوم — جرّب تستورد تاني"`

## Data

[`db/migrations/017_import_v2_and_drive.sql`](../../db/migrations/017_import_v2_and_drive.sql), Part 1, schema `LearningContent`. It is safe to re-run. The from-scratch script `db/schema/02_LearningContent.sql` builds the same tables. Entities: `ContentDA/Entities/Drive.cs` (`DriveSource`, `DriveSourceFile`, `DriveUpdateModes`, `DriveSyncModes`, `DriveSourceStatuses`). EF mapping: `ContentDA/Context/ContentDbContext.Drive.cs`.

`DriveSources`, one connected folder:

| Column | Meaning |
|---|---|
| `UniversityId`, `FacultyId`, `StudyYearId`, `DepartmentId`, `TrackId` | The target, as for an upload. |
| `FolderId`, `FolderName` | The Drive folder. |
| `OwnerEmail` | The Google account that proved it owns or edits the folder. |
| `ConnectedByUserId` | The admin. Automatic imports and notifications are in their name. It changes when another admin takes over a stopped folder. |
| `UpdateMode` | `AddDrafts` (default) or `Overwrite`. |
| `SyncMode` | `Manual` (default) or `Automatic`. |
| `DailyNotification` | Send `driveChangesDetected` when the scheduled check finds changes. |
| `StandingRightsAt`, `StandingRightsByUserId` | The standing rights declaration that automatic sync needs. |
| `Status` | `Active`; `Error` (scheduled sync stopped because the connecting admin lost their rights, until another admin takes it over); or `Disconnected`. |
| `LastCheckedAt`, `LastSyncedAt`, `LastNotifiedAt` | Last check, last approved import, last notification. |
| `PendingChanges` | New and changed files found by the last check and not imported yet. |
| `LastError` | Why the last scheduled check failed, or why the folder is in `Error`. A successful check clears it, except on an `Error` folder, which keeps it until it is taken over. |
| `RowVersion` | Concurrency token. |

Constraints and indexes:

- **`UQ_DriveSources_FolderId_Active`**: a unique index on `FolderId` filtered to `Status <> 'Disconnected'`. A folder can have only one live connection, so a folder one university connected cannot be connected by another, and two simultaneous connects cannot both succeed. A disconnected row does not count, so the folder can be connected again later.
- **`CK_DriveSources_AutomaticNeedsRights`**: `SyncMode = 'Manual' OR StandingRightsAt IS NOT NULL`. Automatic sync imports and approves with nobody at the screen, so the database refuses it without the standing rights declaration, whatever the code does.
- `CK_DriveSources_Target`: a university or a track is required.
- `CK_DriveSources_UpdateMode`, `CK_DriveSources_SyncMode`, `CK_DriveSources_Status`: the allowed values. `CK_DriveSources_PendingChanges`: never negative.
- `IX_DriveSources_UniversityId`, and `IX_DriveSources_Status_SyncMode` for the scheduled check.

`DriveSourceFiles`, one file seen in a folder: `DriveFileId`, `RelativePath`, `MimeType`, `Revision` (the md5, or `v{version}` for a Google Doc or Slides file; once a file is imported, the imported revision), `SizeBytes`, `LastImportJobId`, `LastImportFileId`, `ImportedAt` (null means seen but never imported), `SeenAt` and `RemovedAt`. `FK_DriveSourceFiles_DriveSources` is `ON DELETE CASCADE`. `UQ_DriveSourceFiles_Source_File (DriveSourceId, DriveFileId)` keeps one row per file per folder.

The same migration adds the Drive columns of `ImportJobs` (`DriveSourceId`, `UpdateMode`, `AutoApprove`, `Fetch*`, status `Fetching`, source kind `drive`) and `ImportFiles` (`DriveFileId`, `DriveRevision`, `DriveMimeType`, `ChangeKind`, `PreviousImportFileId`). See [Content import](content-import.md#data).

## Configuration

Section `GoogleDrive` in `ElectroWorld/appsettings.json`, bound to `DriveSettings` in `ContentBL/Drive/DriveContracts.cs`. A numeric value outside its range is clamped to the nearest end.

| Key | Default | Range | Meaning |
|---|---|---|---|
| `Enabled` | true | — | Off: the endpoints answer "not configured" and the sync worker does nothing. |
| `ServiceAccountKeyJson` | `""` | — | The service account's JSON key, inline. **User secrets or `GoogleDrive__ServiceAccountKeyJson` only, never in `appsettings.json`.** |
| `ServiceAccountKeyPath` | `""` | — | Or the path of the key file. Used when `ServiceAccountKeyJson` is empty. |
| `SignInClientId` | `""` | — | OAuth client id that the "Sign in with Google" ID token must be issued for. Blank means `Google:ClientId`. |
| `MaxFilesPerFolder` | 500 | 1–5000 | Most files read from one folder, all levels together. |
| `MaxDepth` | 8 | 1–12 | Deepest folder level read. University/Faculty/Year/Department/Subject/Type/Reference is 7. |
| `SyncIntervalHours` | 24 | 1–168 | How long after its last check a folder is checked again by the scheduled sync. |
| `MaxRetries` | 4 | 0–8 | Retries of one Drive call after a rate limit or a server error. |

Also used:

| Key | Default | Meaning |
|---|---|---|
| `Google:ClientId` | not in `appsettings.json` (empty in `appsettings.Development.json`) | The sign-in client id when `GoogleDrive:SignInClientId` is blank. |
| `Import:MaxUploadMegabytes` | 300 | The largest file fetched from Drive, and the most bytes one Drive import takes. |
| `Import:MaxFiles` | 200 | The most files one Drive import takes. The rest wait for the next import or sync. |
| `Import:StuckProcessingMinutes` | 30 | When an abandoned fetch is claimed again. |
| `Import:ProcessInBackground` | true | The fetch runs in `ImportProcessingWorker`, so an instance with this off never fetches. |

The key and the settings are read at startup, so changes need a restart.

## Rules and edge cases

- **Read-only, and only what was shared.** The client uses the `drive.readonly` scope and never writes to Drive. Shared drives work (`supportsAllDrives`). Trashed items are ignored.
- **The ownership proof counts only a `user` permission** with role `owner`, `organizer`, `fileOrganizer` or `writer` for the verified email. A Viewer cannot connect a folder, and neither can someone with access only through a group.
- **Shortcuts are never followed,** and the walk never leaves the folder.
- **Google Docs and Slides are exported to PDF.** Google refuses exports over 10 MB (`exportSizeLimitExceeded`). That file fails with its own message, and the rest of the import continues.
- **Rate limits are waited out.** A `403` with reason `rateLimitExceeded` or `userRateLimitExceeded`, a `429`, or any `5xx` is retried with exponential backoff: `min(2^n seconds + up to 1 s of jitter, 32 s)`, up to `GoogleDrive:MaxRetries` times, for listing and downloading alike. Drive's quotas are per minute, so waiting is the answer rather than failing the import. The code does not set its own quota numbers.
- **Limits.** A folder scan is capped at `GoogleDrive:MaxFilesPerFolder`. One import takes at most `Import:MaxFiles` files and `Import:MaxUploadMegabytes` in total, in `RelativePath` order, and the rest wait for the next import or sync. Each file is capped at `Import:MaxUploadMegabytes` while it downloads, and read with `Import:MaxPagesPerFile`.
- **Removed files change nothing.** A file deleted from the folder is reported as `Removed`. The lessons made from it stay as they are.
- **Overwrite publishes without review only in automatic mode.** In manual mode the admin still reviews and approves the import, and only then do published lessons show the new version. In automatic mode, `Overwrite` puts a changed file's content into published lessons with no human step. That is what the setting is for.
- **One import of a folder at a time.** While an import of the folder is `Fetching`, `Queued`, `Processing` or `ReadyForReview`, a manual import is 409, and the scheduled sync only checks and does not import again. An automatic approval that failed therefore blocks the next sync until an admin approves or cancels that import.
- **A manual check postpones the scheduled one,** because both set `LastCheckedAt`.
- **Scheduled work runs on current rights.** Before each scheduled check, the connecting admin's role is read again. A removed or deactivated admin's folder stops (`Error`) instead of importing into a university they no longer administer. The import's automatic approval a few minutes later does not check again; it runs within the folder's university scope.
- **The standing declaration stays with its admin.** Switching back to `Manual`, or disconnecting, keeps `StandingRightsAt`, and switching to `Automatic` again does not ask for it again. Only a takeover by a different admin clears it.
- **Reconnecting starts fresh.** A new connection of a disconnected folder has no file history, so every file is `New` and is imported again as new Drafts.
- **An Archived university takes no Drive content.** Connecting a folder to it, and every import from a folder of it, manual or scheduled, is refused with 409. Its approval is refused too, as for every import. A check is still allowed, because it reads Drive and creates nothing.
- **Every manual import needs `acknowledgeRights`.** An automatic import records the date of the folder's standing declaration as its `RightsAcknowledgedAt`.

## Tests

[`Tests/Integration.Tests/DriveImportTests.cs`](../../Tests/Integration.Tests/DriveImportTests.cs) runs the real pipeline on SQL Server through HTTP, against a scripted Drive (`FakeDrive`), a scripted identity check (the token is the email), and captured notifications.

- `AFolderIsConnectedChecked_ImportedAndSyncedFileByFile` proves that:
  - a Google account that does not own or edit the folder gets 403, and the owner (a `writer`) connects with `AddDrafts` and `Manual` by default;
  - the Platform admin cannot connect the same folder again (409), and another university's admin gets 404;
  - the check finds 2 new files and 2 unsupported ones (a `.docx` and a shortcut) without downloading anything, and reads the placement from the path;
  - import without `acknowledgeRights` is 400. With it, the import is `Fetching`, and a second import while that one is in progress is 409. The workers fetch it (the Slides file exported to PDF) and read it, and it is approved;
  - a second check finds nothing changed. After the book changes in Drive, only that file is downloaded and its lessons are added as new Drafts;
  - **regression:** right after that changed file is approved, a check shows 0 new and 0 changed;
  - in `Overwrite` mode, the next change updates a **published** lesson in place: it stays published, holds the new text and no longer holds the old;
  - `Automatic` needs `acknowledgeStandingRights` (400 without). With it, a changed Slides file is fetched, read and approved by the scheduled sync with `AutoApprove`;
  - **regression:** a second scheduled sync after that creates no new import;
  - after disconnecting, the folder is gone from the list and the imported lessons stay.
- `AManualFolderWithTheDailyNotificationTellsItsAdmin_WithoutImporting`: the scheduled check of a Manual folder with the notification sends one notification with 2 pending changes, and creates no import.
- `AFolderWhoseAdminLostTheirRightsStopsSyncing_UntilAnotherAdminTakesItOver`. A University admin connects a folder in `Automatic` mode, then the Platform admin removes them from the university. The scheduled sync sets the folder to `Error` with a `lastError` and imports nothing. The Platform admin then saves a setting. The folder becomes `Active` and `Manual`, has no `standingRightsAt`, and the Platform admin is now its `ConnectedByUserId`.
- `AnArchivedUniversityTakesNoDriveFolder`: connecting a folder to an Archived university is 409 with the "archived" message.
- `AFolderThatIsNotSharedWithThePlatformSaysSo`: connecting a folder the service account cannot see is 400, and the message carries the service-account address.

[`Tests/Content.Tests/GoogleDriveClientTests.cs`](../../Tests/Content.Tests/GoogleDriveClientTests.cs) (unit, no Google call):

- `AServiceAccountKeyLoads_AndNamesTheAccountToShareFoldersWith`;
- `AnyOtherCredentialTypeIsRefused_AndDriveImportReportsItselfUnavailable`: an `external_account` JSON leaves Drive not configured and with no address;
- `NoKeyMeansNotConfigured`.

Integration tests are skipped unless `VOLT_TEST_SQL` points at a throwaway SQL Server.

## Known limits and next steps

- **Fixed 2026-10-06: a changed file no longer stays "Changed" after it is imported.**
  - Before, `DriveSourceService.ImportInternalAsync` copied the revision imported *last time* into `ImportFiles.DriveRevision`, and approval wrote that old revision back. Every later check listed the file as `Changed` again, and automatic sync re-imported it every interval.
  - It now records the revision the check saw.
  - Regression assertions in `AFolderIsConnectedChecked_ImportedAndSyncedFileByFile`: a check right after approval shows 0 changed, and a second scheduled sync creates no new import.
- **Fixed 2026-10-06: a truncated scan no longer reports files as removed.** A scan cut short at `GoogleDrive:MaxFilesPerFolder` marks no unseen file `Removed`.
- **Fixed 2026-10-06: Drive imports respect the import limits.** One import takes at most `Import:MaxFiles` files and `Import:MaxUploadMegabytes` in total, in `RelativePath` order. The rest stay `New` or `Changed` for the next import or sync.
- **Fixed 2026-10-06: scheduled sync re-checks the connecting admin's current rights.**
  - It uses `ContentAccess.StillAdministersAsync` and `IAdminDirectory.IsActivePlatformAdminAsync`.
  - A folder whose admin lost them goes to `Status = Error` with a `lastError`. Nothing is imported or notified until an in-scope admin takes it over by saving its settings.
  - On takeover, a standing declaration that was another admin's is cleared and `SyncMode` returns to `Manual`. So `Error` is now set.
  - Test: `AFolderWhoseAdminLostTheirRightsStopsSyncing_UntilAnotherAdminTakesItOver`.
- **Fixed 2026-10-06: connecting refuses an unknown mode.** `POST /api/admin/drive-sources` answers 400 for an unknown `updateMode` or `syncMode`, with the same messages as `PATCH`, instead of quietly using the default.
- **Fixed 2026-10-06: only a service-account key is accepted.** `GoogleDriveClient` loads the key with `CredentialFactory.FromJson<ServiceAccountCredential>`. External-account and other credential JSON is refused (`Tests/Content.Tests/GoogleDriveClientTests.cs`).
- **Fixed 2026-10-06: failures carry a machine-readable `code`,** and 401 and 403 bodies are the standard envelope (see API).
- **Fixed 2026-10-07: a file Google will not hand over fails on its own.** A non-transient Google error on download or export (404, 401/403, or any other) fails that file with its reason, and the rest of the import goes on. Before, it was treated as an outage, and the fetch kept retrying the same file.
- **Fixed 2026-10-07: a Drive outage no longer hogs the worker or waits forever.** After an outage the claim stays stamped, so the import is retried only once it is stale (`Import:StuckProcessingMinutes`). An import created more than 24 hours earlier is failed on its next outage with `"Drive ما ردّش على المنصة لمدة يوم — جرّب تستورد تاني"`, and the admin is told through `importStatusChanged`.
- **Fixed 2026-10-07: one Drive import of a folder at a time, by hand too.** A manual import while one is still `Fetching`, `Queued`, `Processing` or `ReadyForReview` is 409. Covered by `AFolderIsConnectedChecked_ImportedAndSyncedFileByFile`.
- **Fixed 2026-10-07: an Archived university takes no Drive content.** Connect and every import, manual or scheduled, are 409. Covered by `AnArchivedUniversityTakesNoDriveFolder` (connect only).
- **Fixed 2026-10-07: Google errors at connect are a 400, not a 500.** A Google API error while reading the folder or its permissions names its status code and the address to share with.
- **Fixed 2026-10-07: concurrent saves of a folder's settings are a 409.** `"إعدادات الفولدر اتغيرت في نفس الوقت — حدّث الصفحة وجرّب تاني"`.
- **Fixed 2026-10-07: an `Error` folder keeps its `lastError`.** A manual check no longer clears the reason while the folder is still stopped. Only a takeover does.
- **Removed files are only reported.** The product decision for `Overwrite` included hiding the lessons of files removed from the folder. The code does not do that: it hides only the lessons a changed file's new version no longer has.
- **Some fixes have no automated test:**
  - the per-import cap and a truncated scan: the scripted folder in `DriveImportTests` stays under `Import:MaxFiles`, `Import:MaxUploadMegabytes` and `GoogleDrive:MaxFilesPerFolder`;
  - the per-file Google errors and the 24-hour give-up;
  - the Archived refusal on import, as opposed to connect.
- **A Drive import waits forever without a key.** If the service account key is removed while an import is `Fetching`, the fetcher skips it until the key is back. Cancel it by hand.
- **Polling only.** There are no Drive push notifications. Automatic sync runs at most once per `GoogleDrive:SyncIntervalHours`, checked hourly.
- **Tested only against a scripted Drive.** Before launch, check these against the real Drive API in a staging project:
  - the ownership check: the service account, shared as Viewer, must be able to list the folder's permissions. If Google refuses, connect now answers 400 with the status code instead of failing;
  - shared-drive folders;
  - the export of Google Docs and Slides.
