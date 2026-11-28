# Protected media

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 1: books and images are never served from a public path without a token; uploaded file types are checked from content.

## Why

Lesson and question images used to live in `wwwroot/uploads` and were served by the static-file middleware to anyone who had the URL, with no token. Imported books (see [Content import](content-import.md)) made this worse: a whole textbook must never sit on a public path. The approved rule is that books and images are served only to signed-in users.

Two more weaknesses are closed:

- A file's type was trusted from its extension. A script renamed to `.png` is still a script.
- A stored URL is data, so `../` inside it must never reach a file outside the media folder.

## Who can do what

| Action | Anonymous | Any signed-in user (learner, parent, admin) | University admin | Platform admin |
|---|---|---|---|---|
| `GET /uploads/{**path}`, an image no lesson shows (question and option images) | 401 | yes | yes | yes |
| `GET /uploads/{**path}`, an image a lesson shows | 401 | only if they may see that lesson (published, not in an archived chapter they never started); otherwise 404 | their own university's lessons, drafts included; another university's only as a learner would | yes |
| Upload an image (`POST /api/content/media/images`) | 401 | 403 unless an admin | yes | yes |
| Download an import's original PDF | 401 | 403 unless an admin | their own university's imports | all imports |

## How it works

1. **A private root.**
   - All uploaded files live under `MediaStorage.Root`. That is `Media:RootPath` resolved against the content root (default `App_Data/media`), or used as-is if absolute.
   - The root is outside `wwwroot`, so static files can never serve it.
   - `MediaStorage` (registered as a singleton in `ContentBL/ContentModule.cs`) is the only code that knows this location.
   - Two folders exist under it:
     - `uploads/lessons/`: lesson and question images. Any signed-in user may read them.
     - `originals/{guid}/`: the PDFs and ZIP contents an import was made from. These are for admins only and are never under `/uploads`.
2. **Uploading an image.** `POST /api/content/media/images` is multipart with a field named `file`, open to `AnyAdmin`, with a 6 MB request limit. It runs `LocalImageStorageService.SaveImageAsync`:
   - An empty file is refused: `"الملف فاضي"`.
   - A file over 5 MB is refused: `"حجم الصورة أكبر من 5 ميجا"`.
   - The first 12 bytes are read and `MediaStorage.SniffImageType` decides the type: PNG (`89 50 4E 47 0D 0A 1A 0A`), JPEG (`FF D8 FF`) or WebP (`RIFF....WEBP`). Anything else is refused: `"الملف مش صورة - المسموح بس jpg, jpeg, png, webp"`. The file name and the client's `Content-Type` are ignored.
   - The file is saved as a fresh GUID name with the extension of the **detected** type, using `FileMode.CreateNew`.
   - The returned URL, which is also what the database stores, has the same shape as before: `/uploads/lessons/{guid}.{ext}`.
3. **Serving.** `GET /uploads/{**path}` (`ProtectedMediaController`, `[Authorize]`):
   - The path is resolved with `MediaStorage.PathForUrl`. If it resolves outside the root or the file does not exist, the answer is 404.
   - **Per-lesson authorisation** (`ContentBL/Services/LessonMediaAccess.cs`). The file's **canonical** URL (`MediaStorage.UrlForPath`, so `./` or `//` in the request cannot dodge the match) is looked up in `LessonContents.MediaUrl`, in one indexed query that also says, for each lesson that shows it, whether this caller may see the lesson (`LearnerVisibility.VisibleTo`):
     - no lesson shows it (a question or option image, an orphan): served to any signed-in user, as before;
     - a lesson the caller may see shows it: served;
     - otherwise, for an admin: served when they manage one of those lessons (`ContentAccess.CanManageLessonAsync`), so a draft's author can see its pictures;
     - otherwise 404, exactly like a missing file.
   - The file is returned with `PhysicalFile`, with a content type taken from its extension (which the server itself wrote), range processing on, and `Cache-Control: private, max-age=3600`. A shared cache must never hand an authorised response to someone without a token.
4. **The static-file guard.** `Program.cs` wraps `UseStaticFiles` in `UseWhen(path does not start with /uploads)`. Even a file left in `wwwroot/uploads` by an old deploy cannot be fetched without a token.
5. **Path traversal is refused.** `MediaStorage.Resolve(relative)` combines the path with the root and normalises it with `Path.GetFullPath`. It returns null unless the result is still under `Root + separator`. Every reader goes through it:
   - the controller;
   - `LocalImageStorageService.DeleteImage`, which only deletes URLs under `/uploads/lessons/`;
   - `LocalMediaContentReader`, which reads image bytes for the AI only under `/uploads/lessons/`, up to a byte cap;
   - the import code.
6. **The one-time migrator.** `ElectroWorld/BackgroundJobs/ProtectedMediaMigrator.cs` is an `IHostedService` registered in `Program.cs`. Hosted services start before the web server accepts requests.
   - On start-up it moves every file under `wwwroot/uploads` to the same relative path under the private root, so `/uploads/lessons/x.png` keeps working, now behind a token.
   - It is idempotent: once a file has moved, it is no longer in `wwwroot`.
   - It never overwrites. A name that exists on both sides is left in place and logged as a warning.
   - It does nothing when there is no web root or no `wwwroot/uploads`.
7. **Original import files.**
   - `ImportService.CreateAsync` stores uploads under `originals/{guid}/…`.
   - They are served only by `GET /api/admin/imports/{id}/files/{fileId}/original` (admins, import scope) as `application/pdf` with `Cache-Control: private, no-store`.
   - Cancelling an import deletes its originals folder.
   - No `/uploads` URL ever points at them.

**For the frontend:** send the access token when loading images, just as for API calls. In Flutter: `Image.network(url, headers: {'Authorization': 'Bearer …'})`. `mediaUrl` values are server-relative, so prefix them with the API origin.

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md).

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/uploads/{**path}` | any signed-in user | Serve an uploaded image. 401 without a token; 404 for anything that is not a file of ours, and for a lesson's image the caller may not see (a draft, hidden, or archived-and-never-started lesson; another university's draft). |
| POST | `/api/content/media/images` | Platform or University admin | Upload a PNG, JPEG or WebP (5 MB). Returns `{ url }`. |
| GET | `/api/admin/imports/{id}/files/{fileId}/original` | Platform or University admin, in scope | The original PDF, for the split-screen review. |

## Data

URLs already stored in `LessonContents.MediaUrl` (and image URLs on questions) keep the `/uploads/lessons/...` shape. Only the place the file lives on disk changed.

[`db/migrations/018_known_limits.sql`](../../db/migrations/018_known_limits.sql), Part 1, adds `IX_LessonContents_MediaUrl ON LearningContent.LessonContents (MediaUrl) INCLUDE (LessonId) WHERE MediaUrl IS NOT NULL`, so "which lesson shows this file?" is one seek on every image request (EF: `ContentDA/Context/ContentDbContext.cs`). Original files are referenced by `ImportFiles.StoredPath`, a path relative to the media root, created by [`db/migrations/012_content_import.sql`](../../db/migrations/012_content_import.sql).

## Configuration

| Setting key | Default | Meaning |
|---|---|---|
| `Media:RootPath` | `App_Data/media` | The private media root. A relative path is resolved against the content root. Must not be under `wwwroot`. |
| `Assessment:AiSendImageContent` | `false` | When on, `LocalMediaContentReader` reads image bytes from the root to send to the AI. |
| `Assessment:AiMaxImageBytes` | `1000000` | Largest image the AI reader will send. |

## Rules and edge cases

- **A lesson's image follows the lesson.** It is served to whoever may open the lesson: learners by the visibility rule ([Draft publishing](draft-publishing-and-visibility.md)), admins by scope. Images no lesson shows keep the old rule: any signed-in user. A question image is shown only through its quiz, which has its own gate.
- **An image used by two lessons** is served when the caller may see either of them.
- **Responses stay `private, max-age=3600`.** A learner's own device may keep showing an image for up to an hour after its lesson was hidden; no shared cache ever holds it.
- **Requests with a dot segment,** such as `/uploads/../appsettings.json`, answer 404, and the acceptance test pins this. Inside the server, `MediaStorage.Resolve` independently refuses any path that would leave the media root.
- **Deleting a lesson's content or changing its `mediaUrl`** deletes the old file, but only for URLs under `/uploads/lessons/`. External URLs are left alone.
- **Images extracted by an import** go through `MediaStorage.LessonImagesFolder` as well (`ImportApprover.SaveImage`), so they are protected the same way.
- **The serving content type comes from the extension.** That is safe because every file under `uploads/lessons/` was named by the server from sniffed bytes. A file copied in by hand is served as whatever its extension says.

## Tests

- `Tests/Integration.Tests/Phase1AcceptanceTests.cs`, `UploadedImagesAreServedOnlyWithAToken`:
  - the upload returns `/uploads/lessons/...`;
  - an anonymous GET is 401;
  - a signed-in child gets 200 with `image/png`;
  - a script named `innocent.png` is refused with 400;
  - `/uploads/../appsettings.json` is 404.
- `Tests/Integration.Tests/KnownLimitsContentTests.cs`, `ADraftLessonsImageIsNotServedToLearners_ButIsToItsAdmins_AndQuestionImagesKeepTheirRule`: a draft lesson's image is 404 for a learner (also spelled with `./` and `//`), 200 for the Platform admin and the lesson's University admin, 404 for another university's admin; an image no lesson shows is 200 for the learner; once the lesson is published the learner gets it; after the chapter is archived a newcomer gets 404 and the learner who started it still gets 200.
- `Tests/Content.Tests/MediaStorageTests.cs`, `Every_spelling_of_a_file_has_one_canonical_url`.
- `Tests/Content.Tests/ImportPipelineTests.cs`:
  - `A_pdf_is_read_page_by_page_with_bookmarks_words_and_scanned_pages` checks that an image extracted from a PDF is detected as `image/png` by `MediaStorage.SniffImageType`;
  - the upload-safety tests (`File_type_comes_from_the_content_never_the_name`, `Paths_that_leave_the_upload_are_refused`, the zip-slip test) cover the import side.

## Known limits and next steps

- **Fixed 2026-10-05: `/uploads` URLs are confined to `Root/uploads/`.** `MediaStorage.PathForUrl` now refuses anything that resolves outside the uploads folder. The import originals (`originals/`, under the same root) cannot be reached through `/uploads`, whatever the client or server does with `../`. Covered by `Tests/Content.Tests/MediaStorageTests.cs`.
- **Fixed 2026-10-06: lesson images are authorised per lesson.** A signed-in learner who knows a draft lesson's image URL gets 404; the lesson's admins still see it. One indexed lookup per request (`IX_LessonContents_MediaUrl`, migration 018). Images no lesson shows keep the any-signed-in-user rule.
- **Question and option images** are still readable by any signed-in user who has the URL. They are reached through a quiz, the file names are random GUIDs, and tying them to quiz visibility would need a lookup into the Assessment module on every request.
- **The migrator runs on every start-up.** It is cheap when `wwwroot/uploads` is empty. Name clashes need a person to resolve them.
- **The media root must be on persistent storage and in backups.** Nothing in the repository configures that, and `App_Data/` is not listed in `.gitignore`.
- **Supported image types:** PNG, JPEG and WebP only. Any other format, GIF and SVG included, is refused at upload.
