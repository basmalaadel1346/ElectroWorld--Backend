# ElectroWorld Frontend API Reference

This document is the contract between the ElectroWorld backend (ASP.NET Core 8, `ElectroWorld` host) and its clients: the Child app, the Parent app (Flutter) and the Admin dashboard. It lists every HTTP endpoint the backend exposes. For each one it gives the exact request and response JSON, every error with its real (Arabic) message, and notes on how a client should call it. Everything here was read from the code (controllers, DTOs, services, `ExceptionMiddleware`, `Program.cs`) and reflects the server's actual behavior. Code is referenced by file and class/method name. Samples under `docs/mocks/` are illustrations only; where a mock and this document disagree, this document (and the code behind it) wins.

## Table of contents

1. [Changelog — 2026-10-07](#changelog--2026-10-07) · [Changelog — 2026-10-06](#changelog--2026-10-06) · [Changelog — 2026-10-05](#changelog--2026-10-05)
2. [Conventions](#conventions)
   - [Base URL and routes](#base-url-and-routes)
   - [JSON](#json)
   - [Response shapes](#response-shapes)
   - [Error codes](#error-codes)
   - [Authentication and sessions](#authentication-and-sessions)
   - [Roles: 401, 403 and 404](#roles-401-403-and-404)
   - [Content language](#content-language)
   - [Dates, ids and numbers](#dates-ids-and-numbers)
   - [Pagination](#pagination)
   - [Validation errors (framework 400)](#validation-errors-framework-400)
   - [Response caching](#response-caching)
   - [Status codes](#status-codes)
3. [Endpoint index](#endpoint-index)
4. [Auth & Users](#auth--users)
   - [Choose account type (first login)](#choose-account-type-first-login)
   - [Admin: list accounts](#admin-list-accounts)
   - [Admin: change a learner's account type](#admin-change-a-learners-account-type)
   - [Admin: account-type history](#admin-account-type-history)
   - [Pro mode: your own AI keys](#pro-mode-your-own-ai-keys)
5. [Content](#content)
   - [Admin: list a subject's levels](#admin-list-a-subjects-levels)
   - [Archive / restore a level](#archive--restore-a-level)
   - [Published lessons (home feed)](#published-lessons-home-feed)
   - [Publish a chapter's drafts](#publish-a-chapters-drafts)
   - [Protected media](#protected-media)
   - [Learning progress](#learning-progress)
   - [Chapters (university tracks)](#chapters-university-tracks)
6. [University academics (student)](#university-academics-student)
7. [University academics (admin)](#university-academics-admin)
8. [Content import (admin)](#content-import-admin)
   - [Resumable upload (large files)](#resumable-upload-large-files)
   - [Retry the quizzes of an approved import](#retry-the-quizzes-of-an-approved-import)
9. [Import from Google Drive (admin)](#import-from-google-drive-admin)
10. [Assessment (learner)](#assessment-learner)
11. [Assessment (admin)](#assessment-admin)
    - [Who may author which quiz](#who-may-author-which-quiz)
12. [Gamification](#gamification)
    - [Games](#games)
13. [AI tutoring](#ai-tutoring)
    - [Your past dialogues](#your-past-dialogues)
    - [Delete your tutoring history](#delete-your-tutoring-history)
    - [Circuit hints](#circuit-hints)
    - [Report fixed circuit faults](#report-fixed-circuit-faults)
    - [Circuit error catalogue](#circuit-error-catalogue)
    - [AI spend (Admin)](#ai-spend-admin)
    - [AI spend per month (Admin)](#ai-spend-per-month-admin)
    - [Circuit lab (Admin)](#circuit-lab-admin)
14. [Real-time updates (SignalR)](#real-time-updates-signalr)
15. [Typical frontend flows](#typical-frontend-flows)
16. [Changes in this release (breaking for clients)](#changes-in-this-release-breaking-for-clients)

---

## Changelog — 2026-10-07

Read again from the controllers, DTOs and services. The [Endpoint index](#endpoint-index) now lists every controller action (**211**); rows 209–211 are new here.

**⚠️ Breaking for clients**

- **401 and 403 carry the envelope.** `Program.cs` now registers `JwtBearerEvents.OnChallenge` and `OnForbidden`. A missing, invalid or expired token is **401** `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` with `WWW-Authenticate: Bearer` (`Bearer error="invalid_token"` when a token was sent but is bad or expired); a refused role is **403** `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}`. The 2026-10-06 entry below that called these bodies empty no longer holds. See [Roles: 401, 403 and 404](#roles-401-403-and-404).
- **A lesson's images follow the lesson.** `GET /uploads/{**path}` serves an image that a lesson shows only to someone who may open one of those lessons (a learner who can see it, or an admin who manages it). Anyone else gets **404**, exactly like a missing file. Question and option images are unchanged (any signed-in user). See [Protected media](#protected-media).
- **Archived chapters are per learner.** A learner who never started an archived chapter now gets 404 or nothing for its lessons, lesson detail, access, progress, home feed, chapter map, quiz start, level skip and tutor material. Learners who started it keep all of it. The output-cached `GET /api/content/levels` and `GET /api/content/levels/{id}` leave archived chapters out for everyone.

**✨ Added**

- **A machine-readable `code` on every failure**: `Validation`, `Unauthorized`, `Forbidden`, `NotFound`, `Conflict`, `Gone`, `TooLarge`, `ServerError`, and the specific 409 reasons `HasLearners`, `Published` and `InUse`, which say what to offer instead (archive, hide, remove what is under it). Absent on every success. See [Error codes](#error-codes).
- **[Publish a chapter's drafts](#publish-a-chapters-drafts)** — `PATCH /api/content/levels/{levelId}/lessons/publish`: every `Draft` lesson of a chapter (optionally of one reference) in one call.
- **[Delete your tutoring history](#delete-your-tutoring-history)** — `DELETE /api/tutoring/conversations/{conversationId}` and `DELETE /api/tutoring/history`.
- **Level skip says why it is unavailable**: `unavailableReason` (`NoQuiz`, `NoPublishedLessons` or `NotEnoughQuestions`), with `availableQuestions` / `requiredQuestions`. See [Level-skip status](#level-skip-status).
- **Pro mode:** the `test` result (`AiKeyCheck`) gained `outcome`.
- **`rewardsChanged` is sent.** Every reward grant that paid something (a lesson, a quiz, placement, level skip, a game, or background work) now pushes it on `/hubs/learner`. See [SignalR](#real-time-updates-signalr).

**Changed**

- **Assessment topics and categories:** `GET` list and by id are open to any admin (`Admin` or `UniversityAdmin`; the taxonomy is global, not scoped). Writes stay Platform-admin only.
- **Quiz attempts:** a level-skip quiz is never retried (`previousAttemptId` → 400); a quiz whose lesson the learner may not see is a 404 per learner.
- **Pro-mode keys:** every local check (role, provider, key shape, model, tasks, the 5-key limit) runs **before** the key is sent to the provider, and `PATCH` checks everything before it saves anything.
- **Google Drive:** `POST` connect refuses an unknown `updateMode` / `syncMode` (400, as `PATCH` does), an archived university (409) and a folder Google refuses to read (400 `Google Drive رفض قراءة الفولدر (…)`); `POST …/import` is a 409 while an import of the folder is still in progress, and for an archived university; `PATCH` is a 409 when another save won the race. One import takes at most `Import:MaxFiles` files and `Import:MaxUploadMegabytes` in all, and the rest wait for the next import. A file deleted from Drive (or no longer shared) fails on its own while the rest goes on; an import Drive keeps failing for 24 hours ends `Failed`. The scheduled sync stops (`status: "Error"`) when the connecting admin lost their rights, until another admin saves the folder's settings.
- **Content import:** of two concurrent `…/uploads/{id}/complete` calls one gets 409 `الرفع ده اتقفل`, and a failed create reopens the upload; `…/retry-quizzes` racing the automatic retry is a 409.
- **Games:** sessions left `InProgress` past `Gamification:GameSessionMaxMinutes` are closed as `Abandoned` by a background sweep, and sessions are purged after `Gamification:GameSessionRetentionDays` (365). The daily paid-games cap holds under concurrent finishes.
- **Tutoring:** `topic` is cut to 100 characters and `learningObjective` to 500 rather than refused; new 409 messages on start and answer; the 410 carries `code: Gone`.

---

## Changelog — 2026-10-06

Read again from the controllers, DTOs and services. The [Endpoint index](#endpoint-index) now lists every controller action (**208**); rows 173–208 are new here.

**⚠️ Breaking for clients**

- ~~**401 and 403 from the token and role checks have an empty body.**~~ ⚠️ **Superseded on 2026-10-07:** `Program.cs` now writes the envelope for both (`code` `Unauthorized` / `Forbidden`). See [Roles: 401, 403 and 404](#roles-401-403-and-404).
- **Quiz, question and option authoring is open to University admins** (`AnyAdmin`), scoped to their own university's lesson and chapter quizzes: another university's id is a **404**, a `Standalone` / `Placement` quiz a **403** with its own message. See [Who may author which quiz](#who-may-author-which-quiz).
- **The circuit catalogue is live data.** `GET /api/tutoring/circuit-errors` items gained `concept` and `severity`; the list changes when the Platform admin edits it — sync with `ETag` / `If-None-Match` (304) instead of caching it forever.
- **Child accounts are 6–15** (`Users:ChildMaxAge` default 15, was 14); the age messages changed accordingly.
- **`importStatusChanged` has new statuses** (`Queued`, `Approved`) for Drive imports.

**✨ Added**

- **Pro mode** — `/api/users/me/ai-keys`: a university student's own Claude / OpenAI / Gemini key, tested before it is saved, mapped to tasks (`hints`, `essay_grading`, `tutor`); the key is never returned, only `keyHint`. See [Pro mode](#pro-mode-your-own-ai-keys).
- **Platform admin user tools** — `GET /api/admin/users` (filter learners by account type, role, name/email) and `GET /api/admin/users/{userId}/account-type/history`. The account-type override now stores its `reason` (≤ 500) in that history and answers 409 on a race. See [Admin: list accounts](#admin-list-accounts).
- **Content import:** [resumable uploads](#resumable-upload-large-files) (`/api/admin/imports/uploads`: open, status, `PUT` chunk at `?offset=`, complete, cancel), [`retry-quizzes`](#retry-the-quizzes-of-an-approved-import), `generateQuestions` (AI-proposed questions), OCR of scanned pages (`textSource`, `ocrProvider`), question filters `unanswered` and `origin`, and on the import `generateQuestions`, `driveSourceId`, `updateMode`, `progress`, `quizCreationError`, `unansweredQuestions`; on the approval `questionsWithoutAnswer`, `quizCreationFailed`, `lessonsUpdated`, `lessonsHidden`. New status `Fetching`.
- **[Import from Google Drive](#import-from-google-drive-admin)** — `/api/admin/drive-sources`: setup, connect, list, get, patch, check, import, disconnect; SignalR `driveChangesDetected`.
- **Circuit lab** — [`POST /api/tutoring/circuit-attempts/{attemptId}/outcome`](#report-fixed-circuit-faults); circuit hints take `clientVersion` and return `attemptId`, `concept`, `conceptSource`, `unknownCodes`; home lab cards (`start_lab`, `targetError*`, `targetAttemptId`); the Platform admin's [`/api/admin/circuit-lab`](#circuit-lab-admin) (catalogue, unknown codes, attempts, analytics).
- **AI spend:** [`GET /api/tutoring/admin/ai-spend/monthly`](#ai-spend-per-month-admin); summaries carry `unpricedCalls`; providers `Gemini` and `UserKey`; free paths are priced at 0.
- **Documented for the first time** (they already existed): [`GET /api/content/lessons/published`](#published-lessons-home-feed) and the [learning progress](#learning-progress) endpoints.

---

## Changelog — 2026-10-05

Everything below was read from the controllers, DTOs and services as of this date. Endpoints are numbered in the [Endpoint index](#endpoint-index) (rows 101–172 are new).

**⚠️ Breaking for clients**

- **Uploaded images need the access token.** `GET /uploads/{**path}` is now an authenticated endpoint (`ProtectedMediaController`). The URLs stored in lessons, questions and options did not change, but a request without `Authorization: Bearer <accessToken>` gets **401**. Flutter: `Image.network(url, headers: {'Authorization': 'Bearer $token'})` (or the same header on a cached-image widget). Browser dashboard: an `<img src>` cannot send the header, so fetch the bytes and show a blob URL. See [Protected media](#protected-media).
- **Lessons have three states: `Draft`, `Published`, `Hidden`.** `PATCH /api/content/lessons/{id}/publish` with `false` now gives `Hidden` (never deletable again) for a lesson that was ever published, `Draft` otherwise. Drafts and hidden lessons are invisible to learners: `GET /api/content/levels/{levelId}/lessons` no longer returns them to anyone but the admins responsible, and `GET /api/content/lessons/{id}` answers **404** for them. See [Publish / unpublish lesson](#publish--unpublish-lesson).
- **A missing level, lesson or content item on a Content write is a 404 now** (was 400): create/update/publish/delete/swap of levels, lessons and content items, and the contents reorder. The same 404 answers a University admin who names another university's item.
- **Deleting is refused once learners are involved.** `DELETE /api/content/lessons/{id}` is **409** for a lesson that was ever published or that any learner started; `DELETE /api/content/levels/{id}` is **409** for a level with learner progress. Hide or archive instead.
- **The learner level list shows only what a learner may see.** `GET /api/content/levels` and `GET /api/content/levels/{id}` drop archived levels and levels without a published lesson (and levels of a draft subject or a suspended university). Admins use the new `GET /api/content/levels/admin?trackId=`.
- **Age limits depend on the account type.** Child accounts 6–15 (`Users:ChildMaxAge`; 14 until 2026-10-06), university-student accounts 16 or over, 6–100 before a type is chosen (`Users:*Age` settings). The old fixed 7–18 rule and its message are gone.
- **The level-skip challenge needs a full paper.** It is offered only when the level's **published** lessons supply the whole question count (10 by default); the start error message changed.
- **Circuit hints take catalogue codes.** `errors[].code` must come from the new `GET /api/tutoring/circuit-errors`; a request made only of unknown codes is a 400. `errors[].message` is accepted and ignored.

**✨ Added**

- **Account type** (Child or University Student), chosen once at first login: `PUT /api/users/me/account-type`; changed afterwards only by a Platform admin: `PUT /api/admin/users/{userId}/account-type`. `AuthResponse` and `GET /api/users/me` now carry `accountType` and `accountTypeRequired`.
- **A new role, `UniversityAdmin`**, assigned per university by the Platform admin. Content writes (levels, lessons, lesson contents, image upload) are open to it, limited to its own university; anything elsewhere reads as **404**.
- **The university student's journey** — `/api/academics`: universities → faculties → years → departments → subjects → references, `GET me`, `PUT me/profile`, `PUT me/subjects/{id}` (with `referenceId`). See [University academics (student)](#university-academics-student).
- **The university structure for admins** — `/api/admin/academics`: universities, their admins, faculties, years, departments, subjects, references, link/unlink and status changes. An **archived** university is closed to new content (409), and only a `Parent` (staff) account or an existing University admin can be made a University admin. See [University academics (admin)](#university-academics-admin).
- **Content import** — `/api/admin/imports`: upload a PDF, ZIP or folder, review the preview next to the original pages, edit, approve as Drafts, cancel; plus `GET /api/content/lessons/{lessonId}/source`. Status flow `Queued → Processing → ReadyForReview → Approved | Failed | Cancelled`. See [Content import (admin)](#content-import-admin).
- **SignalR event `importStatusChanged`** on `/hubs/learner`: `{ importId, status, error, endpoint }`, sent to the admin who uploaded the import.
- **Levels:** `GET /api/content/levels/admin?trackId=`, `PATCH /api/content/levels/{id}/archive`, `trackId` on create; responses carry `trackId` (and `isArchived` / `learnerCount` on admin views).
- **Lessons:** `referenceId` on create and update; responses carry `lessonType`, `status`, `referenceId`, `publishedAt` and, after a move or hide, `affectedLearners`.
- **Chapter map:** `chosenReferenceId`, per-chapter `references[]` and `completedReferenceId`; `completedVia` can also be `slides` or `reference`.
- **Games** — `/api/games`: start a session, finish it (pays Sparks within limits), history. See [Games](#games).
- **Tutoring:** `GET /api/tutoring/conversations` (past dialogues), `GET /api/tutoring/conversations/{id}` (transcript), `GET /api/tutoring/circuit-errors`, and for admins `GET /api/tutoring/admin/ai-spend`. `GET /api/tutoring/admin/status` gained `seams[]`.

---

## Conventions

### Base URL and routes

- **Host.** The repository does not configure a production base URL. For local development, `ElectroWorld/Properties/launchSettings.json` uses `http://localhost:5183` and `https://localhost:7222`. `Program.cs` calls `UseHttpsRedirection`, so plain HTTP requests are redirected to HTTPS when an HTTPS port is available.
- **Swagger UI** is served at `/swagger` (and the document at `/swagger/v1/swagger.json`). ⚠️ The `IsDevelopment()` guard around `app.UseSwagger()` / `UseSwaggerUI()` is commented out in `Program.cs`, so it is currently served **in every environment, without authentication**.
- **Every endpoint is under `/api`**, except the protected images at `/uploads/{**path}` and the SignalR hub. Route prefixes:

| Prefix | Controller | Module |
|---|---|---|
| `/api/auth` | `AuthController` | Users |
| `/api/users` | `UsersController` | Users |
| `/api/admin/users` | `AdminUsersController` | Users (Platform admin) |
| ✨ `/api/users/me/ai-keys` | `UserAiKeysController` | Users (Pro mode: a learner's own AI keys) |
| `/api/academics` | `AcademicsController` | Content (university student) |
| `/api/admin/academics` | `AcademicsAdminController` | Content (admin) |
| `/api/admin/imports`, `/api/content/lessons/{lessonId}/source` | `ImportsAdminController` | Content import (admin) |
| ✨ `/api/admin/drive-sources` | `DriveSourcesAdminController` | Content import from Google Drive (admin) |
| `/uploads/{**path}` | `ProtectedMediaController` | Content (protected images, outside `/api`) |
| `/api/games` | `GamesController` | Gamification |
| `/api/content/content-types` | `ContentTypesController` | Content |
| `/api/content/levels`, `/api/content/lessons`, `/api/content/contents` | `LevelsController`, `LessonsController`, `LessonContentsController` | Content |
| `/api/content/media` | `MediaController` | Content |
| `/api/content/progress`, `/api/content/lessons/{lessonId}/progress`, `/api/content/lessons/{lessonId}/access`, `/api/content/levels/{levelId}/access` | `LearningProgressController` | Content (learner progress) |
| `/api/content/learner-type` | `TracksController` | Content (learner type & tracks) |
| `/api/content/chapters` | `ChaptersController` | Content (university chapters) |
| `/api/placement` | `PlacementController` | Assessment (learner) |
| `/api/level-skip` | `LevelSkipController` | Assessment (learner) |
| `/api/quizzes/for-lesson/{lessonId}`, `/api/quizzes/for-level/{levelId}` | `LessonQuizController` | Assessment (learner) |
| `/api/quiz-attempts` | `QuizAttemptController` | Assessment (learner) |
| `/api/user-topic-stats` | `UserTopicStatController` | Assessment (learner) |
| `/api/quizzes` | `QuizController` | Assessment (admin) |
| `/api/questions` | `QuestionController` | Assessment (admin) |
| `/api/question-options` | `QuestionOptionController` | Assessment (admin) |
| `/api/assessment/categories` | `AssessmentCategoryController` | Assessment (admin) |
| `/api/assessment/topics` | `AssessmentTopicController` | Assessment (admin) |
| `/api/gamification` | `GamificationController` | Gamification |
| `/api/tutoring` | `TutoringController` | Tutoring (AI) |
| `/api/tutoring/admin` | `TutoringAdminController` | Tutoring (admin) |
| ✨ `/api/admin/circuit-lab` | `CircuitLabAdminController` | Tutoring (Platform admin: circuit lab) |
| `/hubs/learner` | `LearnerHub` (SignalR, not a controller) | Real-time |

- **Route constraints.** Path ids are declared as `{id:int}` or `{attemptId:long}`; an Assessment category id is `{categoryId:int:range(1,255)}`. A segment that is not a number, or a category id outside 1–255, matches no route: the response is a **404 with an empty body** (not the envelope).
- **Uploaded images** keep their URLs, `/uploads/lessons/<guid>.<ext>`, but ⚠️ **they are no longer static files**: they live in a private folder outside `wwwroot` and are served by `ProtectedMediaController` **only with a valid access token** (`Program.cs` keeps the static-file middleware away from `/uploads`). Every `imageUrl` / `mediaUrl` in the API is a server-relative path: prefix it with the API origin **and send `Authorization: Bearer <accessToken>`**. See [Protected media](#protected-media).
- **Content type.** A global `ProducesAttribute("application/json")` filter makes every controller response `application/json`, except the binary ones (`/uploads/...` images and the import's original PDF). Requests with a body send `Content-Type: application/json`, except the image upload and the import upload, which are `multipart/form-data`.
- **CORS.** `Program.cs` registers no CORS policy (`AddCors`/`UseCors` do not appear anywhere in the solution). Native mobile apps are unaffected. A browser-based dashboard served from another origin should be served from the same origin as the API, or a CORS policy should be added before that integration is attempted.

### JSON

- Serialization is System.Text.Json with the **web defaults**, plus one deliberate change in `Program.cs` (`DefaultIgnoreCondition = WhenWritingNull`). In practice:
  - Response property names are **camelCase** (`attemptId`, `scorePercentage`).
  - Request property names are matched **case-insensitively**; unknown properties are ignored.
  - Numbers may also be sent as numeric strings (`"15"`).
  - **`null` values are omitted from responses.** ⚠️ **Changed in this release.** A field that has no value is **absent from the JSON**, not present as `null`. `"imageUrl": null` used to be written; now the key simply is not there.

    **What a client must do:** treat an ABSENT field exactly as it treated `null`. In Dart, `json['imageUrl']` on a missing key returns `null`, so code that reads a nullable field through the subscript operator keeps working unchanged; code that asserts a key exists (`json.containsKey`, `!`-assertions, a non-nullable field in a generated model) must be relaxed. Collections are still always written — an empty list is a fact, not an absence — and no non-nullable field can disappear.

    Every example in this document is written the new way: if you do not see a key in an example, it was null.
- String "enums" (`quizType`, `questionType`, `difficulty`, `learningLevel`, `status`, `hintsStatus`, `role`, `authProvider`) are plain strings, not JSON enums.
  - **Values the server validates are now matched case-insensitively.** ⚠️ **Changed in this release.** `"multiplechoice"`, `"MultipleChoice"` and `"MULTIPLECHOICE"` are all accepted, and surrounding whitespace is trimmed. Previously only `learningLevel` was flexible and every other field was strictly case-sensitive, so `"multiplechoice"` was rejected by one field and accepted by another with no way to tell which from the outside.
  - **Responses always carry the canonical spelling** (`MultipleChoice`), which is what to compare against. An error message now lists the allowed values, e.g. `نوع السؤال 'mcq' غير صالح (MultipleChoice | TrueFalse | Essay)`.
- Messages (`message`) of envelopes and errors are always Arabic, whatever language the client asks for. The one exception is the encouraging `message` text of the progress map (`GET /api/user-topic-stats` and `GET /api/user-topic-stats/{topicId}`), which is English when the resolved language is `en`.

### Response shapes

A client meets four body shapes. Decode by status code first, then by shape.

**1. The envelope `ApiResponse<T>`** (`Shared/Common/Api/ApiResponse.cs`). Every success body of the **Auth, Users and Content** controllers uses it:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": { "id": 1, "title": "مقدمة في الكهرباء", "description": "مفاهيم أساسية", "order": 1 }
}
```

(`تمت العملية بنجاح` = "the operation succeeded".) The non-generic `ApiResponse` has **no `data` key at all**. It is used where nothing is returned, for example logout, forgot/reset password, deletes and swap-order in Content, and some failures that those controllers write themselves:

```json
{ "success": true, "message": "تم تسجيل الخروج بنجاح" }
```

**2. Bare DTOs.** Every success body of the **Assessment** controllers (`PlacementController`, `LessonQuizController`, `QuizAttemptController`, `UserTopicStatController`, `QuizController`, `QuestionController`, `QuestionOptionController`, `AssessmentCategoryController`, `AssessmentTopicController`) is the DTO itself, with no envelope:

```json
{ "attemptId": 42, "quizId": 15, "startedAt": "2026-09-10T18:30:00.1234567Z", "language": "ar", "languageFallbackApplied": false, "questions": [] }
```

The **Gamification** (`GamificationController`, `GamesController`) and **Tutoring** controllers return bare DTOs too. The new Content controllers (`AcademicsController`, `AcademicsAdminController`, `ImportsAdminController`, ✨ `DriveSourcesAdminController`) and `AdminUsersController`, ✨ `UserAiKeysController`, ✨ `CircuitLabAdminController` and ✨ `POST /api/tutoring/circuit-attempts/{attemptId}/outcome` use the envelope.

A `201 Created` carries a `Location` header, except `POST /api/games/sessions`, which has none. A `204 No Content` has no body.

**3. The error envelope.** Every failure, in **every** module, is the envelope with `success: false`, an Arabic `message` and ✨ a machine-readable `code` ([Error codes](#error-codes)):

```json
{ "success": false, "message": "المحاولة رقم 42 غير موجودة", "data": null, "code": "NotFound" }
```

(`المحاولة رقم 42 غير موجودة` = "attempt 42 does not exist".) Who writes the failure decides whether the `data` key is there:

- **`"data": null` is written** by `ElectroWorld/Middleware/ExceptionMiddleware` (every error raised as an exception — most Assessment, Gamification and learner Tutoring errors) and by the 401 / 403 handlers in `Program.cs` (`JwtBearerEvents.OnChallenge` / `OnForbidden`). Both serialize with plain web defaults.
- **`data` is left out** by every failure a controller returns itself: the `Result` path (`ElectroWorld/Api/ResultResponses.cs` — Content, academics, imports, Drive, admin users, AI keys, circuit lab, the circuit outcome), the failures the Auth, Users, Levels, Lessons, LearningProgress and Media controllers build by hand, and framework 400s. These go through the MVC serializer, which omits nulls (`DefaultIgnoreCondition = WhenWritingNull`).
- The one failure whose `data` is not null: the circuit-hints 400 for unknown codes, `data.unknownCodes` ([Circuit hints](#circuit-hints)).

**Treat a missing `data` exactly like `null`.** `code` is present on every failure and **absent on every success** (`[JsonIgnore(Condition = WhenWritingNull)]` on `ApiResponse.Code`, so even the middleware's web-default serializer leaves it out when null).

**4. Framework responses outside the envelope.** Three remain, none of them an envelope: **415 Unsupported Media Type** and the **404 of [`GET /uploads/{**path}`](#protected-media)** carry an ASP.NET Core `ProblemDetails` body (`type`, `title`, `status`, `traceId`; no `success`), and a **404 for a URL that matches no route** (a non-numeric id, for instance) has an empty body. Model-validation 400s used to be here as `ValidationProblemDetails`; they now use the error envelope ([below](#validation-errors-framework-400)).

**Suggested decoding.** If the body is empty, use the status alone. If it has a boolean `success`, it is an envelope: read `message`, ✨ switch on `code` rather than on the Arabic text, and read `data` when present. If it has `title` and `status` but no `success`, it is a framework `ProblemDetails`: use the status. Otherwise, on a 2xx from an Assessment, Gamification or Tutoring endpoint, it is the DTO.

Mocks for the shared error bodies: `docs/mocks/mock_unauthorized.json` (401), `docs/mocks/mock_forbidden.json` (403), `docs/mocks/mock_server_error.json` (500) and `docs/mocks/mock_validation_error.json` (framework 400). They predate `code`, so they lack that key; the server sends it.

### Error codes

✨ **New on 2026-10-07.** Every failure's `code` (`Shared/Common/Results/Result.cs`, `ResultCodes`). Decide what to show from `code`, and show `message` as the explanation.

| `code` | Status | Meaning |
|---|---|---|
| `Validation` | 400 | The request was wrong: model validation, a business rule (`BusinessRuleException`, `ArgumentException`), or a `Result` failure with no code. Also every 400 the Auth and Users controllers write themselves, and the circuit-hints unknown-codes 400. |
| `Unauthorized` | 401 | No token, or one that is invalid or expired (`Program.cs`); also the login and refresh failures (`AuthController`). |
| `Forbidden` | 403 | The role is not allowed, or a service refused the caller (a Platform-admin-only action, a non-university account on `/api/academics`, a locked lesson, AI keys not allowed …). |
| `NotFound` | 404 | It does not exist — or it is another user's, another university's, or something this learner may not see; all reported the same way. |
| `Conflict` | 409 | A state conflict with no more specific reason: a duplicate, a lost race, already done, not in a state for that action. |
| `HasLearners` | 409 | Learners have started it, so it cannot be deleted (or made a draft again). **Offer archive** (or hide, for a lesson). |
| `Published` | 409 | It was published once, so it is never deleted. **Offer hide.** |
| `InUse` | 409 | Other structure or content still belongs to it. **Offer archive**, or remove what is under it first. |
| `Gone` | 410 | It existed but is over: an expired attempt, a timed quiz past its clock, an abandoned or expired game session, an idle tutoring dialogue. |
| `TooLarge` | 413 | `POST /api/admin/imports` bigger than `Import:MaxUploadMegabytes`. |
| `ServerError` | 500 | Our fault; the message is always the generic `حدث خطأ داخلي في الخادم`. |

**Which endpoints send the specific 409 reasons:**

| `code` | Endpoint and case |
|---|---|
| `HasLearners` | [`DELETE /api/content/levels/{id}`](#delete-level) (learner progress or a completion in it); [`DELETE /api/content/lessons/{id}`](#delete-lesson) for a lesson **never published** that a learner has progress in; [`PATCH …/subjects/{id}/status`](#subjects) and [`PATCH …/references/{id}/status`](#references) back to `Draft` while students study it; [`DELETE …/references/{id}`](#references) that students started. |
| `Published` | [`DELETE /api/content/lessons/{id}`](#delete-lesson) for a lesson that was **ever published**. |
| `InUse` | The academic deletes of a [university](#universities-platform-admin), [faculty](#faculties), [year](#years-of-study), [department](#departments) and [subject](#subjects) that still have something (or someone) under them; [unlinking a reference](#references) the subject has lessons from; [`DELETE …/references/{id}`](#references) that still has lessons but no learners. |

How the code is chosen:

- **`Result` failures** (`ResultResponses.CodeOf`): the result's specific `Reason` when it has one (`HasLearners`, `Published`, `InUse`), otherwise its `Code` (`NotFound`, `Conflict`, `Forbidden`), otherwise `Validation`. The status comes from the `Code`: `NotFound` → 404, `Conflict` → 409, `Forbidden` → 403, anything else → 400.
- **Exceptions** (`ExceptionMiddleware.CodeFor`): from the status — 404 `NotFound`, 403 `Forbidden`, 409 `Conflict`, 410 `Gone`, 400 `Validation`, anything else `ServerError`.
- **Framework 400s** (`ApiBehaviorConfiguration`): `Validation`.
- **Hand-built failures:** `AuthController` 400 → `Validation`, login / refresh 401 → `Unauthorized`; `UsersController` 404 → `NotFound`, 400 → `Validation`, and the account-type choice uses its result's reason or code (409 `Conflict`, 404 `NotFound`, else `Validation`); `GET /api/content/levels/{id}` 404 → `NotFound`; the locked-lesson 403 on `GET /api/content/lessons/{id}` → `Forbidden`; `GET /api/content/lessons/{lessonId}/access` 404 → `NotFound`; the image upload 400 → `Validation`; circuit hints with unknown codes 400 → `Validation`; the import upload 413 → `TooLarge`.

### Authentication and sessions

- **Scheme.** JWT bearer, HMAC-SHA256 (`Shared/Users/JwtTokenGenerator`). Send `Authorization: Bearer <accessToken>` on every endpoint that is not anonymous. The server validates issuer, audience, lifetime and signing key (`Program.cs`). `ClockSkew` is not set, so the library default tolerance of 5 minutes applies.
- **Getting tokens.** `POST /api/auth/guest`, `/register`, `/login`, `/google` and `/refresh` all return an `AuthResponse`:
  - `userId`, `fullName`, `role`, `authProvider`, `age`
  - `accessToken`, `refreshToken`, `accessTokenExpiresAt`
  - ✨ `accountType` (`Child` | `UniversityStudent`; absent until chosen) and `accountTypeRequired` (always present). **When `accountTypeRequired` is `true`, show the "Child or University Student" screen before anything else** and save the answer with [`PUT /api/users/me/account-type`](#choose-account-type-first-login). It is `true` for every learner account (role `Child`) that has not chosen yet, existing accounts included, and always `false` for parents and admins.

  Use `role` and `userId` from this response (or from `GET /api/users/me`) rather than decoding the JWT. The token carries `sub` (user id), a role claim, `authProvider` and `jti`.
- **Lifetimes.**
  - **Access token:** `Jwt:AccessTokenExpirationMinutes`, default **15 minutes** (`Shared/Users/JwtSettings`). None of the repository's `appsettings*.json` files sets it. Read the actual expiry from `accessTokenExpiresAt` (UTC).
  - **Refresh token:** an opaque base64 string, valid **30 days**. That value is hard-coded in `AuthService.IssueTokensAsync`; `JwtSettings.RefreshTokenExpirationDays` is not used.
- **Refresh flow.**
  1. Refresh shortly before `accessTokenExpiresAt`, or when an authenticated call returns 401.
  2. Call `POST /api/auth/refresh` with the stored refresh token. The response carries **both** a new access token and a new refresh token, and the old refresh token is revoked (rotation). Replace both atomically.
  3. Allow only **one refresh in flight** and queue other requests behind it; a second refresh with the already-rotated token returns 401.
  4. Retry the original request once with the new access token.
  5. If refresh itself returns 401, the session is over: clear the tokens and go to login. (A Guest who loses their tokens cannot get back into that account.)
- **Login 401 is not an expired session.** `POST /api/auth/login` returns 401 for wrong credentials, a bad email format and an inactive account. Do not start the refresh flow on it.
- **Logout.** `POST /api/auth/logout` (bearer required) with the refresh token revokes that refresh token only. The access token stays valid until it expires, so delete both locally.
- **Guest upgrade.** Send the guest's `userId` as `existingGuestUserId` to `POST /api/auth/register` or `POST /api/auth/google`. The same user id is kept, so progress is kept. The old guest refresh token is not revoked automatically, so the client should log it out explicitly as part of the upgrade flow.

### Roles: 401, 403 and 404

- **Roles** are `Child`, `Parent`, `Admin` and ✨ `UniversityAdmin` (`Shared/Users/AppRoles`).
  - `Child` and `Parent` are chosen at sign-up (`role`; anything other than `"Parent"` becomes `Child`).
  - **`Child` is the role of every learner, child or university student.** Which of the two an account is, is its **account type** (`accountType`: `Child` | `UniversityStudent`), chosen once at first login ([Choose account type](#choose-account-type-first-login)). Endpoints restricted to the `Child` role (placement, level skip) are therefore open to university students too.
  - `Admin` is the **Platform admin**: every permission, every university. No endpoint creates one.
  - `UniversityAdmin` is a **University admin**: the same content permissions, for their own university only. Only the Platform admin makes one, from an existing active **`Parent` (staff) account** — never a learner account (`POST /api/admin/academics/universities/{id}/admins`). Removing the last assignment makes it a `Parent` account again. The role travels in the access token, so it takes effect from the account's next sign-in; a token already issued keeps its old role until it expires.
- **401 Unauthorized:** the token is missing, malformed, expired or signed wrongly. ✨ **The envelope** (`Program.cs`, `JwtBearerEvents.OnChallenge`): `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}`, with `WWW-Authenticate: Bearer` — `Bearer error="invalid_token"` when a token was sent but is bad or expired. The login and refresh endpoints also return 401 with the envelope, their own messages and `code: "Unauthorized"` (the controller writes those).
- **403 Forbidden: the role is not allowed on that endpoint.** ✨ **The envelope** when the role check (`[Authorize(Roles = …)]`) refuses (`JwtBearerEvents.OnForbidden`): `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}`. A 403 decided by a service (a `Forbidden` result or `ForbiddenException`) carries its own message, also with `code: "Forbidden"`. Role-restricted endpoints:
  - **Admin only (Platform admin):** `/api/tutoring/admin`, `/api/admin/users`, ✨ `/api/admin/circuit-lab`, and the **writes** (`POST`, `PUT`, `PATCH`) of `/api/assessment/categories` and `/api/assessment/topics`.
  - **Any admin (`Admin` or `UniversityAdmin`):** every Content write (levels, lessons, lesson contents, image upload), `GET /api/content/levels/admin`, `/api/admin/academics`, `/api/admin/imports`, ✨ `/api/admin/drive-sources`, ✨ (changed on 2026-10-06) all of `/api/quizzes` except `for-lesson` and `for-level`, `/api/questions` and `/api/question-options` — [scoped](#who-may-author-which-quiz) — and ✨ (changed on 2026-10-07) the **reads** (`GET` list and by id) of `/api/assessment/categories` and `/api/assessment/topics`, which are global (the taxonomy belongs to no university). Inside them, a few actions are Platform-admin-only (creating a university, its status, its admins: **403** `ليس لديك صلاحية` from the service; a `Standalone` or `Placement` quiz: **403** `اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس`).
  - **Child only:** `/api/placement`, `/api/level-skip`.
  - ✨ **University students only:** `/api/academics` (except `GET /api/academics/me`). A `Child`-type account, a parent or an admin gets **403** `المسار الجامعي لحسابات الطلاب الجامعيين بس`; a learner account with no type yet gets **409** (choose first).
  - A `Child` opening a locked lesson also gets a 403 (see [Status codes](#status-codes)).
- **Another user's record is a 404, never a 403.** For another user's attempt, the get, result, submit, retry (`previousAttemptId`) and hint endpoints return **404** with exactly the same message as an id that does not exist, for example `المحاولة رقم 42 غير موجودة`. A response therefore never confirms that someone else's id exists. Profile and topic statistics are always read for the token's own user. The same holds for tutoring dialogues and game sessions.
- ✨ **Another university's anything is a 404 for a University admin.** A University admin who names a faculty, year, department, subject, reference, level, lesson, content item, import, ✨ Drive folder, ✨ quiz, question or option of another university (or of the kids track, which belongs to no university) gets exactly the answer a missing id gets — **404**, on the new endpoints and on the Content writes alike (e.g. `الدرس غير موجود`). Telling them it exists would already be seeing outside their university.

### Content language

Only these endpoints are localized: `POST /api/placement/start`, `GET /api/quizzes/for-lesson/{lessonId}`, `POST /api/quiz-attempts`, `GET /api/quiz-attempts/{attemptId}`, `POST /api/quiz-attempts/{attemptId}/submit`, `GET /api/quiz-attempts/{attemptId}/result`, `GET /api/quiz-attempts/latest`, `POST /api/quiz-attempts/{attemptId}/questions/{questionId}/hint`, `GET /api/user-topic-stats` and `GET /api/user-topic-stats/{topicId}`. Every other endpoint (Auth, Users, Content, placement status, all admin endpoints) ignores language and returns text as stored.

The language is resolved by `ContentLanguageRequestExtensions.ResolveContentLanguage`, then `ContentLanguages.Normalize`:

1. A non-blank `?language=` query value wins. It is trimmed, lower-cased and cut to its primary subtag (`ar-EG` becomes `ar`). An unsupported value such as `fr` becomes `ar`; it does **not** fall through to `Accept-Language`.
2. Otherwise, the highest-weighted `Accept-Language` entry whose primary subtag is `en` or `ar`.
3. Otherwise `ar`.

Each text field then falls back in this order: requested language, then `en`, then the base column. Responses echo the resolved `language`. `languageFallbackApplied: true` means at least one field was not available in that language. The two topic-statistics endpoints apply the same fallback to topic and category names and descriptions, but have no `languageFallbackApplied`. A bad language value never fails a request.

### Dates, ids and numbers

- **Dates are UTC, ISO-8601, but the suffix varies.**
  - A `DateTime` the server set during the same request serializes with `Z` and up to 7 fractional digits (System.Text.Json drops trailing zeros), for example `"2026-09-13T08:30:12.3456789Z"`. Examples: `accessTokenExpiresAt`, `resetTokenExpiresAt`, `startedAt` of a new attempt, `completedAt` and `placement.placedAt` of a fresh submit, `createdAt` of a quiz or lesson in its create response, `updatedAt` of a quiz in its update response.
  - A value read back from SQL Server `datetime2` has no offset, and trailing zeros are dropped too, for example `"2026-09-10T18:42:10.123"` or `"2026-08-01T10:00:00"`. Assessment columns are `DATETIME2(3)`, so their values carry at most 3 fractional digits.
  - **Always parse both forms as UTC.**
- **Ids.**
  - User ids are GUID strings.
  - Levels, lessons, content items, content types, quizzes, questions, options and topics are 32-bit integers.
  - Assessment category ids are `byte` values (1–255).
  - Attempt ids are 64-bit integers (`long`).
- **Small integers.** `displayOrder` and a category's `sortOrder` are `short` values (−32768…32767). `points`, `awardedPoints`, `maxPoints` and `stars` are `byte` values (0–255; `stars` is 0–3).
- **Decimals** such as `scorePercentage` can arrive as `50` (computed in the same request) or `50.00` (read from `DECIMAL(5,2)`). Decode them as a generic number (Dart: `num` then `.toDouble()`), never as a strict double.

### Pagination

Only `GET /api/quizzes` is paged. It returns `PagedResult<T>` (`AssessmentBL/DTOs/Quiz/Common/PagedResult.cs`), bare (no envelope):

```json
{ "items": [ ], "totalCount": 37, "pageNumber": 2, "pageSize": 20 }
```

- Query parameters are `pageNumber` (default 1; values below 1 become 1) and `pageSize` (default 20, clamped to 1–100).
- The response echoes the values actually applied.
- A page past the end returns `items: []` with the real `totalCount`. Page count = `ceil(totalCount / pageSize)`.

Every other list endpoint returns the full list.

### Validation errors (framework 400)

⚠️ **Changed in this release: these now use the envelope like every other error.**

`[ApiController]` validates the request before the action runs. It used to answer with ASP.NET Core's `ValidationProblemDetails` — a body with `title`, `status` and `errors` and **no `success` field** — while every other error in the API used the envelope. A client interceptor that reads `response.success` therefore crashed on exactly the responses a developer meets most while still getting a request right.

`Program.cs` now registers an `InvalidModelStateResponseFactory` (`ElectroWorld/Api/ApiBehaviorConfiguration.cs`) that writes the standard envelope instead, naming the fields that failed:

```json
{
  "success": false,
  "message": "بيانات الطلب غير صحيحة في الحقول: quizId",
  "code": "Validation"
}
```

A body that could not be parsed at all (malformed JSON) has no field to name, so it reads:

```json
{
  "success": false,
  "message": "صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة",
  "code": "Validation"
}
```

✨ `code` is always `Validation`. The `data` key is absent: these go through the MVC serializer, which omits nulls ([Response shapes](#response-shapes)).

**The envelope is the one error shape a client has to parse.** The tables below still label these **400 (framework)**, because the *cause* is model binding rather than a business rule — but the body is the envelope either way, and a client no longer needs a special case.

The framework responses still outside the envelope are **415 Unsupported Media Type** (a `ProblemDetails` body, written before the action runs), the protected-media 404 (`ProblemDetails`) and the no-route 404 (empty) — see [Response shapes](#response-shapes).

What triggers it:

- A missing or unparsable JSON body.
- A value of the wrong JSON type, or `null` for a non-nullable number or bool.
- A query or route value that cannot be converted (`?pageSize=abc`).
- A number out of range for its type (for example `points: 300` for a `byte`).
- A missing, empty or whitespace-only **non-nullable `string`** property. Every project has `<Nullable>enable</Nullable>`, so each `string` without `?` is implicitly `[Required]`.

What does **not** trigger it: a *missing* `int`, `short`, `byte` or `bool` property. It silently binds to `0` / `false`, and the service then decides (often "id 0 not found", or a flag switched off). The endpoint sections point out where this matters.

Business-rule failures detected by services are **400 with the envelope**, a specific Arabic message and `code: "Validation"`.

### Response caching

`Program.cs` enables ASP.NET Core **output caching**, applied per endpoint rather than globally, with two policies (`ElectroWorld/Api/ResponseCachingPolicies.cs`):

| Policy | Duration | Varies by | Used on |
|---|---|---|---|
| `PublicContent` | 60 s | `Accept-Language`, and the query keys `language`, `levelId`, `lessonId`, `isActive`, `pageNumber`, `pageSize`, `quizType` | `GET /api/content/levels`, `GET /api/content/levels/{id}`, `GET /api/quizzes/for-lesson/{lessonId}`, `GET /api/quizzes/for-level/{levelId}` |
| `PerLearner` | 15 s | `Authorization`, `Accept-Language`, `language` | `GET /api/gamification/me`, `GET /api/gamification/shop` |

What this means for a client:

- **Nothing personal is shared.** The per-learner policy varies on the `Authorization` header, and the cache runs **after** authentication, so one child's response can never be served to another. Endpoints that depend on the caller but are not listed above — attempts, results, progress, placement — are **not cached at all**.
- **An admin's edit can take up to 60 seconds to appear** on the cached catalogue reads. That is the deliberate trade: those reads are identical for everyone and get hit by a whole class opening the app at once.
- **A write is never cached**, and no endpoint that changes state is affected.
- If a screen must show an edit immediately after making it (an admin dashboard right after `PUT /api/content/levels/{id}`), read it back from an uncached endpoint, or accept the delay.

### Status codes

| Status | `code` | Body | When |
|---|---|---|---|
| 200 OK | — | Envelope (Auth, Users, Content, academics, imports, Drive, AI keys, circuit lab) or bare DTO (Assessment, Gamification, Tutoring) | Success. A success never has a `code`. |
| 201 Created | — | Bare DTO + `Location` | `POST /api/quiz-attempts` (also when it RESUMES an open attempt — see `resumed`), `POST /api/quizzes`, `POST /api/questions`, `POST /api/question-options`, `POST /api/assessment/categories`, `POST /api/assessment/topics`. ✨ Also `POST /api/games/sessions`, which has **no** `Location` header. |
| 204 No Content | — | Empty | `PATCH /api/quizzes/{quizId}/active`, `PATCH /api/questions/{questionId}/active`, `DELETE /api/question-options/{optionId}`, `PATCH /api/assessment/categories/{categoryId}/active`, `PATCH /api/assessment/topics/{topicId}/active`. ✨ Also `GET /api/tutoring/conversations/active` when there is no open dialogue. |
| 400 Bad Request | `Validation` | Envelope | `BusinessRuleException` or `ArgumentException` from a service. Also `Result` failures without a code (validation and business rules), and the 400s the Auth and Users controllers write themselves, including a few "not found" cases (e.g. `PUT /api/users/me`). ⚠️ Content writes no longer answer 400 for a missing level, lesson or content item: that is now 404. |
| 400 Bad Request | `Validation` | Envelope, no `data` key | Model binding / validation ([above](#validation-errors-framework-400)). |
| 401 Unauthorized | `Unauthorized` | Envelope `غير مصرح لك بالوصول`, `"data": null` (+ `WWW-Authenticate: Bearer`) | ✨ Missing, invalid or expired token (`JwtBearerEvents.OnChallenge`). Login and refresh failures also return 401, with their own messages. |
| 403 Forbidden | `Forbidden` | Envelope | ✨ A role restriction (`[Authorize(Roles = …)]`): `ليس لديك صلاحية`, `"data": null` (`JwtBearerEvents.OnForbidden`). **Or** a locked lesson: `GET /api/content/lessons/{id}` returns 403 with the lesson-gate message when a `Child` has not yet passed the previous lesson's quiz. ✨ Also a `Forbidden` result: a University admin calling a Platform-admin-only action (`ليس لديك صلاحية`), or an account that is not a university student (a `Child`-type learner, a parent, an admin) calling `/api/academics` (`المسار الجامعي لحسابات الطلاب الجامعيين بس`). ✨ Also `ForbiddenException` (a University admin on a `Standalone` / `Placement` quiz), a learner that may not add [AI keys](#pro-mode-your-own-ai-keys), and a Google account that does not own the [Drive folder](#connect-a-folder). |
| 404 Not Found | `NotFound` | Envelope | `KeyNotFoundException`, including **another user's attempt**. Also not-found results of some Users and Content GETs. ✨ Also every `NotFound` result, including **anything in another university** for a University admin, draft/hidden lessons for anyone who does not manage them, and ✨ an archived chapter's lessons for a learner who never started it. |
| 404 Not Found | — | `ProblemDetails` (not the envelope) | ✨ `GET /uploads/{**path}` for a file that does not exist, a path outside the media folder, or a lesson image the caller may not see ([Protected media](#protected-media)). |
| 404 Not Found | — | Empty | No route matched (for example a non-numeric id, or a category id outside 1–255). |
| 409 Conflict | `Conflict`, or ✨ `HasLearners` / `Published` / `InUse` | Envelope | `ConflictException`: state conflicts, lost races, already placed, hints exhausted, attempt not submitted yet. ✨ Also `Conflict` results: a duplicate name or code, deleting something learners have started (archive or hide it instead — the specific [code](#error-codes) says which), an account type already chosen, an import that is not in a state for that action, new content under an **archived** university (`الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول`). ✨ Also a 6th [AI key](#add-a-key), a [chunk](#send-a-chunk) at the wrong `offset` or on a closed upload, a [Drive folder](#connect-a-folder) already connected or Drive import not configured on the server, and an account type changed by a concurrent request. |
| 410 Gone | `Gone` | Envelope | `GoneException`: the attempt expired before it was submitted, **or** a timed quiz (the level-skip challenge) ran out of time. ✨ Also an abandoned or expired game session, and an idle tutoring dialogue. |
| 413 Payload Too Large | `TooLarge` | Envelope | ✨ `POST /api/admin/imports` whose `Content-Length` exceeds `Import:MaxUploadMegabytes` (+1 MB): `حجم الرفع أكبر من المسموح (300 ميجا)`. Above the 2 GB framework ceiling the server refuses the body itself, without the envelope. |
| 415 Unsupported Media Type | — | `ProblemDetails` (not the envelope) | `POST /api/quiz-attempts/{attemptId}/submit` and ✨ `POST /api/placement/attempts/{attemptId}/stages/{stageNumber}/answer` without `Content-Type: application/json`. ✨ Also `PUT /api/admin/imports/uploads/{uploadId}` without `Content-Type: application/octet-stream`. |
| 304 Not Modified | — | Empty | ✨ `GET /api/tutoring/circuit-errors` with an `If-None-Match` that matches the current `ETag`. |
| 500 Internal Server Error | `ServerError` | Envelope, `حدث خطأ داخلي في الخادم` ("an internal server error occurred") | Any other exception, including `InvalidOperationException` and EF Core `DbUpdateException` (for example a string longer than its column). The internal message is never sent. |

✨ **A failed `Result` is mapped in one place** (`ElectroWorld/Api/ResultResponses.cs`): `NotFound` → **404**, `Conflict` → **409**, `Forbidden` → **403**, anything else → **400**, always with the envelope (`message` = the Arabic error, or `تعذّر تنفيذ الطلب` when the service gave none) and `code` = the result's specific reason, else its code, else `Validation` ([Error codes](#error-codes)). The older Auth and Users endpoints still pick a status per endpoint, as each section says.

The exception mapping lives in `ExceptionMiddleware.MapStatusCode`, and its `code` in `ExceptionMiddleware.CodeFor`. For 4xx, the exception's message is sent as `message`; the ` (Parameter 'x')` suffix that .NET appends to `ArgumentException` messages is stripped. If the client aborts the request, nothing is written.

---

## Endpoint index

Every controller action in `ElectroWorld/Controllers`, once each (**211 endpoints** — 211 `[HttpGet]` / `[HttpPost]` / `[HttpPut]` / `[HttpPatch]` / `[HttpDelete]` attributes across the controllers; rows 101–172 are new on 2026-10-05, rows 173–208 on 2026-10-06, rows 209–211 on 2026-10-07). Auth values:

- **Anonymous:** no token needed.
- **Any signed-in:** any valid access token, whatever the role.
- **Admin / Child:** that role is required; any other role gets 403. `Admin` is the Platform admin.
- **Any admin:** `Admin` or `UniversityAdmin`. A University admin is limited to their own university; anything else — another university's, or the kids track — reads as not found.
- **Any admin (scoped):** ✨ the quiz, question and option endpoints — any admin, limited as described in [Who may author which quiz](#who-may-author-which-quiz) (another university's: 404; `Standalone` / `Placement`: 403 for a University admin).
- **(own) / (own uploads):** another user's record reads as 404, exactly like one that does not exist.
- **University student:** any signed-in user may call it, but the service answers 403 for a `Child`-type learner, a parent or an admin, and 409 for a learner account that has not chosen its type.
- **(own attempts):** another user's attempt returns 404, exactly like an attempt that does not exist.

Click a route to jump to its section.

<div style="overflow-x:auto">

| # | Area | Method | Route | Auth | Purpose |
|---|---|---|---|---|---|
| 1 | Auth & Users | `POST` | [`/api/auth/guest`](#register-guest) | Anonymous | Create a guest account and its tokens |
| 2 | Auth & Users | `POST` | [`/api/auth/register`](#register-with-email) | Anonymous | Register with email and password, optionally upgrading a guest |
| 3 | Auth & Users | `POST` | [`/api/auth/login`](#login-with-email) | Anonymous | Log in with email and password |
| 4 | Auth & Users | `POST` | [`/api/auth/google`](#google-sign-in--sign-up) | Anonymous | Sign in or sign up with a Google ID token, optionally upgrading a guest |
| 5 | Auth & Users | `POST` | [`/api/auth/refresh`](#refresh-tokens) | Anonymous | Rotate the access and refresh tokens |
| 6 | Auth & Users | `POST` | [`/api/auth/logout`](#logout) | Any signed-in | Revoke a refresh token |
| 7 | Auth & Users | `POST` | [`/api/auth/forgot-password`](#forgot-password-request-otp) | Anonymous | Email a 6-digit password reset code |
| 8 | Auth & Users | `POST` | [`/api/auth/verify-reset-otp`](#verify-reset-otp) | Anonymous | Exchange the code for a reset token |
| 9 | Auth & Users | `POST` | [`/api/auth/reset-password`](#reset-password) | Anonymous | Set a new password with the reset token |
| 10 | Auth & Users | `PATCH` | [`/api/auth/age`](#set-age) | Any signed-in | Set the caller's age |
| 11 | Auth & Users | `GET` | [`/api/users/me`](#get-my-profile) | Any signed-in | Read the caller's profile |
| 12 | Auth & Users | `PUT` | [`/api/users/me`](#update-my-profile) | Any signed-in | Update the caller's name and age |
| 13 | Content | `GET` | [`/api/content/content-types`](#list-content-types) | Any signed-in | List lesson content types |
| 14 | Content | `GET` | [`/api/content/levels`](#list-levels) | Any signed-in | List the levels a learner may see, in order (cached) |
| 15 | Content | `GET` | [`/api/content/levels/{id}`](#get-level) | Any signed-in | Get one level a learner may see |
| 16 | Content | `POST` | [`/api/content/levels`](#create-level) | Any admin | Create a level in a subject (`trackId`) or the kids track |
| 17 | Content | `PUT` | [`/api/content/levels/{id}`](#update-level) | Any admin | Update a level's title and description |
| 18 | Content | `DELETE` | [`/api/content/levels/{id}`](#delete-level) | Any admin | Delete a level no learner has started — **409** `HasLearners` otherwise |
| 19 | Content | `POST` | [`/api/content/levels/swap-order`](#swap-level-order) | Any admin | ⚠️ **Deprecated** (not idempotent). Swap the order of two levels |
| 20 | Content | `GET` | [`/api/content/levels/{levelId}/lessons`](#list-lessons-of-a-level) | Any signed-in | List a level's lessons — **drafts and hidden lessons only for the admins responsible** |
| 21 | Content | `GET` | [`/api/content/lessons/{id}`](#get-lesson-detail) | Any signed-in | Get a lesson with its content items — **403 for a `Child` while the lesson is locked**, **404 for a draft** unless you manage it |
| 22 | Content | `POST` | [`/api/content/lessons`](#create-lesson) | Any admin | Create a draft lesson |
| 23 | Content | `PUT` | [`/api/content/lessons/{id}`](#update-lesson) | Any admin | Update a lesson or move it to another level |
| 24 | Content | `PATCH` | [`/api/content/lessons/{id}/publish`](#publish--unpublish-lesson) | Any admin | Publish a lesson, or withdraw it (→ `Draft` or `Hidden`) |
| 25 | Content | `DELETE` | [`/api/content/lessons/{id}`](#delete-lesson) | Any admin | Delete a never-published lesson nobody started — **409** (`Published` / `HasLearners`) otherwise |
| 26 | Content | `POST` | [`/api/content/lessons/swap-order`](#swap-lesson-order) | Any admin | ⚠️ **Deprecated** (not idempotent). Swap two lessons of the same level |
| 27 | Content | `POST` | [`/api/content/lessons/{lessonId}/contents`](#add-lesson-content-item) | Any admin | Add a content item to a lesson |
| 28 | Content | `PUT` | [`/api/content/contents/{contentId}`](#update-lesson-content-item) | Any admin | Update a content item |
| 29 | Content | `DELETE` | [`/api/content/contents/{contentId}`](#delete-lesson-content-item) | Any admin | Delete a content item |
| 30 | Content | `POST` | [`/api/content/contents/swap-order`](#swap-lesson-content-order) | Any admin | ⚠️ **Deprecated** (not idempotent). Swap two content items of the same lesson |
| 31 | Content | `POST` | [`/api/content/media/images`](#upload-image) | Any admin | Upload an image (lesson content, question, option) and get its URL |
| 32 | Assessment (learner) | `GET` | [`/api/placement`](#placement-status) | Child | The caller's placement status and result |
| 33 | Assessment (learner) | `POST` | [`/api/placement/start`](#start-or-resume-placement-test) | Child | Start or resume the placement test — now returns **one stage** |
| 34 | Assessment (learner) | `GET` | [`/api/quizzes/for-lesson/{lessonId}`](#lesson-quiz-preview) | Any signed-in | A published lesson's quiz **summary** (no questions any more) |
| 35 | Assessment (learner) | `POST` | [`/api/quiz-attempts?quizId=&previousAttemptId=`](#start-attempt-first-attempt-or-retry) | Any signed-in | Start an attempt (or **resume** the open one), or retry the wrong answers of a finished one |
| 36 | Assessment (learner) | `GET` | [`/api/quiz-attempts/{attemptId}`](#get-attempt-resume) | Any signed-in (own attempts) | Redraw an attempt (resume) |
| 37 | Assessment (learner) | `POST` | [`/api/quiz-attempts/{attemptId}/submit`](#submit-attempt) | Any signed-in (own attempts) | Submit every answer and get the result **immediately** (AI runs afterwards) |
| 38 | Assessment (learner) | `GET` | [`/api/quiz-attempts/{attemptId}/result`](#get-saved-result-recovery-and-essay-polling) | Any signed-in (own attempts) | Saved result: recovery and essay polling |
| 39 | Assessment (learner) | `GET` | [`/api/quiz-attempts/latest`](#get-latest-result) | Any signed-in (own attempts) | Result of the caller's most recently completed attempt |
| 40 | Assessment (learner) | `POST` | [`/api/quiz-attempts/{attemptId}/questions/{questionId}/hint`](#hint-button) | Any signed-in (own attempts) | Hint button (escalating levels) |
| 41 | Assessment (learner) | `GET` | [`/api/user-topic-stats?language=`](#my-topic-statistics) | Any signed-in | The caller's progress map: XP, mastery and stars for every topic, by category |
| 42 | Assessment (learner) | `GET` | [`/api/user-topic-stats/{topicId}?language=`](#one-topics-progress) | Any signed-in | The caller's progress in one topic, with a breakdown per difficulty |
| 43 | Assessment (admin) | `GET` | [`/api/quizzes/{quizId}`](#get-quiz-by-id) | Any admin (scoped) | Get a quiz |
| 44 | Assessment (admin) | `GET` | [`/api/quizzes`](#list-quizzes-paged) | Any admin (scoped) | List quizzes with filters (paged) |
| 45 | Assessment (admin) | `POST` | [`/api/quizzes`](#create-quiz) | Any admin (scoped) | Create a quiz — **as a draft** (`isActive: false`) |
| 46 | Assessment (admin) | `PUT` | [`/api/quizzes/{quizId}`](#update-quiz) | Any admin (scoped) | Replace a quiz's title, description and active flag |
| 47 | Assessment (admin) | `PATCH` | [`/api/quizzes/{quizId}/active?isActive=`](#activate--deactivate-quiz) | Any admin (scoped) | Publish or unpublish a quiz — **retires the incumbent automatically** |
| 48 | Assessment (admin) | `GET` | [`/api/questions?quizId=`](#list-questions-of-a-quiz) | Any admin (scoped) | List a quiz's questions with options and answer key |
| 49 | Assessment (admin) | `GET` | [`/api/questions/{questionId}`](#get-question-by-id) | Any admin (scoped) | Get a question with its options |
| 50 | Assessment (admin) | `POST` | [`/api/questions`](#create-question) | Any admin (scoped) | Create a question (inactive) |
| 51 | Assessment (admin) | `PUT` | [`/api/questions/{questionId}`](#update-question) | Any admin (scoped) | Replace a question, optionally activating it |
| 52 | Assessment (admin) | `PATCH` | [`/api/questions/{questionId}/active?isActive=`](#activate--deactivate-question) | Any admin (scoped) | Activate or deactivate a question |
| 53 | Assessment (admin) | `GET` | [`/api/question-options?questionId=`](#list-options-of-a-question) | Any admin (scoped) | List a question's options |
| 54 | Assessment (admin) | `POST` | [`/api/question-options`](#create-option) | Any admin (scoped) | Add an option to a question |
| 55 | Assessment (admin) | `PUT` | [`/api/question-options/{optionId}`](#update-option) | Any admin (scoped) | Replace an option |
| 56 | Assessment (admin) | `DELETE` | [`/api/question-options/{optionId}`](#delete-option) | Any admin (scoped) | Delete an option that no attempt references |
| 57 | Assessment (admin) | `GET` | [`/api/assessment/categories?isActive=`](#list-assessment-categories) | Any admin | List categories with their translations and topic counts (✨ any admin since 2026-10-07; global) |
| 58 | Assessment (admin) | `GET` | [`/api/assessment/categories/{categoryId}`](#get-assessment-category) | Any admin | Get a category (✨ any admin since 2026-10-07) |
| 59 | Assessment (admin) | `POST` | [`/api/assessment/categories`](#create-assessment-category) | Admin | Create a category (active, id assigned by the server) |
| 60 | Assessment (admin) | `PUT` | [`/api/assessment/categories/{categoryId}`](#update-assessment-category) | Admin | Replace a category's name, order, active flag and (when sent) translations |
| 61 | Assessment (admin) | `PATCH` | [`/api/assessment/categories/{categoryId}/active?isActive=`](#activate--deactivate-assessment-category) | Admin | Activate or deactivate a category |
| 62 | Assessment (admin) | `GET` | [`/api/assessment/topics?categoryId=&learningLevel=&isActive=`](#list-assessment-topics) | Any admin | List topics with filters (the question form's topic picker; ✨ any admin since 2026-10-07; global) |
| 63 | Assessment (admin) | `GET` | [`/api/assessment/topics/{topicId}`](#get-assessment-topic) | Any admin | Get a topic (✨ any admin since 2026-10-07) |
| 64 | Assessment (admin) | `POST` | [`/api/assessment/topics`](#create-assessment-topic) | Admin | Create a topic (active) in an existing category |
| 65 | Assessment (admin) | `PUT` | [`/api/assessment/topics/{topicId}`](#update-assessment-topic) | Admin | Replace a topic and (when sent) its translations |
| 66 | Assessment (admin) | `PATCH` | [`/api/assessment/topics/{topicId}/active?isActive=`](#activate--deactivate-assessment-topic) | Admin | Activate or deactivate a topic |
| 67 | Content | `PUT` | [`/api/content/levels/order`](#reorder-levels) | Any admin | ✨ Set the order of every level from one absolute list (idempotent) |
| 68 | Content | `PUT` | [`/api/content/levels/{levelId}/lessons/order`](#reorder-lessons) | Any admin | ✨ Set the order of a level's lessons from one absolute list (idempotent) |
| 69 | Content | `PUT` | [`/api/content/lessons/{lessonId}/contents/order`](#reorder-lesson-contents) | Any admin | ✨ Set the order of a lesson's content items (idempotent) |
| 70 | Content | `GET` | [`/api/content/lessons/{lessonId}/access`](#lesson-access-is-this-lesson-unlocked) | Any signed-in | ✨ Is this lesson unlocked, and if not, what unlocks it |
| 71 | Content | `GET` | [`/api/content/levels/{levelId}/access`](#level-access-the-whole-lesson-list-at-once) | Any signed-in | ✨ The lock state of every lesson of a level, in one call |
| 72 | Assessment (learner) | `GET` | [`/api/quizzes/for-level/{levelId}`](#level-quiz-lookup) | Any signed-in | ✨ Which quiz belongs to a level |
| 73 | Assessment (learner) | `GET` | [`/api/quiz-attempts/{attemptId}/retry-questions`](#get-retry-questions) | Any signed-in (own attempts) | ✨ The questions you got wrong, with their AI hints |
| 74 | Assessment (learner) | `GET` | [`/api/level-skip/{levelId}`](#level-skip-status) | Child | ✨ May the child try to skip this level, and on what terms |
| 75 | Assessment (learner) | `POST` | [`/api/level-skip/{levelId}/start`](#start-or-resume-level-skip-challenge) | Child | ✨ Start (or resume) the level-skip challenge |
| 76 | Assessment (admin) | `PATCH` | [`/api/questions/{questionId}/correct-option`](#set-the-correct-option-atomic) | Any admin (scoped) | ✨ Move the correct answer to another option, in ONE request |
| 77 | Assessment (admin) | `PUT` | [`/api/questions/order?quizId=`](#reorder-questions) | Any admin (scoped) | ✨ Set the order of a quiz's questions (idempotent) |
| 78 | Assessment (admin) | `PUT` | [`/api/questions/{questionId}/options/order`](#reorder-question-options) | Any admin (scoped) | ✨ Set the order of a question's options (idempotent) |
| 79 | Gamification | `GET` | [`/api/gamification/me`](#my-sparks-streak-and-inventory) | Any signed-in | ✨ Sparks, streak, freezes, inventory and running boosts |
| 80 | Gamification | `GET` | [`/api/gamification/shop`](#the-shop) | Any signed-in | ✨ The shop, priced for this child |
| 81 | Gamification | `POST` | [`/api/gamification/shop/{itemId}/purchase`](#buy-a-shop-item) | Any signed-in | ✨ Buy one item with Sparks |
| 82 | Gamification | `POST` | [`/api/gamification/items/{itemId}/equip`](#equip-an-avatar-item) | Any signed-in | ✨ Wear an avatar item you own |
| 83 | Content | `GET` | [`/api/content/learner-type`](#get-the-chooser) | Any signed-in | ✨ The landing-page chooser: child or university, and which course |
| 84 | Content | `PUT` | [`/api/content/learner-type`](#choose) | Any signed-in | ✨ Save the learner-type / track choice |
| 85 | Content | `GET` | [`/api/content/learner-type/enrollments`](#the-learners-enrolments-and-switching) | Any signed-in | ✨ Every track the learner is enrolled in |
| 86 | Content | `PUT` | [`/api/content/learner-type/current/{trackId}`](#the-learners-enrolments-and-switching) | Any signed-in | ✨ Switch which enrolled track the app opens on |
| 87 | Content | `GET` | [`/api/content/chapters?trackId=`](#the-chapter-map) | Any signed-in | ✨ The chapter map: what is done, and which of the three sources each chapter publishes |
| 88 | Content | `POST` | [`/api/content/chapters/{levelId}/complete`](#skip-a-chapter-on-your-own-word) | Any signed-in | ✨ Mark a chapter complete yourself — no quiz, unverified, reversible |
| 89 | Content | `DELETE` | [`/api/content/chapters/{levelId}/complete`](#skip-a-chapter-on-your-own-word) | Any signed-in | ✨ Undo a self-declared chapter skip |
| 90 | Assessment (learner) | `POST` | [`/api/placement/attempts/{attemptId}/stages/{stageNumber}/answer`](#answer-a-placement-stage) | Child (own attempts) | ✨ Answer one placement stage; get the next, or the result |
| 91 | Tutoring | `POST` | [`/api/tutoring/ask`](#ask-the-tutor) | Any signed-in | ✨ Ask the AI tutor one question about electronics |
| 92 | Tutoring | `POST` | [`/api/tutoring/conversations`](#start-a-tutoring-dialogue) | Any signed-in | ✨ Open a turn-by-turn tutoring dialogue |
| 93 | Tutoring | `POST` | [`/api/tutoring/conversations/{id}/answer`](#answer-a-dialogue-turn) | Any signed-in (own) | ✨ Answer the dialogue's current question |
| 94 | Tutoring | `GET` | [`/api/tutoring/conversations/active`](#your-open-dialogue) | Any signed-in | ✨ Your open dialogue, or 204 |
| 95 | Tutoring | `POST` | [`/api/tutoring/conversations/{id}/end`](#your-open-dialogue) | Any signed-in (own) | ✨ End a dialogue early |
| 96 | Tutoring | `POST` | [`/api/tutoring/circuit-hints`](#circuit-hints) | Any signed-in | ✨ Hints for a circuit that will not work |
| 97 | Tutoring | `POST` | [`/api/tutoring/project-help`](#project-help) | Any signed-in | ✨ Help with a hands-on project |
| 98 | Tutoring | `GET` | [`/api/tutoring/home`](#home-cards) | Any signed-in | ✨ The two home-screen cards |
| 99 | Tutoring | `GET` | [`/api/tutoring/game`](#game-suggestion) | Any signed-in | ✨ Which game to offer next |
| 100 | Tutoring | `GET` | [`/api/tutoring/admin/status`](#ai-service-status-admin) | Admin | ✨ Is the AI service configured and answering |
| 101 | Auth & Users | `PUT` | [`/api/users/me/account-type`](#choose-account-type-first-login) | Any signed-in | ✨ First login: choose Child or University Student, once |
| 102 | Auth & Users | `PUT` | [`/api/admin/users/{userId}/account-type`](#admin-change-a-learners-account-type) | Admin | ✨ Change a learner's account type (Support's request), with a reason |
| 103 | University academics | `GET` | [`/api/academics/universities`](#universities-faculties-years-departments) | University student | ✨ Step 1: the open universities |
| 104 | University academics | `GET` | [`/api/academics/universities/{id}/faculties`](#universities-faculties-years-departments) | University student | ✨ Step 2: a university's faculties |
| 105 | University academics | `GET` | [`/api/academics/faculties/{id}/years`](#universities-faculties-years-departments) | University student | ✨ Step 3: a faculty's years (`hasDepartments`) |
| 106 | University academics | `GET` | [`/api/academics/years/{id}/departments`](#universities-faculties-years-departments) | University student | ✨ Step 4: a year's departments (empty when it has none) |
| 107 | University academics | `GET` | [`/api/academics/years/{id}/subjects?departmentId=`](#a-years-subjects) | University student | ✨ Step 5: the subjects open to the student |
| 108 | University academics | `GET` | [`/api/academics/subjects/{id}/references`](#a-subjects-references) | University student | ✨ Steps 6–8: references, source types, academic years, instructors |
| 109 | University academics | `GET` | [`/api/academics/me`](#where-the-student-is) | Any signed-in | ✨ Account type, academic profile, current subject and every enrolment |
| 110 | University academics | `PUT` | [`/api/academics/me/profile`](#save-the-university-faculty-year-and-department) | University student | ✨ Save (or change) university, faculty, year, department |
| 111 | University academics | `PUT` | [`/api/academics/me/subjects/{id}`](#study-a-subject-from-a-reference) | University student | ✨ Study a subject from a reference (`referenceId`); also switches subject/reference |
| 112 | Academics (admin) | `GET` | [`/api/admin/academics/universities`](#universities-platform-admin) | Any admin | ✨ Universities in scope |
| 113 | Academics (admin) | `POST` | [`/api/admin/academics/universities`](#universities-platform-admin) | Admin | ✨ Create a university |
| 114 | Academics (admin) | `PUT` | [`/api/admin/academics/universities/{id}`](#universities-platform-admin) | Admin | ✨ Rename / reorder a university |
| 115 | Academics (admin) | `PATCH` | [`/api/admin/academics/universities/{id}/status`](#universities-platform-admin) | Admin | ✨ Active / Suspended / Archived |
| 116 | Academics (admin) | `DELETE` | [`/api/admin/academics/universities/{id}`](#universities-platform-admin) | Admin | ✨ Delete an unused university — **409** otherwise |
| 117 | Academics (admin) | `GET` | [`/api/admin/academics/universities/{id}/admins`](#university-admins) | Admin | ✨ A university's admins |
| 118 | Academics (admin) | `POST` | [`/api/admin/academics/universities/{id}/admins`](#university-admins) | Admin | ✨ Make an existing account the university's admin |
| 119 | Academics (admin) | `DELETE` | [`/api/admin/academics/universities/{id}/admins/{userId}`](#university-admins) | Admin | ✨ Remove a University admin |
| 120 | Academics (admin) | `GET` | [`/api/admin/academics/universities/{id}/faculties`](#faculties) | Any admin | ✨ A university's faculties (every status) |
| 121 | Academics (admin) | `POST` | [`/api/admin/academics/universities/{id}/faculties`](#faculties) | Any admin | ✨ Add a faculty |
| 122 | Academics (admin) | `PUT` | [`/api/admin/academics/faculties/{id}`](#faculties) | Any admin | ✨ Edit a faculty |
| 123 | Academics (admin) | `PATCH` | [`/api/admin/academics/faculties/{id}/status`](#faculties) | Any admin | ✨ Active / Archived |
| 124 | Academics (admin) | `DELETE` | [`/api/admin/academics/faculties/{id}`](#faculties) | Any admin | ✨ Delete an unused faculty — **409** otherwise |
| 125 | Academics (admin) | `GET` | [`/api/admin/academics/faculties/{id}/years`](#years-of-study) | Any admin | ✨ A faculty's years |
| 126 | Academics (admin) | `POST` | [`/api/admin/academics/faculties/{id}/years`](#years-of-study) | Any admin | ✨ Add a year (`kind`, `hasDepartments`) |
| 127 | Academics (admin) | `PUT` | [`/api/admin/academics/years/{id}`](#years-of-study) | Any admin | ✨ Edit a year |
| 128 | Academics (admin) | `PATCH` | [`/api/admin/academics/years/{id}/status`](#years-of-study) | Any admin | ✨ Active / Archived |
| 129 | Academics (admin) | `DELETE` | [`/api/admin/academics/years/{id}`](#years-of-study) | Any admin | ✨ Delete an unused year — **409** otherwise |
| 130 | Academics (admin) | `GET` | [`/api/admin/academics/years/{id}/departments`](#departments) | Any admin | ✨ A year's departments |
| 131 | Academics (admin) | `POST` | [`/api/admin/academics/years/{id}/departments`](#departments) | Any admin | ✨ Add a department (only to a year that has them) |
| 132 | Academics (admin) | `PUT` | [`/api/admin/academics/departments/{id}`](#departments) | Any admin | ✨ Edit a department |
| 133 | Academics (admin) | `PATCH` | [`/api/admin/academics/departments/{id}/status`](#departments) | Any admin | ✨ Active / Archived |
| 134 | Academics (admin) | `DELETE` | [`/api/admin/academics/departments/{id}`](#departments) | Any admin | ✨ Delete an unused department — **409** otherwise |
| 135 | Academics (admin) | `GET` | [`/api/admin/academics/years/{id}/subjects?departmentId=`](#subjects) | Any admin | ✨ A year's subjects, every status, with `isVisibleToStudents` |
| 136 | Academics (admin) | `POST` | [`/api/admin/academics/years/{id}/subjects`](#subjects) | Any admin | ✨ Add a subject (Draft) |
| 137 | Academics (admin) | `PUT` | [`/api/admin/academics/subjects/{id}`](#subjects) | Any admin | ✨ Edit a subject |
| 138 | Academics (admin) | `PATCH` | [`/api/admin/academics/subjects/{id}/status`](#subjects) | Any admin | ✨ Draft / Published / Archived |
| 139 | Academics (admin) | `DELETE` | [`/api/admin/academics/subjects/{id}`](#subjects) | Any admin | ✨ Delete an unused subject — **409** otherwise |
| 140 | Academics (admin) | `GET` | [`/api/admin/academics/subjects/{id}/references`](#references) | Any admin | ✨ A subject's references |
| 141 | Academics (admin) | `POST` | [`/api/admin/academics/subjects/{id}/references`](#references) | Any admin | ✨ Add a reference (book / slides / section), Draft |
| 142 | Academics (admin) | `POST` | [`/api/admin/academics/subjects/{id}/references/{referenceId}`](#references) | Any admin | ✨ Link an existing reference to another subject |
| 143 | Academics (admin) | `DELETE` | [`/api/admin/academics/subjects/{id}/references/{referenceId}`](#references) | Any admin | ✨ Unlink a reference from a subject |
| 144 | Academics (admin) | `PUT` | [`/api/admin/academics/references/{id}`](#references) | Any admin | ✨ Edit a reference |
| 145 | Academics (admin) | `PATCH` | [`/api/admin/academics/references/{id}/status`](#references) | Any admin | ✨ Draft / Published / Archived |
| 146 | Academics (admin) | `DELETE` | [`/api/admin/academics/references/{id}`](#references) | Any admin | ✨ Delete an unused reference — **409** otherwise |
| 147 | Content | `GET` | [`/api/content/levels/admin?trackId=`](#admin-list-a-subjects-levels) | Any admin | ✨ Every level of a subject, archived and empty ones included |
| 148 | Content | `PATCH` | [`/api/content/levels/{id}/archive`](#archive--restore-a-level) | Any admin | ✨ Archive a level (or bring it back) |
| 149 | Content import | `POST` | [`/api/admin/imports`](#upload-and-queue-an-import) | Any admin | ✨ Upload a PDF, ZIP or folder (multipart) and queue it |
| 150 | Content import | `GET` | [`/api/admin/imports?status=`](#list-imports) | Any admin | ✨ Imports in scope, newest first |
| 151 | Content import | `GET` | [`/api/admin/imports/{id}`](#the-preview) | Any admin | ✨ The editable preview |
| 152 | Content import | `GET` | [`/api/admin/imports/{id}/questions?fileId=`](#found-questions) | Any admin | ✨ Questions found in the PDFs |
| 153 | Content import | `GET` | [`/api/admin/imports/{id}/files/{fileId}/pages/{page}`](#one-page-of-the-original) | Any admin | ✨ One page: text and word boxes |
| 154 | Content import | `GET` | [`/api/admin/imports/{id}/files/{fileId}/original`](#the-original-pdf) | Any admin | ✨ The original PDF |
| 155 | Content import | `PUT` | [`/api/admin/imports/{id}/files/{fileId}`](#fix-where-a-file-goes) | Any admin | ✨ Fix where a file goes; re-runs matching |
| 156 | Content import | `PUT` | [`/api/admin/imports/{id}/chapters/{chapterId}`](#edit-a-chapter) | Any admin | ✨ Rename a chapter, move its pages, point it at a level |
| 157 | Content import | `POST` | [`/api/admin/imports/{id}/chapters/{chapterId}/split`](#split-merge-reorder-or-drop-chapters) | Any admin | ✨ Split a chapter at a page |
| 158 | Content import | `POST` | [`/api/admin/imports/{id}/chapters/merge`](#split-merge-reorder-or-drop-chapters) | Any admin | ✨ Merge neighbouring chapters |
| 159 | Content import | `PUT` | [`/api/admin/imports/{id}/files/{fileId}/chapters/order`](#split-merge-reorder-or-drop-chapters) | Any admin | ✨ Reorder a file's chapters |
| 160 | Content import | `DELETE` | [`/api/admin/imports/{id}/chapters/{chapterId}`](#split-merge-reorder-or-drop-chapters) | Any admin | ✨ Drop a chapter |
| 161 | Content import | `PATCH` | [`/api/admin/imports/{id}/questions/{questionId}`](#edit-a-found-question) | Any admin | ✨ Edit a question, set its answer, or discard it |
| 162 | Content import | `POST` | [`/api/admin/imports/{id}/approve`](#approve-an-import) | Any admin | ✨ Approve: everything becomes Draft content |
| 163 | Content import | `POST` | [`/api/admin/imports/{id}/cancel`](#cancel-an-import) | Any admin | ✨ Cancel and delete the originals |
| 164 | Content import | `GET` | [`/api/content/lessons/{lessonId}/source`](#lesson-source-split-screen) | Any admin | ✨ A lesson's blocks with their source pages |
| 165 | Content | `GET` | [`/uploads/{**path}`](#protected-media) | Any signed-in | ✨ An uploaded image — **requires the token**; a lesson's image only for whoever may open that lesson |
| 166 | Gamification | `POST` | [`/api/games/sessions`](#start-a-game) | Any signed-in | ✨ Start a game (abandons any open one) |
| 167 | Gamification | `POST` | [`/api/games/sessions/{sessionId}/finish`](#finish-a-game) | Any signed-in (own) | ✨ Finish a game; pays Sparks within limits |
| 168 | Gamification | `GET` | [`/api/games/history?limit=`](#game-history) | Any signed-in | ✨ Recent games, newest first |
| 169 | Tutoring | `GET` | [`/api/tutoring/conversations?page=&pageSize=`](#your-past-dialogues) | Any signed-in | ✨ Past dialogues, newest first (paged) |
| 170 | Tutoring | `GET` | [`/api/tutoring/conversations/{conversationId}`](#your-past-dialogues) | Any signed-in (own) | ✨ One dialogue, turn by turn |
| 171 | Tutoring | `GET` | [`/api/tutoring/circuit-errors`](#circuit-error-catalogue) | Any signed-in | ✨ The circuit fault codes `circuit-hints` accepts |
| 172 | Tutoring | `GET` | [`/api/tutoring/admin/ai-spend?from=&to=`](#ai-spend-admin) | Admin | ✨ AI calls, tokens and estimated cost per day, provider, feature, model |
| 173 | Auth & Users | `GET` | [`/api/admin/users?accountType=&role=&search=&isActive=&page=&pageSize=`](#admin-list-accounts) | Admin | ✨ List accounts (learners by account type, role, name/email), paged |
| 174 | Auth & Users | `GET` | [`/api/admin/users/{userId}/account-type/history`](#admin-account-type-history) | Admin | ✨ Every change of an account's type, with who and why |
| 175 | Auth & Users | `GET` | [`/api/users/me/ai-keys/options`](#what-the-pro-mode-screen-may-offer) | Any signed-in | ✨ Pro mode: may this learner add keys, providers, tasks, default models |
| 176 | Auth & Users | `GET` | [`/api/users/me/ai-keys`](#list-your-keys) | Any signed-in (own) | ✨ The caller's own AI keys — `keyHint` only, never the key |
| 177 | Auth & Users | `POST` | [`/api/users/me/ai-keys`](#add-a-key) | Any signed-in (university students) | ✨ Add a Claude / OpenAI / Gemini key, tested first, mapped to tasks |
| 178 | Auth & Users | `PATCH` | [`/api/users/me/ai-keys/{id}`](#change-pause-or-rotate-a-key) | Any signed-in (own) | ✨ Change a key's tasks or model, pause it, or rotate it |
| 179 | Auth & Users | `DELETE` | [`/api/users/me/ai-keys/{id}`](#delete-a-key) | Any signed-in (own) | ✨ Delete a key; its tasks go back to the platform route |
| 180 | Auth & Users | `POST` | [`/api/users/me/ai-keys/{id}/test`](#test-a-saved-key) | Any signed-in (own) | ✨ Test a saved key now |
| 181 | Content | `GET` | [`/api/content/lessons/published`](#published-lessons-home-feed) | Any signed-in | Home feed: every visible lesson with the caller's `completed` / `inProgress` / `locked` |
| 182 | Content | `GET` | [`/api/content/progress`](#my-completed-lessons) | Any signed-in | The caller's completed lesson ids |
| 183 | Content | `GET` | [`/api/content/lessons/{lessonId}/progress`](#one-lessons-progress) | Any signed-in | One lesson's completion |
| 184 | Content | `POST` | [`/api/content/lessons/{lessonId}/progress`](#mark-a-lesson-complete) | Any signed-in | Mark a lesson complete; pays Sparks once (idempotent) |
| 185 | Content import | `POST` | [`/api/admin/imports/uploads`](#open-an-upload) | Any admin | ✨ Open a resumable upload of one large PDF or ZIP |
| 186 | Content import | `GET` | [`/api/admin/imports/uploads/{uploadId}`](#where-an-upload-stands) | Any admin (own uploads) | ✨ Where an upload stands (`receivedBytes`) |
| 187 | Content import | `PUT` | [`/api/admin/imports/uploads/{uploadId}?offset=`](#send-a-chunk) | Any admin (own uploads) | ✨ Send one chunk (`application/octet-stream`) |
| 188 | Content import | `POST` | [`/api/admin/imports/uploads/{uploadId}/complete`](#complete-it) | Any admin (own uploads) | ✨ Finish the upload: it becomes an import |
| 189 | Content import | `DELETE` | [`/api/admin/imports/uploads/{uploadId}`](#cancel-an-upload) | Any admin (own uploads) | ✨ Abandon an upload |
| 190 | Content import | `POST` | [`/api/admin/imports/{id}/retry-quizzes`](#retry-the-quizzes-of-an-approved-import) | Any admin | ✨ Create the quizzes an approval could not (idempotent) |
| 191 | Drive import | `GET` | [`/api/admin/drive-sources/setup`](#drive-setup) | Any admin | ✨ Is Drive import available; the address to share folders with |
| 192 | Drive import | `POST` | [`/api/admin/drive-sources`](#connect-a-folder) | Any admin | ✨ Connect a shared Drive folder (Google ID token proves ownership) |
| 193 | Drive import | `GET` | [`/api/admin/drive-sources`](#connected-folders) | Any admin | ✨ Connected folders in scope |
| 194 | Drive import | `GET` | [`/api/admin/drive-sources/{id}`](#connected-folders) | Any admin | ✨ One folder |
| 195 | Drive import | `PATCH` | [`/api/admin/drive-sources/{id}`](#change-a-folders-modes) | Any admin | ✨ Update mode, sync mode, daily notification (or take over a stopped folder) |
| 196 | Drive import | `POST` | [`/api/admin/drive-sources/{id}/check`](#check-for-changes) | Any admin | ✨ Structure check and change list, nothing downloaded |
| 197 | Drive import | `POST` | [`/api/admin/drive-sources/{id}/import`](#import-the-folder) | Any admin | ✨ Fetch new and changed files in the background and import them |
| 198 | Drive import | `DELETE` | [`/api/admin/drive-sources/{id}`](#disconnect-a-folder) | Any admin | ✨ Disconnect a folder; imported content stays |
| 199 | Tutoring | `POST` | [`/api/tutoring/circuit-attempts/{attemptId}/outcome`](#report-fixed-circuit-faults) | Any signed-in (own) | ✨ Report which faults of a circuit attempt were fixed |
| 200 | Tutoring | `GET` | [`/api/tutoring/admin/ai-spend/monthly?from=&to=`](#ai-spend-per-month-admin) | Admin | ✨ AI spend per month — the long-term history |
| 201 | Circuit lab | `GET` | [`/api/admin/circuit-lab/catalogue`](#the-catalogue) | Admin | ✨ The fault catalogue, active and retired, with usage |
| 202 | Circuit lab | `GET` | [`/api/admin/circuit-lab/catalogue/{code}`](#the-catalogue) | Admin | ✨ One catalogue entry |
| 203 | Circuit lab | `POST` | [`/api/admin/circuit-lab/catalogue`](#add-a-catalogue-entry) | Admin | ✨ Add a fault code |
| 204 | Circuit lab | `PUT` | [`/api/admin/circuit-lab/catalogue/{code}`](#edit-a-catalogue-entry) | Admin | ✨ Edit (or retire / re-activate) a fault code |
| 205 | Circuit lab | `DELETE` | [`/api/admin/circuit-lab/catalogue/{code}`](#delete-or-retire-a-catalogue-entry) | Admin | ✨ Delete a code — or retire it when attempts reference it |
| 206 | Circuit lab | `GET` | [`/api/admin/circuit-lab/unknown-codes?page=&pageSize=`](#unknown-codes) | Admin | ✨ Codes the simulator sent that the catalogue does not know |
| 207 | Circuit lab | `GET` | [`/api/admin/circuit-lab/attempts?learnerId=&code=&concept=&from=&to=&resolved=`](#recorded-attempts) | Admin | ✨ Recorded circuit attempts, filtered and paged |
| 208 | Circuit lab | `GET` | [`/api/admin/circuit-lab/analytics?from=&to=&top=`](#analytics) | Admin | ✨ What goes wrong in the lab over a date range |
| 209 | Content | `PATCH` | [`/api/content/levels/{levelId}/lessons/publish`](#publish-a-chapters-drafts) | Any admin | ✨ Publish every `Draft` lesson of a chapter (optionally of one reference) at once |
| 210 | Tutoring | `DELETE` | [`/api/tutoring/conversations/{conversationId}`](#delete-your-tutoring-history) | Any signed-in (own) | ✨ Delete one of your dialogues, with every turn |
| 211 | Tutoring | `DELETE` | [`/api/tutoring/history`](#delete-your-tutoring-history) | Any signed-in (own) | ✨ Delete all your dialogues and circuit attempts |

✨ = new in this release (rows 101–172: new on 2026-10-05; rows 173–208 added on 2026-10-06 — 181–184 existed before but were missing from this document; the others are new; rows 209–211 new on 2026-10-07).

</div>

---

## Auth & Users

Controllers: `AuthController` and `UsersController` (`ElectroWorld/Controllers/Users`), backed by `UsersBL.Services.AuthService` and `UsersBL.Services.UserService`. ✨ Also `AdminUsersController` (`api/admin/users`, Platform admin: [list accounts](#admin-list-accounts), [change an account type](#admin-change-a-learners-account-type), [its history](#admin-account-type-history)) and `UserAiKeysController` (`api/users/me/ai-keys`, [Pro mode](#pro-mode-your-own-ai-keys)); these two map failures by result code ([Status codes](#status-codes)).

- Success bodies use the envelope. Failures written by these controllers use the envelope **without a `data` key** and ✨ with a `code` (see [Response shapes](#response-shapes) and [Error codes](#error-codes)): `AuthController` writes `Validation` on its 400s and `Unauthorized` on the login / refresh 401s; `UsersController` writes `NotFound` on its 404 and `Validation` on its 400s.
- Not localized: `?language=` and `Accept-Language` are ignored.
- The controllers turn service `Result` failures into a fixed status per endpoint, so the same kind of failure can be 400 on one endpoint and 401 or 404 on another. Each endpoint lists its exact statuses.
- String lengths are limited only by the database (`FullName` 150, `Email` 255). An over-length value returns 500.

---

### Register guest

`POST /api/auth/guest`: called by the Child app (or the Parent app) on first launch, so a learner can start without an account.

- **Auth:** anonymous. Neither the class nor the action has `[Authorize]`.
- **Headers / language:** `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `RegisterGuestRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `fullName` | string | yes | Must not be empty or whitespace (framework 400). No length check in code; the database column is `nvarchar(150)`, so a longer value causes a 500. |
| `role` | string \| null | no | `"Parent"` (any letter case) creates a Parent. Anything else, including `null`, `"Admin"` or a typo, creates a **Child** (`AuthService.NormalizeRole`). |

```json
{ "fullName": "Youssef", "role": "Child" }
```

- **Success:** `200`

```json
{
  "success": true,
  "message": "تم إنشاء حساب Guest بنجاح",
  "data": {
    "userId": "8b1f3c2e-4d5a-4e6f-9a7b-1c2d3e4f5a6b",
    "fullName": "Youssef",
    "role": "Child",
    "authProvider": "Guest",
    "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
    "refreshToken": "o2V7cQ0m1p0bQy8m3kR0eYj3y0h5Xl8m5nq0m2mYg3v1w3o6h8V0yq3m1r2d5s8t4u7w9x0z1a2b3c4d5e6f7g==",
    "accessTokenExpiresAt": "2026-09-13T10:15:42.1234567Z",
    "accountTypeRequired": true
  }
}
```

| Field | Meaning |
|---|---|
| `userId` | The new user's GUID. **Store it**: guest conversion (`existingGuestUserId` on register or google) needs it. |
| `role` | `"Child"` or `"Parent"`. This endpoint never returns `"Admin"`. |
| `authProvider` | Always `"Guest"` here. Other endpoints return `"Email"` or `"Google"`. |
| `age` | Always absent for a new guest (`null` values are omitted). |
| `accountType` | ✨ `Child` or `UniversityStudent`; **absent** until the learner has chosen (always absent for a new guest, a parent or an admin). |
| `accountTypeRequired` | ✨ Always present. `true` for a learner account (role `Child`) with no type yet — show the chooser and call [`PUT /api/users/me/account-type`](#choose-account-type-first-login); `false` for parents and admins and once a type is chosen. The same two fields are in every `AuthResponse` (register, login, google, refresh). |
| `accessToken` | JWT to send as `Authorization: Bearer <token>`. It carries `sub` (the user id), the role claim, `authProvider` and `jti`. |
| `refreshToken` | Opaque base64 string (64 random bytes). The server stores only its hash. Valid for 30 days (hard-coded in `AuthService.IssueTokensAsync`). |
| `accessTokenExpiresAt` | UTC expiry of `accessToken`, set by `Jwt:AccessTokenExpirationMinutes` (default 15). |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `fullName` missing, empty or whitespace. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 500 | Database failure, for example `fullName` longer than 150 characters. | `حدث خطأ داخلي في الخادم` |

`RegisterGuestAsync` has no business-rule failure path, so no envelope 400 is possible.

- **Frontend notes:** This call is **not idempotent**: every call creates another guest user. Call it once and persist `userId`, `accessToken` and `refreshToken` securely. Mock: `docs/mocks/mock_auth_guest.json`.

---

### Register with email

`POST /api/auth/register`: called by the Parent app and the Child app sign-up screen, including a guest upgrading to a real account.

- **Auth:** anonymous.
- **Headers / language:** `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `RegisterEmailRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `email` | string | yes | Must parse with `System.Net.Mail.MailAddress`, **and** the parsed address must equal the input exactly. Leading or trailing spaces, or a display-name form, are rejected. Must not already exist. No trim or lower-casing on the server. DB column `nvarchar(255)`. |
| `password` | string | yes | Must not be empty or whitespace (framework 400). **No length or strength rule in code.** |
| `fullName` | string | yes | Must not be empty or whitespace. DB column `nvarchar(150)`. |
| `role` | string \| null | no | `"Parent"` (any case) creates a Parent; anything else creates a Child. **Ignored when converting a guest**: the guest keeps its role. |
| `age` | int \| null | no | `null`, or **6 to 100 inclusive** — ⚠️ changed: no account type is chosen at registration, so either type's range is accepted (`UsersSettings.AgeRange`: Child 6–15, University Student 16–100, configurable under `Users`). The range applies to every role, Parent included (`AuthService.IsValidAge`). The account type's own range is checked when it is [chosen](#choose-account-type-first-login). |
| `existingGuestUserId` | GUID \| null | no | When set, the server upgrades that Guest user in place (same `userId`, so progress is kept) instead of creating a new user. |

```json
{
  "email": "mona@example.com",
  "password": "S3cure-pass",
  "fullName": "Mona Adel",
  "role": "Child",
  "age": 11,
  "existingGuestUserId": "8b1f3c2e-4d5a-4e6f-9a7b-1c2d3e4f5a6b"
}
```

- **Success:** `200`. `data` is an `AuthResponse` (fields as in *Register guest*), with `authProvider: "Email"`.

```json
{
  "success": true,
  "message": "تم التسجيل بنجاح",
  "data": {
    "userId": "8b1f3c2e-4d5a-4e6f-9a7b-1c2d3e4f5a6b",
    "fullName": "Mona Adel",
    "role": "Child",
    "authProvider": "Email",
    "age": 11,
    "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
    "refreshToken": "Zm9vYmFyYmF6cXV4...==",
    "accessTokenExpiresAt": "2026-09-13T10:15:42.1234567Z",
    "accountTypeRequired": true
  }
}
```

When converting a guest, `userId` equals `existingGuestUserId`. The server overwrites the guest's `email`, password, `fullName` and `age` (a `null` age clears it) and sets `convertedFromGuestAt`.

- **Errors:** checked in this order (`AuthService.RegisterWithEmailAsync`).

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `email`, `password` or `fullName` missing or blank, or `existingGuestUserId` not a GUID, or `age` not an integer. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Email fails the format check. | `صيغة الإيميل غير صحيحة` ("Email format is invalid") |
| 400 | `age` outside 6 to 100. | `السن لازم يكون بين 6 و 100 سنة` ("Age must be between 6 and 100") |
| 400 | Email already registered. This is checked **before** the guest conversion. | `البريد الإلكتروني مستخدم بالفعل` ("Email already in use") |
| 400 | `existingGuestUserId` does not exist, or that user is no longer a Guest (already converted). | `حساب الـ Guest غير موجود أو اتحول قبل كده` ("Guest account not found or already converted") |
| 500 | Database failure: over-length strings, or two concurrent registrations with the same email hitting the unique index `UQ_Users_Email`. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Not idempotent. A retry after a lost response returns `البريد الإلكتروني مستخدم بالفعل`. Recover by calling login.
  - Trim the email on the client before sending, because the server rejects surrounding whitespace.
  - Do not collect an age outside 6 to 100; the API validates against that range at registration. Choosing the account type later checks the narrower range of that type (6–15 or 16+).
  - After a guest conversion, replace the stored tokens with the new ones. The old guest refresh token is **not** revoked by the server, so call `POST /api/auth/logout` with it to revoke it.
  - Mock: `docs/mocks/mock_auth_register.json`.

---

### Login with email

`POST /api/auth/login`: called by the Parent app and the Child app login screen.

- **Auth:** anonymous.
- **Headers / language:** `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `LoginEmailRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `email` | string | yes | Same format check as register. |
| `password` | string | yes | Must not be blank. |

```json
{ "email": "mona@example.com", "password": "S3cure-pass" }
```

- **Success:** `200`, `data` = `AuthResponse`.

```json
{
  "success": true,
  "message": "تم تسجيل الدخول بنجاح",
  "data": {
    "userId": "8b1f3c2e-4d5a-4e6f-9a7b-1c2d3e4f5a6b",
    "fullName": "Mona Adel",
    "role": "Child",
    "authProvider": "Email",
    "age": 11,
    "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
    "refreshToken": "Zm9vYmFyYmF6cXV4...==",
    "accessTokenExpiresAt": "2026-09-13T10:15:42.1234567Z",
    "accountType": "Child",
    "accountTypeRequired": false
  }
}
```

- **Errors:** the controller maps **every** service failure to **401**, ✨ `code: "Unauthorized"`.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `email` or `password` blank. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | Email fails the format check. | `صيغة الإيميل غير صحيحة` |
| 401 | Unknown email, wrong password, or an account with no password (Google or Guest). | `بيانات الدخول غير صحيحة` ("Invalid login credentials") |
| 401 | Account has `IsActive = false`. | `الحساب غير مفعّل` ("Account is not active") |

- **Frontend notes:**
  - A 401 from this endpoint is a login failure, not an expired session. Do not start the refresh-token flow on it; show `message`.
  - Every successful login issues a **new** refresh token; earlier ones stay valid until they expire or are logged out.
  - No lockout or rate limiting exists in code.
  - Mocks: `docs/mocks/mock_auth_login.json`, `docs/mocks/mock_auth_login_invalid.json`.

---

### Google sign-in / sign-up

`POST /api/auth/google`: called by the Parent app and the Child app after the native Google Sign-In returns an ID token.

- **Auth:** anonymous.
- **Headers / language:** `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `GoogleAuthRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `idToken` | string | yes | Google ID token. It is validated with `GoogleJsonWebSignature.ValidateAsync`, and its audience must be the configured `Google:ClientId`. |
| `role` | string \| null | no | Used **only** when a brand-new user is created. `"Parent"` (any case) creates a Parent; anything else creates a Child. |
| `existingGuestUserId` | GUID \| null | no | Used only when no user is linked to this Google account yet. The Guest is converted in place. |

```json
{
  "idToken": "eyJhbGciOiJSUzI1NiIsImtpZCI6Ij...",
  "role": "Parent",
  "existingGuestUserId": null
}
```

- **Success:** `200`, `data` = `AuthResponse` with `authProvider: "Google"`. The service handles three cases, in this order (`AuthService.LoginOrRegisterWithGoogleAsync`):
  1. **A user is already linked to this Google account.** This is a normal login. `role` and `existingGuestUserId` are **ignored**, and a guest's progress is **not** merged.
  2. **`existingGuestUserId` is set.** That Guest becomes a Google user with the same `userId`. The server stores the Google `email`. `fullName` stays the guest's name unless it was blank, and `age` is unchanged.
  3. **Otherwise** a new user is created. `fullName` is the Google name, or the email when Google sends no name. `age` is `null`.

```json
{
  "success": true,
  "message": "تم الدخول عن طريق Google بنجاح",
  "data": {
    "userId": "c7a1d2e3-5f60-4b71-8c92-a3b4c5d6e7f8",
    "fullName": "Ahmed Ali",
    "role": "Parent",
    "authProvider": "Google",
    "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
    "refreshToken": "YmF6cXV4Zm9vYmFy...==",
    "accessTokenExpiresAt": "2026-09-13T10:15:42.1234567Z",
    "accountTypeRequired": false
  }
}
```

- **Errors:** the controller maps every service failure to **400**, ✨ `code: "Validation"`.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `idToken` blank, or `existingGuestUserId` not a GUID. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Google rejected the token (`InvalidJwtException`): bad signature, wrong audience, or expired. | `Google Token غير صالح` ("Invalid Google token") |
| 400 | An already-linked account has `IsActive = false`. | `الحساب غير مفعّل` |
| 400 | `existingGuestUserId` not found, or that user is not a Guest. | `حساب الـ Guest غير موجود أو اتحول قبل كده` |
| 500 | The Google email already belongs to another user, for example an Email-registered account. There is no uniqueness check in this path, so the unique index `UQ_Users_Email` fails. Also any validator error other than `InvalidJwtException`, such as a network failure while fetching Google certificates. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - The Google flow never collects an age. If `data.age` is absent (null) and the product needs one (the Child app), show the age screen next and call `PATCH /api/auth/age`.
  - The email-collision 500 is not recoverable by retrying. Tell the user to log in with email and password instead.
  - After a guest conversion, revoke the old guest refresh token with `POST /api/auth/logout`, as in register.
  - No mock file exists for this endpoint.

---

### Refresh tokens

`POST /api/auth/refresh`: called by every client's HTTP layer when the access token has expired or is about to expire.

- **Auth:** anonymous. The expired access token is not needed.
- **Headers / language:** `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `RefreshTokenRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `refreshToken` | string | yes | A refresh token from an earlier `AuthResponse`. It must exist, must not be revoked, and must not be expired. |

```json
{ "refreshToken": "Zm9vYmFyYmF6cXV4...==" }
```

- **Success:** `200`, `data` = `AuthResponse` with a **new** `accessToken` **and a new `refreshToken`**. `role`, `fullName` and `age` reflect the current database values.

```json
{
  "success": true,
  "message": "تم تجديد التوكن بنجاح",
  "data": {
    "userId": "8b1f3c2e-4d5a-4e6f-9a7b-1c2d3e4f5a6b",
    "fullName": "Mona Adel",
    "role": "Child",
    "authProvider": "Email",
    "age": 11,
    "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.rotated...",
    "refreshToken": "bmV3bHlSb3RhdGVk...==",
    "accessTokenExpiresAt": "2026-09-13T10:30:42.1234567Z",
    "accountType": "Child",
    "accountTypeRequired": false
  }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or `refreshToken` blank. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | The token is unknown, already revoked (including by an earlier refresh, because of rotation), or expired. ✨ `code: "Unauthorized"`. | `Refresh Token غير صالح أو منتهي` ("Refresh token invalid or expired") |
| 401 | The token's user no longer exists or has `IsActive = false`. | `المستخدم غير موجود أو غير مفعّل` ("User not found or not active") |

- **Frontend notes:**
  - **Rotation.** Every successful call revokes the token you sent. Always replace both stored tokens atomically.
  - **Serialize refreshes.** Use a single in-flight refresh shared by all failing requests. Once one refresh has saved, a second call with the same old token gets 401. The code has no concurrency guard, so two truly simultaneous calls are not reliably rejected either.
  - A 401 from this endpoint means the session is over: clear the tokens and go to login. For a Guest, that means the guest's progress is unreachable unless you still have a valid token.
  - Mock: `docs/mocks/mock_auth_refresh.json`.

---

### Logout

`POST /api/auth/logout`: called by any signed-in user (Child app, Parent app, Admin dashboard).

- **Auth:** Bearer token (any role). The action has `[Authorize]`.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `RefreshTokenRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `refreshToken` | string | yes | The refresh token to revoke. The server does **not** check that it belongs to the caller. |

```json
{ "refreshToken": "Zm9vYmFyYmF6cXV4...==" }
```

- **Success:** `200`. The non-generic envelope has no `data` key.

```json
{ "success": true, "message": "تم تسجيل الخروج بنجاح" }
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or `refreshToken` blank. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | No stored refresh token matches. | `{"success":false,"message":"Token غير موجود","code":"Validation"}` ("Token not found"), with no `data` key |
| 401 | Access token missing, invalid or expired. | `غير مصرح لك بالوصول` |

- **Frontend notes:**
  - Only the refresh token is revoked. The access token is a stateless JWT and stays valid until `accessTokenExpiresAt`, so delete it locally.
  - Logging out a token that is already revoked returns 200 again, which makes retries safe. An unknown token returns 400; treat that as already logged out.
  - If the access token has expired, the call returns 401 before reaching the service. Either refresh first, or just clear local state.
  - Mock: `docs/mocks/mock_auth_logout.json`.

---

### Forgot password (request OTP)

`POST /api/auth/forgot-password`: called by the Parent app and the Child app "forgot password" screen.

- **Auth:** anonymous.
- **Headers / language:** `Content-Type: application/json`. Not localized. The email content is Arabic.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `ForgotPasswordRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `email` | string | yes | Must not be blank. No format check in this endpoint. |

```json
{ "email": "mona@example.com" }
```

- **Success:** always `200`, whether or not the email is registered (`AuthService.ForgotPasswordAsync`).

```json
{ "success": true, "message": "لو الإيميل مسجل، هيوصلك كود إعادة التعيين" }
```

The message means "If the email is registered, you will receive a reset code". Only users with `authProvider = "Email"` get a code. Google and Guest users get the same 200, but no email is sent. For an Email user, the server:

1. Deletes that user's previous unverified, unexpired codes, so only the newest code works.
2. Creates a 6-digit code valid for **15 minutes**.
3. Emails the code (subject `كود إعادة تعيين كلمة المرور - ElectroWorld`, "Password reset code - ElectroWorld").

If SMTP fails, the request still returns 200 and no email arrives.

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or `email` blank. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 500 | Database failure while saving the code. SMTP failures are swallowed. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Always move to the OTP screen after 200.
  - A "resend code" button can call this again; it invalidates the previous code.
  - There is no server-side rate limit, so throttle the resend button on the client (for example a 60-second cooldown).
  - Mock: `docs/mocks/mock_auth_forgot_password.json`.

---

### Verify reset OTP

`POST /api/auth/verify-reset-otp`: called by the Parent app and the Child app OTP screen.

- **Auth:** anonymous.
- **Headers / language:** `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `VerifyResetOtpRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `email` | string | yes | The same email that was sent to forgot-password. |
| `otp` | string | yes | The 6-digit code, compared by exact hash. Strip spaces on the client. |

```json
{ "email": "mona@example.com", "otp": "482913" }
```

- **Success:** `200`

```json
{
  "success": true,
  "message": "الكود صحيح",
  "data": {
    "resetToken": "k3J9x2Q7m1Z8p4R6t0Y5w2E8u1I3o7P9a4S6d8F0g2H5j7K9l1Z3x5C7v9B1n3M5q7W9e1R3t5Y7u9I1o3P5a7S9d==",
    "resetTokenExpiresAt": "2026-09-13T10:10:42.1234567Z"
  }
}
```

| Field | Meaning |
|---|---|
| `resetToken` | Single-use token for `POST /api/auth/reset-password`. The server stores only its hash. |
| `resetTokenExpiresAt` | UTC, **10 minutes** after verification. |

- **Errors:** all are 400, checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or a field blank. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | No user with this email. | `بيانات غير صحيحة` ("Incorrect data") |
| 400 | No usable code: never requested, older than 15 minutes, already verified once, or **5 wrong attempts reached**. | `الكود منتهي أو غير صالح، اطلب كود جديد` ("Code expired or invalid, request a new one") |
| 400 | Wrong code. Each wrong attempt increments the counter. | `الكود غير صحيح` ("Incorrect code") |

- **Frontend notes:**
  - On `الكود غير صحيح` let the user try again. After the 5th wrong attempt every further try returns `الكود منتهي أو غير صالح، اطلب كود جديد`; then offer "send a new code" (forgot-password).
  - A code verifies **once**. If the response is lost, verifying again fails, so start over with forgot-password.
  - Keep `resetToken` in memory only, and move to the new-password screen immediately (10-minute window).
  - Mocks: `docs/mocks/mock_auth_verify_otp.json`, `docs/mocks/mock_auth_verify_otp_invalid.json`.

---

### Reset password

`POST /api/auth/reset-password`: called by the Parent app and the Child app new-password screen.

- **Auth:** anonymous.
- **Headers / language:** `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `ResetPasswordRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `email` | string | yes | The same email used to verify the code. |
| `resetToken` | string | yes | From verify-reset-otp. Must belong to this user and be unexpired and unused. |
| `newPassword` | string | yes | Must not be blank. **No length or strength rule in code.** |

```json
{
  "email": "mona@example.com",
  "resetToken": "k3J9x2Q7m1Z8p4R6t0Y5w2E8u1I3o7P9...==",
  "newPassword": "N3w-secure-pass"
}
```

- **Success:** `200`. No `data` key and **no tokens**.

```json
{ "success": true, "message": "تم تغيير كلمة المرور بنجاح" }
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or a field blank. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | No user with this email. | `{"success":false,"message":"بيانات غير صحيحة","code":"Validation"}` |
| 400 | Reset token wrong, belongs to another email, expired (older than 10 minutes), or already used. | `{"success":false,"message":"جلسة إعادة التعيين منتهية أو غير صالحة، ابدأ من كود جديد","code":"Validation"}` ("Reset session expired or invalid, start again from a new code") |

- **Frontend notes:**
  - The reset token is single-use. A retry after a lost 200 returns the session-expired error, but the password **was** changed. On that error after a timeout, offer login before "start over".
  - After success, send the user to login; this endpoint does not sign them in.
  - Existing refresh tokens on other devices are **not** revoked by the server.
  - Apply client-side password rules, because the server has none.
  - No mock file exists.

---

### Set age

`PATCH /api/auth/age`: called by the Child app right after Google sign-in (which never collects an age). Any signed-in user can call it.

- **Auth:** Bearer token (any role). The action has `[Authorize]`.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized. The user id comes from the token's `sub` claim, never from the body.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `SetAgeRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `age` | int | yes | ⚠️ **The range of the account's type**: 6–15 for a `Child` account, 16–100 for a `UniversityStudent` account, 6–100 while no type is chosen (and for parents and admins, who have none). A missing `age` binds as `0` and fails the range check; `null` is a framework 400. |

```json
{ "age": 12 }
```

- **Success:** `200`, `data` = `UserProfileResponse` (fields described under *Get my profile*).

```json
{
  "success": true,
  "message": "تم تحديث السن بنجاح",
  "data": {
    "id": "c7a1d2e3-5f60-4b71-8c92-a3b4c5d6e7f8",
    "email": "ahmed@example.com",
    "fullName": "Ahmed Ali",
    "role": "Child",
    "authProvider": "Google",
    "age": 12,
    "isActive": true,
    "createdAt": "2026-08-01T10:00:00",
    "accountType": "Child",
    "accountTypeRequired": false
  }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `age` is `null` or not an integer. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | `age` outside the account type's range, including a missing `age` (bound as `0`). | `سن حساب الطفل لازم يكون بين 6 و 15 سنة` / `سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر` / `السن لازم يكون بين 6 و 100 سنة` (no type) |
| 400 | The token's user no longer exists. | `المستخدم غير موجود` ("User not found") |
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |

- **Frontend notes:**
  - This is idempotent: setting the same age twice gives the same result.
  - The current access token's claims do not include age, so no refresh is needed afterwards.
  - Use the `data` object to update the cached profile.
  - No mock file exists.

---

### Get my profile

`GET /api/users/me`: called by any signed-in user (Child app, Parent app, Admin dashboard).

- **Auth:** Bearer token (any role). The class has `[Authorize]`.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:** none.
- **Request body:** none.
- **Success:** `200`

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "id": "8b1f3c2e-4d5a-4e6f-9a7b-1c2d3e4f5a6b",
    "email": "mona@example.com",
    "fullName": "Mona Adel",
    "role": "Child",
    "authProvider": "Email",
    "age": 11,
    "isActive": true,
    "convertedFromGuestAt": "2026-09-12T18:03:11.523",
    "createdAt": "2026-09-10T09:41:27.117",
    "accountType": "Child",
    "accountTypeRequired": false
  }
}
```

| Field | Meaning |
|---|---|
| `id` | User GUID. It matches `userId` in `AuthResponse`. |
| `accountType` | ✨ `Child` or `UniversityStudent`. **Absent** until the learner has chosen, and always absent for parents and admins. |
| `accountTypeRequired` | ✨ Always present. `true` = a learner account that has not chosen its type yet: show the chooser and call [`PUT /api/users/me/account-type`](#choose-account-type-first-login). |
| `email` | `null` for a Guest. |
| `role` | `"Child"`, `"Parent"`, `"Admin"` or ✨ `"UniversityAdmin"`. No endpoint creates an `Admin`; a `UniversityAdmin` is made by the Platform admin. |
| `authProvider` | `"Email"`, `"Google"` or `"Guest"`. |
| `age` | `null` until it is set. |
| `isActive` | Account flag. No endpoint changes it. |
| `convertedFromGuestAt` | UTC time of the guest-to-Email or guest-to-Google upgrade, or `null`. Read from the database, so it has no `Z` suffix. |
| `createdAt` | UTC, read from the database, so it has no `Z` suffix. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 404 | The token is valid but its user no longer exists. | `{"success":false,"message":"المستخدم غير موجود","code":"NotFound"}` |

- **Frontend notes:**
  - Safe to cache and re-fetch at app start.
  - Use `authProvider === "Guest"` to show a "create an account to save your progress" prompt.
  - This endpoint does not check `isActive`.
  - Mock: `docs/mocks/mock_users_me.json`.

---

### Update my profile

`PUT /api/users/me`: called by any signed-in user from the profile/settings screen.

- **Auth:** Bearer token (any role). The class has `[Authorize]`.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `UpdateProfileRequest`. This is a full replacement of both fields.

| Field | Type | Required | Rules |
|---|---|---|---|
| `fullName` | string | yes | Must not be blank. DB column `nvarchar(150)`, so a longer value causes a 500. |
| `age` | int \| null | no, but see note | `null`, or within the account type's range (6–15 Child, 16–100 University Student, 6–100 before a type is chosen). **A missing or `null` age clears the stored age** (`UserService.UpdateProfileAsync` assigns it unconditionally). |

Email, role and password cannot be changed here.

```json
{ "fullName": "Mona A. Adel", "age": 12 }
```

- **Success:** `200`, `data` = `UserProfileResponse`.

```json
{
  "success": true,
  "message": "تم تحديث البيانات بنجاح",
  "data": {
    "id": "8b1f3c2e-4d5a-4e6f-9a7b-1c2d3e4f5a6b",
    "email": "mona@example.com",
    "fullName": "Mona A. Adel",
    "role": "Child",
    "authProvider": "Email",
    "age": 12,
    "isActive": true,
    "createdAt": "2026-09-10T09:41:27.117",
    "accountType": "Child",
    "accountTypeRequired": false
  }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, `fullName` blank, or `age` not an integer. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | The token's user no longer exists. This returns **400** (`code: "Validation"`), not 404 as in GET. | `المستخدم غير موجود` |
| 400 | `age` outside the account type's range. | `سن حساب الطفل لازم يكون بين 6 و 15 سنة` / `سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر` / `السن لازم يكون بين 6 و 100 سنة` |
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 500 | Database failure, for example `fullName` longer than 150 characters. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Always send the current `age` back, even when only the name changes; otherwise the age is erased.
  - Idempotent (a PUT with the same body gives the same result).
  - The age range follows the account type (`UsersSettings`); parents and admins have no type, so they get the widest range (6–100).
  - No mock file exists.

---

### Choose account type (first login)

✨ **New on 2026-10-05.**

`PUT /api/users/me/account-type`: called by the learner app on the first screen after sign-in, whenever `accountTypeRequired` is `true` (in the `AuthResponse` or in `GET /api/users/me`).

**Why it exists.** A child and a university student use two different products with different safety rules: the gamified kids ladder, or the university journey ([University academics](#university-academics-student)). The account type says which, and it is chosen **once**: every later login enters as the same type, and **the app cannot change it**. Only a Platform admin can, on Support's request ([below](#admin-change-a-learners-account-type)).

- **Auth:** Bearer token (any role). The class has `[Authorize]`. Only learner accounts (role `Child`) have a type: a parent or admin gets 400.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `ChooseAccountTypeRequest` (`UsersBL/DTOs/UserDtos.cs`).

| Field | Type | Required | Rules |
|---|---|---|---|
| `accountType` | string | yes | `Child` or `UniversityStudent`, **any letter case**, trimmed. Missing or blank is a framework 400. |

```json
{ "accountType": "UniversityStudent" }
```

- **Success:** `200`, `data` = `UserProfileResponse` (fields as in [Get my profile](#get-my-profile)), now with `accountType` set and `accountTypeRequired: false`.

```json
{
  "success": true,
  "message": "تم حفظ نوع الحساب",
  "data": {
    "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "email": "sara@example.com",
    "fullName": "Sara Ali",
    "role": "Child",
    "authProvider": "Email",
    "age": 19,
    "isActive": true,
    "createdAt": "2026-08-01T10:00:00",
    "accountType": "UniversityStudent",
    "accountTypeRequired": false
  }
}
```

- **Errors:** checked in this order (`LearnerAccountService.ChooseAsync`). ✨ The controller writes `code` from the result: `Conflict` on the 409, `NotFound` on the 404, `Validation` on every 400.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `accountType` missing or blank. | `بيانات الطلب غير صحيحة في الحقول: accountType` |
| 400 | Not `Child` or `UniversityStudent`. | `نوع الحساب غير صالح (Child \| UniversityStudent)` |
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 404 | The token's user no longer exists. | `المستخدم غير موجود` |
| 400 | The account is a parent or an admin. | `نوع الحساب بيتحدد لحسابات المتعلمين بس` ("The account type is only set for learner accounts") |
| 409 | A **different** type was already chosen. | `نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق. تواصل مع الدعم لو محتاج تغييره.` ("The account type was already set and can't be changed from the app. Contact support if you need to change it.") — or, when two first-login requests raced, `نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق.` |
| 400 | The stored age does not fit the requested type (only when an age is known). | `سن حساب الطفل لازم يكون بين 6 و 15 سنة` / `سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر` |

- **Frontend notes:**
  - **Idempotent.** Sending the type the account already has returns `200` with the profile; only a *different* type is refused.
  - Make the choice deliberate (a confirmation step): the learner cannot undo it. On 409, show the message and a way to contact support.
  - Age limits are configurable (`Users:ChildMinAge`, `ChildMaxAge`, `UniversityMinAge`, `MaxAge`; defaults 6, 15, 16, 100). Read the error message rather than hard-coding them.
  - The landing-page chooser `PUT /api/content/learner-type` also sets the account type when none is set yet ([Learner type & tracks](#learner-type--tracks)).
  - The access token does not carry the account type, so no refresh is needed afterwards.

---

### Admin: list accounts

✨ **New on 2026-10-06.**

`GET /api/admin/users?accountType=&role=&search=&isActive=&page=&pageSize=`: called by the Admin dashboard to find an account — for example the learners who still have to choose a type, or every university student. Spans every account on the platform, not one university.

- **Auth:** roles: `Admin` (Platform admin). Class-level `[Authorize(Roles = AppRoles.Admin)]` on `AdminUsersController`; a University admin, a parent or a learner gets 403.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Query parameters** (`AdminUserQuery`, `UsersBL/DTOs/AdminUserDtos.cs`) — every filter is optional, and they combine (AND):

| Name | Type | Required | Rules |
|---|---|---|---|
| `accountType` | string | no | `Child`, `UniversityStudent`, or `none` (no type: learners who have not chosen yet, **and** every parent and admin). Any letter case. Anything else is a 400. |
| `role` | string | no | `Parent`, `Child` (a learner of **either** type), `Admin`, `UniversityAdmin`. Any letter case. Anything else is a 400. `role=Child&accountType=none` = "learners who still have to choose". |
| `search` | string | no | Part of the full name or the email, case-insensitive, at most 100 characters (trimmed). `%` and `_` are matched literally. |
| `isActive` | bool | no | `true` or `false`. |
| `page` | int | no | From 1 (default 1); below 1 is read as 1. |
| `pageSize` | int | no | 1–100, default 20; out of range is clamped. |

- **Request body:** none.
- **Success:** `200`, `data` = `AdminUserPage`, **newest account first** (`createdAt`, then id):

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "items": [
      {
        "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
        "email": "sara@example.com",
        "fullName": "Sara Ali",
        "role": "Child",
        "accountType": "UniversityStudent",
        "accountTypeChosenAt": "2026-10-01T09:00:00",
        "age": 19,
        "isActive": true,
        "createdAt": "2026-09-28T10:00:00"
      }
    ],
    "page": 1,
    "pageSize": 20,
    "totalCount": 1
  }
}
```

| Field | Meaning |
|---|---|
| `items[].email` | Absent for a Guest. |
| `items[].role` | `Child`, `Parent`, `Admin` or `UniversityAdmin`. |
| `items[].accountType` | `Child` or `UniversityStudent`; **absent** when the account has none. |
| `items[].accountTypeChosenAt` | When the type was last set, by the learner or an admin (UTC). Absent when there is no type. |
| `items[].age` | Absent until set. |
| `page` / `pageSize` | The values actually applied. |
| `totalCount` | Matching accounts across all pages. Page count = `ceil(totalCount / pageSize)`. |

No password hash, provider id or token is ever returned.

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | `isActive`, `page` or `pageSize` not convertible. | `بيانات الطلب غير صحيحة في الحقول: Page` |
| 400 | Unknown `accountType`. | `{"success":false,"message":"نوع الحساب غير صالح (Child \| UniversityStudent \| none)","code":"Validation"}` |
| 400 | Unknown `role`. | `الدور غير صالح (Parent \| Child \| Admin \| UniversityAdmin)` |
| 400 | `search` longer than 100 characters. | `كلمة البحث لازم متزيدش عن 100 حرف` |
| 401 / 403 | No valid token / not the Platform admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:** an unknown filter value is a 400, never an empty page — show the message. Pair a row with [the history](#admin-account-type-history) and [the override](#admin-change-a-learners-account-type).

---

### Admin: change a learner's account type

✨ **New on 2026-10-05.**

`PUT /api/admin/users/{userId}/account-type`: called by the Admin dashboard when Support asks for an account type to be changed. The only way a type changes after the learner's first choice.

- **Auth:** roles: `Admin` (Platform admin). The class has `[Authorize(Roles = AppRoles.Admin)]`; a University admin gets 403.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `userId` | GUID (route, `{userId:guid}`) | yes | The learner. A value that is not a GUID matches no route (404, empty body). |

- **Request body:** `application/json`, type `AdminSetAccountTypeRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `accountType` | string | yes | `Child` or `UniversityStudent`, any letter case. |
| `reason` | string | yes | Why, **at most 500 characters** (trimmed). ✨ Stored with the change in the account's history (`Users.AccountTypeChanges`, read it with [`GET …/account-type/history`](#admin-account-type-history)) together with who changed what from what; also written to the log (clipped to 200 characters). Missing or blank is a framework 400. |

```json
{ "accountType": "UniversityStudent", "reason": "طلب الدعم رقم 1182: الطالبة سجلت كطفل بالغلط" }
```

- **Success:** `200`, `data` = `UserProfileResponse` of the learner.

```json
{
  "success": true,
  "message": "تم تغيير نوع الحساب",
  "data": {
    "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "email": "sara@example.com",
    "fullName": "Sara Ali",
    "role": "Child",
    "authProvider": "Email",
    "age": 19,
    "isActive": true,
    "createdAt": "2026-08-01T10:00:00",
    "accountType": "UniversityStudent",
    "accountTypeRequired": false
  }
}
```

- **Errors:** checked in this order (`UserService.AdminSetAccountTypeAsync`).

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `accountType` / `reason` missing or blank. | `بيانات الطلب غير صحيحة في الحقول: reason` |
| 400 | Not `Child` or `UniversityStudent`. | `نوع الحساب غير صالح (Child \| UniversityStudent)` |
| 400 | `reason` blank (a backstop behind the framework check). | `سبب التغيير مطلوب` |
| 400 | ✨ `reason` longer than 500 characters. | `سبب التغيير لازم ميزيدش عن 500 حرف` |
| 401 / 403 | No valid token / not the Platform admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 404 | No such user. | `المستخدم غير موجود` |
| 400 | The account is not a learner (parent or admin). | `نوع الحساب بيتحدد لحسابات المتعلمين بس` |
| 400 | The learner's known age does not fit the new type. | `سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر` |
| 409 | ✨ Another request changed the type at the same moment; nothing was written. Reload and retry. | `نوع الحساب اتغيّر في نفس اللحظة من طلب تاني. حدّث البيانات وحاول تاني.` |

- **Frontend notes:**
  - ✨ **Enrolments.** The learner's current track of the **old** type stops being current, so the app shows the track chooser (`trackSelectionRequired: true` on `GET /api/content/learner-type` and `GET /api/academics/me`). **Nothing is deleted**: every enrolment, completion and lesson progress stays, and choosing an old track again (after a switch back) resumes it.
  - ✨ **Same type = no change.** Sending the type the account already has returns `200` with the profile and adds **no** history row (the history records changes only). The enrolment step still runs; re-sending the override is how Support repairs a learner whose enrolment step failed.
  - The type, its history row (with `reason` and the admin's id) and the change are written in one transaction; the row is visible at once in [the history](#admin-account-type-history).
  - No mock file exists.

---

### Admin: account-type history

✨ **New on 2026-10-06.**

`GET /api/admin/users/{userId}/account-type/history`: called by the Admin dashboard's account screen, to show Support how a learner's type got where it is.

- **Auth:** roles: `Admin` (Platform admin). Class-level `[Authorize(Roles = AppRoles.Admin)]` on `AdminUsersController`; a University admin, a parent or a learner gets 403.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `userId` | GUID (route, `{userId:guid}`) | yes | The account. A value that is not a GUID matches no route (404, empty body). |

- **Request body:** none.
- **Success:** `200`, `data` = a list of `AccountTypeChangeResponse` (`UsersBL/DTOs/AdminUserDtos.cs`), **newest first**:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    {
      "id": 42,
      "previousType": "Child",
      "newType": "UniversityStudent",
      "source": "AdminOverride",
      "reason": "الطالبة في أولى هندسة، اتأكدنا من ولي الأمر",
      "changedByUserId": "9b2d7c1e-4f3a-4c55-9d0e-1a2b3c4d5e6f",
      "changedByName": "Support Admin",
      "changedAt": "2026-10-05T11:20:00"
    },
    {
      "id": 17,
      "newType": "Child",
      "source": "SelfChoice",
      "changedByUserId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "changedByName": "Sara Ali",
      "changedAt": "2026-09-28T10:02:00"
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `previousType` | The type before the change. **Absent** for the learner's first choice — and for an override recorded before migration 013, whose previous type was never stored. |
| `newType` | `Child` or `UniversityStudent`. |
| `source` | `SelfChoice` (the learner's own first choice, from no type) or `AdminOverride` (a Platform admin, with a reason). |
| `reason` | The admin's reason. Absent for a self choice. For an override made before migration 013 it says the reason was not recorded. |
| `changedByUserId` / `changedByName` | The learner (self choice) or the admin (override). `changedByName` is absent when that account no longer exists — the record stays. |
| `changedAt` | UTC, read from the database (no `Z` suffix). |

Accounts that had a type before migration 013 start with one row dated when it was set. An account that never had a type has an **empty list**.

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 / 403 | No valid token / not the Platform admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 404 | No such account. | `{"success":false,"message":"المستخدم غير موجود","code":"NotFound"}` |

- **Frontend notes:** read-only; safe to re-fetch after every [override](#admin-change-a-learners-account-type).

---

### Pro mode: your own AI keys

✨ **New on 2026-10-06.** Controller: `UserAiKeysController` (`ElectroWorld/Controllers/Users/UserAiKeysController.cs`, route `api/users/me/ai-keys`), backed by `UsersBL/Services/UserAiKeyService.cs` and the AI integration's key check (`AIIntegration/Routing/AiKeyVerifier.cs`). DTOs: `UsersBL/DTOs/UserAiKeyDtos.cs`.

**What it is.** A university student may add their own **Claude**, **OpenAI** or **Gemini** API key and map it to tasks: `hints` (hints for wrong answers and the Hint button), `essay_grading` (AI grading of essays) and `tutor` (the tutor, the guided dialogue, circuit hints, project help and the game choice). Those tasks then try the learner's key first — **at the learner's own expense** — and fall back to the platform's free route when it fails. Without a key nothing changes.

**The key is never returned.** It is checked with one tiny call **before** it is saved, stored encrypted, and every response shows only `keyHint` (`…` + its last 4 characters). No endpoint ever sends it back, not even to its owner.

Common to every endpoint below:

- **Auth:** Bearer token (any role). The class has `[Authorize]`. Every endpoint acts on the **caller's own** keys only: another user's key id is a 404 `المفتاح غير موجود`, exactly like one that does not exist.
- **Who may add a key:** a learner account (role `Child`) whose account type is `UniversityStudent`. `Child`-type accounts only when the platform allows it (`Ai:UserKeys:AllowChildAccounts`, **off** by default); parents and admins never. [`GET …/options`](#what-the-pro-mode-screen-may-offer) says so in `allowed`.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json` on POST/PATCH. Not localized. Bodies use the envelope.
- **Limits:** at most **5 keys** per learner; one key per task (mapping a task to a key takes it from whichever key had it).

| Field (`UserAiKeyResponse`) | Meaning |
|---|---|
| `id` | Key id (64-bit integer). |
| `provider` | `Claude` \| `OpenAI` \| `Gemini`. |
| `keyHint` | `…` + the key's last 4 characters, e.g. `"…a1b2"`. The only trace of the key in any response. |
| `model` | The model chosen for this key. **Absent** = the configured default (see `defaultModels` in the options). |
| `tasks` | The tasks this key answers, sorted: any of `essay_grading`, `hints`, `tutor`. May be empty after another key took them all. |
| `isActive` | `false` = paused: kept, but no call uses it. |
| `createdAt` | UTC. |
| `lastUsedAt` | Last successful call with this key (UTC). Absent until then. |
| `lastErrorAt` / `lastError` | Last failure (UTC) and a short code — the `outcome` of the failed call, e.g. `rejected`, `rate_limited`, `timeout` (at most 40 characters). Cleared when the key is replaced. Absent until then. |

#### What the Pro-mode screen may offer

`GET /api/users/me/ai-keys/options` — call it before showing the screen.

- **Success:** `200`, `data` = `UserAiKeyOptionsResponse`:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "allowed": true,
    "providers": ["Claude", "OpenAI", "Gemini"],
    "tasks": ["hints", "essay_grading", "tutor"],
    "defaultModels": { "Claude": "claude-opus-5-5", "OpenAI": null, "Gemini": "gemini-3.8-flash" },
    "maxKeys": 5
  }
}
```

| Field | Meaning |
|---|---|
| `allowed` | `true` when this account may add keys **and** the feature is on (`Ai:UserKeys:Enabled`). `false` for `Child`-type accounts (by default), parents, admins, and everyone when the feature is off: hide the screen. |
| `providers` / `tasks` | The values `POST` accepts. |
| `defaultModels` | The model used when a key names none, per provider. ⚠️ A **`null`** value (OpenAI by default) means there is no default: the learner **must** type a model for that provider. Dictionary values are written even when `null`. |
| `maxKeys` | Keys one learner may hold (5). |

- **Errors:** 401.

#### List your keys

`GET /api/users/me/ai-keys` — the caller's keys, oldest first. **Never the keys themselves.**

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 12, "provider": "Claude", "keyHint": "…a1b2", "tasks": ["essay_grading", "hints"], "isActive": true, "createdAt": "2026-10-05T18:02:11.483", "lastUsedAt": "2026-10-06T08:15:40.120" },
    { "id": 13, "provider": "OpenAI", "keyHint": "…9f0e", "model": "gpt-4.1-mini", "tasks": ["tutor"], "isActive": false, "createdAt": "2026-10-05T18:10:02.007", "lastErrorAt": "2026-10-05T19:00:00.500", "lastError": "rejected" }
  ]
}
```

- **Errors:** 401. A learner with no keys (or an account that may not have any) gets `200` with `[]`.

#### Add a key

`POST /api/users/me/ai-keys` — body `CreateUserAiKeyRequest`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `provider` | string | yes | `Claude` \| `OpenAI` \| `Gemini`, any letter case. |
| `apiKey` | string | yes | The key: 20–400 characters after trimming, no spaces. Stored encrypted; never returned. |
| `model` | string | no | A model id: letters, digits and `. _ : / -`, at most 100. Blank = the provider's default (`defaultModels`); **required for OpenAI** while its default is `null`. |
| `tasks` | string[] | yes | At least one of `hints`, `essay_grading`, `tutor` (any letter case; duplicates ignored). A task already mapped to another of your keys **moves** to this one. |

```json
{ "provider": "Claude", "apiKey": "sk-ant-api03-…", "tasks": ["hints", "essay_grading"] }
```

✨ **Every local check runs first** (`UserAiKeyService.CheckCanAddAsync`): the account, the provider, the key's shape, the model, the tasks and the 5-key limit. A request refused anyway **never reaches the provider**. Only then is the key tested, with one tiny call to the provider (`AiKeyVerifier`); a key the provider rejects is **not saved**.

- **Success:** `200`, message `تم حفظ المفتاح` ("the key was saved"), `data` = the new key (`UserAiKeyResponse`).
- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing; `provider`, `apiKey` or `tasks` missing (or a blank string). | `بيانات الطلب غير صحيحة في الحقول: ApiKey` (the server names the C# property) |
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 403 | The feature is switched off on this server. | `مفاتيح الـ AI الخاصة مقفولة حالياً` |
| 403 | This account may not use its own keys (not a university student; children unless allowed; parents; admins). | `مفاتيح الـ AI الخاصة متاحة لحسابات الطلاب الجامعيين بس` |
| 400 | Unknown provider. | `المزوّد لازم يكون واحد من: Claude, OpenAI, Gemini` |
| 400 | Key blank, shorter than 20 or longer than 400 characters (after trimming). | `المفتاح لازم يكون من 20 لـ 400 حرف` |
| 400 | Key contains a space. | `المفتاح مينفعش يكون فيه مسافات` |
| 400 | `model` has characters outside `A-Z a-z 0-9 . _ : / -`, or is longer than 100. | `اسم الموديل فيه حروف غير مسموحة` |
| 400 | `tasks` empty, or a value that is not a task. | `اختار مهمة واحدة على الأقل من: hints, essay_grading, tutor` |
| 409 | Already 5 keys. | `أقصى عدد مفاتيح 5` |
| 400 | OpenAI key without a model, and no default configured (the first thing the provider check looks at). | `لازم تحدد اسم الموديل لمفتاح OpenAI` |
| 400 | The provider refused the key. | `المفتاح اترفض من المزوّد — اتأكد إنه صحيح وإن حسابك مفعّل` |
| 400 | The provider rate-limited the check. | `المزوّد رفض الطلب بسبب الحدود — جرّب بعد شوية` |
| 400 | The provider did not answer in time. | `المزوّد مردّش في الوقت المحدد — جرّب تاني` |
| 400 | Any other failure of the check (wrong model name, network). | `مقدرناش نتواصل مع المزوّد بالمفتاح ده — اتأكد من المفتاح واسم الموديل` |

- **Frontend notes:**
  - The check takes one round trip to the provider: show a spinner and disable the button while the request runs.
  - Show the provider's error text as is — it says what the learner can fix.
  - Never keep the key in client storage after the request; the server is its only home.
  - Not idempotent: two identical requests make two keys.

#### Change, pause or rotate a key

`PATCH /api/users/me/ai-keys/{id}` — body `UpdateUserAiKeyRequest`, **every field optional**; only what is sent changes.

| Field | Type | Rules |
|---|---|---|
| `apiKey` | string | A replacement key (rotation): **tested first** with the key's provider and model, like on add; 20–400 characters, no spaces. Clears `lastError` / `lastErrorAt`. |
| `model` | string | A new model id (same rules as on add). **An empty string `""` clears it** back to the default. Not re-tested unless `apiKey` is sent too. |
| `tasks` | string[] | The **full** set of tasks for this key (replaces the old set; at least one). Tasks taken here leave your other keys. |
| `isActive` | bool | `false` pauses the key without deleting it; `true` resumes it. |

```json
{ "tasks": ["tutor"], "isActive": true }
```

- **Path:** `id` — `{id:long}`.
- **Success:** `200`, message `تم التعديل`, `data` = the key (`UserAiKeyResponse`).
- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 404 | Not your key (or no such key). | `المفتاح غير موجود` |
| 400 | The new `apiKey` has the wrong length or a space. | `المفتاح لازم يكون من 20 لـ 400 حرف` / `المفتاح مينفعش يكون فيه مسافات` |
| 400 | `model` has characters that are not allowed. | `اسم الموديل فيه حروف غير مسموحة` |
| 400 | `tasks` sent empty or with an unknown value. | `اختار مهمة واحدة على الأقل من: hints, essay_grading, tutor` |
| 404 | `apiKey` sent for a stored key that can no longer be decrypted. | `المفتاح غير موجود` |
| 400 | The new `apiKey` failed the provider check. | The provider messages listed under [Add a key](#add-a-key) |

✨ **All or nothing** (changed on 2026-10-07): every check above runs **before** anything is saved (`UserAiKeyService.CheckCanUpdateAsync`), and a new `apiKey` is sent to the provider only after the local checks pass. A 400 leaves the key exactly as it was.

#### Delete a key

`DELETE /api/users/me/ai-keys/{id}` — its tasks go back to the platform's free route.

- **Success:** `200`, `{ "success": true, "message": "تم حذف المفتاح" }` (no `data`).
- **Errors:** 401; 404 `المفتاح غير موجود`.

#### Test a saved key

`POST /api/users/me/ai-keys/{id}/test` — one tiny call with the stored key and model, now. No body.

- **Success:** `200` **whether or not the key works** — read `data.ok`. `data` = `AiKeyCheck`:

```json
{ "success": true, "message": "المفتاح شغال", "data": { "ok": true, "model": "claude-opus-5-5" } }
```

```json
{ "success": true, "message": "المفتاح مش شغال", "data": { "ok": false, "model": "gpt-4.1-mini", "error": "المفتاح اترفض من المزوّد — اتأكد إنه صحيح وإن حسابك مفعّل", "outcome": "rejected" } }
```

| Field | Meaning |
|---|---|
| `ok` | The provider answered with this key and model. |
| `model` | The model that was checked (after defaults). Absent when the provider or key could not even be tried. |
| `error` | Why not, in words the learner can act on (the provider messages of [Add a key](#add-a-key)). Absent when `ok`. |
| `outcome` | ✨ Why not, as a code to switch on (`AIIntegration/Routing/AiKeyVerifier.cs`): `rejected` (the provider refused the key — ✨ a refused Claude or Gemini key now reports this too), `rate_limited`, `timeout`, `invalid` (no usable provider / key, or an OpenAI key with no model), `unusable_reply` (the provider answered with something unusable), or `failed` (anything else). Absent when `ok`. |

The result is recorded on the key: success sets `lastUsedAt`; a failure sets `lastErrorAt` and ✨ `lastError` = the `outcome` (`failed` when there is none).

- **Errors:** 401; 404 `المفتاح غير موجود` (not your key, or a stored key that can no longer be decrypted — delete it and add it again).

---

## Content

Controllers in `ElectroWorld/Controllers/Content` (`ContentTypesController`, `LevelsController`, `LessonsController`, `LessonContentsController`, `MediaController`, ✨ `ProtectedMediaController`), backed by `ContentBL.Services`.

- Reads (`GET`) are open to any signed-in role. Every write, and the image upload, is for **any admin** (`Admin` or ✨ `UniversityAdmin`), scoped by `ContentBL/Services/ContentAccess.cs`:
  - the **Platform admin** manages everything;
  - a **University admin** manages only the levels, lessons and content items of their own university's subjects. The kids track and the original courses belong to no university and are the Platform admin's alone. Anything outside their university is answered exactly like a missing id (that endpoint's usual "not found" status and message).
- ✨ **Who sees drafts.** A lesson is `Draft`, `Published` or `Hidden`. Drafts and hidden lessons are visible **only to the admins responsible for them**. Everyone else — learners, parents, and admins of other universities — gets the *learner view* (`ContentDA/Queries/LearnerVisibility.cs`): a lesson is visible when it is published, its reference (if any) is not a draft, its subject is not a draft (an archived subject stays visible to those who started it) and its university (if any) is active; a level is visible when it is not archived and has a visible lesson. Outside that view a lesson or level simply does not exist (empty list or 404).
- ✨ **Archived chapters are per learner** (changed on 2026-10-07). An archived level (chapter) stays visible, with its lessons, to every learner who **started** it (any lesson progress in it, or a chapter completion) and disappears for everyone else — in the lesson list, lesson detail, lesson and level access, progress, the home feed, the chapter map, quiz start, level skip and the tutor's lesson material: 404 or nothing (`LearnerVisibility.VisibleToLearner`). Only the output-cached `GET /api/content/levels` and `GET /api/content/levels/{id}`, which cannot know who asks, leave archived levels out for everyone.
- Success bodies use the envelope. ⚠️ **A missing (or out-of-scope) level, lesson or content item on a write is now a 404** — it used to be 400. Every Content controller maps failures through `ResultResponses` (404 / 409 / 403 / 400 by result code, with ✨ the envelope's [`code`](#error-codes)); each endpoint lists its statuses. Failure bodies of these endpoints have **no `data` key** (except a 401 / 403 from the token and role checks, and a 500, which carry `"data": null`).
- Not localized: titles and texts come back exactly as the admin stored them.
- String lengths are limited only by the database (`Title` 200, `Description` 1000, `MediaUrl` 500). An over-length value returns 500.
- University chapters and lessons are authored here too: create a level with `trackId` = the subject id, and a lesson with `referenceId` = the reference it is taken from. The university structure itself (subjects, references) is in [University academics (admin)](#university-academics-admin).

---

### List content types

`GET /api/content/content-types`: called by the Admin dashboard (lesson-content editor) and readable by the Child app.

- **Auth:** Bearer token (any role). The class has `[Authorize]`.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:** none.
- **Request body:** none.
- **Success:** `200`. Sorted by `id` (`ContentTypeRepository.GetAllAsync`).

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 1, "name": "Text" },
    { "id": 2, "name": "Image" },
    { "id": 3, "name": "TextAndImage" }
  ]
}
```

The rows come from the `LearningContent.ContentTypes` table. The repository contains no seed data for it. The ids and names above are taken from the Swagger example and the mock, not from a seed script.

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |

- **Frontend notes:**
  - This is a lookup table: fetch it once per session and cache it.
  - Do not hard-code ids; match by `name`.
  - Mock: `docs/mocks/mock_content_types.json`.

---

### List levels

`GET /api/content/levels`: called by the Child app (level map) and, for a quick look, the Admin dashboard.

- **Auth:** Bearer token (any role).
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Caching:** `PublicContent`, 60 s ([Response caching](#response-caching)).
- **Path / query parameters:** none.
- **Request body:** none.
- **Success:** `200`. Sorted by `order` ascending. ⚠️ **Only the levels a learner may see** (`LevelRepository.GetVisibleAsync`, rule in `ContentDA/Queries/LearnerVisibility.cs`): a level is listed when it is **not archived** and has at least one **published** lesson (whose reference, if it has one, is not a draft), in a subject that is not a draft and a university that is active. Because the response is cached for everyone, it never depends on who asks — admins included — so ✨ an archived level is left out even for the learners who started it (their own view is the [chapter map](#the-chapter-map)). The list is empty when nothing is visible.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 1, "title": "مقدمة في الكهرباء", "description": "مفاهيم أساسية", "order": 1, "trackId": 1 },
    { "id": 2, "title": "الدوائر البسيطة", "order": 2, "trackId": 1 }
  ]
}
```

| Field | Meaning |
|---|---|
| `order` | Display position, set by the server and changed only by reorder or swap-order. Values need not be contiguous (a delete leaves a gap). The placement test uses the same ordering (`LevelCatalogService`). |
| `trackId` | ✨ The track (the kids ladder, or a university subject) the level belongs to. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |

- **Frontend notes:**
  - Render in the order returned; do not compute positions from `order` values.
  - The list mixes every track. A learner's own map is better drawn from `GET /api/content/chapters?trackId=` ([Chapters](#chapters-university-tracks)).
  - **Admin dashboard:** a level you just created has no published lesson yet, so it is **not** in this list. Use [`GET /api/content/levels/admin?trackId=`](#admin-list-a-subjects-levels).
  - Mock: `docs/mocks/mock_levels_list.json`.

---

### Get level

`GET /api/content/levels/{id}`: called by the Child app and the Admin dashboard.

- **Auth:** Bearer token (any role).
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Caching:** `PublicContent`, 60 s.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | A non-integer value gets a routing 404 with an empty body. |

- **Request body:** none.
- **Success:** `200`

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": { "id": 1, "title": "مقدمة في الكهرباء", "description": "مفاهيم أساسية", "order": 1, "trackId": 1 }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 404 | No level with this id, **or** ⚠️ a level a learner may not see (archived, no published lesson, draft subject, suspended university). Same answer for every caller, admins included — and, because it is cached for everyone, for a learner who started an archived level too. | `{"success":false,"message":"المستوى غير موجود","code":"NotFound"}` ("Level not found") |

- **Frontend notes:** Mock: `docs/mocks/mock_level_detail.json`. Admins read a draft level through [`GET /api/content/levels/admin?trackId=`](#admin-list-a-subjects-levels).

---

### Create level

`POST /api/content/levels`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`). The class has `[Authorize]` and the action has `[Authorize(Roles = AppRoles.AnyAdmin)]`.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `CreateLevelRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `title` | string | yes | Must not be blank. DB column `nvarchar(200)`, so a longer value causes a 500. |
| `description` | string \| null | no | DB column `nvarchar(1000)`. |
| `trackId` | int \| null | no | ✨ The subject (or the kids track) the level belongs to. **Omitted → the kids track** (code `kids`), as before — which only the Platform admin manages. A University admin must send one of their own university's subjects. |

Do not send `order`. The server sets it to the highest `order` **in that track** + 1.

```json
{ "title": "Chapter 1: Basic Laws", "description": "Ohm and Kirchhoff", "trackId": 12 }
```

- **Success:** `200`. The admin view of the level (`isArchived`, `learnerCount`).

```json
{
  "success": true,
  "message": "تم إنشاء المستوى بنجاح",
  "data": { "id": 41, "title": "Chapter 1: Basic Laws", "description": "Ohm and Kirchhoff", "order": 1, "trackId": 12, "isArchived": false, "learnerCount": 0 }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or `title` blank. | `بيانات الطلب غير صحيحة في الحقول: title` |
| 404 | The track does not exist, **or** it is outside the caller's scope (another university, or the kids track for a University admin). | `{"success":false,"message":"المادة المحددة غير موجودة","code":"NotFound"}` ("The selected subject doesn't exist") |
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 403 | The caller is not an admin. | `ليس لديك صلاحية` |
| 500 | Database failure, for example over-length `title` or `description`. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Not idempotent: a double submit creates two levels. Disable the button while the request is in flight.
  - Levels have no publish flag of their own: a level becomes visible to learners **when its first lesson is published** (and its subject and university are open).
  - On the kids track it also becomes part of the placement ordering.

---

### Update level

`PUT /api/content/levels/{id}`: called by the Admin dashboard.

- **Auth:** roles: any admin, scoped (another university's level reads as missing).
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | Must be an existing level the caller manages. |

- **Request body:** `application/json`, type `UpdateLevelRequest`. This is a full replacement of `title` and `description`; `order` and `trackId` are not changeable here.

| Field | Type | Required | Rules |
|---|---|---|---|
| `title` | string | yes | Must not be blank. At most 200 characters (DB limit). |
| `description` | string \| null | no | At most 1000 characters (DB limit). Sending `null` or omitting it **clears** the description. |

```json
{ "title": "مقدمة في الكهرباء - محدّث", "description": "وصف جديد" }
```

- **Success:** `200`, the admin view of the level.

```json
{
  "success": true,
  "message": "تم تعديل المستوى بنجاح",
  "data": { "id": 1, "title": "مقدمة في الكهرباء - محدّث", "description": "وصف جديد", "order": 1, "trackId": 1, "isArchived": false, "learnerCount": 37 }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or `title` blank. | `بيانات الطلب غير صحيحة في الحقول: title` |
| 404 | No level with this id, or one outside the caller's scope. ⚠️ Was 400 before this release. | `المستوى غير موجود` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 500 | Database failure (over-length strings). | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:** Idempotent. Send the existing description back if it was not edited. The learner reads are cached for 60 s, so the new title can take up to a minute to reach the app.

---

### Delete level

`DELETE /api/content/levels/{id}`: called by the Admin dashboard.

- **Auth:** roles: any admin, scoped.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | Must be an existing level the caller manages, that **no learner has started** and that has **no lessons**. |

- **Request body:** none.
- **Success:** `200`

```json
{ "success": true, "message": "تم مسح المستوى بنجاح" }
```

- **Errors:** error bodies have no `data` key.

| Status | When | Example |
|---|---|---|
| 404 | No level with this id, or one outside the caller's scope. ⚠️ Was 400 before this release. | `{"success":false,"message":"المستوى غير موجود","code":"NotFound"}` |
| 409 | ✨ Learners have progress or a completion in it. Completed progress never regresses, so the level is archived instead. ✨ `code: "HasLearners"`. | `{"success":false,"message":"فيه 37 طالب بدأوا الشابتر ده، فمينفعش يتمسح. اعمله أرشيف بدل كده (PATCH .../archive).","code":"HasLearners"}` |
| 400 | Any database error while saving the delete (`DbUpdateException`), in practice lessons still attached through the `FK_Lessons_Levels` constraint. | `{"success":false,"message":"مينفعش تمسح المستوى ده لأن فيه دروس مرتبطة بيه، امسح الدروس الأول","code":"Validation"}` ("Can't delete this level because it has lessons; delete the lessons first") |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:**
  - Show a confirmation dialog first. On 409 (`code: "HasLearners"`), offer **Archive** ([below](#archive--restore-a-level)).
  - A second delete of the same id returns 404 `المستوى غير موجود`; treat that as already deleted.
  - Assessment data (`Quizzes.LevelId`, `UserPlacements.PlacedLevelId`) points at levels with **no foreign key**, and this endpoint does not check it. Deleting a level used by a quiz or a placement result succeeds and leaves those records pointing at a missing level. Warn the admin in the UI.

---

### Admin: list a subject's levels

✨ **New on 2026-10-05.**

`GET /api/content/levels/admin?trackId=`: called by the Admin dashboard (a subject's chapter list).

- **Auth:** roles: any admin, scoped. Not cached.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `trackId` | int (query) | yes | The subject (or the kids track). Missing binds as `0`, which does not exist (404). |

- **Request body:** none.
- **Success:** `200`. **Every** level of the track — levels with no published lesson and archived ones included, which the learner endpoints never show — in track order, with its state.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 41, "title": "Chapter 1: Basic Laws", "order": 1, "trackId": 12, "isArchived": false, "learnerCount": 37 },
    { "id": 42, "title": "Chapter 2: Circuit Theorems", "order": 2, "trackId": 12, "isArchived": true, "learnerCount": 5 }
  ]
}
```

| Field | Meaning |
|---|---|
| `isArchived` | Archived: hidden from every learner who had not started it. Admin views only. |
| `learnerCount` | Learners with progress or a completion in it. Decides whether delete is allowed (only at 0). Admin views only. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 404 | No such track, or one outside the caller's scope (another university; the kids track for a University admin). | `{"success":false,"message":"المادة غير موجودة","code":"NotFound"}` |

---

### Archive / restore a level

✨ **New on 2026-10-05.**

`PATCH /api/content/levels/{id}/archive`: called by the Admin dashboard. **The way to retire a chapter students have used**, since delete is refused once anyone started it.

- **Auth:** roles: any admin, scoped.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** `id` — int (route).
- **Request body:** `application/json`, type `SetArchivedRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `isArchived` | bool | yes | `true` archives, `false` brings it back. **A missing field binds as `false` and restores the level.** |

```json
{ "isArchived": true }
```

- **Success:** `200`, the admin view of the level. Message `تم أرشفة المستوى` ("Level archived") for `true`, `تم إرجاع المستوى من الأرشيف` ("Level restored") for `false`.

```json
{
  "success": true,
  "message": "تم أرشفة المستوى",
  "data": { "id": 42, "title": "Chapter 2: Circuit Theorems", "order": 2, "trackId": 12, "isArchived": true, "learnerCount": 5 }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `isArchived` not a boolean. | `صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 404 | No such level, or one outside the caller's scope. | `المستوى غير موجود` |

- **Frontend notes:**
  - What a learner sees: an archived level **disappears** from the chapter map — and its lessons from every learner endpoint — for every learner who had not started it, and **stays**, with their progress, for everyone who had. The cached `GET /api/content/levels` leaves it out for everyone.
  - Idempotent. Archiving keeps the first archive date.

---

### Swap level order

`POST /api/content/levels/swap-order`: called by the Admin dashboard (drag-and-drop reorder, one swap at a time).

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), scoped to the caller's university.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `SwapLevelsOrderRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `firstLevelId` | int | yes | Must exist. A missing field binds as `0`, which does not exist. |
| `secondLevelId` | int | yes | Must exist, and must differ from `firstLevelId`. |

```json
{ "firstLevelId": 1, "secondLevelId": 3 }
```

- **Success:** `200`. The two levels exchange their `order` values.

```json
{ "success": true, "message": "تم تبديل الترتيب بنجاح" }
```

- **Errors:** error bodies have no `data` key.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or an id is not an integer. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Both ids are the same. | `مينفعش تبدل ترتيب المستوى بنفسه` ("Can't swap a level with itself") |
| 404 | Either level does not exist, or is outside the caller's scope. ⚠️ Was 400. | `واحد من المستويين غير موجود` ("One of the two levels doesn't exist") |
| 400 | ✨ The levels belong to different tracks. | `مينفعش تبدل ترتيب مستويين من مسارين مختلفين` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:**
  - **Not idempotent.** Repeating the same swap swaps the two back, so never retry blindly.
  - After the call, re-fetch `GET /api/content/levels` instead of assuming the result.
  - Moving an item several positions takes several adjacent swaps.
  - Changing the order also changes placement ordering.

---

### List lessons of a level

`GET /api/content/levels/{levelId}/lessons`: called by the Child app (the lesson list inside a level) and the Admin dashboard (the lesson editor).

- **Auth:** Bearer token (any role).
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `levelId` | int (route) | yes | An unknown level returns `200` with an empty list, not 404. |

- **Request body:** none.
- **Success:** `200`. Sorted by `sortOrder`. ⚠️ **What comes back depends on who asks** (`LessonService.GetByLevelIdAsync`):
  - **The admins responsible for the level** (the Platform admin; the University admin of its subject's university) get **every** lesson — `Draft`, `Published` and `Hidden`.
  - **Everyone else** — learners, parents, admins of other universities — gets only the lessons **the caller** may see as a learner, and an **empty list** for a level they may not see (✨ including an archived level they never started). That empty list is indistinguishable from a level that does not exist, on purpose.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    {
      "id": 5,
      "levelId": 1,
      "title": "مقدمة عن الدائرة الكهربية",
      "sortOrder": 1,
      "isPublished": true,
      "lessonType": "lesson",
      "createdAt": "2026-08-05T09:00:00",
      "status": "Published",
      "publishedAt": "2026-08-06T10:12:00"
    },
    {
      "id": 6,
      "levelId": 1,
      "title": "القياسات الكهربية",
      "description": "الفولت والأمبير",
      "sortOrder": 2,
      "isPublished": false,
      "lessonType": "lesson",
      "createdAt": "2026-09-10T10:00:00",
      "status": "Draft"
    }
  ]
}
```

(The second item is what an admin of the level sees; a learner's list would not contain it.)

| Field | Meaning |
|---|---|
| `sortOrder` | Position inside the level. Set by the server and changed by reorder, swap-order, or moving the lesson to another level. Values can have gaps. |
| `isPublished` | `true` exactly when `status` is `Published`. Kept for older clients. |
| `lessonType` | `lesson` or `finalLevelQuiz`. |
| `status` | ✨ `Draft` (never published), `Published`, or `Hidden` (was published, then withdrawn — never deletable again). Learners only ever receive `Published`. |
| `referenceId` | ✨ On a university subject, the reference (book / slides / section) the lesson is taken from. Absent on the kids track. |
| `publishedAt` | ✨ When it was **first** published. Absent on a lesson that never was. A lesson that has one can be hidden but never deleted. |
| `affectedLearners` | ✨ Only in the response to a structural edit (move, change of reference, hide): how many learners have progress in the lesson. Absent in lists. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |

- **Frontend notes:**
  - **Child app:** the server now filters drafts and hidden lessons out for you. Keep the `isPublished` check only as a safety net.
  - **Admin dashboard:** draw a status badge from `status`, not from `isPublished`: `Hidden` and `Draft` are both `isPublished: false` but behave differently (a hidden lesson cannot be deleted).
  - An empty list can mean "no lessons", "no such level", or "nothing you may see".
  - Mock: `docs/mocks/mock_lessons_by_level.json` (predates `status` / `lessonType`).

---

### Published lessons (home feed)

`GET /api/content/lessons/published`: called by the Child app's home feed. Every lesson a learner may see, from every level, ordered by the level's `order` and then the lesson's `sortOrder`, with the caller's own progress state.

- **Auth:** Bearer token (any role). The class has `[Authorize]`.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:** none.
- **Request body:** none.
- **Success:** `200`, `data` = a list of `LessonHomeResponse` (`ContentBL/DTOs/LessonDtos.cs`, `LessonService.GetPublishedAsync`):

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "lessonId": 5, "levelName": "كوكب الكهرباء", "lessonName": "ما هي الكهرباء", "isFirstLevelLesson": true, "lessonType": "lesson", "lessonStatus": "completed" },
    { "lessonId": 6, "levelName": "كوكب الكهرباء", "lessonName": "الدائرة الكهربية", "isFirstLevelLesson": false, "lessonType": "lesson", "lessonStatus": "inProgress" },
    { "lessonId": 7, "levelName": "كوكب الكهرباء", "lessonName": "المقاومة", "isFirstLevelLesson": false, "lessonType": "finalLevelQuiz", "lessonStatus": "locked" }
  ]
}
```

| Field | Meaning |
|---|---|
| `levelName` / `lessonName` | The level's and the lesson's titles, as stored. |
| `isFirstLevelLesson` | The first lesson of its level (among the returned ones) — the one the app draws as a star. |
| `lessonType` | `lesson` or `finalLevelQuiz`. |
| `lessonStatus` | Computed per request, not stored: `completed` (the caller marked it complete), `inProgress` (the **first** not-completed lesson of the whole list), `locked` (every not-completed lesson after it). |

Only the [learner view](#content) is returned: published lessons whose subject is not a draft, whose university (if any) is active, and whose level (chapter) is not archived — unless this learner already started it. Drafts and hidden lessons never appear, whoever asks.

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |

- **Frontend notes:**
  - `lessonStatus` is a **linear** reading of the whole list across every level and track; it does not apply the quiz gate. For the real lock state of a level's lessons use [`GET /api/content/levels/{levelId}/access`](#level-access-the-whole-lesson-list-at-once); the gate itself is enforced on [`GET /api/content/lessons/{id}`](#get-lesson-detail).
  - The list spans every track a learner may see (kids track and universities alike). A university student's course screens should use the [chapter map](#the-chapter-map) instead.

---

### Get lesson detail

`GET /api/content/lessons/{id}`: called by the Child app (the lesson reader) and the Admin dashboard (the lesson editor).

- **Auth:** Bearer token (any role).
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | Lesson id. |

- **Request body:** none.
- **Success:** `200`. `contents` is sorted by `sortOrder`. The admins responsible for the lesson read it in any state; everyone else reads it only while a learner may see it (otherwise 404).

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "id": 5,
    "levelId": 1,
    "title": "مقدمة عن الدائرة الكهربية",
    "sortOrder": 1,
    "isPublished": true,
    "lessonType": "lesson",
    "createdAt": "2026-08-05T09:00:00",
    "contents": [
      {
        "id": 10,
        "lessonId": 5,
        "contentTypeId": 1,
        "contentTypeName": "Text",
        "content": "الدائرة الكهربية بتتكون من مصدر للجهد وموصلات وحمل.",
        "sortOrder": 1
      },
      {
        "id": 11,
        "lessonId": 5,
        "contentTypeId": 2,
        "contentTypeName": "Image",
        "mediaUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
        "sortOrder": 2
      },
      {
        "id": 12,
        "lessonId": 5,
        "contentTypeId": 3,
        "contentTypeName": "TextAndImage",
        "content": "المقاومة بتقلل شدة التيار المار في الدائرة.",
        "mediaUrl": "/uploads/lessons/2c4e6a8b-1d3f-5a7c-9e1b-4f6a8c0e2d4f.png",
        "sortOrder": 3
      }
    ],
    "status": "Published"
  }
}
```

| Field | Meaning |
|---|---|
| `status` / `referenceId` | ✨ As in the lesson list. (`publishedAt` is not part of the detail response.) |
| `contents[].contentTypeName` | The name from the content-types table, for choosing a renderer. |
| `contents[].content` | Text body, or absent. Stored as `nvarchar(max)`, returned as-is (no markup processing). |
| `contents[].mediaUrl` | Server-relative path such as `/uploads/lessons/<guid>.png`, or whatever string the admin saved. Prefix it with the API base URL **and send the access token**: ⚠️ `/uploads` is now [protected](#protected-media). |
| `contents[].sortOrder` | Position inside the lesson. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 403 | A `Child` opening a lesson that is still locked (see [Lesson access](#lesson-access-is-this-lesson-unlocked)). `code: "Forbidden"`. | `{"success":false,"message":"لازم تنجح في اختبار درس \"ما هي الكهرباء\" الأول عشان تفتح الدرس ده.","code":"Forbidden"}` |
| 404 | No lesson with this id, **or** ⚠️ a `Draft` / `Hidden` lesson (or one a learner may not see — ✨ e.g. in an archived chapter they never started) asked for by anyone who does not manage it — learners, parents, admins of other universities. | `{"success":false,"message":"الدرس غير موجود","code":"NotFound"}` ("Lesson not found") |

- **Frontend notes:**
  - The server no longer returns unpublished lessons to learners, so a lesson that was hidden while the app had it open now answers 404: go back to the list.
  - The server does not check that `contentTypeName` matches which of `content` and `mediaUrl` are filled, so render defensively: show text if `content` is non-empty and an image if `mediaUrl` is non-empty.
  - Image URLs are random GUID names that never change, so they are safe to cache for a long time (the server sends `Cache-Control: private, max-age=3600`).
  - Mocks: `docs/mocks/mock_lesson_detail.json`, `docs/mocks/mock_lesson_not_found.json`.

---

### Create lesson

`POST /api/content/lessons`: called by the Admin dashboard.

- **Auth:** roles: any admin, scoped to the level's university.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `CreateLessonRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `levelId` | int | yes | Must be an existing level the caller manages. A missing field binds as `0`, which does not exist. |
| `title` | string | yes | Must not be blank. At most 200 characters (DB limit). |
| `description` | string \| null | no | At most 1000 characters (DB limit). |
| `lessonType` | string | no | `lesson` (default) or `finalLevelQuiz`, any case. |
| `referenceId` | int \| null | no | ✨ On a university subject: the reference the lesson is taken from. It must be **linked to the level's subject** ([References](#references)). Must be omitted on a level that belongs to no track. |

Do not send `sortOrder`, `isPublished` or `status`. The server sets `sortOrder` to the highest in that level + 1, and the lesson starts as **`Draft`**.

```json
{ "levelId": 41, "title": "Ohm's law", "description": "V = I × R", "referenceId": 31 }
```

- **Success:** `200`. `createdAt` has a `Z` suffix here because the server just set it.

```json
{
  "success": true,
  "message": "تم إنشاء الدرس بنجاح",
  "data": {
    "id": 210,
    "levelId": 41,
    "title": "Ohm's law",
    "description": "V = I × R",
    "sortOrder": 1,
    "isPublished": false,
    "lessonType": "lesson",
    "createdAt": "2026-10-05T10:00:12.3456789Z",
    "status": "Draft",
    "referenceId": 31
  }
}
```

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or `title` blank. | `بيانات الطلب غير صحيحة في الحقول: title` |
| 404 | The level does not exist, or is outside the caller's scope. ⚠️ Was 400. | `المستوى المحدد غير موجود` ("The selected level doesn't exist") |
| 400 | `lessonType` is not `lesson` or `finalLevelQuiz`. | `نوع الدرس غير صالح` |
| 400 | `referenceId` sent for a level that belongs to no track. | `المستوى ده مش تابع لمادة، فمينفعش يتربط بمرجع` |
| 400 | `referenceId` is not linked to the level's subject. | `المرجع المحدد مش مربوط بمادة الشابتر ده` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 500 | Database failure (over-length strings). | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Not idempotent; guard against double submit.
  - The lesson starts as a draft. Add content, then publish with `PATCH /api/content/lessons/{id}/publish`, or ✨ a whole chapter's drafts at once with [`PATCH /api/content/levels/{levelId}/lessons/publish`](#publish-a-chapters-drafts). **Nothing is ever published automatically** — imports included.

---

### Update lesson

`PUT /api/content/lessons/{id}`: called by the Admin dashboard.

- **Auth:** roles: any admin, scoped (both the lesson and the target level must be the caller's).
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | Must be an existing lesson the caller manages. |

- **Request body:** `application/json`, type `UpdateLessonRequest`. A full replacement of `levelId`, `title`, `description` and `lessonType`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `levelId` | int | yes | Must be an existing level the caller manages. **Always send the current level** unless you are moving the lesson (a missing value binds as `0`, which fails). If it differs from the current level, the lesson moves and gets `sortOrder` = the new level's highest + 1. |
| `title` | string | yes | Must not be blank. At most 200 characters (DB limit). |
| `description` | string \| null | no | `null` or omitted **clears** it. At most 1000 characters. |
| `lessonType` | string | no | `lesson` (default) or `finalLevelQuiz`. **Omitted resets it to `lesson`**: send the current value back. |
| `referenceId` | int \| null | no | ✨ A reference linked to the (target) level's subject. **Omitted or `null` keeps the lesson's current reference** — an older client that does not know the field cannot detach a lesson from its source by accident. |

The publish state is not changed by this endpoint.

```json
{ "levelId": 41, "title": "Ohm's law (revised)", "description": "V = I × R", "lessonType": "lesson", "referenceId": 32 }
```

- **Success:** `200`. `createdAt` comes from the database, so it has no `Z` suffix. ✨ When the lesson moved to another level or changed reference, `affectedLearners` says how many learners have progress in it; their progress is kept either way.

```json
{
  "success": true,
  "message": "تم تعديل الدرس بنجاح",
  "data": {
    "id": 210,
    "levelId": 41,
    "title": "Ohm's law (revised)",
    "description": "V = I × R",
    "sortOrder": 1,
    "isPublished": true,
    "lessonType": "lesson",
    "createdAt": "2026-10-05T10:00:12.3456789",
    "status": "Published",
    "referenceId": 32,
    "publishedAt": "2026-10-05T11:00:00",
    "affectedLearners": 12
  }
}
```

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or `title` blank. | `بيانات الطلب غير صحيحة في الحقول: title` |
| 404 | No lesson with this id, or one outside the caller's scope. ⚠️ Was 400. | `الدرس غير موجود` |
| 404 | The target level does not exist, or is outside the caller's scope. ⚠️ Was 400. | `المستوى المحدد غير موجود` |
| 400 | Invalid `lessonType`. | `نوع الدرس غير صالح` |
| 400 | The reference (sent, or kept) is not linked to the target level's subject — e.g. moving a lesson into another subject. | `المرجع المحدد مش مربوط بمادة الشابتر ده` / `المستوى ده مش تابع لمادة، فمينفعش يتربط بمرجع` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 500 | Database failure (over-length strings). | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:** Idempotent when the level is unchanged. Moving a lesson back to its original level does **not** restore its old position. Show `affectedLearners` to the admin when it is present.

---

### Publish / unpublish lesson

`PATCH /api/content/lessons/{id}/publish`: called by the Admin dashboard. ✨ **One of the two ways a lesson is ever published** — the other is [publishing a chapter's drafts](#publish-a-chapters-drafts) at once; creation and imports always make drafts, and nothing is published automatically.

- **Auth:** roles: any admin, scoped.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | Must be an existing lesson the caller manages. |

- **Request body:** `application/json`, type `SetPublishedRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `isPublished` | bool | yes | `true` publishes, `false` withdraws. **A missing field binds as `false` and withdraws the lesson.** `null` is a framework 400. |

```json
{ "isPublished": false }
```

**The three states** (`ContentDA/Entities/Reference.cs` `LessonStates`, `ContentBL/Services/LessonService.cs` `LessonPublishing`):

| From | `isPublished: true` | `isPublished: false` |
|---|---|---|
| `Draft` (never published) | → `Published`, `publishedAt` set | stays `Draft` |
| `Published` | stays `Published` | → **`Hidden`** |
| `Hidden` | → `Published` (`publishedAt` keeps its first value) | stays `Hidden` |

A `Hidden` lesson is hidden from learners exactly like a draft — **its quiz is hidden with it** (Assessment asks `ILessonAvailability`) — but every learner's progress in it is kept, and it can never be deleted again.

- **Success:** `200`. The message depends on the value: `تم نشر الدرس` ("Lesson published") for `true`, `تم إخفاء الدرس` ("Lesson hidden") for `false`. ✨ After a withdrawal, `affectedLearners` says how many learners have progress in the lesson you just hid.

```json
{
  "success": true,
  "message": "تم إخفاء الدرس",
  "data": {
    "id": 6,
    "levelId": 1,
    "title": "القياسات الكهربية",
    "description": "الفولت والأمبير",
    "sortOrder": 2,
    "isPublished": false,
    "lessonType": "lesson",
    "createdAt": "2026-09-13T10:00:12.3456789",
    "status": "Hidden",
    "publishedAt": "2026-09-14T08:00:00",
    "affectedLearners": 23
  }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `isPublished` not a boolean. | `صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة` |
| 404 | No lesson with this id, or one outside the caller's scope. ⚠️ Was 400. | `الدرس غير موجود` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:**
  - Idempotent; safe to retry.
  - No server-side check that the lesson has content or a quiz before publishing.
  - Publishing is what makes the lesson's quiz available in Assessment (`GET /api/quizzes/for-lesson` and attempt start go through `ILessonAvailability`), what makes its level visible to learners once it is the first published lesson, and what lets the level-skip challenge draw from it.
  - Label the `false` action by the lesson's state: "Unpublish (back to draft)" for a never-published lesson, "Hide" otherwise.
  - To publish a whole chapter after an import, use [Publish a chapter's drafts](#publish-a-chapters-drafts) instead of one call per lesson.

---

### Publish a chapter's drafts

✨ **New on 2026-10-07.**

`PATCH /api/content/levels/{levelId}/lessons/publish`: called by the Admin dashboard — typically right after an [import](#approve-an-import) has turned a book into a chapter of drafts. Publishes every **`Draft`** lesson of one chapter (level) in one call, or only the drafts taken from one reference (`LessonsController.PublishLevel`, `LessonService.PublishLevelAsync`, DTOs in `ContentBL/DTOs/LessonDtos.cs`).

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), **scoped exactly like the single publish**: a level outside the caller's university (or the kids track, for a University admin) reads as missing.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json` when a body is sent. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `levelId` | int (route) | yes | A level (chapter) the caller manages. |

- **Request body:** optional, `application/json`, type `PublishLevelLessonsRequest`. `{}` or no body at all publishes the whole chapter.

| Field | Type | Required | Rules |
|---|---|---|---|
| `referenceId` | int \| null | no | Publish only the drafts taken from this reference. It must be linked to the chapter's subject — the same check a lesson's own `referenceId` goes through — so a typo is a 400, not "0 published". Omitted or `null`: every draft of the chapter. |

```json
{ "referenceId": 7 }
```

**What it does.** Each `Draft` lesson of the selection becomes `Published` with `publishedAt` stamped — the same rules as [`PATCH /api/content/lessons/{id}/publish`](#publish--unpublish-lesson) with `true` — in `sortOrder`, then id, order. **`Hidden` lessons are left hidden**: they were withdrawn on purpose, and a bulk publish must not quietly undo that (publish one of them on its own to bring it back); `hiddenLessonsLeft` counts them. Lessons already `Published` are untouched. Everything is saved **once**: the chapter goes live as a whole or not at all. No check that the lessons have content or a quiz.

- **Success:** `200`, message `تم نشر {n} دروس` (`n` = `publishedCount`, so `تم نشر 0 دروس` when there was nothing to publish), `data` = `PublishLevelLessonsResponse`:

```json
{
  "success": true,
  "message": "تم نشر 3 دروس",
  "data": { "levelId": 41, "referenceId": 7, "publishedCount": 3, "publishedLessonIds": [101, 102, 104], "hiddenLessonsLeft": 1 }
}
```

| Field | Meaning |
|---|---|
| `levelId` | The chapter. |
| `referenceId` | The reference filter as sent; absent when the whole chapter was asked for. |
| `publishedCount` | Lessons this call published. `0` when there was nothing left to publish. |
| `publishedLessonIds` | Those lessons, in teaching order (`sortOrder`, then id). Empty when nothing was published. |
| `hiddenLessonsLeft` | `Hidden` lessons of the same selection, left hidden on purpose. |

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | The body is not valid JSON, or `referenceId` is not a number. | `بيانات الطلب غير صحيحة في الحقول: …` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 404 | No level with this id, or one outside the caller's scope. | `{"success":false,"message":"المستوى غير موجود","code":"NotFound"}` |
| 400 | `referenceId` sent for a level that belongs to no track at all. | `المستوى ده مش تابع لمادة، فمينفعش يتربط بمرجع` |
| 400 | `referenceId` is not linked to the chapter's subject. | `المرجع المحدد مش مربوط بمادة الشابتر ده` |

- **Frontend notes:**
  - **Idempotent.** A second call publishes nothing new (`publishedCount: 0`) and still answers `200`; safe to retry.
  - Show `hiddenLessonsLeft` when it is above 0, so the admin knows some lessons stayed hidden on purpose.
  - Publishing is what makes the lessons (and, with the first one, the chapter) visible to learners, and their quizzes available — see [Publish / unpublish lesson](#publish--unpublish-lesson). On a university subject the subject and the reference must be published too ([References](#references)). The learner level list is cached for up to 60 s.

---

### Delete lesson

`DELETE /api/content/lessons/{id}`: called by the Admin dashboard.

- **Auth:** roles: any admin, scoped.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | ✨ Must be a lesson the caller manages that was **never published** and that **no learner has started**. |

- **Request body:** none.
- **Success:** `200`. The lesson and **all its content items** are deleted. Every content image under `/uploads/lessons/` is **removed from storage**.

```json
{ "success": true, "message": "تم مسح الدرس بنجاح" }
```

- **Errors:** error bodies have no `data` key.

| Status | When | Example |
|---|---|---|
| 404 | No lesson with this id, or one outside the caller's scope. ⚠️ Was 400. | `{"success":false,"message":"الدرس غير موجود","code":"NotFound"}` |
| 409 | ✨ The lesson was ever published (`publishedAt` set) — ✨ `code: "Published"`. | `{"success":false,"message":"مينفعش تمسح درس اتنشر قبل كده أو فيه طلاب بدأوه. اخفيه بدل ما تمسحه (PATCH .../publish بـ false).","code":"Published"}` |
| 409 | ✨ Never published, but a learner has progress in it — ✨ `code: "HasLearners"`. Deleting it would delete their progress. | The same message, `"code":"HasLearners"` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 500 | Database failure while saving. The image files may already be gone at that point, because they are deleted before the save. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Irreversible; confirm first. Offer the delete button only for `status: "Draft"` lessons without `publishedAt`; offer **Hide** for the rest — and on a 409 (`Published` or `HasLearners`, same message), offer **Hide** instead.
  - A repeat call returns 404 `الدرس غير موجود`; treat that as already deleted.
  - A quiz linked through `Quizzes.LessonId` is **not** checked or removed (no foreign key), so warn the admin to handle the lesson's quiz.
  - Image files are deleted even if the same URL is also used elsewhere, for example a question image uploaded once and reused.

---

### Swap lesson order

`POST /api/content/lessons/swap-order`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), scoped to the caller's university.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `SwapLessonsOrderRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `firstLessonId` | int | yes | Must exist. |
| `secondLessonId` | int | yes | Must exist, differ from `firstLessonId`, and be **in the same level**. |

```json
{ "firstLessonId": 5, "secondLessonId": 6 }
```

- **Success:** `200`. The two lessons exchange their `sortOrder` values.

```json
{ "success": true, "message": "تم تبديل الترتيب بنجاح" }
```

- **Errors:** error bodies have no `data` key.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or an id is not an integer. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Both ids are the same. | `مينفعش تبدل ترتيب الدرس بنفسه` ("Can't swap a lesson with itself") |
| 404 | Either lesson does not exist, or is outside the caller's scope. ⚠️ Was 400. | `واحد من الدرسين غير موجود` ("One of the two lessons doesn't exist") |
| 400 | The lessons are in different levels. | `مينفعش تبدل ترتيب درسين من مستويين مختلفين` ("Can't swap lessons from two different levels") |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:** **Not idempotent.** A repeat swaps the lessons back. Re-fetch the level's lessons after each call.

---

### Add lesson content item

`POST /api/content/lessons/{lessonId}/contents`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), scoped to the caller's university.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `lessonId` | int (route) | yes | Must be an existing lesson. |

- **Request body:** `application/json`, type `CreateLessonContentRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `contentTypeId` | int | yes | Must exist in content types. A missing field binds as `0`, which does not exist. |
| `content` | string \| null | conditional | At least one of `content` and `mediaUrl` must be non-blank. Stored as `nvarchar(max)`. |
| `mediaUrl` | string \| null | conditional | Normally the `url` returned by `POST /api/content/media/images`. **Not validated**: any string is accepted. At most 500 characters (DB limit). |

Do not send `sortOrder`; the server sets it to the highest in that lesson + 1. The server does **not** check that the content type matches the fields, so the dashboard should enforce that Text has `content`, Image has `mediaUrl`, and TextAndImage has both.

```json
{ "contentTypeId": 3, "content": "المقاومة بتقلل شدة التيار المار في الدائرة.", "mediaUrl": "/uploads/lessons/2c4e6a8b-1d3f-5a7c-9e1b-4f6a8c0e2d4f.png" }
```

- **Success:** `200`

```json
{
  "success": true,
  "message": "تم إضافة المحتوى بنجاح",
  "data": {
    "id": 12,
    "lessonId": 5,
    "contentTypeId": 3,
    "contentTypeName": "TextAndImage",
    "content": "المقاومة بتقلل شدة التيار المار في الدائرة.",
    "mediaUrl": "/uploads/lessons/2c4e6a8b-1d3f-5a7c-9e1b-4f6a8c0e2d4f.png",
    "sortOrder": 3
  }
}
```

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or a field has the wrong JSON type. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 404 | No lesson with this id, or one outside the caller's scope. ⚠️ Was 400. | `الدرس غير موجود` |
| 400 | Unknown `contentTypeId`. | `نوع المحتوى غير موجود` ("Content type doesn't exist") |
| 400 | Both `content` and `mediaUrl` are blank. | `لازم يكون في نص أو صورة على الأقل` ("There must be at least text or an image") |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 500 | Database failure, for example `mediaUrl` longer than 500 characters. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Not idempotent: a double submit adds two items.
  - Typical flow: upload the image, then create the item with the returned `url`.
  - If creation fails after an upload, the uploaded file is left orphaned on disk; the server never cleans those up.

---

### Update lesson content item

`PUT /api/content/contents/{contentId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), scoped to the caller's university.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `contentId` | int (route) | yes | Must be an existing content item. No `lessonId` is needed. |

- **Request body:** `application/json`, type `UpdateLessonContentRequest`. This is a full replacement of the three fields; `sortOrder` and `lessonId` do not change.

| Field | Type | Required | Rules |
|---|---|---|---|
| `contentTypeId` | int | yes | Must exist. |
| `content` | string \| null | conditional | At least one of `content` and `mediaUrl` must be non-blank. `null` clears it. |
| `mediaUrl` | string \| null | conditional | At most 500 characters (DB limit). **If this differs from the stored value, the old file under `/uploads/lessons/` is deleted from disk**, even if the database save then fails. |

```json
{ "contentTypeId": 2, "content": null, "mediaUrl": "/uploads/lessons/9a7b6c5d-4e3f-4a2b-8c1d-0e9f8a7b6c5d.png" }
```

- **Success:** `200`

```json
{
  "success": true,
  "message": "تم تعديل المحتوى بنجاح",
  "data": {
    "id": 12,
    "lessonId": 5,
    "contentTypeId": 2,
    "contentTypeName": "Image",
    "content": null,
    "mediaUrl": "/uploads/lessons/9a7b6c5d-4e3f-4a2b-8c1d-0e9f8a7b6c5d.png",
    "sortOrder": 3
  }
}
```

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or wrong JSON types. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 404 | No content item with this id, or one outside the caller's scope. ⚠️ Was 400. | `عنصر المحتوى غير موجود` ("Content item not found") |
| 400 | Unknown `contentTypeId`. | `نوع المحتوى غير موجود` |
| 400 | Both `content` and `mediaUrl` are blank. | `لازم يكون في نص أو صورة على الأقل` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| 500 | Database failure (over-length `mediaUrl`). | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Always send the current `mediaUrl` back unchanged when only the text is edited. Sending `null` or a different string permanently deletes the old image file.
  - A retry with the same body is safe: the URL no longer differs, so nothing more is deleted.
  - Never point two items (or a question) at the same uploaded URL. Upload the file again instead.

---

### Delete lesson content item

`DELETE /api/content/contents/{contentId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), scoped to the caller's university.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `contentId` | int (route) | yes | Must be an existing content item. |

- **Request body:** none.
- **Success:** `200`. The item is removed and its image (if under `/uploads/lessons/`) is deleted from disk. The remaining items keep their `sortOrder` values, so a gap remains.

```json
{ "success": true, "message": "تم مسح المحتوى بنجاح" }
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 404 | No content item with this id, or one outside the caller's scope. ⚠️ Was 400. | `{"success":false,"message":"عنصر المحتوى غير موجود","code":"NotFound"}` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:** Irreversible. A repeat call returns 404 `عنصر المحتوى غير موجود`; treat that as already deleted.

---

### Swap lesson content order

`POST /api/content/contents/swap-order`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), scoped to the caller's university.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `application/json`, type `SwapLessonContentsOrderRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `firstContentId` | int | yes | Must exist. |
| `secondContentId` | int | yes | Must exist, differ from `firstContentId`, and be **in the same lesson**. |

```json
{ "firstContentId": 11, "secondContentId": 12 }
```

- **Success:** `200`. The two items exchange their `sortOrder` values.

```json
{ "success": true, "message": "تم تبديل الترتيب بنجاح" }
```

- **Errors:** error bodies have no `data` key.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or an id is not an integer. | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Both ids are the same. | `مينفعش تبدل ترتيب العنصر بنفسه` ("Can't swap an item with itself") |
| 404 | Either item does not exist, or is outside the caller's scope. ⚠️ Was 400. | `واحد من العنصرين غير موجود` ("One of the two items doesn't exist") |
| 400 | The items are in different lessons. | `مينفعش تبدل ترتيب عنصرين من درسين مختلفين` ("Can't swap items from two different lessons") |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:** **Not idempotent.** A repeat swaps the items back. Re-fetch `GET /api/content/lessons/{id}` after each call.

---

### Upload image

`POST /api/content/media/images`: called by the Admin dashboard, for lesson content images and for Assessment question and option images (`CreateQuestionDto`, `CreateQuestionOptionDto`).

- **Auth:** roles: any admin (`Admin`, ✨ `UniversityAdmin`). The class has `[Authorize(Roles = AppRoles.AnyAdmin)]`. An image belongs to no university until a lesson or question uses it, so there is no scope check here.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: multipart/form-data`. Not localized.
- **Path / query parameters:** none.
- **Request body:** `multipart/form-data`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `file` | file | yes | Not empty. At most **5 MB** (checked by the service); the whole request is capped at 6 MB by `[RequestSizeLimit]`. ⚠️ **The type is read from the file's own bytes** (`MediaStorage.SniffImageType`): it must really be a PNG, JPEG or WebP. The file name's extension and the part's `Content-Type` are ignored, and the stored file gets the extension of its real type (`.png`, `.jpg`, `.webp`). |

```
POST /api/content/media/images
Authorization: Bearer eyJhbGciOi...
Content-Type: multipart/form-data; boundary=----b

------b
Content-Disposition: form-data; name="file"; filename="circuit.png"
Content-Type: image/png

<binary>
------b--
```

- **Success:** `200`

```json
{
  "success": true,
  "message": "تم رفع الصورة بنجاح",
  "data": { "url": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png" }
}
```

| Field | Meaning |
|---|---|
| `url` | Server-relative path `/uploads/lessons/<random-guid><ext>`. Store it exactly as returned (as `mediaUrl`, or a question or option image URL). To display it, prefix it with the API base URL **and send the access token** — ⚠️ it is no longer public ([Protected media](#protected-media)). |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | No `file` part, or the request is not multipart. `file` is a non-nullable `IFormFile`, so it is implicitly required. | `بيانات الطلب غير صحيحة في الحقول: file` |
| 400 | The file is 0 bytes. | `الملف فاضي` ("The file is empty") |
| 400 | The file is over 5 MB (and the request is still within 6 MB). | `حجم الصورة أكبر من 5 ميجا` ("Image is larger than 5 MB") |
| 400 | ✨ The bytes are not a PNG, JPEG or WebP, whatever the name says. | `الملف مش صورة - المسموح بس jpg, jpeg, png, webp` ("The file is not an image; only jpg, jpeg, png, webp") |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |
| non-200 without envelope | The whole request is over 6 MB: the server stops reading the body before the action runs. The exact status is not set by this code. | (no envelope) |
| 500 | A storage write failure. The internal message is hidden. | `حدث خطأ داخلي في الخادم` |

- **Frontend notes:**
  - Check the size (5 MB or less) on the client before uploading. A renamed non-image is refused whatever its extension.
  - Not idempotent: each upload creates a new file with a new URL, and unused uploads are never deleted by the server. Upload only when the admin confirms the image.
  - For Assessment questions and options, the image also needs an admin-written image description; see [Assessment authoring concepts](#assessment-authoring-concepts).
  - Mock: `docs/mocks/mock_image_upload.json`.

---

### Protected media

✨ **New on 2026-10-05. ⚠️ Breaking for every client that shows an image.**

`GET /uploads/{**path}` — for example `GET /uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png`. Called by every screen that shows a lesson, question or option image.

**What changed.** Uploaded images used to be static files under `wwwroot/uploads`, readable by anyone who had the URL. The approved rule is that books and images are not served from a public path without a token, so they now live in a private folder (`Media:RootPath`, default `App_Data/media`, outside `wwwroot`) and are served by `ProtectedMediaController` to signed-in users only. **The URLs did not change** — every `mediaUrl` and `imageUrl` already stored keeps working, as long as the request carries the token. Files left in `wwwroot/uploads` by an older deployment are moved at start-up (`ProtectedMediaMigrator`), and `Program.cs` keeps the static-file middleware away from `/uploads` either way.

- **Auth:** Bearer token (any role). The class has `[Authorize]`. Unlike the SignalR hub, a token in the query string (`?access_token=`) is **not** accepted here.
- **Headers:** `Authorization: Bearer <accessToken>`. Range requests are supported.
- **Path:** the rest of the stored URL after `/uploads/`. Only files under the media root's `uploads/` folder are ever served (`MediaStorage.PathForUrl`): a path that climbs out of it, however its `../` is spelled — towards the import originals, for instance — or a file that does not exist is a 404.
- ✨ **Who may read which image** (changed on 2026-10-07; `ContentBL/Services/LessonMediaAccess.cs`). The decision is made on the canonical stored URL of the file found, never on the request's own spelling (`./` or `//` change nothing):
  - **An image a lesson shows** (a content item's `mediaUrl`) is served only if **one** of the lessons showing it is visible to the caller as a learner — published, in a subject, university and reference that allow it, in a chapter that is not archived or that the caller started — **or** the caller is an admin who manages one of those lessons (drafts included: they are authoring it). Anyone else — a learner who learned a draft's image URL, an admin of another university — gets the **same 404 as a missing file**. A draft's image is not a way round the draft rule.
  - **An image no lesson shows** (question and option images, orphans) keeps the old rule: any signed-in user. Question images are gated by the quiz that serves them, not here.
- **Success:** `200` with the image bytes, `Content-Type` `image/png`, `image/jpeg` or `image/webp` (from the stored extension), and `Cache-Control: private, max-age=3600` — a browser or the app may cache it, a shared proxy must not.
- **Errors:**

| Status | When | Body |
|---|---|---|
| 401 | Token missing, invalid or expired. | The envelope, `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 404 | No such file, a path outside the media folder, or ✨ a lesson image the caller may not see. | Not the envelope: ASP.NET Core's `ProblemDetails` (`{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,"traceId":"…"}`), because the action returns a bare `NotFound()`. Decide on the status. |

- **Frontend notes:**
  - **Flutter:** `Image.network(baseUrl + mediaUrl, headers: {'Authorization': 'Bearer $accessToken'})`. With `cached_network_image`, pass the same `httpHeaders`. Key the cache on the URL only (not on the token), so a token refresh does not re-download every image.
  - **Admin dashboard (browser):** an `<img src="…">` cannot send an `Authorization` header. Fetch the image with the header and display a blob URL (`URL.createObjectURL`), or proxy it through the dashboard's own backend.
  - On a 401, refresh the token as for any API call and retry; do not show a broken image straight away.
  - ✨ A 404 on a lesson image usually means the lesson was hidden, went back to draft, or is in an archived chapter the learner never started: drop the image (and re-read the lesson) rather than retrying.
  - The import's original PDFs are **never** under `/uploads`; a student cannot fetch a book. Admins read them through [`GET /api/admin/imports/{id}/files/{fileId}/original`](#the-original-pdf).

---

### Lesson access: is this lesson unlocked?

✨ **New in this release.**

`GET /api/content/lessons/{lessonId}/access`

**The rule.** A child cannot open a lesson until they have **passed the quiz of the lesson before it** in the same level. The first lesson of a level is always open, and a lesson whose predecessor has no active quiz counts as passed — locking a course because an admin has not written a quiz yet would be worse than not gating at all.

"Passed" means any completed attempt of that quiz scoring at least `Assessment:LessonQuizPassPercentage` (default 60). Retries count: a child who got it right on the second try has learned it.

- **Auth:** Bearer token (any role).
- **Success:** `200 OK`, the envelope:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "lessonId": 6,
    "isUnlocked": false,
    "isCompleted": false,
    "requiredLessonId": 5,
    "requiredLessonTitle": "ما هي الكهرباء",
    "reason": "PreviousLessonQuizNotPassed",
    "message": "لازم تنجح في اختبار درس \"ما هي الكهرباء\" الأول عشان تفتح الدرس ده."
  }
}
```

| Field | Meaning |
|---|---|
| `isUnlocked` | The child may open the lesson. |
| `isCompleted` | They have already marked it complete. |
| `requiredLessonId` / `requiredLessonTitle` | The lesson whose quiz unlocks this one. Absent when `isUnlocked`. |
| `reason` | A stable code to switch on: `Unlocked`, `PreviousLessonQuizNotPassed`, `ChapterAlreadyComplete` (university tracks: open for revision, not required). `LessonNotPublished` is no longer returned: a draft or hidden lesson is a 404. |
| `message` | A ready-to-show sentence in Arabic. Prefer it over composing your own. |

- **Errors:** 401; 404 `{"success":false,"message":"الدرس غير موجود","code":"NotFound"}` — no such lesson, a draft / hidden one, or ✨ one in an archived chapter the caller never started (`LearningProgressController` writes this 404 itself, with `code: NotFound`); 500.
- **Mock:** `mock_lesson_access_locked.json`.

> This endpoint is a **query**. The enforcement is on `GET /api/content/lessons/{id}` itself, which returns **403** with the same `message` when a `Child` opens a locked lesson. Admins and parents are never gated — they review and supervise content they have no progress in.

---

### Level access: the whole lesson list at once

✨ **New in this release.**

`GET /api/content/levels/{levelId}/access`

The same answer for every published lesson of a level, in lesson order, so the lesson-list screen can draw its padlocks in **one** call instead of one call per lesson. It costs two queries whatever the lesson count.

- **Auth:** Bearer token (any role).
- **Success:** `200 OK`, the envelope wrapping a list of the objects above:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "lessonId": 5, "isUnlocked": true, "isCompleted": true, "reason": "Unlocked", "message": "الدرس متاح، يلا نبدأ!" },
    { "lessonId": 6, "isUnlocked": false, "isCompleted": false, "requiredLessonId": 5, "requiredLessonTitle": "ما هي الكهرباء", "reason": "PreviousLessonQuizNotPassed", "message": "لازم تنجح في اختبار درس \"ما هي الكهرباء\" الأول عشان تفتح الدرس ده." }
  ]
}
```

- **Errors:** 401; 500. An unknown or empty level returns `200` with `[]` — and so does ✨ an archived level the caller never started.
- **Mock:** `mock_level_access.json`.

---

### Learning progress

Controller: `LearningProgressController` (route `api/content`), backed by `ContentBL/Services/LearningProgressService.cs`. Any signed-in account records and reads **its own** progress only (the user id comes from the token). Success bodies use the envelope; failures are mapped by result code.

#### My completed lessons

`GET /api/content/progress` — the ids of every lesson the caller has marked complete, for the checkmarks.

```json
{ "success": true, "message": "تمت العملية بنجاح", "data": [5, 6, 9] }
```

- **Errors:** 401. A caller with no progress gets `200` with `[]`.

#### One lesson's progress

`GET /api/content/lessons/{lessonId}/progress`

```json
{ "success": true, "message": "تمت العملية بنجاح", "data": { "lessonId": 5, "isCompleted": true, "completedAt": "2026-09-10T14:00:00.123" } }
```

`completedAt` (UTC, from the database) is absent while `isCompleted` is `false`. "Not completed yet" is a normal `200`, not an error.

- **Errors:** 401; 404 `الدرس غير موجود` (`code: NotFound`) — no such lesson, a draft / hidden lesson, or ✨ one in an archived chapter the caller never started (it does not exist for them).

#### Mark a lesson complete

`POST /api/content/lessons/{lessonId}/progress` — no body. Records the completion, pays Sparks and advances the streak; on a university track it can also complete the chapter.

- **Success:** `200`, message `تم تسجيل إكمال الدرس بنجاح`, `data` = `LessonProgressResponse`:

```json
{
  "success": true,
  "message": "تم تسجيل إكمال الدرس بنجاح",
  "data": {
    "lessonId": 5,
    "completedAt": "2026-09-10T14:00:00.1234567Z",
    "rewards": {
      "sparksEarned": 5,
      "sparksBalance": 150,
      "currentStreakDays": 4,
      "longestStreakDays": 9,
      "streakExtendedToday": true,
      "freezesSpent": 0,
      "freezesAvailable": 1,
      "lines": [ { "reason": "LessonCompleted", "sparks": 5, "message": "‏+5 شرارة لإنهاء الدرس" } ]
    }
  }
}
```

`rewards` has the shape described under [Submit attempt](#submit-attempt) and [How Sparks are earned](#how-sparks-are-earned).

- **Idempotent.** A lesson already completed returns `200` again with its original `completedAt`, **no new row and no second reward** (`rewards.sparksEarned: 0`, with the current balance and streak so the reward bar stays right).
- **On a university track** (a chapter with several sources), completing the last lesson of one source completes the whole chapter, so the next chapter opens. This never fails the request.
- The reward never fails the request either: the completion is recorded first.
- **Errors:**

| Status | When | Example |
|---|---|---|
| 401 | Token missing, invalid or expired. | `غير مصرح لك بالوصول` |
| 404 | No such lesson, a draft / hidden one, or ✨ one in an archived chapter the caller never started. | `{"success":false,"message":"الدرس غير موجود","code":"NotFound"}` |
| 400 | The save failed (the lesson vanished meanwhile, or a concurrent duplicate). Re-read the progress. | `{"success":false,"message":"الدرس غير موجود","code":"Validation"}` |

- **Frontend notes:** this endpoint does **not** check the quiz gate; call it when the learner finishes the lesson screen they were allowed to open. Redraw the reward bar from `rewards` in this response. ✨ When it paid something, a [`rewardsChanged`](#real-time-updates-signalr) push also goes to the learner's other connections; the screen that called this needs nothing more than `rewards`.

---

### Reorder levels

✨ **New in this release.** `PUT /api/content/levels/order` — Admin.

### Reorder lessons

✨ **New in this release.** `PUT /api/content/levels/{levelId}/lessons/order` — Admin.

### Reorder lesson contents

✨ **New in this release.** `PUT /api/content/lessons/{lessonId}/contents/order` — Admin.

**All three work the same way, and all three replace a `swap-order` endpoint that is now deprecated.**

**Why.** A swap is **not idempotent**: applying it twice puts the two items back where they started. A client that retried after a timeout — or an admin who tapped twice — silently reverted their own change, leaving the dashboard and the database disagreeing with nothing to indicate it. An absolute order describes a **state**, so sending it ten times leaves exactly the order sending it once does.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), scoped to the caller's university.
- **Request body:**

```json
{ "orderedIds": [3, 1, 2] }
```

Send **every** id of the set being ordered, each exactly once, first to last. The server renumbers them `1..n` in a single transaction.

✨ **Levels are ordered per track.** A list whose ids all belong to one track reorders that track only and must contain **every** level of it; the track keeps the `order` slots it already had, so other tracks do not move. Any admin of the track may do it. A list mixing tracks — the original global behaviour — is the Platform admin's only.

- **Success:** `200 OK`, the envelope. Levels and lessons return the reordered list; contents return `{ "success": true, "message": "تم تعديل الترتيب بنجاح" }`.
- **Errors:**

| Status | When | Example message |
|---|---|---|
| 400 | An id is missing from the list | `"لازم تبعت الترتيب كامل؛ العناصر الناقصة: 7"` |
| 400 | An id appears twice | `"العنصر رقم 3 مكرر في قائمة الترتيب"` |
| 400 | An id belongs to another level/lesson | `"العنصر رقم 99 مش من ضمن العناصر اللي بتترتب"` |
| 400 | Lessons: the level has no lessons, or is outside the caller's scope | `"المستوى ده مفيهوش دروس"` |
| 404 | Contents: the lesson has no content items, or is outside the caller's scope | `"الدرس ده مفيهوش عناصر محتوى"` |
| 404 | Levels: a list of one track the caller does not manage | `"المسار غير موجود"` |
| 400 | Levels: a list mixing several tracks, sent by a University admin (only the Platform admin may reorder globally) | `"الترتيب لازم يكون لمستويات مسار واحد"` |
| 401 / 403 | Not signed in / not an admin | — |

  A partial list is **rejected, not half-applied**: a stale screen should reload, not overwrite. If you get one of these 400s, re-read the list and send the order again.

---

## University academics (student)

✨ **The whole section is new on 2026-10-05.** Controller: `AcademicsController` (`ElectroWorld/Controllers/Content/AcademicsController.cs`, route `api/academics`), backed by `ContentBL.Services.AcademicCatalogService`. DTOs: `ContentBL/DTOs/AcademicDtos.cs`. Success bodies use the envelope; failures are mapped by result code ([Status codes](#status-codes)).

**The journey.** A university student picks, in order:

```
University → Faculty → Year → Department (only if the year has departments) → Subject
           → Source type → Academic year → Instructor / Reference → study, chapter by chapter
```

and then studies the subject on the chapter map, `GET /api/content/chapters?trackId={subjectId}` ([Chapters](#chapters-university-tracks)). Lessons, lesson access, progress, quizzes and the level-skip challenge are the same endpoints the kids track uses.

Three rules shape every endpoint here:

- **University Student accounts only.** A `Child`-type account, and a parent or admin account (which never has a type), gets **403** `المسار الجامعي لحسابات الطلاب الجامعيين بس` ("The university path is for university-student accounts only"). A **learner** account that has not chosen its type yet gets **409** `اختار نوع الحساب الأول (PUT /api/users/me/account-type)` — it can fix that. `GET /api/academics/me` is the exception: it works for everyone and reports the type.
- **Only what is open.** Every list shows only what a new student could study right now: active universities, faculties, years and departments, and **published** subjects that have a published reference with a published lesson — never a draft. A subject the student **already** studies stays listed even after it is archived ("those who started continue").
- **Every choice can change at any time, and progress never moves.** University, faculty, year, department, subject, source type, academic year and instructor can all be changed. Progress is kept per lesson and per chapter of a subject, so it stays where it was — under the old university too — and is there again if the student comes back.

Common to every endpoint below:

- **Auth:** Bearer token (any role); the service applies the account-type rule above.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized: names come back as stored (`name` and the optional English `nameEn`).
- Ids are `int` route values (`{id:int}`); a non-numeric id is a routing 404 with an empty body.
- Common errors: **401** `غير مصرح لك بالوصول`; **403** / **409** as above.

---

### Universities, faculties, years, departments

```text
GET /api/academics/universities                    step 1
GET /api/academics/universities/{id}/faculties     step 2
GET /api/academics/faculties/{id}/years            step 3
GET /api/academics/years/{id}/departments          step 4
```

- **Request body:** none.
- **Success:** `200`, a list sorted by the admin's `sortOrder`, then name (years: by `sortOrder`, then teaching order Preparatory → Seventh).

Universities, faculties and departments are `CatalogItemResponse`:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 1, "name": "جامعة القاهرة", "nameEn": "Cairo University", "subjectCount": 24 },
    { "id": 3, "name": "جامعة عين شمس", "subjectCount": 11 }
  ]
}
```

Years are `CatalogYearResponse`:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 7, "kind": "Preparatory", "displayName": "الإعدادي", "hasDepartments": false, "subjectCount": 6 },
    { "id": 8, "kind": "First", "displayName": "First", "hasDepartments": true, "subjectCount": 9 }
  ]
}
```

| Field | Meaning |
|---|---|
| `subjectCount` | Subjects a **new** student could choose under it right now. For a department it includes the subjects the whole year shares. Use it to grey out or hide empty branches. |
| `nameEn` | Optional English name; absent when the admin set none. |
| `kind` | `Preparatory` \| `First` \| `Second` \| `Third` \| `Fourth` \| `Fifth` \| `Sixth` \| `Seventh`. |
| `displayName` | The admin's name for the year, or `kind` when none was set. Show this. |
| `hasDepartments` | **`false` → skip step 4**: the year's subjects are shared by every student of the year. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 404 | Faculties of a university that does not exist or is not active. | `الجامعة غير موجودة` |
| 404 | Years of a faculty that does not exist or is not active (or whose university is not). | `الكلية غير موجودة` |
| 404 | Departments of a year that does not exist or is not active. | `السنة غير موجودة` |

- **Frontend notes:**
  - `GET …/years/{id}/departments` answers `200` with `[]` for a year without departments; you will normally not call it at all, because `hasDepartments` already said so.
  - Archived structure disappears from these lists, but a student's saved profile still points at it ([`GET me`](#where-the-student-is)).

---

### A year's subjects

`GET /api/academics/years/{id}/subjects?departmentId=` — step 5.

| Name | Type | Required | Rules |
|---|---|---|---|
| `id` | int (route) | yes | An active year. |
| `departmentId` | int (query) | when the year has departments | The department's own subjects **plus** the ones the whole year shares. For a year without departments every subject is shared, so leave it out. |

- **Success:** `200`, a list of `CatalogSubjectResponse`:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 12, "title": "Electric Circuits 1", "description": "DC and AC circuit analysis", "departmentId": 4, "chapterCount": 8, "isEnrolled": true, "isCurrent": true },
    { "id": 15, "title": "Mathematics 1", "chapterCount": 10, "isEnrolled": false, "isCurrent": false }
  ]
}
```

| Field | Meaning |
|---|---|
| `departmentId` | Absent for a subject the whole year shares. |
| `chapterCount` | Chapters a learner may see (with a published lesson, not archived). |
| `isEnrolled` | The student already studies it. A subject archived since is still listed when this is `true`. |
| `isCurrent` | The subject the app opens on. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 404 | No such active year. | `السنة غير موجودة` |
| 400 | The year has departments and `departmentId` was not sent. | `السنة دي فيها أقسام، اختار القسم الأول` ("This year has departments; choose the department first") |

---

### A subject's references

`GET /api/academics/subjects/{id}/references` — steps 6–8: source type → academic year → instructor / reference.

- **Success:** `200`, a `SubjectReferencesResponse`: the references a student may study the subject from, plus the distinct source types, academic years and instructors among them, so the app asks **only the questions that have more than one answer**.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "subjectId": 12,
    "subjectTitle": "Electric Circuits 1",
    "references": [
      { "id": 31, "sourceType": "book", "title": "Engineering Circuit Analysis", "academicYear": 2026, "instructorName": "د. أحمد سامي", "instructorRole": "Doctor", "chapterCount": 8, "lessonCount": 42, "isChosen": true },
      { "id": 32, "sourceType": "slides", "title": "Lecture slides", "academicYear": 2026, "instructorName": "م. سارة علي", "instructorRole": "TA", "chapterCount": 8, "lessonCount": 30, "isChosen": false }
    ],
    "sourceTypes": ["book", "slides"],
    "academicYears": [2026],
    "instructors": [
      { "name": "د. أحمد سامي", "role": "Doctor" },
      { "name": "م. سارة علي", "role": "TA" }
    ]
  }
}
```

| Field | Meaning |
|---|---|
| `references[]` | Published references linked to the subject that have at least one visible lesson in it — plus the archived one the student already chose, if any. Sorted by the admin's order, then source type (book, slides, section), newest academic year, title. |
| `sourceType` | `book` \| `slides` \| `section`. |
| `instructorRole` | `Doctor` \| `TA`; absent when not recorded. `academicYear` and `instructorName` are absent when not recorded too. |
| `chapterCount` / `lessonCount` | Chapters and visible lessons this reference covers **in this subject**. |
| `isChosen` | The reference the student currently studies from. |
| `sourceTypes` / `academicYears` / `instructors` | The distinct values present. **If a list has one entry, skip that question.** When more than one Doctor, TA or reference remains after the questions, let the student pick the reference itself. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 404 | The subject is not open to new students and the student does not already study it (or it is a draft, or its university is not active). | `المادة غير موجودة` |

---

### Where the student is

`GET /api/academics/me` — everything the university home screen needs to resume. **Works for every account** (no account-type check), so the app can call it right after sign-in.

- **Success:** `200`, a `MyAcademicsResponse`:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "accountType": "UniversityStudent",
    "profile": {
      "universityId": 1,
      "universityName": "جامعة القاهرة",
      "facultyId": 2,
      "facultyName": "كلية الهندسة",
      "studyYearId": 8,
      "studyYearName": "First",
      "departmentId": 4,
      "departmentName": "كهرباء",
      "updatedAt": "2026-10-05T09:00:00"
    },
    "current": {
      "subjectId": 12,
      "subjectTitle": "Electric Circuits 1",
      "universityId": 1,
      "referenceId": 31,
      "referenceTitle": "Engineering Circuit Analysis",
      "sourceType": "book",
      "academicYear": 2026,
      "instructorName": "د. أحمد سامي",
      "isCurrent": true,
      "isAvailable": true,
      "chaptersCompleted": 3,
      "chapterCount": 8
    },
    "enrollments": [
      {
        "subjectId": 12,
        "subjectTitle": "Electric Circuits 1",
        "universityId": 1,
        "referenceId": 31,
        "referenceTitle": "Engineering Circuit Analysis",
        "sourceType": "book",
        "academicYear": 2026,
        "instructorName": "د. أحمد سامي",
        "isCurrent": true,
        "isAvailable": true,
        "chaptersCompleted": 3,
        "chapterCount": 8
      },
      {
        "subjectId": 15,
        "subjectTitle": "Mathematics 1",
        "universityId": 1,
        "isCurrent": false,
        "isAvailable": false,
        "chaptersCompleted": 2,
        "chapterCount": 10
      }
    ],
    "trackSelectionRequired": false
  }
}
```

| Field | Meaning |
|---|---|
| `accountType` | `Child` \| `UniversityStudent`; absent while not chosen. If it is not `UniversityStudent`, do not show the university journey. |
| `profile` | Where the student studies; **absent** until [`PUT me/profile`](#save-the-university-faculty-year-and-department). `studyYearName` is the year's display name. `departmentId` / `departmentName` are absent for a year without departments. |
| `current` | The enrolment the app opens on; absent when the student has not chosen a subject — ✨ or when the current enrolment is of the **other** account type (after a Platform admin changed the type; that enrolment is then listed with `isCurrent: false`). It is also the first item of `enrollments`. |
| `trackSelectionRequired` | ✨ Always present. `true` when the account has no current enrolment **of its own type** on any track (course tracks included) — nothing chosen yet, or the type was [changed by a Platform admin](#admin-change-a-learners-account-type). Show the chooser; every enrolment and its progress is still there, and choosing an old track again resumes it. |
| `enrollments[]` | Every university subject the student has studied, current first, then by title. |
| `referenceId` … `instructorName` | The chosen reference and what it fixes (source type, academic year, instructor). Absent until a reference is chosen. |
| `isAvailable` | `false` when the subject is a draft again or its university is suspended/archived. **The progress is kept and shown**; offer the student to choose again. (An archived subject stays available to those who started it.) |
| `chaptersCompleted` / `chapterCount` | Completed chapters (any route) / chapters a learner may see. |

- **Errors:** 401 only.

---

### Save the university, faculty, year and department

`PUT /api/academics/me/profile` — save (or change) where the student studies.

- **Request body:** `application/json`, type `SaveAcademicProfileRequest`.

| Field | Type | Required | Rules |
|---|---|---|---|
| `universityId` | int | yes | An active university. A missing value binds as `0` and fails the chain check. |
| `facultyId` | int | yes | An active faculty **of that university**. |
| `studyYearId` | int | yes | An active year **of that faculty**. |
| `departmentId` | int \| null | exactly when the year has departments | An active department of that year; **must be absent/`null`** for a year without departments. |

```json
{ "universityId": 1, "facultyId": 2, "studyYearId": 8, "departmentId": 4 }
```

- **Success:** `200`, message `تم حفظ اختيارك` ("Your choice was saved"), `data` = `AcademicProfileResponse` (the `profile` object of [`GET me`](#where-the-student-is); `updatedAt` here comes from the database, without `Z`).

```json
{
  "success": true,
  "message": "تم حفظ اختيارك",
  "data": {
    "universityId": 1,
    "universityName": "جامعة القاهرة",
    "facultyId": 2,
    "facultyName": "كلية الهندسة",
    "studyYearId": 8,
    "studyYearName": "First",
    "departmentId": 4,
    "departmentName": "كهرباء",
    "updatedAt": "2026-10-05T09:00:00.123"
  }
}
```

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or not JSON. | `صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة` |
| 400 | The university, faculty and year are not all active and do not belong to each other. | `الجامعة والكلية والسنة لازم يكونوا متاحين وتابعين لبعض` |
| 400 | The year has departments, and `departmentId` is missing or not an active department of it. | `السنة دي فيها أقسام، فلازم تختار قسم تابع لها` |
| 400 | The year has no departments, and a `departmentId` was sent. | `السنة دي من غير أقسام، فمتبعتش قسم` |
| 409 | Two saves raced; nothing was saved. Retry. | `تعذّر حفظ الاختيار بسبب طلب متزامن، برجاء إعادة المحاولة` |

- **Frontend notes:** Idempotent. Changing it later keeps every enrolment and all progress — the subjects list simply follows the new year/department.

---

### Study a subject from a reference

`PUT /api/academics/me/subjects/{id}` — study a subject; also **how the student switches subject or reference**.

Makes the subject current (any other enrolment stops being current) and records the reference, which fixes the source type, academic year and instructor in one choice. Calling it again with another `referenceId` switches reference; calling it for another subject switches subject. **Neither touches progress** — finishing a chapter from **any** reference completes it.

- **Path:** `id` — the subject (int).
- **Request body:** `application/json`, type `ChooseSubjectRequest`. **Send at least `{}`**: an empty body is a framework 400.

| Field | Type | Required | Rules |
|---|---|---|---|
| `referenceId` | int \| null | no | A **published** reference linked to this subject — or the archived one the student already studies from, which they may keep. **Omitted or `null` keeps the current reference** (none on a first enrolment). |

```json
{ "referenceId": 31 }
```

- **Success:** `200`, message `تم حفظ اختيارك`, `data` = the subject's `AcademicEnrollmentResponse` (as in `enrollments[]` of [`GET me`](#where-the-student-is)), now with `isCurrent: true`.

```json
{
  "success": true,
  "message": "تم حفظ اختيارك",
  "data": {
    "subjectId": 12,
    "subjectTitle": "Electric Circuits 1",
    "universityId": 1,
    "referenceId": 31,
    "referenceTitle": "Engineering Circuit Analysis",
    "sourceType": "book",
    "academicYear": 2026,
    "instructorName": "د. أحمد سامي",
    "isCurrent": true,
    "isAvailable": true,
    "chaptersCompleted": 3,
    "chapterCount": 8
  }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | No body at all. | `صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة` |
| 404 | The subject is not open to new students and the student does not already study it (a draft, another audience's track, a suspended university). | `المادة غير موجودة` |
| 400 | `referenceId` is not a published reference of this subject (nor the archived one already chosen). | `المرجع ده مش متاح للمادة دي` ("This reference isn't available for this subject") |
| 409 | Two taps raced; nothing was saved. Retry. | `تعذّر حفظ الاختيار بسبب طلب متزامن، برجاء إعادة المحاولة` |

- **Frontend notes:**
  - Idempotent: the same subject and reference again changes nothing.
  - Then open the chapter map with `GET /api/content/chapters?trackId={id}`; its `chosenReferenceId` and each chapter's `references[].isChosen` say which tab to open first.
  - Kids-track and original courses are chosen through [`PUT /api/content/learner-type`](#choose), not here; this endpoint only accepts subjects of a university.

---

## University academics (admin)

✨ **The whole section is new on 2026-10-05.** Controller: `AcademicsAdminController` (`ElectroWorld/Controllers/Content/AcademicsAdminController.cs`, route `api/admin/academics`), backed by `ContentBL.Services.AcademicAdminService`; University-admin assignment by `UsersBL.Services.AdminDirectoryService`. DTOs: `ContentBL/DTOs/AcademicDtos.cs`. Success bodies use the envelope; failures are mapped by result code (404 / 409 / 403 / 400).

The structure: **University → Faculty → Year → Department → Subject → Reference.** Chapters (levels) and lessons of a subject are managed with the existing [Content](#content) endpoints: create a level with `trackId` = the subject id, and a lesson with `referenceId`.

**Who may do what:**

| | Platform admin (`Admin`) | University admin (`UniversityAdmin`) |
|---|---|---|
| Create a university, edit it, change its status, delete it, assign or remove its admins | yes | — (**403** `ليس لديك صلاحية`) |
| List universities | every one | their own |
| Faculties, years, departments, subjects, references | every university | own university only |
| A reference linked to subjects of **more than one** university (`isShared`) | edits it | — (reads as 404) |

Rules that apply to every endpoint below:

- **Auth:** roles: any admin — `[Authorize(Roles = AppRoles.AnyAdmin)]`. Anyone else gets **403** `ليس لديك صلاحية`.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json` on writes. Not localized.
- **Something in another university is a 404, never a 403** — with the same message as an id that does not exist.
- **Nothing with students under it is deleted.** Every delete answers **409** with a message saying to archive (or suspend) instead. Delete is for structure nobody has used yet. ✨ The 409's [`code`](#error-codes) says why: `InUse` (something or someone is still under it — offer archive, or remove what is under it), `HasLearners` (students started it — offer archive); every other 409 here (a duplicate, an archived university) is `Conflict`.
- **An `Archived` university is closed to new content.** Creating a faculty, year, department, subject or reference under it, or linking a reference to one of its subjects, answers **409** `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` ("This university is archived and closed to new content — set it back to Active first"). Edits, status changes and deletes still work. A `Suspended` university stays open: content can be prepared while it is hidden.
- **Names:** `name` / `title` are required and trimmed: blank → 400 `الاسم مطلوب`; too long → 400 `الاسم لا يتجاوز 200 حرف` (`300` for a reference title). Optional English names (`nameEn`) and descriptions are trimmed, and blank becomes absent.
- **Status values** are matched case-insensitively and returned in their canonical spelling.
- **Status changes of a faculty, year or department** return the envelope **without `data`**; re-read the list afterwards. Status changes of a university, subject or reference return the updated object.
- **A faculty, year or department id that does not exist answers 404**, for the Platform admin too (fixed 2026-10-05; covered by `HardeningTests.AMissingFacultyYearOrDepartmentIs404_EvenForThePlatformAdmin`).

---

### Universities (Platform admin)

| Method | Route | Who | Body | Success message |
|---|---|---|---|---|
| `GET` | `/api/admin/academics/universities` | Any admin | — | `تمت العملية بنجاح` |
| `POST` | `/api/admin/academics/universities` | Platform admin | `CreateUniversityRequest` | `تم إنشاء الجامعة` |
| `PUT` | `/api/admin/academics/universities/{id}` | Platform admin | `UpdateUniversityRequest` | `تم تعديل الجامعة` |
| `PATCH` | `/api/admin/academics/universities/{id}/status` | Platform admin | `SetStatusRequest` | `تم تغيير حالة الجامعة` |
| `DELETE` | `/api/admin/academics/universities/{id}` | Platform admin | — | `تم مسح الجامعة` (no `data`) |

**`GET`** returns every university for the Platform admin and only their own for a University admin, sorted by `sortOrder`, then name. **`POST`, `PUT` and `PATCH`** return the university.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 1, "code": "cairo-university", "name": "جامعة القاهرة", "nameEn": "Cairo University", "status": "Active", "sortOrder": 0, "facultyCount": 3, "subjectCount": 24 }
  ]
}
```

| Field | Meaning |
|---|---|
| `code` | Stable machine name, unique. Fixed at creation (not editable). |
| `status` | `Active` (visible to students), `Suspended` (every subject hidden from students at once; progress kept; reversible; still open to new content), `Archived` (retired: hidden like Suspended, **and closed to new content** — 409 on every create under it). |
| `facultyCount` / `subjectCount` | Faculties, and subjects of every status. |

Request bodies:

| Body | Field | Type | Required | Rules |
|---|---|---|---|---|
| `CreateUniversityRequest` | `code` | string | yes | Trimmed and lower-cased, then **3–40 characters of `a-z`, `0-9` and `-`**, not starting or ending with `-`. Unique. |
| | `name` | string | yes | ≤ 200. |
| | `nameEn` | string \| null | no | |
| | `sortOrder` | int | no | Default `0`. |
| `UpdateUniversityRequest` | `name`, `nameEn`, `sortOrder` | as above | | A full replacement: an omitted `nameEn` is cleared and an omitted `sortOrder` becomes `0`. |
| `SetStatusRequest` | `status` | string | yes | `Active` \| `Suspended` \| `Archived`. |

```json
{ "code": "cairo-university", "name": "جامعة القاهرة", "nameEn": "Cairo University", "sortOrder": 0 }
```

```json
{ "status": "Suspended" }
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | `code` does not match the pattern. | `الكود لازم يكون من 3 لـ 40 حرف إنجليزي صغير أو رقم أو -` |
| 400 | `name` blank or too long. | `الاسم مطلوب` / `الاسم لا يتجاوز 200 حرف` |
| 400 | Unknown status. | `الحالة لازم تكون واحدة من: Active, Suspended, Archived` |
| 403 | A University admin calling `POST`, `PUT`, `PATCH` or `DELETE`. | `ليس لديك صلاحية` |
| 404 | No such university. | `الجامعة غير موجودة` |
| 409 | `POST`: the code is taken. | `فيه جامعة بنفس الكود` |
| 409 | `DELETE`: it has faculties, subjects or students. ✨ `code: "InUse"`. | `الجامعة فيها محتوى أو طلاب، فمينفعش تتمسح. أوقفها (Suspended) أو أرشفها بدل كده.` |

- **Frontend notes:** A new university is `Active` but invisible to students until it has a published subject with a published reference that has a published lesson. Suspending is the safe way to take a university off the app: its students' progress returns with it.

---

### University admins

| Method | Route | Who | Body | Success message |
|---|---|---|---|---|
| `GET` | `/api/admin/academics/universities/{id}/admins` | Platform admin | — | `تمت العملية بنجاح` |
| `POST` | `/api/admin/academics/universities/{id}/admins` | Platform admin | `{ "email": "…" }` | `تم تعيين أدمن الجامعة` |
| `DELETE` | `/api/admin/academics/universities/{id}/admins/{userId}` | Platform admin | — | `تم إلغاء تعيين الأدمن` (no `data`) |

`GET` returns the list, oldest assignment first; `POST` returns the one admin:

```json
{
  "success": true,
  "message": "تم تعيين أدمن الجامعة",
  "data": { "userId": "c7a1d2e3-5f60-4b71-8c92-a3b4c5d6e7f8", "fullName": "Dr. Hany Mostafa", "email": "hany@cu.edu.eg", "assignedAt": "2026-10-05T09:30:00Z" }
}
```

**`POST`** makes an **existing, active** account (found by its email, trimmed) the admin of this university: its role becomes `UniversityAdmin`. **Only a `Parent` (staff) account, or an account that already is a University admin, qualifies** — a learner account is refused, so one mistyped email can neither hand a child's account admin rights nor end a student's learning account. One university per admin. Assigning the same account to the same university again succeeds and changes nothing. The role travels in the access token, so it applies from the account's **next sign-in**; a token already issued keeps its old role until it expires (15 minutes by default).

**`DELETE`** removes the assignment (`userId` is a GUID route value). An account left with no university becomes a `Parent` account again.

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | `email` missing or blank. | `بيانات الطلب غير صحيحة في الحقول: email` |
| 400 | No account has this email. | `مفيش حساب بالإيميل ده. الشخص لازم يسجّل الأول.` |
| 400 | The account is a Platform admin. | `الحساب ده أدمن المنصة بالفعل وعنده كل الصلاحيات.` |
| 400 | The account is a learner account (role `Child`). | `الحساب ده حساب متعلم. أدمن الجامعة لازم يكون حساب منفصل لولي أمر أو موظف، مش حساب طالب.` |
| 400 | The account is inactive. | `الحساب ده موقوف.` |
| 400 | The account is already the admin of another university. | `الحساب ده أدمن لجامعة تانية بالفعل. كل أدمن لجامعة واحدة.` |
| 403 | A University admin calling any of these. | `ليس لديك صلاحية` |
| 404 | `GET` / `POST`: no such university. | `الجامعة غير موجودة` |
| 404 | `DELETE`: that account is not an admin of this university. | `الأدمن ده مش مربوط بالجامعة دي` |

- **Frontend notes:** A University admin needs a separate staff account: ask the person to register one (as a parent account) before assigning it.

---

### Faculties

| Method | Route | Body | Success message |
|---|---|---|---|
| `GET` | `/api/admin/academics/universities/{id}/faculties` | — | `تمت العملية بنجاح` |
| `POST` | `/api/admin/academics/universities/{id}/faculties` | `SaveFacultyRequest` | `تم إضافة الكلية` |
| `PUT` | `/api/admin/academics/faculties/{id}` | `SaveFacultyRequest` | `تم تعديل الكلية` |
| `PATCH` | `/api/admin/academics/faculties/{id}/status` | `SetStatusRequest` (`Active` \| `Archived`) | `تم تغيير حالة الكلية` (no `data`) |
| `DELETE` | `/api/admin/academics/faculties/{id}` | — | `تم مسح الكلية` (no `data`) |

`SaveFacultyRequest`: `name` (string, required, ≤ 200, unique within the university), `nameEn` (optional), `sortOrder` (int, default `0`; omitted on `PUT` resets it to `0`).

```json
{ "name": "كلية الهندسة", "nameEn": "Faculty of Engineering", "sortOrder": 1 }
```

`FacultyResponse` (every status is listed, sorted by `sortOrder`, then name):

```json
{
  "success": true,
  "message": "تم إضافة الكلية",
  "data": { "id": 2, "universityId": 1, "name": "كلية الهندسة", "nameEn": "Faculty of Engineering", "status": "Active", "sortOrder": 1, "yearCount": 0 }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | `name` blank or too long; unknown status. | `الاسم مطلوب` / `الحالة لازم تكون Active أو Archived` |
| 404 | No such university (list, create) or faculty — or one outside a University admin's university. | `الجامعة غير موجودة` / `الكلية غير موجودة` |
| 409 | Another faculty of the university has this name. | `فيه كلية بنفس الاسم في الجامعة دي` |
| 409 | `POST` under an archived university. | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 409 | `DELETE`: it has years or students. ✨ `code: "InUse"`. | `الكلية فيها سنين دراسية أو طلاب، فمينفعش تتمسح. أرشفها بدل كده.` |

---

### Years of study

| Method | Route | Body | Success message |
|---|---|---|---|
| `GET` | `/api/admin/academics/faculties/{id}/years` | — | `تمت العملية بنجاح` |
| `POST` | `/api/admin/academics/faculties/{id}/years` | `SaveStudyYearRequest` | `تم إضافة السنة` |
| `PUT` | `/api/admin/academics/years/{id}` | `SaveStudyYearRequest` | `تم تعديل السنة` |
| `PATCH` | `/api/admin/academics/years/{id}/status` | `SetStatusRequest` (`Active` \| `Archived`) | `تم تغيير حالة السنة` (no `data`) |
| `DELETE` | `/api/admin/academics/years/{id}` | — | `تم مسح السنة` (no `data`) |

`SaveStudyYearRequest`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `kind` | string | yes | `Preparatory` \| `First` \| `Second` \| `Third` \| `Fourth` \| `Fifth` \| `Sixth` \| `Seventh`, any case. **Once each per faculty.** On `PUT`, an unrecognised value is ignored (the year keeps its kind). |
| `name` | string \| null | no | A display name (e.g. `الإعدادي`). Absent → the `kind` is displayed. On `PUT`, omitted clears it. |
| `hasDepartments` | bool | no | Whether its students choose a department. A Preparatory year usually does not, and its subjects are then shared by every student. Missing binds as `false`. |
| `sortOrder` | int \| null | no | `POST`: defaults to the kind's teaching rank (Preparatory 0, First 1 …). `PUT`: omitted keeps the current value. |

```json
{ "kind": "Preparatory", "name": "الإعدادي", "hasDepartments": false }
```

`StudyYearResponse` (sorted by `sortOrder`, then teaching order):

```json
{
  "success": true,
  "message": "تم إضافة السنة",
  "data": { "id": 7, "facultyId": 2, "kind": "Preparatory", "displayName": "الإعدادي", "hasDepartments": false, "status": "Active", "sortOrder": 0, "departmentCount": 0, "subjectCount": 0 }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | `POST`: unknown `kind`. | `السنة لازم تكون واحدة من: Preparatory, First, Second, Third, Fourth, Fifth, Sixth, Seventh` |
| 400 | Unknown status. | `الحالة لازم تكون Active أو Archived` |
| 404 | No such faculty (list, create) or year, or one outside a University admin's university. | `الكلية غير موجودة` / `السنة غير موجودة` |
| 409 | The faculty already has a year of this kind. | `السنة دي موجودة بالفعل في الكلية` |
| 409 | `POST` under an archived university. | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 409 | `PUT` with `hasDepartments: false` on a year that has departments. | `السنة دي فيها أقسام، أرشفها الأول قبل ما تلغي الأقسام` |
| 409 | `DELETE`: it has departments, subjects or students. ✨ `code: "InUse"`. | `السنة فيها أقسام أو مواد أو طلاب، فمينفعش تتمسح. أرشفها بدل كده.` |

- **Frontend notes:** `PUT` is a full replacement of `name` and `hasDepartments`: send the current values back.

---

### Departments

| Method | Route | Body | Success message |
|---|---|---|---|
| `GET` | `/api/admin/academics/years/{id}/departments` | — | `تمت العملية بنجاح` |
| `POST` | `/api/admin/academics/years/{id}/departments` | `SaveDepartmentRequest` | `تم إضافة القسم` |
| `PUT` | `/api/admin/academics/departments/{id}` | `SaveDepartmentRequest` | `تم تعديل القسم` |
| `PATCH` | `/api/admin/academics/departments/{id}/status` | `SetStatusRequest` (`Active` \| `Archived`) | `تم تغيير حالة القسم` (no `data`) |
| `DELETE` | `/api/admin/academics/departments/{id}` | — | `تم مسح القسم` (no `data`) |

`SaveDepartmentRequest`: `name` (required, ≤ 200, unique within the year), `nameEn` (optional), `sortOrder` (default `0`).

```json
{ "name": "كهرباء", "nameEn": "Electrical Engineering", "sortOrder": 1 }
```

`DepartmentResponse`:

```json
{
  "success": true,
  "message": "تم إضافة القسم",
  "data": { "id": 4, "studyYearId": 8, "name": "كهرباء", "nameEn": "Electrical Engineering", "status": "Active", "sortOrder": 1, "subjectCount": 0 }
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | `POST` to a year without departments. | `السنة دي من غير أقسام. فعّل الأقسام للسنة الأول.` |
| 400 | `name` blank or too long; unknown status. | `الاسم مطلوب` / `الحالة لازم تكون Active أو Archived` |
| 404 | No such year (list, create) or department, or one outside a University admin's university. | `السنة غير موجودة` / `القسم غير موجود` |
| 409 | Another department of the year has this name. | `فيه قسم بنفس الاسم في السنة دي` |
| 409 | `POST` under an archived university. | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 409 | `DELETE`: it has subjects or students. ✨ `code: "InUse"`. | `القسم فيه مواد أو طلاب، فمينفعش يتمسح. أرشفه بدل كده.` |

---

### Subjects

| Method | Route | Body | Success message |
|---|---|---|---|
| `GET` | `/api/admin/academics/years/{id}/subjects?departmentId=` | — | `تمت العملية بنجاح` |
| `POST` | `/api/admin/academics/years/{id}/subjects` | `CreateSubjectRequest` | `تم إضافة المادة` |
| `PUT` | `/api/admin/academics/subjects/{id}` | `UpdateSubjectRequest` | `تم تعديل المادة` |
| `PATCH` | `/api/admin/academics/subjects/{id}/status` | `SetStatusRequest` (`Draft` \| `Published` \| `Archived`) | `تم تغيير حالة المادة` |
| `DELETE` | `/api/admin/academics/subjects/{id}` | — | `تم مسح المادة` (no `data`) |

A subject is a university **track** whose levels are its chapters (`usesChapters: true`, self-declared chapter skip allowed). **It is created as a `Draft`**: nothing reaches students until an admin publishes it **and** it has a published reference with a published lesson.

`GET` lists the year's subjects of **every** status. Without `departmentId`, every subject of the year; with it, only that department's own subjects (the shared ones have no department).

Request bodies:

| Body | Field | Type | Required | Rules |
|---|---|---|---|---|
| `CreateSubjectRequest` | `title` | string | yes | ≤ 200. **Unique within its year and department** — it is the key an import matches on. |
| | `description` | string \| null | no | |
| | `departmentId` | int \| null | no | A department **of this year**. Leave it empty for a subject the whole year shares. |
| | `code` | string \| null | no | Same pattern as a university code; unique. Generated (`subj-` + 12 hex characters) when omitted. |
| `UpdateSubjectRequest` | `title`, `description` | as above | | A full replacement; the department and code are fixed. |

```json
{ "title": "Electric Circuits 1", "description": "DC and AC circuit analysis", "departmentId": 4 }
```

`SubjectResponse`:

```json
{
  "success": true,
  "message": "تم إضافة المادة",
  "data": {
    "id": 12,
    "code": "subj-3f9a1c0b2d4e",
    "title": "Electric Circuits 1",
    "description": "DC and AC circuit analysis",
    "universityId": 1,
    "studyYearId": 8,
    "departmentId": 4,
    "status": "Draft",
    "isVisibleToStudents": false,
    "chapterCount": 0,
    "referenceCount": 0,
    "enrolledLearners": 0
  }
}
```

| Field | Meaning |
|---|---|
| `status` | `Draft` (only its admins see it), `Published` (students see it, once it has published content), `Archived` (hidden from new students; those who started continue). |
| `isVisibleToStudents` | **What a student's subject list actually checks:** `Published`, in an active university, with at least one `Published` reference that has a published lesson in a non-archived chapter of this subject. Show it next to `status` so "published but invisible" is obvious. |
| `chapterCount` / `referenceCount` / `enrolledLearners` | Every chapter (any state), linked references, enrolled students. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | `title` blank or too long. | `الاسم مطلوب` / `الاسم لا يتجاوز 200 حرف` |
| 400 | `departmentId` is not a department of this year. | `القسم ده مش تابع للسنة دي` |
| 400 | `code` does not match the pattern. | `الكود لازم يكون من 3 لـ 40 حرف إنجليزي صغير أو رقم أو -` |
| 400 | Unknown status. | `الحالة لازم تكون Draft أو Published أو Archived` |
| 404 | No such year (list, create) or subject — including a non-university track — or one outside a University admin's university. | `السنة غير موجودة` / `المادة غير موجودة` |
| 409 | `POST` under an archived university. | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 409 | Same title in the same year and department. | `فيه مادة بنفس الاسم في نفس السنة والقسم` |
| 409 | The code is taken. | `فيه مادة بنفس الكود` |
| 409 | `PATCH` back to `Draft` while students are enrolled. ✨ `code: "HasLearners"`. | `فيه طلاب بيدرسوا المادة دي، فمينفعش ترجع مسودة. أرشفها بدل كده.` |
| 409 | `DELETE`: it has chapters, references or students. ✨ `code: "InUse"`. | `المادة فيها شابترات أو مراجع أو طلاب، فمينفعش تتمسح. أرشفها بدل كده.` |

---

### References

A **reference** is one source a subject is taught from: a book, a set of slides, or section sheets — for one academic year and one instructor. Lessons point at it (`referenceId`), and a student studies a subject from one reference at a time; finishing any reference completes the chapter.

| Method | Route | Body | Success message |
|---|---|---|---|
| `GET` | `/api/admin/academics/subjects/{id}/references` | — | `تمت العملية بنجاح` |
| `POST` | `/api/admin/academics/subjects/{id}/references` | `SaveReferenceRequest` | `تم إضافة المرجع` |
| `POST` | `/api/admin/academics/subjects/{id}/references/{referenceId}` | — | `تم ربط المرجع بالمادة` |
| `DELETE` | `/api/admin/academics/subjects/{id}/references/{referenceId}` | — | `تم فصل المرجع عن المادة` (no `data`) |
| `PUT` | `/api/admin/academics/references/{id}` | `SaveReferenceRequest` | `تم تعديل المرجع` |
| `PATCH` | `/api/admin/academics/references/{id}/status` | `SetStatusRequest` (`Draft` \| `Published` \| `Archived`) | `تم تغيير حالة المرجع` |
| `DELETE` | `/api/admin/academics/references/{id}` | — | `تم مسح المرجع` (no `data`) |

**Create** (`POST …/subjects/{id}/references`) makes a reference **as a `Draft`**, owned by the subject's university, and links it to the subject. **Link** (`POST …/subjects/{id}/references/{referenceId}`) uses an existing reference in another subject too — one book, stored once, used by several. Linking it to a subject of **another university** makes it **shared** (`isShared: true`, no owner): from then on only the Platform admin may edit it, and in practice only the Platform admin can make that link. Linking a reference that is already linked returns it, unchanged. **Unlink** removes the link only.

`SaveReferenceRequest`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `sourceType` | string | yes | `book` \| `slides` \| `section`. Also accepted: `books`; `slide`, `lecture`, `lectures`; `sections`, `tutorial`, `tutorials`; and the Arabic `كتاب`, `كتب`, `سلايدات`, `محاضرات`, `سكشن`, `سكاشن`. Returned as the canonical value. |
| `title` | string | yes | ≤ 300. |
| `academicYear` | int (`short`) \| null | no | 2000–2100. |
| `instructorName` | string \| null | no | ≤ 150. |
| `instructorRole` | string \| null | no | `Doctor` \| `TA`, any case. |

A reference is **unique within a subject** by source type + title + academic year + instructor name: the 2027 edition, or another Doctor's slides, is a new reference; a second "2026 book by Dr X" is a 409 naming the first.

```json
{ "sourceType": "book", "title": "Engineering Circuit Analysis", "academicYear": 2026, "instructorName": "د. أحمد سامي", "instructorRole": "Doctor" }
```

`ReferenceResponse`:

```json
{
  "success": true,
  "message": "تم إضافة المرجع",
  "data": {
    "id": 31,
    "sourceType": "book",
    "title": "Engineering Circuit Analysis",
    "academicYear": 2026,
    "instructorName": "د. أحمد سامي",
    "instructorRole": "Doctor",
    "status": "Draft",
    "lessonCount": 0,
    "publishedLessonCount": 0,
    "isShared": false,
    "ownerUniversityId": 1
  }
}
```

| Field | Meaning |
|---|---|
| `status` | `Draft` (its lessons are invisible to students even when published), `Published`, `Archived` (hidden from new students; those who chose it may keep it). |
| `lessonCount` / `publishedLessonCount` | Lessons taken from it **in this subject** (for `PUT` and `PATCH`: in the first subject it is linked to). |
| `isShared` | Linked to subjects of more than one university — only the Platform admin edits it. |
| `ownerUniversityId` | The university that owns it; absent once shared. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | Unknown `sourceType`. | `نوع المرجع لازم يكون book أو slides أو section` |
| 400 | `title` blank or longer than 300. | `الاسم مطلوب` / `الاسم لا يتجاوز 300 حرف` |
| 400 | `academicYear` outside 2000–2100. | `السنة الأكاديمية لازم تكون بين 2000 و 2100` |
| 400 | `instructorName` longer than 150. | `اسم المحاضر لا يتجاوز 150 حرف` |
| 400 | `instructorRole` not `Doctor` or `TA`. | `دور المحاضر لازم يكون Doctor أو TA` |
| 400 | Unknown status. | `الحالة لازم تكون Draft أو Published أو Archived` |
| 404 | No such subject (or a non-university track, or another university's). | `المادة غير موجودة` |
| 404 | No such reference, or one the caller may not manage (another university's, or shared — for a University admin). | `المرجع غير موجود` |
| 404 | Unlink: the reference is not linked to this subject. | `المرجع مش مربوط بالمادة دي` |
| 409 | Create or link under an archived university. | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 409 | Create: the subject already has this reference. | `المرجع ده موجود بالفعل في المادة (رقم 31)` |
| 409 | Link: the subject already has a reference with the same data. | `المادة فيها مرجع بنفس البيانات بالفعل (رقم 31)` |
| 409 | Update: another reference of one of its subjects has the same data. | `فيه مرجع بنفس البيانات في نفس المادة (رقم 31)` |
| 409 | Unlink: the subject has lessons from this reference. ✨ `code: "InUse"`. | `المادة فيها دروس من المرجع ده. أرشف المرجع بدل ما تفصله.` |
| 409 | `PATCH` back to `Draft` while students study from it. ✨ `code: "HasLearners"`. | `فيه طلاب بيدرسوا من المرجع ده، فمينفعش يرجع مسودة. أرشفه بدل كده.` |
| 409 | `DELETE`: students started it (checked first). ✨ `code: "HasLearners"`. | `فيه طلاب بدأوا المرجع ده، فمينفعش يتمسح. أرشفه بدل كده.` |
| 409 | `DELETE`: it still has lessons, but no learners. ✨ `code: "InUse"`. | `المرجع فيه دروس. امسح الدروس الأول أو أرشف المرجع.` |

- **Frontend notes:**
  - Editing a reference's `sourceType` updates the source of every lesson taken from it, so the chapter map's tabs follow.
  - A subject only becomes visible to students when **one of its references is `Published`** and has a published lesson: publish the reference as well as the subject and the lessons.

---

## Content import (admin)

✨ **The whole section is new on 2026-10-05.** Controller: `ImportsAdminController` (`ElectroWorld/Controllers/Content/ImportsAdminController.cs`, route `api/admin/imports`), backed by `ContentBL/Import/ImportService.cs` (upload, preview, edits), `ImportProcessor` + the `ImportProcessingWorker` background job (reading), and `ImportApprover` (approval). DTOs: `ContentBL/DTOs/ImportDtos.cs`. Feature write-up: `docs/features/content-import.md`.

**What it does.** An admin uploads a PDF, a ZIP, or a whole folder of PDFs (a book, the Doctor's slides, the TA's section sheets). The server checks it, reads it **in the background** and proposes the whole structure — subject, references, chapters, the lessons each chapter will become, and the questions printed in the book. The admin reviews that preview **next to the original pages**, fixes what the machine got wrong, and approves. **Approval only ever creates Drafts**: Draft subjects and references, chapters with Draft lessons, and inactive quizzes of inactive questions. Nothing reaches a student until an admin publishes it with the existing endpoints.

✨ **New on 2026-10-06:** files too large for one request go through [resumable uploads](#resumable-upload-large-files) (`…/uploads`); a Google Drive folder can be the source ([Import from Google Drive](#import-from-google-drive-admin)); `generateQuestions` asks the AI to propose questions too; scanned pages are read by **OCR**; and [`POST …/{id}/retry-quizzes`](#retry-the-quizzes-of-an-approved-import) finishes an approval whose quiz step failed.

**Status flow** (`ImportJobStatuses`):

```
POST /api/admin/imports ────────────────────┐
POST …/uploads/{uploadId}/complete ─────────┼──► Queued ──(worker)──► Processing ──► ReadyForReview ──(approve)──► Approved
POST …/drive-sources/{id}/import ──► Fetching ┘                              │                 │
                                       └──► Failed                            └──► Failed       └──(cancel)──► Cancelled
```

| `status` | Meaning | What the dashboard does |
|---|---|---|
| `Fetching` | ✨ A Drive import downloading its files in the background; `progress` counts them. `Failed` if none could be downloaded. | Show the progress. Cancel is allowed. |
| `Queued` | Uploaded and checked; waiting for the worker (it looks every `Import:ProcessingIntervalSeconds`, 10 s by default). | Show "reading…". Cancel is allowed. |
| `Processing` | Being read. | Same. Wait for `importStatusChanged`. |
| `ReadyForReview` | At least one file was read. **The only state in which the preview can be edited or approved.** | Open the review screen. |
| `Failed` | No file could be read (`error` says so), or reading crashed. Each file's own `error` says why. | Show the reasons; cancel and re-upload. |
| `Approved` | Content created as Drafts. Final. | Link to the subjects / lessons to publish them. |
| `Cancelled` | Cancelled; its uploaded originals are deleted. Final. | — |

**Who may do what:**

| | Platform admin | University admin |
|---|---|---|
| Import into a university | every university | own university only |
| Import into the kids track (`trackId` of the kids track) | yes | — (**404**) |
| See, edit, approve, cancel an import; download an original | every import | imports of their own university |

Common to every endpoint below:

- **Auth:** roles: any admin — `[Authorize(Roles = AppRoles.AnyAdmin)]`; anyone else gets **403** `ليس لديك صلاحية`. An import of another university reads as **404** `الاستيراد غير موجود`, exactly like one that does not exist.
- **Headers / language:** `Authorization: Bearer <accessToken>`. Not localized. Bodies are the envelope (except the original PDF).
- **Edits are allowed only while `ReadyForReview`.** In any other state every edit answers **409** `التعديل متاح بس والاستيراد جاهز للمراجعة` ("Editing is only available while the import is ready for review"). Each edit returns the **whole updated preview** (`ImportJobResponse`), except the question edit, which returns the question.
- **Real-time:** when reading finishes (`ReadyForReview` or `Failed`), the admin who uploaded it receives `importStatusChanged` on `/hubs/learner` ([SignalR](#real-time-updates-signalr)). ✨ A Drive import also announces the end of its download (`Queued`, or `Failed` when nothing could be fetched), and an automatic Drive sync its automatic approval (`Approved`, or `ReadyForReview` with the reason when it could not be approved). Polling `GET /api/admin/imports/{id}` works too.

---

### Upload and queue an import

`POST /api/admin/imports` — `multipart/form-data`.

- **Request body:** a multipart form (`ImportUploadForm` → `CreateImportRequest`).

| Field | Type | Required | Rules |
|---|---|---|---|
| `files` | file, repeated | yes | One PDF, **one** ZIP, or many PDFs (a folder). The type of every file is decided **from its content** (`%PDF-` / `PK\x03\x04`), never from its extension. A file that is not a PDF is kept in the list as `Skipped` with its reason. |
| `paths` | string, repeated (`paths[i]` for `files[i]`) | no | Each file's path **inside the uploaded folder**, e.g. `Circuits 1/Books/2026 Dr Ahmed/book.pdf`. When missing or blank, the part's file name is used. This is how each file is placed (below). |
| `acknowledgeRights` | bool | **yes, must be `true`** | The admin confirms they have the right to use the content. Who and when is recorded with the import (`rightsAcknowledgedAt`). |
| `universityId` | int | one of `universityId` / `trackId` | The target university. |
| `facultyId` | int | no | Must belong to the university. Optional when the folder levels name it. |
| `studyYearId` | int | no | Must belong to the university (and to `facultyId` when sent). **Needed to create new subjects** — or name the year in the folder path. |
| `departmentId` | int | no | Must belong to `studyYearId`. |
| `trackId` | int | one of `universityId` / `trackId` | A known target instead of matching by name: a university subject, or the kids track (Platform admin only). The import's university is then the subject's. |
| `chapterCount` | int | no | How many chapters each book has — tried first when splitting (clamped 1–200). |
| `lessonPages` | int | no | Pages per lesson when a chapter has no sub-headings. Default **4** (clamped 1–50). |
| `extractImages` | bool | no | Default **`true`**: pictures of at least 120 px become protected lesson images on approval. |
| `subjectTitle` | string | no | Default subject for files whose path does not name one (a single loose PDF). |
| `sourceType` | string | no | Default `book` \| `slides` \| `section` (aliases as for [references](#references)). |
| `referenceTitle` | string | no | Default reference title (beats the file-name fallback). |
| `academicYear` | int | no | Default academic year. |
| `instructorName` | string | no | Default instructor. |
| `instructorRole` | string | no | Default `Doctor` \| `TA`. |
| `generateQuestions` | bool | no | ✨ Default **`false`**. `true` = also propose **AI-generated** questions from each chapter's text (up to `Import:GeneratedQuestionsPerChapter`, 5, per chapter and `Import:MaxGeneratedQuestionsPerImport`, 150, per import; chapters with too little text are skipped). They are drafts with `origin: "Generated"` and `answerSource: "Ai"`, reviewed like the printed ones. |

**How a path places a file** (`ImportPathParser`):

```
[University / Faculty / Year / Department /] Subject / Books|Slides|Sections / Reference folder / file.pdf
```

- The **type folder** is the anchor, in English or Arabic: `Books` / `كتب`, `Slides` / `Lectures` / `محاضرات`, `Sections` / `سكاشن`. The folder before it is the **subject**; the one after it is the **reference**, whose name carries the year and instructor: `Circuit Analysis (2026, Dr Ahmed Samy)`, `2027 - م. سارة علي`.
- Instructor markers: `Dr` / `Prof` / `د.` / `دكتور` → Doctor; `Eng` / `TA` / `م.` / `مهندس` / `معيد` → TA.
- The form's default fields fill in whatever the path did not say.

```
POST /api/admin/imports
Authorization: Bearer eyJhbGciOi...
Content-Type: multipart/form-data; boundary=----b

------b
Content-Disposition: form-data; name="acknowledgeRights"

true
------b
Content-Disposition: form-data; name="universityId"

1
------b
Content-Disposition: form-data; name="studyYearId"

8
------b
Content-Disposition: form-data; name="files"; filename="book.pdf"
Content-Type: application/pdf

<binary>
------b
Content-Disposition: form-data; name="paths"

Electric Circuits 1/Books/Engineering Circuit Analysis (2026, Dr Ahmed Samy)/book.pdf
------b
Content-Disposition: form-data; name="files"; filename="week1.pdf"
Content-Type: application/pdf

<binary>
------b
Content-Disposition: form-data; name="paths"

Electric Circuits 1/Slides/Lecture slides (2026, م. سارة علي)/week1.pdf
------b--
```

- **Success:** `200`, message `تم الرفع وجاري قراءة الملفات` ("Uploaded; the files are being read"), `data` = the import (`ImportJobResponse`, [below](#the-preview)) with `status: "Queued"`, its files `Pending` (or `Skipped`) and no chapters yet. `sourceKind` is `pdf` (one PDF), `zip` (one ZIP) or `folder` (several files).

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 413 | `Content-Length` over `Import:MaxUploadMegabytes` (300 MB by default) + 1 MB. ✨ `code: "TooLarge"`. Above 2 GB the framework refuses the body before the controller (no envelope). | `{"success":false,"message":"حجم الرفع أكبر من المسموح (300 ميجا)","code":"TooLarge"}` |
| 400 | `acknowledgeRights` is not `true`. | `لازم تأكد إن عندك حق استخدام المحتوى ده قبل الرفع (acknowledgeRights)` |
| 400 | No files. | `مفيش ملفات مرفوعة` |
| 404 | Neither `universityId` nor `trackId`. | `حدد الجامعة (أو المادة) اللي هيتم الاستيراد ليها` |
| 404 | `trackId` does not exist or is outside the caller's scope (the kids track for a University admin). | `المادة المحددة غير موجودة` |
| 404 | `trackId` is neither a university subject nor the kids track. | `الاستيراد بيكون لمادة جامعة أو لمسار الأطفال بس` |
| 404 | `universityId` does not exist or is not the caller's. | `الجامعة غير موجودة` |
| 404 | `facultyId` / `studyYearId` / `departmentId` do not chain. | `الكلية مش تابعة للجامعة دي` / `السنة مش تابعة للكلية دي` / `القسم مش تابع للسنة دي` |
| 409 | The target university is **archived** (closed to new content). | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 400 | More than `Import:MaxFiles` files (200). | `عدد الملفات أكبر من المسموح (200)` |
| 400 | Total size over the limit. | `حجم الرفع أكبر من المسموح (300 ميجا)` |
| 400 | An unsafe path (`../`, absolute, drive letter) — the whole upload is refused. | `فيه ملف مساره غير آمن، فالرفع اترفض بالكامل` |
| 400 | ZIP: empty; too many entries; unsafe entry path; expands past `Import:MaxUncompressedMegabytes` (1024); an entry with a decompression-bomb ratio. The whole upload is refused. | `ملف الـ ZIP فاضي` / `الـ ZIP فيه مسار ملف غير آمن، فاترفض بالكامل` / `حجم الملفات بعد فك الضغط أكبر من المسموح` / `الـ ZIP فيه ملف نسبة ضغطه غير طبيعية، فاترفض بالكامل` |
| 400 | Not one valid PDF in the upload. | `مفيش ولا ملف PDF صالح في الرفع ده` |
| 401 / 403 | No valid token / not an admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:**
  - Show the rights checkbox on **every** upload; it is required each time.
  - For a folder upload (`<input type="file" webkitdirectory>`), send each file's `webkitRelativePath` as its `paths` entry, in the same order as `files`.
  - A ZIP inside a folder upload is not opened: it is `Skipped` with `ملف ZIP جوه فولدر مش مدعوم — ارفعه لوحده`.
  - Not idempotent: each upload is a new import.
  - ✨ For a big file (a scanned book, a whole course as a ZIP) prefer the [resumable upload](#resumable-upload-large-files): this endpoint makes the server buffer the entire body before anything checks it, and a dropped connection loses all of it.

---

### Resumable upload (large files)

✨ **New on 2026-10-06.** For **one** PDF or ZIP too large for a single request (a folder: ZIP it first). The client opens an upload with the file's name and size, sends the bytes in chunks, and completes it with the usual import fields. A dropped connection costs one chunk: `GET` says where to resume. Backed by `ContentBL/Import/ImportUploadService.cs`; DTOs `OpenImportUploadRequest` / `ImportUploadResponse` in `ContentBL/DTOs/ImportDtos.cs`.

- **An upload belongs to the admin who opened it.** Anyone else — another admin included — gets **404** `الرفع غير موجود`, exactly like an id that does not exist.
- **Unfinished uploads expire** after `Import:UploadSessionHours` (24 h by default; `expiresAt` says when); the import worker deletes their bytes.
- Completing it runs **every check a normal upload gets** (type from content, ZIP safety, limits, rights acknowledgement), through the same code.

`ImportUploadResponse` — returned by open, status and every chunk:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "id": "6f1c2d3e-4b5a-4c6d-8e7f-9a0b1c2d3e4f",
    "fileName": "Engineering Circuit Analysis.pdf",
    "totalBytes": 157286400,
    "receivedBytes": 16777216,
    "chunkBytes": 8388608,
    "status": "Open",
    "expiresAt": "2026-10-07T09:00:00.123"
  }
}
```

| Field | Meaning |
|---|---|
| `id` | The upload id (GUID) for the other calls. |
| `fileName` | The file name (its path is dropped). It becomes the import's `originalName` and is parsed for placement like a single uploaded file. |
| `totalBytes` | The size declared on open. |
| `receivedBytes` | Bytes stored so far: **the `offset` the next chunk must start at**. |
| `chunkBytes` | The largest chunk accepted (`Import:UploadChunkMegabytes`, 8 MB by default, at most 64 MB). |
| `status` | `Open` \| `Complete` \| `Expired` (expired or cancelled). |
| `expiresAt` | UTC; unfinished after this, it is deleted. |
| `importId` | The import it became, once completed. Absent before. |

#### Open an upload

`POST /api/admin/imports/uploads` — body `OpenImportUploadRequest`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `fileName` | string | yes | The file's name; must be a safe relative name (no `..`, no absolute path or drive letter). |
| `totalBytes` | long | yes | The file's size in bytes: more than 0 and at most `Import:MaxUploadMegabytes` (300 MB by default) — refused before a single byte is sent. |

```json
{ "fileName": "Engineering Circuit Analysis.pdf", "totalBytes": 157286400 }
```

- **Success:** `200`, message `تم فتح الرفع`, `data` = `ImportUploadResponse` with `receivedBytes: 0`.
- **Errors:** 400 (framework) body missing or `fileName` missing; 400 `اسم الملف غير صالح`; 400 `حجم الملف لازم يكون أكبر من صفر`; 400 `حجم الرفع أكبر من المسموح (300 ميجا)`; 401 / 403 not signed in / not an admin.

#### Where an upload stands

`GET /api/admin/imports/uploads/{uploadId}` — after a dropped connection, read `receivedBytes` and resume from there.

- **Success:** `200`, `data` = `ImportUploadResponse`.
- **Errors:** 404 `الرفع غير موجود` (no such upload, or not yours); a `uploadId` that is not a GUID matches no route (404, empty body).

#### Send a chunk

`PUT /api/admin/imports/uploads/{uploadId}?offset={offset}` — **body: the raw bytes**, `Content-Type: application/octet-stream` (any other content type is a **415**). At most `chunkBytes` per request (the request body is capped at 65 MB whatever the setting).

| Name | Type | Required | Rules |
|---|---|---|---|
| `uploadId` | GUID (route) | yes | From open. |
| `offset` | long (query) | yes | Where this chunk starts in the file. **Must equal `receivedBytes`.** Missing = `0`. |

```
PUT /api/admin/imports/uploads/6f1c2d3e-4b5a-4c6d-8e7f-9a0b1c2d3e4f?offset=16777216
Authorization: Bearer eyJhbGciOi...
Content-Type: application/octet-stream
Content-Length: 8388608

<8388608 bytes>
```

- **Success:** `200`, `data` = `ImportUploadResponse` with the new `receivedBytes` (= `offset` + the bytes of this chunk). The last chunk may be shorter.
- **Errors:**

| Status | When | Example |
|---|---|---|
| 404 | No such upload, or not yours. | `الرفع غير موجود` |
| 409 | The upload is no longer `Open` (completed, cancelled or expired). | `الرفع ده اتقفل` |
| 409 | `offset` is not `receivedBytes` — e.g. a retry of a chunk that was already stored. Resume from the number in the message. | `الجزء لازم يبدأ من 16777216 — كمّل من آخر جزء اتسجل` |
| 400 | `Content-Length` is 0 or larger than `chunkBytes`. | `حجم الجزء لازم يكون أقل من 8 ميجا` |
| 400 | More bytes arrived than `chunkBytes` or than the rest of the file. | `الجزء أكبر من المسموح أو أكبر من باقي الملف` |
| 400 | No bytes arrived. | `الجزء فاضي` |
| 409 | Two requests for the same offset raced; the other one won. | `الجزء ده اتسجل قبل كده` |
| 415 | Not `application/octet-stream`. | Framework response (no envelope) |

#### Complete it

`POST /api/admin/imports/uploads/{uploadId}/complete` — once `receivedBytes == totalBytes`. Body: **the import's fields as JSON** (`CreateImportRequest`): the same fields as the [multipart form](#upload-and-queue-an-import) except `files` and `paths` — `acknowledgeRights` (required, `true`), `universityId` / `trackId`, `facultyId`, `studyYearId`, `departmentId`, `chapterCount`, `lessonPages`, `extractImages` (default `true`), `subjectTitle`, `sourceType`, `referenceTitle`, `academicYear`, `instructorName`, `instructorRole`, `generateQuestions` (default `false`).

```json
{ "acknowledgeRights": true, "universityId": 1, "studyYearId": 8, "subjectTitle": "Electric Circuits 1", "sourceType": "book", "generateQuestions": true }
```

- **Success:** `200`, message `تم الرفع وجاري قراءة الملفات`, `data` = the new import (`ImportJobResponse`, `status: "Queued"`), exactly as [Upload and queue an import](#upload-and-queue-an-import). The upload becomes `Complete` with `importId`, and its chunk file is deleted.
- **Errors:** 404 `الرفع غير موجود`; 409 `الرفع ده اتقفل` (already completed or cancelled — ✨ **and the loser of two concurrent completes**: the upload is claimed by closing it in one conditional update, so a double tap or a retried request never makes two imports of the same file); 409 `الملف لسه ما اكتملش (16777216 من 157286400)`; then **every error of [Upload and queue an import](#upload-and-queue-an-import)** (rights, target, archived university, size, ZIP safety, not a PDF…). A failed check — or a failure while the import is being created — **reopens** the upload (`Open`): fix the fields and complete again.

#### Cancel an upload

`DELETE /api/admin/imports/uploads/{uploadId}` — abandon it; its bytes are deleted.

- **Success:** `200`, `{ "success": true, "message": "تم إلغاء الرفع" }` (no `data`). The upload becomes `Expired`.
- **Errors:** 404 `الرفع غير موجود`.

---

### List imports

`GET /api/admin/imports?status=` — imports in scope, **newest first**, at most 200.

| Name | Type | Required | Rules |
|---|---|---|---|
| `status` | string (query) | no | ✨ `Fetching` \| `Queued` \| `Processing` \| `ReadyForReview` \| `Approved` \| `Failed` \| `Cancelled`, compared as stored. |

- **Success:** `200`, a list of `ImportJobSummary`:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 7, "status": "ReadyForReview", "sourceKind": "folder", "originalName": "2 files", "fileCount": 2, "totalBytes": 18874368, "universityId": 1, "createdAt": "2026-10-05T09:00:00.123", "completedAt": "2026-10-05T09:01:12.456" },
    { "id": 6, "status": "Failed", "sourceKind": "pdf", "originalName": "scan.pdf", "fileCount": 1, "totalBytes": 5242880, "universityId": 1, "createdAt": "2026-10-04T15:20:00.001", "completedAt": "2026-10-04T15:20:09.310", "error": "مفيش ولا ملف اتقرا — شوف سبب كل ملف" }
  ]
}
```

`originalName` is the file's path for a single upload, `"N files"` otherwise, ✨ and `"Drive: <folder name>"` for a Drive import (`sourceKind: "drive"`). `trackId`, `completedAt`, `approvedAt` and `error` are absent when not set. Only imports of the caller's university are listed for a University admin (the kids-track imports belong to no university, so only the Platform admin sees them).

---

### The preview

`GET /api/admin/imports/{id}` — the editable preview: every file, where it goes (`AddTo` an existing subject/reference/chapter, or `Create` one), its chapters, and the lessons each chapter will become.

- **Success:** `200`, `ImportJobResponse`:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "id": 7,
    "status": "ReadyForReview",
    "sourceKind": "folder",
    "originalName": "2 files",
    "universityId": 1,
    "studyYearId": 8,
    "lessonPages": 4,
    "extractImages": true,
    "totalBytes": 18874368,
    "fileCount": 2,
    "rightsAcknowledgedAt": "2026-10-05T09:00:00.123",
    "generateQuestions": false,
    "createdAt": "2026-10-05T09:00:00.123",
    "completedAt": "2026-10-05T09:01:12.456",
    "files": [
      {
        "id": 21,
        "relativePath": "Electric Circuits 1/Books/Engineering Circuit Analysis (2026, Dr Ahmed Samy)/book.pdf",
        "status": "Extracted",
        "pageCount": 412,
        "scannedPageCount": 0,
        "subjectTitle": "Electric Circuits 1",
        "sourceType": "book",
        "referenceTitle": "Engineering Circuit Analysis",
        "academicYear": 2026,
        "instructorName": "Ahmed Samy",
        "instructorRole": "Doctor",
        "subjectAction": "AddTo",
        "matchedSubjectId": 12,
        "referenceAction": "Create",
        "chapterSplitMethod": "Bookmarks",
        "unassignedPages": 14,
        "questionCount": 37,
        "questionsWithoutAnswer": 5,
        "chapters": [
          {
            "id": 301,
            "title": "Chapter 1: Basic Laws",
            "startPage": 15,
            "endPage": 52,
            "sortOrder": 1,
            "action": "AddTo",
            "matchedLevelId": 41,
            "lessons": [
              { "title": "Chapter 1: Basic Laws — Introduction", "startPage": 15, "endPage": 16 },
              { "title": "1.1 Ohm's law", "startPage": 17, "endPage": 24 }
            ]
          }
        ]
      },
      {
        "id": 22,
        "relativePath": "Electric Circuits 1/Slides/notes.docx",
        "status": "Skipped",
        "error": "مش ملف PDF (النوع اتحدد من محتوى الملف)",
        "subjectAction": "Create",
        "referenceAction": "Create",
        "unassignedPages": 0,
        "questionCount": 0,
        "questionsWithoutAnswer": 0,
        "chapters": []
      }
    ],
    "unansweredQuestions": [
      { "id": 902, "fileId": 21, "pageNumber": 51, "number": "4", "kind": "TrueFalse", "text": "Kirchhoff's current law follows from conservation of charge.", "options": ["True", "False"], "answerSource": "None", "status": "Draft", "origin": "Printed" }
    ]
  }
}
```

| Field | Meaning |
|---|---|
| `status` / `error` | The import's state ([table above](#content-import-admin)); `error` only when `Failed`. |
| `chapterCount`, `lessonPages`, `extractImages` | The options it runs with. |
| `rightsAcknowledgedAt` | When the uploader confirmed the rights. |
| `completedAt` / `approvedAt` | When reading finished / when it was approved. Absent until then. |
| `files[].status` | `Pending` (not read yet), `Extracted` (read), `Skipped` (not a PDF; `error` says why), `Failed` (damaged, password-protected, too many pages…; `error` says why). An `Extracted` file with scanned pages also carries an `error` note about them. |
| `files[].pageCount` / `scannedPageCount` | Pages, and pages with an image and almost no text (**scanned**). ✨ Scanned pages are now read by **OCR** through the AI providers (`Import:OcrEnabled`, at most `Import:MaxOcrPagesPerImport`, 300, per import); an OCR page must be checked against the original (`textSource: "Ocr"` on [the page](#one-page-of-the-original)), and a page no provider could read stays empty and needs typing by hand. The file's `error` then says so: `{n} صفحة متصورة اتقرت بالـ OCR — راجعها جنب الأصل`, `{n} صفحة متصورة من غير نص — محتاجة كتابة يدوي`, or `{n} صفحة اتقرت بالـ OCR (راجعها) و{m} صفحة متصورة ماتقريتش`. |
| `files[].subjectTitle` … `instructorRole` | Where the file goes, from its path and the form defaults. Fix them with [`PUT …/files/{fileId}`](#fix-where-a-file-goes). |
| `files[].subjectAction` / `matchedSubjectId` | `AddTo` an existing subject (`matchedSubjectId`), or `Create` one on approval. Subjects match by year, department and a loose title comparison. |
| `files[].referenceAction` / `matchedReferenceId` | `AddTo` an existing reference, `Create` one, or `None` (kids track: no references). References match by source type, title, academic year and instructor — the 2027 edition is a new reference. |
| `files[].chapterSplitMethod` | How the chapters were found: `Manual` (from `chapterCount`), `Bookmarks`, `Headings` ("Chapter 3", "الفصل الثالث" at the top of a page), or `Size` (`Import:DefaultChapterPages`, 20). |
| `files[].unassignedPages` | Pages in no chapter — usually the cover, contents and preface. Pull them in with a chapter edit if they matter. |
| `files[].questionCount` / `questionsWithoutAnswer` | Draft questions found, and how many have no answer yet (they cannot be activated until one is set). |
| `chapters[].action` / `matchedLevelId` | `AddTo` an existing chapter of the subject (by title or chapter number), or `Create` one. |
| `chapters[].levelId` | The chapter created or used on approval; absent before. |
| `chapters[].lessons[]` | **Computed, read-only**: the lessons approval will make — cut at sub-headings ("3.1 Ohm's law"), plus an introduction for pages before the first one; otherwise `lessonPages` pages each. |
| `generateQuestions` | ✨ Always present: whether AI-generated questions were asked for. |
| `driveSourceId` | ✨ The [Drive folder](#import-from-google-drive-admin) the import came from; absent for an upload. `sourceKind` is then `drive`. |
| `updateMode` | ✨ Drive imports only: `AddDrafts` (a changed file's lessons become new Drafts beside the old ones) or `Overwrite` (they update the lessons the previous version produced, in place). |
| `progress` | ✨ Drive imports only, while `Fetching` (and kept afterwards): `{ fetchedFiles, totalFiles, fetchedBytes, totalBytes }`. `totalFiles` / `totalBytes` are absent until known. |
| `quizCreationError` / `quizCreationFailedAt` | ✨ Set when the quiz step after approval failed (e.g. `2 درس أسئلته ماتعملتش`); the worker retries on its own and [`POST …/retry-quizzes`](#retry-the-quizzes-of-an-approved-import) fixes it now. Absent otherwise. |
| `unansweredQuestions` | ✨ Always present (possibly empty): the **draft questions with no correct answer** — the ones that cannot be activated — first 200, ordered by file, page, id, each shaped as in [Found questions](#found-questions). Show each one with its page from the original and set the answer inline with [`PATCH …/questions/{id}`](#edit-a-found-question) (`correctIndex`). Its count is the approval's `questionsWithoutAnswer`. |

- **Errors:** 404 `الاستيراد غير موجود` (no such import, or another university's).

---

### Found questions

`GET /api/admin/imports/{id}/questions?fileId=&unanswered=&origin=` — the questions found in the PDFs (numbered multiple-choice questions with 2–6 options, and true/false statements), with the answer from the book's answer key when it had one, ✨ and the AI-generated ones when `generateQuestions` was on. Ordered by file, page, id.

| Name | Type | Required | Rules |
|---|---|---|---|
| `fileId` | int (query) | no | Only this file's questions. |
| `unanswered` | bool (query) | no | ✨ Default `false`. `true` = only **draft** questions with **no correct answer yet** — the ones that cannot be activated (the same list as the preview's `unansweredQuestions`, without its 200 cap). |
| `origin` | string (query) | no | ✨ `Printed` (found in the book) or `Generated` (proposed by the AI). Omit for both. Another value matches nothing (empty list). |

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": [
    { "id": 901, "fileId": 21, "pageNumber": 51, "number": "3", "kind": "MultipleChoice", "text": "The equivalent resistance of two 10 Ω resistors in parallel is:", "options": ["20 Ω", "10 Ω", "5 Ω", "2 Ω"], "correctIndex": 2, "answerSource": "Key", "status": "Draft", "origin": "Printed" },
    { "id": 902, "fileId": 21, "pageNumber": 51, "number": "4", "kind": "TrueFalse", "text": "Kirchhoff's current law follows from conservation of charge.", "options": ["True", "False"], "answerSource": "None", "status": "Draft", "origin": "Printed" },
    { "id": 950, "fileId": 21, "pageNumber": 22, "kind": "MultipleChoice", "text": "A 10 Ω resistor carries 2 A. What is the voltage across it?", "options": ["5 V", "12 V", "20 V", "0.2 V"], "correctIndex": 2, "answerSource": "Ai", "status": "Draft", "origin": "Generated" }
  ]
}
```

| Field | Meaning |
|---|---|
| `kind` | `MultipleChoice` \| `TrueFalse`. |
| `correctIndex` | 0-based into `options`; absent when there is no answer yet. |
| `answerSource` | `Key` (the book's answer key), `Admin` (set in review), ✨ `Ai` (a generated question's answer, as the model gave it — check it), `None`. |
| `status` | `Draft` (will be created on approval) or `Discarded`. |
| `createdQuestionId` | After approval, the Assessment question it became. |
| `origin` | ✨ Always present: `Printed` (found in the book) or `Generated` (proposed by the AI from the chapter's text, placed on the page its quoted sentence came from — review it like any other). |
| `targetLessonId` | ✨ After approval, the lesson whose quiz it was placed in. Absent before, and for a question on pages outside every chapter. |
| `number` | The number printed next to it; absent for a generated question. |

- **Errors:** 404 `الاستيراد غير موجود`.

---

### One page of the original

`GET /api/admin/imports/{id}/files/{fileId}/pages/{page}` — for the split-screen review: the page's text, whether it is scanned, and **every word with its box**, so the screen can highlight where an item came from. `page` is 1-based.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "fileId": 21,
    "pageNumber": 17,
    "pageCount": 412,
    "text": "1.1 Ohm's law\nThe voltage across a resistor is directly proportional to the current…",
    "isScanned": false,
    "width": 612,
    "height": 792,
    "words": [
      { "text": "1.1", "x": 72, "y": 70.5, "width": 14.2, "height": 11 },
      { "text": "Ohm's", "x": 90.4, "y": 70.5, "width": 33.1, "height": 11 }
    ],
    "textSource": "Text"
  }
}
```

| Field | Meaning |
|---|---|
| `isScanned` | The page is an image with almost no text of its own. |
| `textSource` | ✨ Always present: `Text` (the PDF's own text), `Ocr` (read from the page image by the AI — **check it against the original**), or `None` (scanned and unread: type it by hand). |
| `ocrProvider` | ✨ Which provider read an `Ocr` page (at most 20 characters). Absent otherwise. |

Coordinates are **PDF points, origin top-left**; `width` / `height` are the page's size, so scale boxes by `renderedWidth / width`. If the word boxes cannot be read, the text is still returned with `words: []` and `width` / `height` `0`.

- **Errors:** 404 `الاستيراد غير موجود` (no such import or file), 404 `الصفحة غير موجودة` (no such page).

---

### The original PDF

`GET /api/admin/imports/{id}/files/{fileId}/original` — the uploaded PDF itself, for the left side of the split screen. **Admins only; never under `/uploads`**, so a student can never fetch a book.

- **Success:** `200`, `Content-Type: application/pdf`, `Content-Disposition: attachment` with the file's name, `Cache-Control: private, no-store`. Range requests are supported (a PDF viewer can load page by page).
- **Errors:** 404 `الملف غير موجود` (envelope) — no such import or file, another university's, a `Skipped` file, or originals already deleted by a cancel.
- **Frontend notes:** a browser viewer cannot put the bearer token on an `<iframe src>`: fetch the PDF with the `Authorization` header and hand the bytes (or a blob URL) to the viewer (pdf.js).

---

### Fix where a file goes

`PUT /api/admin/imports/{id}/files/{fileId}` — correct the placement read from the path. **Matching re-runs afterwards** (subject, reference, chapters), so the actions in the preview may change. `ReadyForReview` only.

Body `UpdateImportFileRequest` — every field optional; **an omitted or blank field keeps its current value**:

| Field | Rules |
|---|---|
| `subjectTitle` | ≤ 200 (clipped). |
| `sourceType` | `book` \| `slides` \| `section` (or an alias). |
| `referenceTitle` | ≤ 300 (clipped). |
| `academicYear` | int. |
| `instructorName` | ≤ 150 (clipped). |
| `instructorRole` | `Doctor` \| `TA`. |

```json
{ "subjectTitle": "Electric Circuits 1", "sourceType": "slides", "instructorName": "سارة علي", "instructorRole": "TA" }
```

- **Success:** `200`, message `تم التعديل`, `data` = the whole preview.
- **Errors:** 400 `نوع المرجع لازم يكون book أو slides أو section`; 400 `دور المحاضر لازم يكون Doctor أو TA`; 404 `الاستيراد غير موجود` (no such import or file); 409 `التعديل متاح بس والاستيراد جاهز للمراجعة`.

---

### Edit a chapter

`PUT /api/admin/imports/{id}/chapters/{chapterId}` — rename a chapter, move its page range, and/or point it at an existing chapter of the subject. `ReadyForReview` only.

Body `UpdateImportChapterRequest`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `title` | string | yes | Not blank (clipped to 200). |
| `startPage` / `endPage` | int | yes | `1 ≤ startPage ≤ endPage ≤ pageCount`, and not overlapping another chapter of the file. |
| `levelId` | int \| null | no | Add this chapter to an **existing** chapter (level) of the file's subject. Omit to keep what matching chose. |
| `clearLevel` | bool | no | `true` (with no `levelId`) = create a new chapter instead of joining one. |

```json
{ "title": "Chapter 3: Circuit Theorems", "startPage": 89, "endPage": 140, "levelId": 43 }
```

- **Success:** `200`, message `تم التعديل`, the whole preview.
- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | `title` blank. | `اسم الشابتر مطلوب` |
| 400 | Page range invalid. | `نطاق الصفحات غير صحيح` |
| 400 | The pages overlap another chapter. | `الصفحات دي داخلة في شابتر تاني` |
| 400 | `levelId` is not a chapter of the same subject (or the file has no subject yet). | `الشابتر المختار مش تابع لنفس المادة` |
| 404 | No such import or chapter. | `الاستيراد غير موجود` |
| 409 | Not `ReadyForReview`. | `التعديل متاح بس والاستيراد جاهز للمراجعة` |

---

### Split, merge, reorder or drop chapters

All `ReadyForReview` only; each returns the whole preview; **409** `التعديل متاح بس والاستيراد جاهز للمراجعة` otherwise, **404** `الاستيراد غير موجود` for an unknown import or chapter.

| Endpoint | Body | Success message | Rules and errors |
|---|---|---|---|
| `POST /api/admin/imports/{id}/chapters/{chapterId}/split` | `{ "atPage": 120, "newTitle": "Chapter 3b" }` | `تم التقسيم` | `atPage` starts the new chapter: it must be inside the chapter and after its first page (400 `صفحة التقسيم لازم تكون جوه الشابتر وبعد أول صفحة فيه`). `newTitle` is optional (default: the old title + ` (2)`). |
| `POST /api/admin/imports/{id}/chapters/merge` | `{ "chapterIds": [301, 302] }` | `تم الدمج` | Two or more chapters (400 `اختار شابترين أو أكتر للدمج`) of **the same file** (400 `الشابترات لازم تكون من نفس الملف`) that are **next to each other** in order (400 `الشابترات لازم تكون جنب بعض في الترتيب`). The first keeps its title and spans all their pages. |
| `PUT /api/admin/imports/{id}/files/{fileId}/chapters/order` | `{ "orderedIds": [302, 301, 303] }` | `تم الترتيب` | **Every** chapter id of the file, once each — the same rules and messages as the [reorder endpoints](#reorder-levels) (e.g. 400 `لازم تبعت الترتيب كامل؛ العناصر الناقصة: 303`). |
| `DELETE /api/admin/imports/{id}/chapters/{chapterId}` | — | `تم الحذف` | Drops the chapter: its pages are not imported. |

---

### Edit a found question

`PATCH /api/admin/imports/{id}/questions/{questionId}` — edit a question, set its answer "next to the page", or discard it. `ReadyForReview` only.

Body `UpdateImportQuestionRequest` — every field optional; only what is sent changes:

| Field | Type | Rules |
|---|---|---|
| `text` | string | Not blank (clipped to 2000). |
| `options` | string[] | 2–6 non-blank options (blank entries are dropped first; each clipped to 500). A `correctIndex` that no longer fits is cleared. |
| `correctIndex` | int | 0-based into the (new) options. Sets `answerSource: "Admin"`. |
| `discard` | bool | `true` = not created on approval (`status: "Discarded"`); `false` = back to `Draft`. |

```json
{ "correctIndex": 1 }
```

- **Success:** `200`, message `تم التعديل`, `data` = the question (as in [Found questions](#found-questions)).
- **Errors:** 400 `نص السؤال مطلوب`; 400 `لازم يكون فيه من 2 لـ 6 اختيارات`; 400 `رقم الإجابة الصحيحة خارج الاختيارات`; 404 `الاستيراد غير موجود` / `السؤال غير موجود`; 409 `التعديل متاح بس والاستيراد جاهز للمراجعة`.

---

### Approve an import

`POST /api/admin/imports/{id}/approve` — everything becomes **Draft** content. Only from `ReadyForReview`, and only once. No body.

1. **Every file is validated first**, and nothing is created if any is incomplete: each read file with chapters needs a known subject, or a known study year (from the form or the path) plus a subject title, inside the caller's scope. The 400 names the files, joined by ` | `.
2. **One transaction** creates the content: new subjects (Draft; a subject named by two files is created once), new references (Draft, linked to the subject; none on the kids track), chapters (new or joined), Draft lessons that remember their source file and pages, one text block per page, and image blocks (when `extractImages`).
3. **After the commit**, the questions become one **inactive** lesson quiz of **inactive** questions per lesson. A failure there is a warning; the lessons stay, `quizCreationFailed` is `true`, the import keeps a `quizCreationError`, the worker retries on its own (`Import:MaxAutomaticQuizRetries`, 5) and [`POST …/retry-quizzes`](#retry-the-quizzes-of-an-approved-import) retries now. ✨ Activating them uses the [Assessment admin endpoints](#assessment-admin), which are now open to **any admin**: a University admin reviews and activates the quizzes of their own university's lessons.
4. ✨ **Drive sync in `Overwrite` mode:** a changed file updates, in place, the lessons its previous version produced (same lesson ids, so learners' progress and the published state stay; blocks an admin added by hand are kept after the new ones) — `lessonsUpdated`. Lessons of the previous version the new one no longer has are **hidden** if they were published (never deleted) — `lessonsHidden`; draft ones are left alone.

- **Success:** `200`, message `تمت الموافقة — كل المحتوى اتعمل كمسودة` ("Approved — all the content was created as drafts"), `data` = `ImportApprovalResponse`:

```json
{
  "success": true,
  "message": "تمت الموافقة — كل المحتوى اتعمل كمسودة",
  "data": {
    "importId": 7,
    "subjectsCreated": [],
    "subjectsAddedTo": [12],
    "referencesCreated": [31, 32],
    "referencesAddedTo": [],
    "chaptersCreated": 2,
    "chaptersAddedTo": 6,
    "lessonsCreated": 64,
    "imagesExtracted": 18,
    "questionsCreated": 32,
    "warnings": [
      "5 سؤال من غير إجابة صحيحة — مش هيتفعّل لحد ما تحددها"
    ],
    "questionsWithoutAnswer": 5,
    "quizCreationFailed": false,
    "lessonsUpdated": 0,
    "lessonsHidden": 0
  }
}
```

| Field | Meaning |
|---|---|
| `subjectsCreated` / `subjectsAddedTo`, `referencesCreated` / `referencesAddedTo` | Ids of the subjects and references made or used (all new ones are Drafts). |
| `chaptersCreated` / `chaptersAddedTo`, `lessonsCreated`, `imagesExtracted`, `questionsCreated` | Counts. |
| `questionsWithoutAnswer` | ✨ Draft questions with no correct answer: they were created inactive and cannot be activated until an answer is set. |
| `quizCreationFailed` | ✨ `true` when the quiz step after the commit failed for at least one lesson; see [retry](#retry-the-quizzes-of-an-approved-import). |
| `lessonsUpdated` / `lessonsHidden` | ✨ Drive sync in `Overwrite` mode only (otherwise `0`): lessons updated in place, and published lessons hidden because the new version no longer has them. |

`warnings` (always present, possibly empty) can also report scanned pages (`… صفحة متصورة (scanned) من غير نص — محتاجة OCR أو كتابة يدوي`), ✨ pages read by OCR (`… صفحة اتقرت بالـ OCR — راجع نصها قبل النشر`), questions on pages outside any chapter, an unknown source type recorded as `book`, a matched chapter that was archived or deleted meanwhile (a new one was made), or a lesson whose quiz could not be created (`أسئلة درس "…" ماتعملتش — هتتعاد تلقائياً، أو اضغط "إعادة إنشاء الأسئلة"`).

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | No read file has chapters. | `مفيش ولا ملف فيه شابترات للاستيراد` |
| 400 | One or more files cannot be placed. | `Circuits/book.pdf: مش عارف السنة الدراسية — اختارها في الرفع أو سمّي الفولدر بيها` (others: `اسم المادة ناقص — عدّله في المعاينة`, `السنة الدراسية غير موجودة`, `المادة المختارة غير موجودة`, `المادة دي مش مادة جامعة ولا مسار الأطفال`) |
| 400 | The transaction failed; **nothing was created** (and any images saved are deleted). Retry. | `الموافقة فشلت ومفيش أي محتوى اتعمل — جرّب تاني` |
| 404 | No such import, or another university's. | `الاستيراد غير موجود` |
| 409 | Not `ReadyForReview` (already approved, cancelled, failed, still reading). | `الاستيراد حالته Approved ومينفعش يتوافق عليه` |
| 409 | The import's university was **archived** since the upload. | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 409 | A concurrent approval (or edit) won the race. | `الاستيراد ده اتوافق عليه أو اتغير من شاشة تانية` |

- **Frontend notes:** Disable the button while the request runs (it can take a while on a big book). A second approval is a 409, never a duplicate. Next: publish the lessons (and the subject and references, if new) — a whole chapter at once with ✨ [Publish a chapter's drafts](#publish-a-chapters-drafts), or one by one with [Publish / unpublish lesson](#publish--unpublish-lesson); then [University academics (admin)](#university-academics-admin).

---

### Retry the quizzes of an approved import

✨ **New on 2026-10-06.** `POST /api/admin/imports/{id}/retry-quizzes` — create the quizzes an approval could not (the content was committed, the quiz step failed: `quizCreationFailed: true` on the approval, `quizCreationError` on the import). No body.

**Idempotent:** a quiz that was created but never recorded is found, not created again, so pressing it twice never duplicates anything. The import worker also retries on its own (`Import:MaxAutomaticQuizRetries`, 5 by default). Questions of a lesson deleted since approval are skipped.

- **Success:** `200`, message `تمت إعادة المحاولة`, `data` = `ImportQuizRetryResult`:

```json
{ "success": true, "message": "تمت إعادة المحاولة", "data": { "questionsCreated": 12, "questionsStillPending": 0, "completed": true } }
```

| Field | Meaning |
|---|---|
| `questionsCreated` | Questions created by this retry. |
| `questionsStillPending` | Placed questions that still have no quiz. It can stay above 0 for questions of a lesson deleted since approval (they are skipped). |
| `completed` | `true` when no lesson failed this time; the import's `quizCreationError` is then cleared. Otherwise it reads e.g. `1 درس لسه أسئلته ماتعملتش`: try again later. |

- **Errors:** 404 `الاستيراد غير موجود` (no such import, or another university's); 409 `إعادة إنشاء الأسئلة بتكون بعد الموافقة بس` (the import is not `Approved`); ✨ 409 `فيه محاولة تانية شغالة على نفس الاستيراد — جرّب كمان شوية` — the automatic retry (or another admin) was saving this import at the same moment. Nothing is lost (quiz writes are idempotent on the import key): try again a little later.

---

### Cancel an import

`POST /api/admin/imports/{id}/cancel` — cancel an import that was not approved; **its uploaded originals are deleted**. Allowed in any state except `Approved` and `Cancelled` (an import being read is cancelled too, and its result is discarded). No body.

- **Success:** `200`, message `تم إلغاء الاستيراد`, `data` = the import with `status: "Cancelled"`.
- **Errors:** 404 `الاستيراد غير موجود`; 409 `الاستيراد حالته Approved بالفعل` / `الاستيراد حالته Cancelled بالفعل`.

---

### Lesson source (split-screen)

`GET /api/content/lessons/{lessonId}/source` — for an approved (imported) lesson: its content blocks with the page each came from, and the import file to open beside them. Works for any lesson; one that was not imported simply has no file.

- **Auth:** any admin, scoped (route on `ImportsAdminController`).

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "lessonId": 210,
    "importId": 7,
    "fileId": 21,
    "fileName": "book.pdf",
    "startPage": 17,
    "endPage": 24,
    "blocks": [
      { "contentId": 5001, "contentType": "Text", "text": "1.1 Ohm's law\nThe voltage across a resistor…", "sourcePage": 17 },
      { "contentId": 5002, "contentType": "Image", "mediaUrl": "/uploads/lessons/0b6f2a1e-9c3d-4e5f-8a7b-1c2d3e4f5a6b.png", "sourcePage": 18 }
    ]
  }
}
```

Fetch the pages with `GET /api/admin/imports/{importId}/files/{fileId}/pages/{n}` (or the PDF with `…/original`). `importId`, `fileId`, `fileName`, `startPage`, `endPage` and each block's `sourcePage` are absent for content that was not imported.

- **Errors:** 404 `الدرس غير موجود` (no such lesson, or one outside the caller's scope).

---

## Import from Google Drive (admin)

✨ **The whole section is new on 2026-10-06.** Controller: `DriveSourcesAdminController` (`ElectroWorld/Controllers/Content/DriveSourcesAdminController.cs`, route `api/admin/drive-sources`), backed by `ContentBL/Drive/DriveSourceService.cs`, `DriveFetcher` (background download) and the `DriveSyncWorker` (daily check). DTOs: `ContentBL/DTOs/DriveDtos.cs`.

**What it does.** A Google Drive course folder becomes an import source: the [upload pipeline](#content-import-admin) with Drive as its first step. The platform reads the folder through its own **service account**, read-only; files are copied into the platform's private storage, and students never touch Drive.

**Setup, once per folder:**

1. [`GET …/setup`](#drive-setup) gives the service account's address.
2. The admin shares the folder with that address as **Viewer** (read-only, that folder only).
3. The admin presses "Sign in with Google" on the dashboard and posts the **Google ID token** with the folder link to [`POST /api/admin/drive-sources`](#connect-a-folder). The folder's permissions must name **that Google account as owner or editor** — that is what ties the folder to the admin's university. A folder can be connected by one university at a time.

**Then:** [`POST …/{id}/check`](#check-for-changes) (structure check and change list, nothing downloaded) → [`POST …/{id}/import`](#import-the-folder) (files fetched in the background with `progress`, status `Fetching`) → the usual reading, [preview](#the-preview) and [approval](#approve-an-import).

**Per folder:**

- `updateMode` — `AddDrafts` (default): a changed file's lessons become **new Drafts** beside the old ones; `Overwrite`: a changed file **updates in place** the lessons its previous version produced (same ids, progress kept; lessons it no longer has are hidden if published).
- `syncMode` — `Manual` (default): the admin presses "Check for changes", optionally with a **daily notification** (`dailyNotification`, the SignalR message [`driveChangesDetected`](#real-time-updates-signalr)); `Automatic`: changes are fetched, read **and approved** on their own, under a **standing rights declaration** (`acknowledgeStandingRights`) recorded once (`standingRightsAt`).

Common to every endpoint below:

- **Auth:** roles: any admin — `[Authorize(Roles = AppRoles.AnyAdmin)]`; anyone else gets **403**. **Scope as for imports:** a University admin sees and manages only their own university's folders; the kids track (and every folder) is the Platform admin's. A folder outside the caller's scope reads as **404** `الفولدر غير موجود`, exactly like one that does not exist.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json` on bodies. Not localized. Bodies use the envelope; failures are mapped by result code.
- **Not configured.** When Drive import is off or has no service account (`GoogleDrive:Enabled`, `GoogleDrive:ServiceAccountKeyJson`), connect, check and import answer **409** `الاستيراد من Google Drive مش متظبط على السيرفر (GoogleDrive:ServiceAccountKeyJson)`. Read [`setup`](#drive-setup) first and hide the feature when `configured` is `false`.

`DriveSourceResponse` — returned by connect, list, get and patch:

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "id": 3,
    "folderId": "1AbCdEfGhIjKlMnOpQrStUvWxYz012345",
    "folderName": "Electric Circuits 1",
    "ownerEmail": "dr.ahmed@example.edu",
    "universityId": 1,
    "studyYearId": 8,
    "updateMode": "AddDrafts",
    "syncMode": "Manual",
    "dailyNotification": true,
    "status": "Active",
    "lastCheckedAt": "2026-10-06T07:00:12.345",
    "lastSyncedAt": "2026-10-05T10:20:00.000",
    "pendingChanges": 2,
    "knownFiles": 41,
    "createdAt": "2026-10-01T09:00:00.123"
  }
}
```

| Field | Meaning |
|---|---|
| `folderId` / `folderName` | The Drive folder (name as Drive shows it, at connection time). |
| `ownerEmail` | The Google account that proved it owns or edits the folder. |
| `universityId`, `facultyId`, `studyYearId`, `departmentId`, `trackId` | The import target, as given on connect (each absent when not set). They are the defaults of every import from this folder. |
| `updateMode` | `AddDrafts` \| `Overwrite`. |
| `syncMode` | `Manual` \| `Automatic`. |
| `dailyNotification` | Manual folders: push `driveChangesDetected` when the daily check finds changes. |
| `standingRightsAt` | When the standing rights declaration was made (needed for `Automatic`). Absent until then. |
| `status` | `Active`, `Disconnected`, or `Error` — the scheduled sync **stopped** because the admin who connected the folder no longer administers its university (`lastError`: `اللي ربط الفولدر ده مبقاش أدمن عليه — المزامنة اتوقفت لحد ما أدمن تاني يحفظ إعداداته ويتولاه`). Another admin [saving its settings](#change-a-folders-modes) takes it over. A failed scheduled check only writes `lastError`. |
| `lastCheckedAt` / `lastSyncedAt` | Last check; last **approved** import from the folder. UTC, absent until then. |
| `pendingChanges` | New + changed files found by the last check. |
| `lastError` | Why the last scheduled check failed, e.g. `تعذّر فحص الفولدر — اتأكد إنه لسه متشارك مع المنصة`, or why the sync stopped (`status: "Error"`). Cleared by the next successful check or a takeover. |
| `knownFiles` | Files seen in the folder and not removed since. |

---

### Drive setup

`GET /api/admin/drive-sources/setup` — whether Drive import is available, and the address to share folders with.

```json
{ "success": true, "message": "تمت العملية بنجاح", "data": { "configured": true, "serviceAccountEmail": "volt-drive@volt-platform.iam.gserviceaccount.com", "signInConfigured": true } }
```

| Field | Meaning |
|---|---|
| `configured` | Drive import is on and the service account is set up. `false` → hide the feature. |
| `serviceAccountEmail` | The address to share each folder with, as **Viewer**. Absent when not configured. |
| `signInConfigured` | "Sign in with Google" (the identity check) is set up: `GoogleDrive:SignInClientId` or `Google:ClientId`. Without it no folder can be connected. |

- **Errors:** 401 / 403.

---

### Connect a folder

`POST /api/admin/drive-sources` — body `ConnectDriveSourceRequest`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `folder` | string | yes | The folder's link (`…/folders/{id}` or `…?id={id}`) or its bare id. |
| `googleIdToken` | string | yes | The ID token from "Sign in with Google" on the dashboard (audience: `GoogleDrive:SignInClientId`, else `Google:ClientId`). Proves which Google account the admin is. |
| `universityId` | int | one of `universityId` / `trackId` | The target university — the same rules as the [upload](#upload-and-queue-an-import). |
| `facultyId`, `studyYearId`, `departmentId` | int | no | Must chain to the university, as on upload. |
| `trackId` | int | one of `universityId` / `trackId` | A university subject, or the kids track (Platform admin only). |
| `updateMode` | string | no | `AddDrafts` (default when absent) \| `Overwrite`, any letter case. ✨ An unknown value is a **400**, as on PATCH (it used to become the default silently). |
| `syncMode` | string | no | `Manual` (default when absent) \| `Automatic`, any letter case. ✨ An unknown value is a **400**. |
| `dailyNotification` | bool | no | Default `false`. |
| `acknowledgeStandingRights` | bool | for `Automatic` | `true` = the admin declares the right to use **every future automatic import** from this folder. Required with `syncMode: "Automatic"`. |

```json
{ "folder": "https://drive.google.com/drive/folders/1AbCdEfGhIjKlMnOpQrStUvWxYz012345", "googleIdToken": "eyJhbGciOiJSUzI1NiIs…", "universityId": 1, "studyYearId": 8, "dailyNotification": true }
```

- **Success:** `200`, message `تم توصيل الفولدر`, `data` = `DriveSourceResponse`.
- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing; `folder` or `googleIdToken` missing or blank. | `بيانات الطلب غير صحيحة في الحقول: GoogleIdToken` |
| 409 | Drive import not configured on the server. | `الاستيراد من Google Drive مش متظبط على السيرفر (GoogleDrive:ServiceAccountKeyJson)` |
| 404 | Target missing or out of scope (the [upload's](#upload-and-queue-an-import) target errors). | `حدد الجامعة (أو المادة) اللي هيتم الاستيراد ليها` / `المادة المحددة غير موجودة` / `الجامعة غير موجودة` / `الكلية مش تابعة للجامعة دي` … |
| 409 | ✨ The target university is **archived** (closed to new content). | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 400 | ✨ Unknown `updateMode`. | `طريقة التحديث لازم تكون AddDrafts أو Overwrite` |
| 400 | ✨ Unknown `syncMode`. | `طريقة المزامنة لازم تكون Manual أو Automatic` |
| 400 | `Automatic` without `acknowledgeStandingRights`. | `المزامنة التلقائية محتاجة إقرار دائم إن عندك حق استخدام محتوى الفولدر (acknowledgeStandingRights)` |
| 400 | `folder` is neither a folder link nor an id. | `لينك أو رقم الفولدر غير صحيح` |
| 400 | The Google ID token is invalid or expired. | `سجّل الدخول بحساب جوجل الأول (التوكن غير صالح أو منتهي)` |
| 400 | The service account cannot see the folder (not shared, or not a folder). | `الفولدر مش ظاهر للمنصة. شاركه (Viewer) مع volt-drive@… وجرّب تاني` |
| 400 | ✨ Google refused to read the folder or its permissions (access, quota …); the number is Google's HTTP status. | `Google Drive رفض قراءة الفولدر (403). اتأكد إنه متشارك مع volt-drive@… وجرّب تاني` |
| 403 | The signed-in Google account is not the folder's owner or an editor. | `حساب جوجل اللي سجلت بيه مش مالك أو محرر للفولدر ده — سجّل بالحساب اللي عنده الفولدر` |
| 409 | The folder is already connected (by anyone), or two admins connected it at once. | `الفولدر ده متوصّل بالفعل` |
| 401 / 403 | No valid token / not an admin. | — |

- **Frontend notes:** get a fresh ID token right before the call (they expire within the hour). Not idempotent: a second connect of the same folder is a 409.

---

### Connected folders

`GET /api/admin/drive-sources` — the folders in the caller's scope, **newest first**, disconnected ones left out. `data` = a list of `DriveSourceResponse`.

`GET /api/admin/drive-sources/{id}` — one folder (a disconnected one too). **404** `الفولدر غير موجود` for an unknown id or one outside the caller's scope.

---

### Change a folder's modes

`PATCH /api/admin/drive-sources/{id}` — body `UpdateDriveSourceRequest`, **every field optional**:

| Field | Type | Rules |
|---|---|---|
| `updateMode` | string | `AddDrafts` \| `Overwrite` (any letter case). Applies to imports started afterwards. |
| `syncMode` | string | `Manual` \| `Automatic`. Switching to `Automatic` the first time needs `acknowledgeStandingRights: true`. |
| `dailyNotification` | bool | On or off. |
| `acknowledgeStandingRights` | bool | Default `false`. Records the standing declaration (who and when) if none exists yet. |

```json
{ "syncMode": "Automatic", "acknowledgeStandingRights": true }
```

**Taking over a stopped folder.** On a folder in `status: "Error"`, any PATCH by an admin in scope (even an empty body `{}`) makes that admin its connecting admin and sets it back to `Active`. The standing rights declaration belonged to the previous admin: unless the new admin made it, it is cleared and the folder goes back to `Manual` — send `syncMode: "Automatic"` with `acknowledgeStandingRights: true` to restore automatic sync.

- **Success:** `200`, message `تم الحفظ`, `data` = `DriveSourceResponse`.
- **Errors:** 404 `الفولدر غير موجود`; 409 `الفولدر ده اتفصل` (disconnected); 400 `طريقة التحديث لازم تكون AddDrafts أو Overwrite`; 400 `طريقة المزامنة لازم تكون Manual أو Automatic`; 400 `المزامنة التلقائية محتاجة إقرار دائم إن عندك حق استخدام محتوى الفولدر (acknowledgeStandingRights)`; ✨ 409 `إعدادات الفولدر اتغيرت في نفس الوقت — حدّث الصفحة وجرّب تاني` — another admin, or the scheduled sync, saved this folder first: nothing of this request was saved; reload and try again. A 400 or 409 saves nothing, the takeover of a stopped folder included.

---

### Check for changes

`POST /api/admin/drive-sources/{id}/check` — the **structure check** and the list of new, changed and removed files. **Nothing is downloaded.** No body. Also updates the folder's `lastCheckedAt` and `pendingChanges`.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "sourceId": 3,
    "folderName": "Electric Circuits 1",
    "newFiles": 1,
    "changedFiles": 1,
    "unchangedFiles": 38,
    "removedFiles": 1,
    "unsupportedFiles": 1,
    "truncated": false,
    "warnings": [],
    "files": [
      { "driveFileId": "1QwErTyUiOpAsDfGhJkL", "relativePath": "Books/Engineering Circuit Analysis (2026, Dr Ahmed Samy)/ch3.pdf", "change": "New", "kind": "Pdf", "sizeBytes": 5242880, "sourceType": "book", "referenceTitle": "Engineering Circuit Analysis", "problem": "مفيش فولدر مادة قبل فولدر النوع — حدد المادة في المعاينة" },
      { "driveFileId": "1ZxCvBnMaSdFgHjKlQwE", "relativePath": "Electric Circuits 1/Slides/Week 1 (2026, م. سارة علي)/week1", "change": "Changed", "kind": "GoogleSlides", "subjectTitle": "Electric Circuits 1", "sourceType": "slides", "referenceTitle": "Week 1" },
      { "driveFileId": "1PoIuYtReWqLkJhGfDsA", "relativePath": "Electric Circuits 1/notes.docx", "change": "Unsupported", "kind": "Unsupported", "sizeBytes": 20480, "problem": "النوع ده مش مدعوم (application/vnd.openxmlformats-officedocument.wordprocessingml.document) — PDF أو Google Docs / Slides بس" },
      { "driveFileId": "1MnBvCxZlKjHgFdSaPoI", "relativePath": "Electric Circuits 1/Books/old.pdf", "change": "Removed", "kind": "", "sizeBytes": 1048576, "problem": "اتشال من الفولدر — المحتوى اللي اتعمل منه زي ما هو" }
    ]
  }
}
```

| Field | Meaning |
|---|---|
| `newFiles` / `changedFiles` | What an import would fetch. A file counts as `New` until an import of it is **approved**; `Changed` when its revision moved since then (md5 for a PDF, the version for a Google Doc/Slides file). |
| `unchangedFiles` / `removedFiles` / `unsupportedFiles` | The rest. A removed file is noted, **never acted on**: nothing imported from it is deleted. |
| `truncated` | The folder holds more than `GoogleDrive:MaxFilesPerFolder` (500) files; only the first were read. |
| `warnings` | e.g. `الفولدر فيه أكتر من 500 ملف؛ اتقرا أول 500 بس`, or a folder deeper than `GoogleDrive:MaxDepth` (8): `الفولدر "…" أعمق من المسموح (8 مستويات) فماتقراش`. |
| `files[].change` | `New` \| `Changed` \| `Unchanged` \| `Removed` \| `Unsupported`. |
| `files[].kind` | `Pdf` \| `GoogleDoc` \| `GoogleSlides` \| `Shortcut` \| `Unsupported` (empty for a removed file). Shortcuts are never followed: `اختصار (shortcut) — مش بيتقرا؛ حط الملف نفسه في الفولدر`. |
| `files[].subjectTitle` / `sourceType` / `referenceTitle` | Where the import would place it, read from its path ([path rules](#upload-and-queue-an-import)); absent when the path does not say. |
| `files[].problem` | Why it will not be imported, or what does not fit the structure: `مفيش فولدر نوع (Books / Slides / Sections) في المسار — هيتسجل كتاب ممكن تغيّره في المعاينة`, `مفيش فولدر مادة قبل فولدر النوع — حدد المادة في المعاينة`. Absent when fine. |

- **Errors:** 409 not configured; 404 `الفولدر غير موجود`; 409 `الفولدر ده اتفصل`.

---

### Import the folder

`POST /api/admin/drive-sources/{id}/import` — fetch and import the folder's **new and changed** files (or all of them): a normal import whose files are downloaded in the background. Body `DriveImportRequest`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `acknowledgeRights` | bool | **yes, must be `true`** | The same declaration as every upload. |
| `onlyChanges` | bool | no | Default `true`: new and changed files only. `false`: every importable file again. |
| `chapterCount`, `lessonPages`, `extractImages`, `generateQuestions`, `subjectTitle`, `sourceType` | | no | As on the [upload form](#upload-and-queue-an-import) (`extractImages` defaults to `true`, `generateQuestions` to `false`). The target comes from the folder. |

```json
{ "acknowledgeRights": true, "onlyChanges": true, "generateQuestions": true }
```

- **Success:** `200`, message `جاري تحميل الملفات من Drive`, `data` = the new import (`ImportJobResponse`) with `status: "Fetching"`, `sourceKind: "drive"`, `originalName: "Drive: Electric Circuits 1"`, `driveSourceId`, the folder's `updateMode`, files `Pending`, and `progress: { "fetchedFiles": 0, "totalFiles": 2, "fetchedBytes": 0, "totalBytes": 9437184 }`. Follow it like any import: `importStatusChanged` arrives when the download ends (`Queued`, or `Failed` with `مفيش ملف اتحمّل من Drive — شوف سبب كل ملف`) and again when reading ends. Google Docs and Slides are exported as PDF; a file whose content is not a PDF fails with `الملف مش PDF (النوع اتحدد من محتوى الملف)`.
- ✨ **One import is capped** like one upload: at most `Import:MaxFiles` (200) files and `Import:MaxUploadMegabytes` (300 MB) in all, taken in path order (a single file larger than the byte cap is still taken when it is the first). The rest stay `New` / `Changed` and come with the next import or sync — nothing is dropped. Compare `progress.totalFiles` with the check's `newFiles + changedFiles` to tell the admin more is waiting.
- ✨ **One file's failure does not stop the others.** A file deleted from Drive or no longer shared fails with `الملف اتشال من Drive أو مبقاش متشارك مع المنصة`; one the platform lost access to with `المنصة مبقاش ليها صلاحية على الملف ده في Drive`; other refusals with `Drive رفض تحميل الملف (…)`, `الملف أكبر من الحجم المسموح`, `ملف Google Docs/Slides أكبر من 10 ميجا بعد التحويل لـ PDF — احفظه PDF في Drive` or `التحميل من Drive ما اكتملش`. The rest of the import goes on. A Drive **outage** pauses the fetch and it resumes later; an import Drive keeps failing for **24 hours** ends `Failed` with `Drive ما ردّش على المنصة لمدة يوم — جرّب تستورد تاني` (and `importStatusChanged`).
- **Errors:**

| Status | When | Example |
|---|---|---|
| 409 | Drive import not configured. | `الاستيراد من Google Drive مش متظبط على السيرفر (GoogleDrive:ServiceAccountKeyJson)` |
| 400 | `acknowledgeRights` is not `true`. | `لازم تأكد إن عندك حق استخدام المحتوى ده قبل الاستيراد (acknowledgeRights)` |
| 404 | No such folder, or out of scope. | `الفولدر غير موجود` |
| 409 | The folder was disconnected. | `الفولدر ده اتفصل` |
| 409 | ✨ An import of this folder is still in progress (`Fetching`, `Queued`, `Processing` or `ReadyForReview`). | `فيه استيراد من الفولدر ده لسه شغال — كمّله (وافق عليه) أو الغيه الأول` |
| 409 | ✨ The folder's university is **archived** (closed to new content). | `الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول` |
| 409 | Nothing new or changed (with `onlyChanges: true`), or nothing importable. | `مفيش ملفات جديدة أو متغيرة في الفولدر` |

- **Frontend notes:** ✨ the archived-university rule is checked here **and** again on approval (409). Approving the import is what marks its files as imported; until then they stay `New` on the next check. One import of a folder at a time: approve or cancel the open one before importing again.

**Automatic folders.** Every `GoogleDrive:SyncIntervalHours` (24 by default) the worker checks each `Active` folder that is `Automatic` (or `Manual` with `dailyNotification`), on the connecting admin's authority read again at that moment — if they no longer administer the folder's university, the folder goes to `status: "Error"` (with `lastError`) and the scheduled sync stops until another admin in scope [saves its settings](#change-a-folders-modes) and takes it over; automatic sync then needs that admin's own `acknowledgeStandingRights`. An automatic folder with changes is imported **and approved** with nobody at the screen — unless an import of it is still in progress — and the admin who connected it gets `importStatusChanged` with `Approved` (or `ReadyForReview` and the reason when it could not be approved). A manual folder with the notification gets [`driveChangesDetected`](#real-time-updates-signalr), at most about once a day.

---

### Disconnect a folder

`DELETE /api/admin/drive-sources/{id}` — stop using the folder. **Imported content stays** (it is the platform's copy); the folder's sync goes back to `Manual` and it leaves the list. Remove the service account from the folder's sharing in Drive too: until then it can still *see* the folder, though nothing reads it.

- **Success:** `200`, `{ "success": true, "message": "تم فصل الفولدر — شيل مشاركة المنصة من الفولدر في Drive كمان" }` (no `data`). Calling it again on a disconnected folder succeeds again.
- **Errors:** 404 `الفولدر غير موجود`. A disconnected folder can be connected again with [`POST`](#connect-a-folder).

---

## Assessment (learner)

Placement, lesson quiz preview, attempts, hints and topic statistics: `PlacementController`, `LessonQuizController`, `QuizAttemptController` and `UserTopicStatController` (`ElectroWorld/Controllers/AssessmentModule`), backed by `AssessmentBL.Services`.

- Success bodies are **bare DTOs**. Errors use the envelope with a [`code`](#error-codes) — framework 400s included; only a 415 is a framework `ProblemDetails` (see [Response shapes](#response-shapes)). Errors raised by the services carry `"data": null`.
- Most endpoints here are localized; see [Content language](#content-language).
- Timestamps and decimals can arrive in two formats; see [Dates, ids and numbers](#dates-ids-and-numbers).
- `imageDescription` is admin-only and never appears in these responses.

---

### Learner type & tracks

✨ **New in this release.** The first screen after sign-in, and it comes **before**
placement.

**Why it exists.** The product serves two audiences with nothing in common but the
subject. A nine-year-old follows one gamified ladder; a university student taking
**Circuits 1** follows a syllabus, and may take **Logic 1** the same term without
either course knowing about the other. There used to be one global level list, which
meant placing both on the same ladder — and adding eight courses to it would have
made the child's map forty levels long.

So levels now belong to a **track**, a learner enrols in one, and placement happens
per track.

#### Get the chooser

`GET /api/content/learner-type` — any signed-in user.

One call draws the whole screen: both learner types, and for each the tracks it
offers.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "learnerTypes": [
      {
        "learnerType": "Child",
        "title": "طفل",
        "description": "رحلة ملعّبة في عالم الكهرباء، مستوى ورا مستوى.",
        "requiresTrackChoice": false,
        "tracks": [
          { "id": 1, "code": "kids", "learnerType": "Child", "title": "عالم الكهرباء", "sortOrder": 1, "levelCount": 3, "isEnrolled": false, "isCurrent": false }
        ]
      },
      {
        "learnerType": "UniversityStudent",
        "title": "طالب جامعي",
        "description": "اختر الكورس اللي بتدرسه، وهنحدد مستواك فيه ونبدأ من المكان المناسب.",
        "requiresTrackChoice": true,
        "tracks": [
          { "id": 2, "code": "electronics-1", "learnerType": "UniversityStudent", "title": "إلكترونيات 1", "sortOrder": 1, "levelCount": 0, "isEnrolled": false, "isCurrent": false },
          { "id": 4, "code": "circuits-1", "learnerType": "UniversityStudent", "title": "دوائر كهربية 1", "sortOrder": 3, "levelCount": 12, "isEnrolled": false, "isCurrent": false }
        ]
      }
    ],
    "trackSelectionRequired": true
  }
}
```

| Field | Meaning |
|---|---|
| `current` | The learner's chosen track, or **absent** when they have not chosen — ✨ or when the current enrolment is of the other account type (after a Platform admin changed it) — which is the state this screen exists to resolve, not an error. When present, skip the screen and go to `GET /api/placement`. |
| `trackSelectionRequired` | ✨ Always present. `true` when the learner has no current track of their own type: show this screen. Their enrolments and progress are all kept. |
| `accountType` | ✨ The account's fixed type (`Child` \| `UniversityStudent`), absent while not chosen. **Once it is set, `learnerTypes` holds only that type.** University subjects of a university are **not** in this list: they are chosen through the [university journey](#university-academics-student). |
| `requiresTrackChoice` | Whether to show the track list. `false` for a child: there is one ladder, and asking "which course?" when there is only one is a question with no meaning. |
| `levelCount` | How big the course is. Worth showing before a student commits to one. |
| `description` | ✨ The track's description, when it has one (absent otherwise). |
| `isEnrolled` / `isCurrent` | Lets the screen say "continue" rather than "start". |
| `code` | Stable machine name (`circuits-1`). Prefer it over `id` if your UI special-cases a course. |

The seeded tracks are `kids`, `electronics-1`, `electronics-2`, `circuits-1`,
`circuits-2`, `control-1`, `control-2`, `logic-1`, `logic-2`. Admins add more.

#### Choose

`PUT /api/content/learner-type` — any signed-in user.

```json
{ "learnerType": "UniversityStudent", "trackId": 4 }
```

| Field | Rules |
|---|---|
| `learnerType` | Required. `Child` or `UniversityStudent`, **case-insensitive**. |
| `trackId` | Omit it only when the type has **exactly one** open track (the kids track for a child): it is then chosen automatically, for either type. With several the call fails with `لازم تختار الكورس`; with none, `لا توجد مسارات متاحة لنوع المتعلم ده حاليًا`. |

- **Success:** `200`, message `تم حفظ اختيارك`, the envelope wrapping the enrolment (`trackId`, `trackCode`, `trackTitle`, `learnerType`, `isCurrent`, `enrolledAt`, `levelCount`).
- **Errors:** `400` `"نوع المتعلم غير صالح (Child | UniversityStudent)"`, `"لازم تختار الكورس"`, `"المسار المحدد غير موجود"`, `"المسار المحدد لا يتوافق مع نوع المتعلم"`, `"المسار المحدد غير متاح للتسجيل حاليًا"`, ✨ `"مواد الجامعات بتتختار من PUT /api/academics/me/subjects/{id}"` (a `trackId` of a university subject), ✨ an age that does not fit the type (`"سن حساب الطفل لازم يكون بين 6 و 15 سنة"` / `"سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر"`), `"لا توجد مسارات متاحة لنوع المتعلم ده حاليًا"`, `"البيانات المرسلة غير صحيحة"` (no body), `"المستخدم غير موجود"`, `"تعذّر حفظ الاختيار بسبب طلب متزامن، برجاء إعادة المحاولة"` (a concurrent request won — retry; a **400** here, while Academics answers the same race with 409); ✨ `409` `"نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق. تواصل مع الدعم لو محتاج تغييره."` (the account already has the **other** type; `نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق.` when two first choices raced); `401`.

- ✨ **The first choice fixes the account type.** For a learner account that has not chosen yet, this call also sets its account type, exactly like [`PUT /api/users/me/account-type`](#choose-account-type-first-login). Choosing the other type afterwards is a `409`. Parents and admins have no account type and enrol as before.

- **Frontend notes:**
  - **Idempotent.** Sending the same choice again creates nothing and resets nothing. Choosing a track the learner is already enrolled in makes it current again, with their progress and placement intact.
  - There is **no `userId` in the body** — it comes from the token. If it were in the body, one child could enrol another in a course.

#### The learner's enrolments, and switching

`GET /api/content/learner-type/enrollments` lists them all, current first — a
university student may hold Circuits 1 and Logic 1 at once, each with its own
placement and progress.

✨ After a Platform admin [changed the account type](#admin-change-a-learners-account-type),
enrolments of the other type are still listed (their progress is kept) but always with
`isCurrent: false`.

`PUT /api/content/learner-type/current/{trackId}` switches which one the app opens
on, without touching progress in either. Success: `200`, message `تم تبديل المسار`,
the enrolment. Errors: `400` `"مش مسجّل في المسار ده. اختاره من شاشة البداية الأول."`
when they are not enrolled in it (use the chooser to enrol first); ✨ `409`
`"المسار ده لنوع حساب تاني، فمينفعش يتفتح من حسابك. اختار مسار من شاشة البداية."` for a
track of the other account type; `400` `"تعذّر حفظ الاختيار بسبب طلب متزامن، برجاء إعادة المحاولة"`
when a concurrent request won.

**A university student chooses freely.** There are no prerequisites between courses:
Circuits 2 can be enrolled in without Circuits 1. Their department decided what they
are registered for; the app is not the registrar.

---

### Chapters (university tracks)

Controller: `ChaptersController` (`ElectroWorld/Controllers/Content`), backed by
`ContentBL.Services.ChapterService`.

**On a university track a level is a chapter, and the chapter is taught three times
over — from the book, the section and the lecture.** The three are the same material
said three ways, so **finishing any one of them finishes the chapter**, and the other
two stay open for revision without being required.

Two consequences for the client:

- ✨ On a university subject the unit is the **reference** (one book, one Doctor's slides, one TA's sections): gating, progress and completion run per reference exactly as described below for sources, and **finishing any one reference completes the chapter**.
- **Lesson gating runs *within* a source.** Lesson 3 of the book is unlocked by
  lesson 2 of the book, never by the section's last lesson. The first lesson of
  *each* source is open, so the learner may start from any of the three.
- **A completed chapter unlocks every lesson in it**, with the lesson-access reason
  `ChapterAlreadyComplete` — open for revision, none of them required.

#### The chapter map

`GET /api/content/chapters?trackId=` — any signed-in user. One call draws the whole
course screen.

`trackId` is optional; omit it for the learner's current track.

- **Success:** `200 OK`, `ApiResponse<ChapterMapResponse>` →
  [`mock_chapter_map.json`](mocks/mock_chapter_map.json)
- **`400`:** no `trackId` and no track chosen yet — ✨ or the current track is of the other account type (after a Platform admin changed it) — (`لازم تختار المسار الأول من PUT /api/content/learner-type`) → send them to `GET /api/content/learner-type` (a university student: to the [university journey](#university-academics-student)).
- ✨ **`404`** `المسار غير موجود`: no such track, **or** a draft track (subject), **or** a subject of a university that is not `Active` (suspended or archived) — those do not exist for a learner.

```json
{
  "trackId": 12,
  "trackCode": "subj-3f9a1c0b2d4e",
  "trackTitle": "Electric Circuits 1",
  "usesChapters": true,
  "allowsSelfDeclaredSkip": true,
  "chapters": [
    {
      "levelId": 41,
      "title": "Chapter 1: Basic Laws",
      "order": 1,
      "isCompleted": true,
      "completedVia": "reference",
      "isSelfDeclared": false,
      "completedAt": "2026-10-03T10:15:00Z",
      "isUnlocked": true,
      "sources": [],
      "references": [
        { "referenceId": 31, "title": "Engineering Circuit Analysis", "sourceType": "book", "academicYear": 2026, "instructorName": "د. أحمد سامي", "instructorRole": "Doctor", "lessonCount": 5, "completedLessonCount": 5, "isComplete": true, "isChosen": true },
        { "referenceId": 32, "title": "Lecture slides", "sourceType": "slides", "academicYear": 2026, "instructorName": "م. سارة علي", "instructorRole": "TA", "lessonCount": 4, "completedLessonCount": 1, "isComplete": false, "isChosen": false }
      ],
      "completedReferenceId": 31
    }
  ],
  "chosenReferenceId": 31
}
```

| Field | What it means for the UI |
|---|---|
| `usesChapters` | `false` for the kids track, and `sources` is then empty — render it as a plain level list. **No `400`:** you do not need to know the track type before asking. → [`mock_chapter_map_child_track.json`](mocks/mock_chapter_map_child_track.json) |
| `allowsSelfDeclaredSkip` | Whether to show the "I have already done this" button at all. |
| `isUnlocked` | The chapter before it is complete (the first chapter is always unlocked). Draw the padlock from this. |
| `isCompleted` | Done by *any* route. This is what unlocks the next chapter. |
| `completedVia` | `book` \| `section` \| `slides` \| `lecture` \| `reference` \| `quiz` \| `placement` \| `self`. ✨ `reference` = finished by completing one reference's lessons (see `completedReferenceId`). |
| `isSelfDeclared` | Unverified — the learner said so. Only these can be undone. |
| `sources[]` | One tab per presentation. A source with no published lessons is **absent**, so there is never an empty tab to render. |
| `completedLessonCount` / `lessonCount` | Per-source progress, ready to show as `3/5`. |
| `chosenReferenceId` | ✨ Top level. The reference the student chose for this subject ([`PUT /api/academics/me/subjects/{id}`](#study-a-subject-from-a-reference)); absent when none. Open that reference's tab first. |
| `sources[]` (changed) | ✨ Now covers only lessons **without** a `referenceId` (the original per-source chapters). Their `lecture` source is reported as `slides`. On a subject whose lessons carry a reference, `sources` is empty and the tabs come from `references[]`. |
| `references[]` | ✨ Per chapter: one entry per reference that has visible lessons in it — `referenceId`, `title`, `sourceType`, `academicYear`, `instructorName`, `instructorRole`, `lessonCount`, `completedLessonCount`, `isComplete`, `isChosen`. **Finishing any one reference completes the chapter.** Empty on tracks without references. |
| `completedReferenceId` | ✨ Per chapter: the reference whose lessons completed it, when that is how it was completed. |

✨ **Only chapters a learner may see are listed:** a chapter with no published lesson is left out (✨ unless the learner already completed it), and an **archived** chapter is shown only to learners who had already started it (with their progress).

> After a level-skip pass or a placement, every source reads as complete — the
> lessons really are credited as known. `completedVia` is what tells a chapter the
> student read apart from one they were placed above.

#### Skip a chapter on your own word

```text
POST   /api/content/chapters/{levelId}/complete
DELETE /api/content/chapters/{levelId}/complete
```

Any signed-in user. **No quiz, no lessons, no verification — at the student's own
responsibility, by design.**

The learner this is for has already covered the chapter in their own lectures and may
hold a grade in it. Making them re-sit it, or pass a skip quiz on material they were
examined on last term, is a reason to close the app rather than a reason to study.

- **`POST` success:** `200 OK` →
  [`mock_chapter_self_declared.json`](mocks/mock_chapter_self_declared.json).
  Records `completedVia: "self"`, `isSelfDeclared: true`, and unlocks the next
  chapter. **Idempotent:** a second call describes what is already there rather than
  failing.
- **`POST` `400`:** the track does not allow it →
  [`mock_chapter_self_declare_not_allowed.json`](mocks/mock_chapter_self_declare_not_allowed.json).
  Kids tracks never do: an eight-year-old tapping "I already know this" is not a
  statement about what they know. Also `400` when the learner is not enrolled in the
  track (`لازم تكون مسجّل في المسار ده الأول`).
- ✨ **`POST` `404`** `المستوى غير موجود`: no such level, **or** one this learner may not
  see (no published lesson, or archived and never started by them) — declaring a draft
  chapter done would be progress on content that does not exist for them.
- **`DELETE` success:** `200 OK` →
  [`mock_chapter_self_declared_revoked.json`](mocks/mock_chapter_self_declared_revoked.json).
  The chapter reopens from the beginning. **Idempotent:** a chapter that was never
  marked returns `200` with `isCompleted: false`.
- **`DELETE` `400`:** the completion was *earned* →
  [`mock_chapter_revoke_earned.json`](mocks/mock_chapter_revoke_earned.json).
  A chapter finished by working through a source, by passing the level-skip quiz, or
  by placement is an achievement rather than a decision — `DELETE` must not erase
  real progress on one request.

**For a verified skip, use the level-skip challenge instead:**
`POST /api/level-skip/{levelId}/start`. That one is proof; this one is trust.

#### Lesson access on a chapter track

[`GET /api/content/levels/{levelId}/access`](#level-access-the-whole-lesson-list-at-once) (and `GET /api/content/lessons/{lessonId}/access`) gain one reason value:

| `reason` | Meaning |
|---|---|
| `ChapterAlreadyComplete` | Open, but not required — the chapter is done and this lesson belongs to a source they did not use. |

→ [`mock_lesson_access_chapter_complete.json`](mocks/mock_lesson_access_chapter_complete.json)

---

### Placement status

`GET /api/placement`: called right after sign-in, and after the learner has chosen a
track.

- **Auth:** roles: `Child`.
- **Success:** `200 OK`, a bare `PlacementStatusDto`:

```json
{
  "status": "Required",
  "placementQuizId": 7,
  "trackId": 4,
  "trackTitle": "دوائر كهربية 1",
  "maxQuestions": 20,
  "questionsAsked": 0
}
```

| `status` | Meaning | What the app does |
|---|---|---|
| `TrackNotChosen` | ✨ **New.** No track chosen yet. | Send them to `GET /api/content/learner-type`. There is nothing to place them *within* until they choose. |
| `Required` | New learner. | Show the test. |
| `Optional` | They already have quiz history (joined before placement existed). | You may offer it. |
| `InProgress` | A test is open. | `POST /api/placement/start` resumes it at `currentStageNumber`. |
| `Completed` | Placed. `result` is included. | Skip. |
| `Unavailable` | No active placement quiz, or no level in the track has assessment questions. | Skip. |

| Field | Meaning |
|---|---|
| `trackId` / `trackTitle` | The curriculum the learner is being placed within. Absent for `TrackNotChosen`. |
| `maxQuestions` | ✨ The **hard cap** on the whole test. Worth showing before the child starts: "about 20 questions" is a promise this test keeps. |
| `currentStageNumber`, `questionsAsked` | Where an in-progress test has got to. |

- **Errors:** `401`; `403` if not `Child`; `500`.
- **Mocks:** `mock_placement_status_required.json`, `mock_placement_status_completed.json`.

---

### Start or resume placement test

`POST /api/placement/start`

⚠️ **Changed in this release: the test is adaptive and served in STAGES.**

It used to hand over every question at once — four per level, so a forty-level track
meant **160 questions** between a new learner and the app. Nobody finishes that, so a
feature meant to help a learner start became the thing that stopped them. Capping the
old design would not have helped either: a cap on an exhaustive sweep just truncates
it somewhere arbitrary.

Instead it now probes **one level at a time**: a few questions, graded before the next
stage is served, bisecting to the first level the learner has not mastered. Forty
levels resolve in about **six stages, eighteen questions** — whatever the learner's
true level is — and `maxQuestions` is a cap the test cannot exceed.

- **Auth:** roles: `Child`.
- **Success:** `200 OK`, a `PlacementStageDto` holding **one stage**:

```json
{
  "attemptId": 58,
  "quizId": 7,
  "trackId": 4,
  "stageNumber": 1,
  "levelId": 12,
  "levelTitle": "تحليل الدوائر",
  "questionsAsked": 3,
  "maxQuestions": 20,
  "estimatedStagesRemaining": 5,
  "isComplete": false,
  "language": "ar",
  "languageFallbackApplied": false,
  "questions": [
    {
      "questionId": 301,
      "questionText": "ما قانون أوم؟",
      "questionType": "MultipleChoice",
      "difficulty": "Medium",
      "displayOrder": 1,
      "points": 1,
      "options": [
        { "optionId": 3001, "optionText": "V = I × R", "displayOrder": 1 },
        { "optionId": 3002, "optionText": "V = I ÷ R", "displayOrder": 2 }
      ]
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `stageNumber` | Post this stage's answers to `.../stages/{stageNumber}/answer`. |
| `levelId` / `levelTitle` | The level being checked — show it, so the child sees what is being asked about rather than a bare question count. |
| `questionsAsked` / `maxQuestions` | A progress bar the child can trust: the test genuinely cannot exceed the cap. |
| `estimatedStagesRemaining` | Worst case. It can finish sooner, never later. |
| `isComplete` | `false` here. It becomes `true` on the stage that ends the test. |

- **Errors:**

| Status | When | Message |
|---|---|---|
| 401 / 403 | Not signed in / not `Child` | — |
| 400 | No track chosen yet | `"اختر إن كنت طفلًا أو طالبًا جامعيًا أولًا من شاشة البداية"` |
| 409 | Already placed **in this track** | `"تم تحديد مستواك بالفعل في هذا المسار، لا يمكن إعادة اختبار تحديد المستوى"` |
| 404 | No active placement quiz | `"لا يوجد اختبار تحديد مستوى متاح حاليًا"` |
| 400 | ✨ The track has no levels | `"اختبار تحديد المستوى غير متاح حاليًا: لا توجد مستويات في هذا المسار"` |
| 400 | The track has no level with active assessment questions | `"اختبار تحديد المستوى غير متاح حاليًا: لا توجد أسئلة تقييم مفعّلة للمستويات"` |
| 400 | ✨ The level chosen for the first stage has no usable assessment questions (deactivated, or without a correct option, since the probe map was read) | `"المستوى رقم 4 لا يحتوي على أسئلة تقييم مفعّلة"` / `"المستوى رقم 4 لا يحتوي على أسئلة تقييم قابلة للتصحيح"` |
| 409 | ✨ Two starts raced and the winner's test could not be read back (rare; the normal outcome is the open test, resumed) | `"تعذّر بدء اختبار تحديد المستوى بسبب طلب متزامن، برجاء إعادة المحاولة"` |

An open test is resumed (it is never restarted) before any of the checks after "already placed".

- **Frontend notes:**
  - **Safe to press twice.** A second call resumes the open test at the stage awaiting an answer; it never discards stages already answered.
  - **Not through `/api/quiz-attempts`.** Starting or submitting a placement attempt there is a `400` pointing here — those endpoints answer everything at once, which is exactly what this replaced.

---

### Answer a placement stage

✨ **New in this release.**

`POST /api/placement/attempts/{attemptId}/stages/{stageNumber}/answer`

- **Auth:** roles: `Child`. Only your own attempts.
- **Request body:**

```json
{
  "answers": [
    { "questionId": 301, "selectedOptionId": 3001 },
    { "questionId": 302, "selectedOptionId": 3014 },
    { "questionId": 303, "selectedOptionId": 3021 }
  ]
}
```

Send an answer for **every** question of the stage, right or wrong. A missing answer
is a `400` naming the gaps: a placement decision made from a partial stage would be
wrong in a way the learner could not see.

- **Success:** `200 OK`, another `PlacementStageDto`. **Loop on `isComplete`:**
  - `false` — `questions` is the next stage. Post its answers to `.../stages/{stageNumber + 1}/answer`.
  - `true` — `result` is the placement:

```json
{
  "attemptId": 58,
  "stageNumber": 6,
  "questionsAsked": 18,
  "maxQuestions": 20,
  "estimatedStagesRemaining": 0,
  "isComplete": true,
  "result": {
    "levelId": 9,
    "levelTitle": "الدوائر المتسلسلة",
    "levelOrder": 9,
    "trackId": 4,
    "scorePercentage": 66.67,
    "passPercentage": 75,
    "placedAt": "2026-09-28T09:20:11.4210000Z",
    "questionsAsked": 18,
    "stoppedAtQuestionLimit": false,
    "lessonsCompleted": 22,
    "levels": [
      { "levelId": 4, "levelTitle": "أساسيات", "questionsAsked": 3, "correctAnswers": 3, "totalPoints": 3, "earnedPoints": 3, "scorePercentage": 100, "mastered": true, "assessed": true, "probed": true },
      { "levelId": 9, "levelTitle": "الدوائر المتسلسلة", "questionsAsked": 3, "correctAnswers": 1, "totalPoints": 3, "earnedPoints": 1, "scorePercentage": 33.33, "mastered": false, "assessed": true, "probed": true }
    ]
  },
  "language": "ar"
}
```

| Result field | Meaning |
|---|---|
| `levelId` | Where to start the learner. |
| `lessonsCompleted` | Lessons the placement marked complete — every lesson of every level it **probed and passed** below the placed one. The map shows them done rather than as homework the child never did, and the lesson gate lets them straight in. |
| `questionsAsked` | What the test cost. Under `maxQuestions`, always. |
| `stoppedAtQuestionLimit` | Rare: the search ran out of questions before it converged, so the placement is the conservative end of what was still in doubt. |
| `levels[]` | ⚠️ **Only the levels the test actually PROBED**, plus the placed one. It is not every level: listing forty with zeros would suggest the learner failed thirty-nine, when the truth is the search never asked. `probed: false` marks the placed level when it was not itself probed. |

- **Errors:**

| Status | When | Message |
|---|---|---|
| 400 (framework) | Body missing or malformed | `بيانات الطلب غير صحيحة في الحقول: …` |
| 415 (framework) | `Content-Type` not `application/json` | A framework `ProblemDetails`, not the envelope |
| 404 | Not one of YOUR attempts | `"المحاولة رقم 58 غير موجودة"` |
| 410 | The test expired (or was abandoned) | `"اختبار تحديد المستوى رقم 58 انتهت صلاحيته، برجاء بدء اختبار جديد"` |
| 409 | ✨ No stage is waiting for an answer | `"المحاولة رقم 58 ليس فيها مرحلة في انتظار إجابة"` |
| 409 | The stage has not started yet | `"المرحلة رقم 3 لم تبدأ بعد؛ المرحلة الحالية هي رقم 2"` |
| 400 | ✨ The track has no levels any more | `"لا توجد مستويات متاحة لتحديد مستوى الطالب"` |
| 400 | ✨ An `answers` item is `null` | `"قائمة الإجابات تحتوي على عنصر فارغ"` |
| 400 | ✨ The same question twice | `"السؤال رقم 302 مكرر في قائمة الإجابات"` |
| 400 | An answer names a question from another stage | `"السؤال رقم 401 لا يخص هذه المرحلة"` |
| 400 | A question of the stage is unanswered | `"يجب الإجابة على كل أسئلة المرحلة؛ الأسئلة بدون إجابة: 302"` |
| 400 | `selectedOptionId` does not exist | `"الاختيار رقم 3099 غير موجود"` |
| 400 | ✨ `selectedOptionId` belongs to another question | `"الاختيار رقم 3014 لا يخص السؤال رقم 301"` |
| 409 | ✨ A concurrent answer for the same stage was saved first; nothing of this request was saved | `"تم تسجيل إجابات المرحلة رقم 2 بالفعل، برجاء إعادة تحميل الاختبار"` |
| 400 | ✨ The next stage's level has no usable assessment questions | `"المستوى رقم 9 لا يحتوي على أسئلة تقييم مفعّلة"` / `"المستوى رقم 9 لا يحتوي على أسئلة تقييم قابلة للتصحيح"` |
| 409 | ✨ The placement was written by a concurrent request (the learner is placed in this track) | `"تم تحديد مستواك بالفعل في هذا المسار، لا يمكن إعادة اختبار تحديد المستوى"` |

A completed attempt answers `200` with its result again, whatever the stage number; a stage number **lower** than the one waiting is a double-tapped Send and is answered with the stage actually waiting.

- **Frontend notes:**
  - **Safe to send twice.** Answering a stage that was already graded returns the stage actually waiting — nothing is graded twice and no answer is lost.
  - **Only probed levels are credited.** A level the bisection skipped over is one nobody checked, so its lessons are *not* marked complete: telling a child they had finished work they never saw would be worse than the extra lessons.
  - **The trade-off, stated plainly.** Bisection assumes that mastering level 20 implies level 19. A learner with a gap low down who is strong higher up can be placed one level generous. The exhaustive alternative was more accurate and required 160 questions, so nobody completed it — and the first lesson quiz corrects the error anyway.

---

### Lesson quiz preview

`GET /api/quizzes/for-lesson/{lessonId}`: called by the child app on the lesson screen, to draw the "start the quiz" card.

⚠️ **Changed in this release: this no longer returns the questions.**

The questions of a quiz are served in exactly one place — `POST /api/quiz-attempts` — because only that response is the **frozen** set the submission is graded against. Serving a second, unfrozen copy here invited the app to render one set and submit against another (an admin editing the quiz in between was enough), and it made a screen that needs a title and a count carry the whole quiz. Render the card from this response; render the quiz itself from the attempt.

- **Auth:** Bearer token (any role). Class-level `[Authorize]` on `LessonQuizController` has no roles.
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`. The quiz title and description use the same fallback chain.
- **Caching:** `PublicContent` — up to 60 s, varying by language ([Response caching](#response-caching)).
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `lessonId` | int (path) | yes | Route constraint `:int`. A non-integer value matches no route and returns a 404 with no envelope. |
| `language` | string (query) | no | `en` or `ar`. Anything else → `ar`. |

- **Request body:** none.
- **Success:** `200 OK`. The body is a bare `LessonQuizResponseDto`. (`description` is absent here because it is null — see [JSON](#json).)

```json
{
  "quizId": 15,
  "lessonId": 5,
  "title": "اختبار الدائرة الكهربية",
  "totalQuestions": 3,
  "totalPoints": 5,
  "language": "ar",
  "languageFallbackApplied": false
}
```

| Field | Meaning |
|---|---|
| `quizId` | Pass to `POST /api/quiz-attempts?quizId={quizId}`. |
| `totalQuestions` | Count of **active** questions, which is what a first attempt would contain. |
| `totalPoints` | Sum of those questions' points: what a perfect attempt is worth. ✨ New. |
| `languageFallbackApplied` | True if the quiz title or description is not in the requested language. |

- **Errors:**

| Status | When | Example message |
|---|---|---|
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | Lesson does not exist **or** is not visible to learners — not published, ✨ or in a draft subject / draft reference, or in a university that is not active (`QuizService.GetForLessonAsync`; the cases are indistinguishable) | `"الدرس رقم 5 غير موجود"` (lesson 5 does not exist) |
| 404 | The lesson has no active `LessonQuiz` with at least one active question | `"لا يوجد اختبار متاح للدرس رقم 5"` (no quiz available for lesson 5) |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

- **Frontend notes:**
  - **Migration:** any code reading `questions` from this response must move to `POST /api/quiz-attempts`. There is no flag to get the old shape back.
  - **Mock:** `mock_lesson_quiz.json` (updated to the new shape).
  - If a lesson has several active LessonQuizzes, the newest is used.
  - Treat a 404 as "no quiz for this lesson" and hide the quiz entry point.
  - ✨ This response is cached for everyone, so it cannot know who asks: it ignores whether the lesson's chapter is archived. Starting the quiz is checked **per learner** — a learner who never started an archived chapter gets 404 `الاختبار رقم {quizId} غير متاح` from `POST /api/quiz-attempts`.
  - Mocks: `mock_lesson_quiz.json` and `mock_lesson_quiz_not_found.json`.

---

### Level quiz lookup

✨ **New in this release.**

`GET /api/quizzes/for-level/{levelId}`: answers "the child is on level 3 — which quiz do I open?" in one call. The app previously had to page through the Admin quiz list (which a child cannot even call) and guess which quiz belonged to the level.

Returns the level's active **LevelAssessment** quiz. Same shape as the per-lesson lookup — a summary, not the questions. ⚠️ Not the same visibility rule: it only checks that the level **exists** (any level, unfiltered), so it also answers for an archived level or a level of a draft subject or a non-active university, where the per-lesson lookup would answer 404.

- **Auth:** Bearer token (any role).
- **Headers / language:** `Authorization`. Localized like the per-lesson lookup.
- **Caching:** `PublicContent` — up to 60 s.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `levelId` | int (path) | yes | Route constraint `:int`. |
| `language` | string (query) | no | `en` or `ar`. Anything else → `ar`. |

- **Request body:** none.
- **Success:** `200 OK`, a bare `LevelQuizResponseDto`:

```json
{
  "levelId": 3,
  "quizId": 21,
  "title": "تقييم المستوى الثالث",
  "totalQuestions": 8,
  "totalPoints": 12,
  "language": "ar",
  "languageFallbackApplied": false
}
```

- **Errors:**

| Status | When | Example message |
|---|---|---|
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | No such level | `"المستوى رقم 3 غير موجود"` |
| 404 | The level has no active `LevelAssessment` quiz with active questions | `"لا يوجد اختبار متاح للمستوى رقم 3"` |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

- **Frontend notes:**
  - Start it with `POST /api/quiz-attempts?quizId={quizId}`, exactly like a lesson quiz.
  - A 404 means the level has no assessment yet: hide the entry point rather than showing an error.
  - **Mock:** `mock_level_quiz.json`.

---

### Start attempt (first attempt or retry)

`POST /api/quiz-attempts?quizId={quizId}[&previousAttemptId={attemptId}][&language=]`: called by the child app to start answering a quiz, or to retry the wrong answers of a finished attempt.

- **Auth:** Bearer token (any role). Class-level `[Authorize]` with no roles, and no action-level attribute.
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `quizId` | int | yes (in practice) | Must be an existing, active quiz, and not the Placement quiz. A lesson's quiz also needs its lesson to be **visible to the caller** (published — ✨ and, in an archived chapter, one the caller started). If omitted, it binds to `0` and returns 404 `"الاختبار رقم 0 غير موجود"`. A non-numeric value is a framework 400 (envelope). |
| `previousAttemptId` | long | no | Omit for a first attempt. For a retry: must be **your own** attempt of the **same** `quizId`, with status `Completed`, not already retried, and with at least one wrong MCQ/TF answer. ✨ Not allowed for a level-skip quiz (400). |
| `language` | string | no | `en` or `ar`. |

- **Request body:** none.
- **Success:** `201 Created`. The `Location` header points to `GET /api/quiz-attempts/{attemptId}`. The body is a bare `QuizAttemptResponseDto`.

First attempt:
```json
{
  "attemptId": 42,
  "quizId": 15,
  "startedAt": "2026-09-10T18:30:00.1234567Z",
  "language": "ar",
  "languageFallbackApplied": false,
  "questions": [
    {
      "questionId": 101,
      "questionText": "ما هو الجهد الكهربي؟",
      "questionType": "MultipleChoice",
      "imageUrl": null,
      "difficulty": "Easy",
      "displayOrder": 1,
      "points": 1,
      "currentHint": null,
      "options": [
        { "optionId": 1001, "optionText": "فرق الجهد بين نقطتين", "imageUrl": null, "displayOrder": 1 },
        { "optionId": 1002, "optionText": "مقاومة مرور التيار", "imageUrl": null, "displayOrder": 2 }
      ]
    },
    {
      "questionId": 102,
      "questionText": "ما وحدة قياس المقاومة الكهربية؟",
      "questionType": "MultipleChoice",
      "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
      "difficulty": "Medium",
      "displayOrder": 2,
      "points": 2,
      "currentHint": null,
      "options": [
        { "optionId": 1004, "optionText": "الأوم", "imageUrl": null, "displayOrder": 1 },
        { "optionId": 1005, "optionText": "الفولت", "imageUrl": null, "displayOrder": 2 },
        { "optionId": 1006, "optionText": null, "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png", "displayOrder": 3 }
      ]
    },
    {
      "questionId": 103,
      "questionText": "المصباح يضيء بدون مصدر كهربي.",
      "questionType": "TrueFalse",
      "imageUrl": null,
      "difficulty": "Easy",
      "displayOrder": 3,
      "points": 1,
      "currentHint": null,
      "options": [
        { "optionId": 1010, "optionText": "صح", "imageUrl": null, "displayOrder": 1 },
        { "optionId": 1011, "optionText": "خطأ", "imageUrl": null, "displayOrder": 2 }
      ]
    },
    {
      "questionId": 104,
      "questionText": "اشرح بأسلوبك لماذا يضيء المصباح عند غلق الدائرة الكهربية.",
      "questionType": "Essay",
      "imageUrl": null,
      "difficulty": "Hard",
      "displayOrder": 4,
      "points": 3,
      "currentHint": null,
      "options": []
    }
  ]
}
```
Retry of attempt 42, where question 102 was wrong (`?quizId=15&previousAttemptId=42`):
```json
{
  "attemptId": 43,
  "quizId": 15,
  "startedAt": "2026-09-10T18:45:00.7654321Z",
  "language": "ar",
  "languageFallbackApplied": false,
  "questions": [
    {
      "questionId": 102,
      "questionText": "ما وحدة قياس المقاومة الكهربية؟",
      "questionType": "MultipleChoice",
      "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
      "difficulty": "Medium",
      "displayOrder": 2,
      "points": 2,
      "currentHint": "افتكر إن الوحدة اسمها على اسم العالم الألماني.",
      "options": [
        { "optionId": 1004, "optionText": "الأوم", "imageUrl": null, "displayOrder": 1 },
        { "optionId": 1005, "optionText": "الفولت", "imageUrl": null, "displayOrder": 2 },
        { "optionId": 1006, "optionText": null, "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png", "displayOrder": 3 }
      ]
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `attemptId` | The attempt id. Needed for get, submit, hint and result. |
| `resumed` | ✨ **New.** `true` when this call re-served an attempt that was already open instead of creating one — a double tap, or a retry after a lost response. The attempt, its questions and its frozen points are exactly what the first call returned. |
| `startedAt` | UTC, with `Z`. The attempt expires `Assessment:InProgressAttemptTimeoutMinutes` (default 180, minimum 30) after this. On a resumed attempt this is the ORIGINAL start time. |
| `expiresAt`, `timeLimitSeconds` | ✨ **New.** Present only for a quiz played against a clock (today: the level-skip challenge). Absent for every other quiz. On a resumed attempt they describe the time LEFT, not a fresh window. |
| `hearts` | ✨ **New.** Present only for a quiz played on hearts (today: the level-skip challenge): wrong answers allowed before the run is lost. |
| `removedQuestionIds`, `notice` | ✨ **New.** On a retry: questions the child got wrong last time that an admin has deactivated since, and a ready-to-show sentence explaining their absence. `removedQuestionIds` is `[]` and `notice` is absent when there is nothing to say. |
| `questions[]` | First attempt: every **active** question of the quiz, ordered by `displayOrder`. Retry: only questions that were **wrong** in `previousAttemptId` and are still active, ordered by `displayOrder` (the original numbers are kept, e.g. `2`). A retry never contains essays. |
| `questions[].points` | Frozen into this attempt (`QuizAttemptQuestions.Points`). The submit is scored with these values, even if an admin changes the question later. |
| `questions[].currentHint` | First attempt: `null`. Retry: the latest hint saved on that question in the previous attempt, in the requested language, or else the latest in any language. It can be a post-submit AI hint or a Hint-button hint. `null` if there is none. |
| `languageFallbackApplied` | True if any question or option text fell back. |

- **Errors** (in the order the service checks them, `QuizAttemptService.StartAsync`):

| Status | When | Example message |
|---|---|---|
| 400 (framework) | `quizId` or `previousAttemptId` not a number | `بيانات الطلب غير صحيحة في الحقول: quizId` (envelope, `code: Validation`) |
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | Quiz does not exist | `"الاختبار رقم 15 غير موجود"` (quiz 15 does not exist) |
| 400 | Quiz is inactive | `"الاختبار رقم 15 غير مفعّل"` (quiz 15 is not active) |
| 404 | ✨ The quiz's lesson is not visible to **this learner** — missing, draft or hidden, in a draft subject / reference or a non-active university, or in an archived chapter they never started | `"الاختبار رقم 15 غير متاح"` (quiz 15 not available) |
| 400 | ✨ The **Placement** quiz: it is served stage by stage | `"اختبار تحديد المستوى يبدأ من POST /api/placement/start"` |
| 400 | ✨ Level-skip quiz with `previousAttemptId` | `"اختبار تخطي المستوى لا تتم إعادته"` (the level-skip challenge is not retried) |
| 400 | ✨ Level-skip quiz that is not linked to a level | `"اختبار تخطي المستوى رقم 31 غير مرتبط بمستوى"` |
| 400 | ✨ Level-skip quiz whose level's published lessons cannot fill a whole paper (an open challenge is resumed before this check) | `"اختبار تخطي المستوى رقم 2 غير متاح حاليًا: أسئلة الدروس المنشورة في المستوى أقل من 10 سؤال"` (the number after `رقم` is the **level** id) |
| 400 | First attempt: quiz has no active questions | `"الاختبار رقم 15 لا يحتوي على أسئلة مفعّلة"` (quiz has no active questions) |
| 404 | Retry: `previousAttemptId` does not exist **or belongs to someone else** | `"المحاولة رقم 42 غير موجودة"` (attempt 42 does not exist) |
| 400 | Retry: previous attempt is of another quiz | `"المحاولة رقم 42 لا تخص الاختبار رقم 15"` (attempt 42 does not belong to quiz 15) |
| 400 | Retry: previous attempt not Completed (still InProgress or Abandoned) | `"لا يمكن إعادة المحاولة رقم 42 لأنها لم تكتمل"` (cannot retry attempt 42 because it was not completed) |
| 400 | Retry: previous attempt was already retried **and that retry is finished** (an open retry is resumed instead — see `resumed`) | `"تمت إعادة المحاولة رقم 42 من قبل"` (attempt 42 was already retried) |
| 400 | Retry: previous attempt had no wrong answers | `"المحاولة رقم 42 لا تحتوي على إجابات خاطئة لإعادتها"` (no wrong answers to retry) |
| 400 | Retry: every wrong question has since been deactivated | `"أسئلة المحاولة رقم 42 الخاطئة لم تعد متاحة لإعادتها"` (the wrong questions are no longer available) |
| 400 | A MCQ/TF question has no correct option | `"لا يمكن بدء المحاولة: الأسئلة أرقام 102 ليس لها إجابة صحيحة"` |
| 409 | A concurrent start won the race **and** its attempt could not then be read back (rare; the normal outcome is a 201 with `resumed: true`) | `"تعذّر بدء محاولة للاختبار رقم 15 بسبب طلب متزامن، برجاء إعادة المحاولة"` |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

- **Frontend notes:**
  - ✨ **Safe to press twice. Changed in this release.** A learner may have only **one live attempt per quiz**. A second start — a double-tapped button, an app retrying after a lost response — **resumes the first** and says so with `resumed: true`.

    It used to create a SECOND attempt: the first was orphaned `InProgress` until the sweep abandoned it, and only one of the two could ever be submitted. The database enforces the rule now (`UQ_QuizAttempts_OneInProgressPerUserQuiz`), so even two simultaneous requests can only ever produce one attempt.

    You may still disable the button while the request is in flight, but nothing breaks if you do not.
  - **Retry flow:**
    1. Submit returns the score. The retry questions are **not** in it any more — fetch them from [`GET /api/quiz-attempts/{attemptId}/retry-questions`](#get-retry-questions) when the child taps "try again", or as soon as the `hintsReady` push arrives.
    2. `POST /api/quiz-attempts?quizId={quizId}&previousAttemptId={attemptId}` creates a new attempt holding only the still-active wrong questions, with their latest hints.
    3. Submit that attempt like any other, answering every question it contains.
    4. Each attempt can be retried **once**. A retry can itself be retried if it still has wrong answers, which makes a chain.
    5. A result with `wrongAnswers: 0` (or only essays) cannot be retried (400).
  - ✨ **Deactivated questions are now explained.** If an admin retired a question the child got wrong, the retry leaves it out — as before — but this response now lists it in `removedQuestionIds` and gives you `notice`, a sentence in the child's language saying the question was removed. Show it; the child was otherwise handed a shorter quiz than the result promised, with no explanation. Render the retry from **this** response either way.
  - **Keep the retry hints from this response.** `GET /api/quiz-attempts/{retryAttemptId}` reads hints saved on the retry attempt itself, so the hints carried over from the previous attempt do not come back there.
  - ✨ A **Placement** quiz id is refused here (400, pointing at `POST /api/placement/start`). A **LevelSkip** quiz id works and follows that type's own rules (no retry, a full paper, the clock); the app should still use `POST /api/level-skip/{levelId}/start`.
  - Mocks: `mock_start_attempt.json`, `mock_start_retry.json`, `mock_start_attempt_resumed.json`, `mock_start_retry_question_removed.json`.
  - The server does not refuse Parent or Admin tokens here.
  - Mocks: `mock_start_attempt.json`, `mock_start_retry.json`, `mock_start_attempt_mixed_ar.json`, `mock_start_attempt_mixed_en.json`, `mock_start_attempt_fallback.json`.

---

### Get attempt (resume)

`GET /api/quiz-attempts/{attemptId}`: called by the child app to redraw an attempt (after an app restart, or to reopen a quiz screen).

- **Auth:** Bearer token (any role). Only the caller's own attempts are visible.
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `attemptId` | long (path) | yes | Route constraint `:long`. Must be one of **your** attempts. |
| `language` | string (query) | no | `en` or `ar`. |

- **Request body:** none.
- **Success:** `200 OK`. The body is a bare `QuizAttemptResponseDto`, the same shape as Start. `startedAt` is read from the DB and has no offset.
```json
{
  "attemptId": 42,
  "quizId": 15,
  "startedAt": "2026-09-10T18:30:00.123",
  "language": "ar",
  "languageFallbackApplied": false,
  "questions": [
    {
      "questionId": 101,
      "questionText": "ما هو الجهد الكهربي؟",
      "questionType": "MultipleChoice",
      "imageUrl": null,
      "difficulty": "Easy",
      "displayOrder": 1,
      "points": 1,
      "currentHint": null,
      "options": [
        { "optionId": 1001, "optionText": "فرق الجهد بين نقطتين", "imageUrl": null, "displayOrder": 1 },
        { "optionId": 1002, "optionText": "مقاومة مرور التيار", "imageUrl": null, "displayOrder": 2 }
      ]
    },
    {
      "questionId": 102,
      "questionText": "ما وحدة قياس المقاومة الكهربية؟",
      "questionType": "MultipleChoice",
      "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
      "difficulty": "Medium",
      "displayOrder": 2,
      "points": 2,
      "currentHint": "الوحدة دي مش بتقيس الجهد ولا شدة التيار.",
      "options": [
        { "optionId": 1004, "optionText": "الأوم", "imageUrl": null, "displayOrder": 1 },
        { "optionId": 1005, "optionText": "الفولت", "imageUrl": null, "displayOrder": 2 },
        { "optionId": 1006, "optionText": null, "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png", "displayOrder": 3 }
      ]
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `questions[]` | Exactly the questions frozen into this attempt, including any deactivated since start. Each one must still be answered on submit. Text comes from the live question (localized). Placement attempts are re-sorted by level, then display order, and renumbered `1..n` as they were served. Other attempts are ordered by `displayOrder`. |
| `questions[].points` | The points **frozen at attempt start**, not the live value. |
| `questions[].currentHint` | Latest hint saved **on this attempt** for that question: a Hint-button hint while the attempt is live, or a post-submit AI hint afterwards. Requested language first, otherwise the latest in any language. `null` if none. |

- **Errors:**

| Status | When | Example message |
|---|---|---|
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | Attempt does not exist **or belongs to another user** (same message) | `"المحاولة رقم 42 غير موجودة"` |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

- **Frontend notes:**
  - Returns 200 for an attempt in **any** state: InProgress, Completed or Abandoned/expired. The response has **no status or expiry field**. To find out, submit (410 if expired) or call `GET …/result` (409 means not submitted yet, 410 means expired). You can also estimate expiry locally as `startedAt` + the server's timeout (default 180 min), but that value is server configuration.
  - For a **retry** attempt, hints carried over from the previous attempt are not returned here (see Start attempt). Keep them from the Start response.
  - Mocks: `mock_get_attempt.json`, `mock_attempt_not_found.json`.

---

### Submit attempt

`POST /api/quiz-attempts/{attemptId}/submit`: called by the child app when the child finishes a quiz, a retry, the placement test or a level-skip challenge.

⚠️ **Changed in this release, in three ways:**

1. **The request field `mistakes` is now `answers`.** It always meant "the answer to every MCQ/TrueFalse question", not "the ones you got wrong"; the old name described the backend's storage and misled every reader.
2. **The response no longer contains `retryQuestions`.** They depend on AI hints written *after* the score is committed, so they now have their own endpoint: [`GET /api/quiz-attempts/{attemptId}/retry-questions`](#get-retry-questions).
3. **This request no longer waits for the AI.** It grades, commits and returns; hints and essay grading run on a background worker and announce themselves over [the learner hub](#real-time-updates-signalr). It used to block for up to 15 seconds on an AI call for a score that had already been committed before the AI was even asked.

- **Auth:** Bearer token (any role). Only the caller's own attempts.
- **Headers / language:** `Authorization`, `Content-Type: application/json` (the action has `[Consumes("application/json")]`; any other type gets 415). Localized: `?language=` → `Accept-Language` → `ar`. The resolved language is the one the AI writes **hints** and **essay feedback** in. It is stored with each essay, so the feedback keeps it even if the result is later fetched in another language.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `attemptId` | long (path) | yes | Must be one of **your** attempts. |
| `language` | string (query) | no | `en` or `ar`. |

- **Request body:** `application/json`, `SubmitQuizAttemptDto`. **Every question of the attempt must be answered exactly once.**

| Field | Type | Required | Rules |
|---|---|---|---|
| `answers` | array | yes when the attempt has MCQ/TF questions | ⚠️ **Renamed from `mistakes`.** The answer to **every** `MultipleChoice` and `TrueFalse` question, right or wrong. The server decides correctness against the answer key frozen at attempt start. Omitting the property is treated as an empty list. Sending `null` fails validation (400). |
| `answers[].questionId` | int | yes | A MCQ/TF question of this attempt. No duplicates. An Essay id here is rejected. |
| `answers[].selectedOptionId` | int | yes | An existing option **of that question**. |
| `essayAnswers` | array | yes when the attempt has essays | One entry per `Essay` question. Omitting it is treated as an empty list. Sending `null` fails validation (400). |
| `essayAnswers[].questionId` | int | yes | An Essay question of this attempt. No duplicates. |
| `essayAnswers[].answerText` | string | yes | Not blank. At most `Assessment:EssayAnswerMaxLength` characters after trimming (default 4000, clamped 100–20000). Stored trimmed. |

```json
{
  "answers": [
    { "questionId": 101, "selectedOptionId": 1001 },
    { "questionId": 102, "selectedOptionId": 1005 },
    { "questionId": 103, "selectedOptionId": 1011 }
  ],
  "essayAnswers": [
    { "questionId": 104, "answerText": "لأن غلق الدائرة يعمل مسار كامل للتيار فيعدّي في المصباح وينوّره." }
  ]
}
```

> **Migration:** sending `mistakes` no longer binds anything. Because a missing list is treated as empty, an un-migrated client does not get a helpful parse error — it gets `400` with `"يجب الإجابة على كل أسئلة الاختبار؛ الأسئلة بدون إجابة: …"` listing every MCQ/TF question. If you see that 400 on a request you believe is complete, you are still sending `mistakes`.

- **Success:** `200 OK`. The body is a bare `QuizAttemptResultDto`.

Example: 101 (MCQ, 1 pt) right, 102 (MCQ, 2 pts) wrong, 103 (TF, 1 pt) right, 104 (Essay, 3 pts) not yet graded. Note the absent keys — a null field is omitted ([JSON](#json)):

```json
{
  "attemptId": 42,
  "quizId": 15,
  "completedAt": "2026-09-10T18:42:10.1234567Z",
  "totalQuestions": 4,
  "autoGradedQuestions": 3,
  "pendingEssayQuestions": 1,
  "essayResults": [
    { "questionId": 104, "status": "Pending", "maxPoints": 3 }
  ],
  "correctAnswers": 2,
  "wrongAnswers": 1,
  "scorePercentage": 50,
  "totalPoints": 7,
  "earnedPoints": 2,
  "pendingPoints": 3,
  "language": "ar",
  "languageFallbackApplied": false,
  "hintsStatus": "Pending",
  "rewards": {
    "sparksEarned": 5,
    "sparksBalance": 145,
    "currentStreakDays": 4,
    "longestStreakDays": 9,
    "streakExtendedToday": true,
    "freezesSpent": 0,
    "freezesAvailable": 1,
    "lines": [
      { "reason": "QuizCompleted", "sparks": 5, "message": "‏+5 شرارة لإنهاء الاختبار" }
    ]
  }
}
```

⚠️ **A Placement attempt is never submitted here.** The placement test is answered stage by stage on [`POST /api/placement/attempts/{attemptId}/stages/{stageNumber}/answer`](#answer-a-placement-stage); submitting its attempt to this endpoint is a **400** (see the errors below). A completed placement attempt can still be **read back** with [`GET …/result`](#get-saved-result-recovery-and-essay-polling) and [`GET …/latest`](#get-latest-result): `placement` is then filled in, with the shape of the stage answer's `result` (only the levels the test probed, each with `probed`), and there are no hints.

**Scoring and points** (`AttemptScoring.ScorePercentage` / `AttemptScoring.CountPoints`). Every question weighs the `points` frozen when the attempt started (1 unless the admin set another value).

| Field | Exactly | Essays included? | Can change after submit? |
|---|---|---|---|
| `totalQuestions` | Questions in the attempt | yes | no |
| `autoGradedQuestions` | MultipleChoice + TrueFalse questions | no | no |
| `correctAnswers` | **Count** of MCQ/TF answered correctly | no | no |
| `wrongAnswers` | **Count** of MCQ/TF answered wrong (the only answers stored) | no | no |
| `scorePercentage` | Points of correct MCQ/TF ÷ points of all MCQ/TF × 100, 2dp, midpoint away from zero. `0` when the attempt has no MCQ/TF (essay-only quiz). | **no, never** | **no**: saved at submit |
| `totalPoints` | Sum of points of **every** question | yes | no |
| `earnedPoints` | Points of correct MCQ/TF + `awardedPoints` of **Graded** essays | yes | **grows** while essays are Pending |
| `pendingPoints` | Sum of `maxPoints` of essays still **Pending** | yes | shrinks to 0 |
| `pendingEssayQuestions` | Essays still **Pending** | yes | shrinks to 0 |

In the example: score = 2 (101 + 103) ÷ 4 (101 + 102 + 103) = 50. `totalPoints` = 1 + 2 + 1 + 3 = 7. `earnedPoints` = 2. `pendingPoints` = 3. If the AI later awards 2 of 3, `earnedPoints` becomes 4 and `pendingPoints` becomes 0, while `scorePercentage` stays 50. A **NotGraded** essay stays in `totalPoints`, earns 0, and is no longer pending. `earnedPoints` is final once `pendingEssayQuestions` is 0.

| Other field | Meaning |
|---|---|
| `completedAt` | When the result was saved (UTC). |
| `essayResults[]` | Every essay answer of the attempt, ordered by question `displayOrder`. |
| `essayResults[].status` | `Pending`: the AI has not finished; it will. `Graded`: final, with `awardedPoints` (0…`maxPoints`) and `feedback`. `NotGraded`: final, earns 0, no feedback. ✨ **An essay now always reaches a final state** — see the grading timeline below. |
| `essayResults[].maxPoints` | The essay question's frozen points. |
| `hintsStatus` | ⚠️ **A fresh submission now returns `Pending`.** `NotRequired`: no wrong answers (always so for placement and level-skip). `Pending`: there are wrong answers and the AI is still writing their hints. `Generated` / `Partial` / `Unavailable`: final — every, some, or no retry question carries a hint. The score is final whatever this says. |
| `languageFallbackApplied` | `false` on a submission (there is no localized list in the body any more). |
| `placement` | Present only when reading back a completed Placement attempt (`GET …/result`, `GET …/latest`); never on this endpoint, which refuses placement attempts. See above. |
| `levelSkip` | ✨ **New.** Present only for a [level-skip challenge](#level-skip-status): `passed`, `heartsAllowed`, `heartsRemaining`, `wrongAnswers`, `scorePercentage`, `passPercentage`, `lessonsCompleted`. |
| `rewards` | ✨ **New.** The Sparks this attempt earned and the streak after it — everything the reward bar needs without a second call. See [Gamification](#gamification). All zeros when the Gamification module is not configured. |

- **Errors** (roughly in check order, `QuizAttemptService.SubmitAsync` / `GradeAndCommitAsync`):

| Status | When | Example message |
|---|---|---|
| 400 (framework) | Missing or malformed JSON body, wrong field types, `"answers": null`, `"essayAnswers": null`, or a missing/empty `answerText` | `{"success":false,"message":"بيانات الطلب غير صحيحة في الحقول: essayAnswers","code":"Validation"}` (no `data` key) |
| 415 (framework) | `Content-Type` not `application/json` | A framework `ProblemDetails`, not the envelope |
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | Attempt does not exist **or belongs to another user** | `"المحاولة رقم 42 غير موجودة"` |
| 200 (replay) | Attempt is already `Completed`: the saved result is returned, and the body is **not** re-validated or re-graded | — |
| 410 | Attempt is Abandoned, or still InProgress but older than the timeout (it is marked Abandoned now) | `"المحاولة رقم 42 انتهت صلاحيتها قبل تسليمها، برجاء بدء محاولة جديدة"` |
| 410 | ✨ A **timed** quiz whose clock ran out (level-skip) | `"انتهى وقت المحاولة رقم 71 (180 ثانية)، برجاء بدء محاولة جديدة"` |
| 400 | ✨ A **Placement** attempt: it is answered stage by stage, never submitted whole (checked right after the clock) | `"مراحل اختبار تحديد المستوى تُسلَّم من POST /api/placement/attempts/58/stages/{stageNumber}/answer"` |
| 400 | An `answers` item is `null` | `"قائمة الإجابات تحتوي على عنصر فارغ"` |
| 400 | Same `questionId` twice in `answers` | `"السؤال رقم 102 مكرر في قائمة الإجابات"` |
| 400 | `answers` item for a question not in the attempt, or for an Essay | `"السؤال رقم 104 لا يخص هذه المحاولة أو لا يُصحّح تلقائيًا"` |
| 400 | An `essayAnswers` item is `null` | `"قائمة الإجابات المقالية تحتوي على عنصر فارغ"` |
| 400 | Same `questionId` twice in `essayAnswers` | `"السؤال رقم 104 مكرر في قائمة الإجابات المقالية"` |
| 400 | `essayAnswers` item for a non-essay question, or one not in the attempt | `"السؤال رقم 101 ليس سؤالًا مقاليًا في هذه المحاولة"` |
| 400 | Blank `answerText` | `"إجابة السؤال رقم 104 فارغة"` |
| 400 | `answerText` too long | `"إجابة السؤال رقم 104 تتجاوز 4000 حرفًا"` |
| 400 | At least one question unanswered (ids listed ascending) — **also what an un-migrated `mistakes` client gets** | `"يجب الإجابة على كل أسئلة الاختبار؛ الأسئلة بدون إجابة: 101, 104"` |
| 400 | `selectedOptionId` does not exist | `"الاختيار رقم 1099 غير موجود"` |
| 400 | `selectedOptionId` belongs to another question | `"الاختيار رقم 1004 لا يخص السؤال رقم 101"` |
| 409 | A concurrent request interfered (another submit, the expiry sweep, a statistics row update or a deadlock). Nothing was saved and the attempt is still InProgress. | `"تعذّر تسليم المحاولة رقم 42 بسبب طلب متزامن، برجاء إعادة المحاولة"` |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

If a concurrent submit of the **same** attempt wins the race, this request returns that saved result with 200 instead of an error. If the sweep abandoned it, the answer is 410.

- **Frontend notes:**
  - ✨ **How the request runs now.**
    1. **Phase A, inline — all the child waits for.** Validate, grade, commit (answers, score, statistics, placement) and grant the Sparks. Then return.
    2. **Phase B, on a background worker.** AI hints for the wrong answers, then AI grading of the essays. Each announces itself on [the learner hub](#real-time-updates-signalr) (`hintsReady`, `essaysGraded`).
    3. Nothing in Phase B can fail this request or change `scorePercentage`.

    **A normal client timeout is now appropriate** — this is a database write, not an AI call. The old advice to allow 30–45 s no longer applies.
  - **Safe to repeat.** Resubmitting a Completed attempt returns the saved result with 200: no second grading, no second reward, no second AI job. **Recovery after a lost response:** call `GET /api/quiz-attempts/{attemptId}/result`.
    - 200: the submit went through; show it.
    - 409 "not submitted yet": nothing was saved; submit again.
    - 410: expired; start a new attempt.
  - On **409 "concurrent request"**, just resubmit the same body. On **410**, start a new attempt (the answers are lost). On a **400 listing unanswered ids**, send the child back to those questions — or check that you migrated `mistakes` → `answers`.
  - **Build the body from the attempt's questions.** Every `MultipleChoice`/`TrueFalse` question goes into `answers`, every `Essay` into `essayAnswers`. Do not filter to wrong answers: the client does not know the key, and a missing answer is a 400.
  - **Retry questions:** fetch them from [`GET /api/quiz-attempts/{attemptId}/retry-questions`](#get-retry-questions) when the child taps "try again", or when the `hintsReady` push arrives. They are not in this response.
  - ✨ **Essays now always finish.** Prefer the `essaysGraded` push over polling; if you poll, poll `GET …/result` while `pendingEssayQuestions > 0`.
    - Fields that change: `essayResults[].status`, `awardedPoints`, `feedback`, `pendingEssayQuestions`, `earnedPoints`, `pendingPoints`.
    - Fields that never change: `scorePercentage`, `correctAnswers`, `wrongAnswers`, `totalPoints`.
    - Timeline with default settings:
      1. **Background attempt**, usually within seconds of the submit.
      2. **Retries** every `EssayEvaluationIntervalMinutes` (2 min), with the wait after a failure growing by `EssayEvaluationRetryMinutes` (10 min) × attempts made.
      3. ✨ **A hard deadline.** After `EssayGradingDeadlineMinutes` (default 60) the answer is settled whatever the AI is doing: graded from the question's admin-authored keywords if it has any (`status: "Graded"`, and the feedback says which ideas were found), or `NotGraded` if it has none. **An essay can no longer sit `Pending` forever**, which is what happened whenever the essay AI was unconfigured or unreachable.
    - Suggested UI: show the MCQ score at once and an "essay being graded" state; refresh on the push, on screen open, or on pull-to-refresh. Polling faster than the worker interval gains nothing.
  - `rewards.lines` is ready to display as a "+N Sparks, because…" list.
  - Mocks: `mock_submit_mixed_request.json`, `mock_submit_attempt_request.json`, `mock_submit_attempt_result.json`, `mock_submit_perfect_score.json`, `mock_submit_mixed_result_ar.json`, `mock_submit_mixed_result_en.json`, `mock_submit_essay_only_result.json`, `mock_submit_essay_graded_result.json`, `mock_submit_placement_result.json`, `mock_submit_missing_answers.json`, `mock_attempt_ai_failure.json`, `mock_attempt_already_completed.json`, `mock_attempt_abandoned.json`, `mock_essay_empty_answer.json`, `mock_essay_not_essay_question.json`, `mock_mistake_on_essay_question.json`. The request mocks have been updated to `answers`, and the result mocks no longer carry `retryQuestions` or `null` fields.

---

### Get saved result (recovery and essay polling)

`GET /api/quiz-attempts/{attemptId}/result`: called by the child app to recover a lost submit response, refresh essay grades, or reopen a past result.

⚠️ **Changed in this release:** like the submit response, this no longer carries `retryQuestions`. They live at [`GET /api/quiz-attempts/{attemptId}/retry-questions`](#get-retry-questions).

- **Auth:** Bearer token (any role). The owner comes from the token's `sub` claim, never from the request.
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`. Essay `feedback` stays in the language used at submit.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `attemptId` | long (path) | yes | One of **your** attempts. |
| `language` | string (query) | no | `en` or `ar`. |

- **Request body:** none.
- **Success:** `200 OK`, a bare `QuizAttemptResultDto` — the same fields as Submit. Here is the earlier attempt after the AI graded the essay:

```json
{
  "attemptId": 42,
  "quizId": 15,
  "completedAt": "2026-09-10T18:42:10.123",
  "totalQuestions": 4,
  "autoGradedQuestions": 3,
  "pendingEssayQuestions": 0,
  "essayResults": [
    {
      "questionId": 104,
      "status": "Graded",
      "awardedPoints": 2,
      "maxPoints": 3,
      "feedback": "إجابة جميلة! اذكر كمان إن الدائرة لازم تكون مقفولة."
    }
  ],
  "correctAnswers": 2,
  "wrongAnswers": 1,
  "scorePercentage": 50.00,
  "totalPoints": 7,
  "earnedPoints": 4,
  "pendingPoints": 0,
  "language": "ar",
  "languageFallbackApplied": false,
  "hintsStatus": "Generated"
}
```

An essay the AI could not grade reads `{ "questionId": 104, "status": "NotGraded", "maxPoints": 3 }`, with `earnedPoints: 2` and `pendingPoints: 0`. ✨ One graded by the question's keywords after the deadline reads as an ordinary `"Graded"` — with `feedback` naming how many key ideas were found — because to the child it is simply their grade.

| Field | Differences from the Submit response |
|---|---|
| `scorePercentage` / `correctAnswers` / `completedAt` | The values saved at submit, never recomputed. `scorePercentage` comes from `DECIMAL(5,2)`, e.g. `50.00`. |
| `wrongAnswers` | Count of stored wrong answers. |
| `essayResults` / `pendingEssayQuestions` / `earnedPoints` / `pendingPoints` | Re-read on every call, so they include grades that arrived after the submit. |
| `hintsStatus` | Derived from **every hint saved on this attempt**: background AI hints **and** Hint-button hints taken during the attempt. It settles from `Pending` to `Generated`/`Partial`/`Unavailable` once the hint job has had its chance. Placement and level-skip: always `NotRequired`. |
| `rewards` | **All zeros here.** Rewards are granted once, by the submit, and this endpoint grants nothing. Read the live wallet from [`GET /api/gamification/me`](#my-sparks-streak-and-inventory). |
| `placement` | For a completed placement attempt: rebuilt by `AdaptivePlacementService.DescribeAsync` — the same object the last [stage answer](#answer-a-placement-stage) returned as `result` (only the probed levels, plus the placed one). Absent otherwise. |
| `levelSkip` | For level-skip attempts: recomputed from the saved snapshot, so it always matches what the submit said. Absent otherwise. |
| `languageFallbackApplied` | Always `false`: there is no localized list in this body any more. |

- **Errors** (`QuizAttemptService.GetResultAsync`):

| Status | When | Example message |
|---|---|---|
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | Attempt does not exist **or belongs to another user** | `"المحاولة رقم 42 غير موجودة"` |
| 409 | Attempt is still InProgress (not expired): not submitted yet | `"المحاولة رقم 42 لم يتم تسليمها بعد، برجاء إرسال الإجابات"` |
| 410 | Attempt is Abandoned, or InProgress past the timeout | `"المحاولة رقم 42 انتهت صلاحيتها قبل تسليمها، برجاء بدء محاولة جديدة"` |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

- **Frontend notes:**
  - Read-only and idempotent. Safe to call as often as needed. It is still the **essay polling endpoint** — but prefer the `essaysGraded` push on [the learner hub](#real-time-updates-signalr) and use polling as the fallback.
  - **Recovery algorithm after a submit with no response:** 200 → show it. 409 → resubmit the same body. 410 → start a new attempt.
  - **Start a retry from here:** fetch [`GET …/retry-questions`](#get-retry-questions), then `POST /api/quiz-attempts?quizId={quizId}&previousAttemptId={attemptId}`. Only possible when `wrongAnswers > 0` and this attempt has not already been retried to completion.
  - Do not cache this response while essays are Pending. Once `pendingEssayQuestions == 0` and `hintsStatus` is no longer `Pending`, it no longer changes. The server does not cache it either.
  - Mocks: `mock_attempt_result.json`, `mock_attempt_result_essay_not_graded.json`, `mock_attempt_result_not_submitted.json`, `mock_attempt_abandoned.json`, `mock_attempt_not_found.json`.
  - To reopen the caller's last result without an id, use [`GET /api/quiz-attempts/latest`](#get-latest-result).

---

### Get retry questions

✨ **New in this release.**

`GET /api/quiz-attempts/{attemptId}/retry-questions`: the questions the child got wrong in a submitted attempt, each with its latest AI hint.

**Why it is its own endpoint.** The hints are written by the AI *after* the result is committed. Keeping them inside the result meant the submit had to wait for the AI before it could answer at all — for a score that was already saved. Splitting them lets the submission return immediately and lets this endpoint tell you honestly whether the hints exist yet.

- **Auth:** Bearer token (any role). Only the caller's own attempts.
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`. The language picks the question text and which hint is shown (requested language first, otherwise the latest in any language).
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `attemptId` | long (path) | yes | One of **your** attempts, already submitted. |
| `language` | string (query) | no | `en` or `ar`. |

- **Request body:** none.
- **Success:** `200 OK`, a bare `RetryQuestionsDto`:

```json
{
  "attemptId": 42,
  "quizId": 15,
  "hintsStatus": "Generated",
  "language": "ar",
  "languageFallbackApplied": false,
  "questions": [
    {
      "questionId": 102,
      "questionText": "ما وحدة قياس المقاومة الكهربية؟",
      "questionType": "MultipleChoice",
      "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
      "difficulty": "Medium",
      "displayOrder": 2,
      "points": 2,
      "currentHint": "افتكر إن الوحدة اسمها على اسم العالم الألماني.",
      "options": [
        { "optionId": 1004, "optionText": "الأوم", "displayOrder": 1 },
        { "optionId": 1005, "optionText": "الفولت", "displayOrder": 2 },
        { "optionId": 1006, "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png", "displayOrder": 3 }
      ]
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `hintsStatus` | `NotRequired`: nothing was wrong (also always the case for placement and level-skip, which are never retried). `Pending`: the AI is still writing — ask again, or wait for the push. `Generated`: every question has a hint. `Partial`: some do. `Unavailable`: none could be produced. **The retry works in every one of these states** — a missing hint is a missing hint, not a blocked retry. |
| `questions[]` | The wrong MCQ/TrueFalse questions in `displayOrder`, localized, never with `isCorrect`. Includes questions an admin has deactivated since; the retry attempt itself will leave those out and tell the child so. |
| `questions[].currentHint` | The latest hint saved for that question in this attempt — a background AI hint or a Hint-button hint taken during the attempt. Absent when there is none. |
| `questions[].points` | The question's **live** points. The retry attempt freezes whatever is live when it starts. |

- **Errors:** identical to `GET …/result` — 401, 404 (missing or another user's), 409 (not submitted yet), 410 (expired), 500.

- **Frontend notes:**
  - **When to call it:** when the child taps "try again", or as soon as the `hintsReady` push arrives on [the learner hub](#real-time-updates-signalr).
  - **If you get `Pending`** and want the hint before showing the retry, wait for the push or re-poll every few seconds — the job normally finishes within seconds of the submit. Do not block the retry on it: the child can retry without hints.
  - Then start the retry: `POST /api/quiz-attempts?quizId={quizId}&previousAttemptId={attemptId}`, and render from **that** response.
  - Mocks: `mock_retry_questions.json`, `mock_retry_questions_pending.json`.

---

### Get latest result

`GET /api/quiz-attempts/latest`: called by the child app to show the last result (for example a "your last quiz" card) without keeping an attempt id.

- **Auth:** Bearer token (any role). The user comes from the token's `sub` claim; the request carries no id.
- **Headers / language:** `Authorization`. Localized like `GET …/result`: `?language=` → `Accept-Language` → `ar`.
- **Path / query parameters:** none required.

| Name | Type | Required | Rules |
|---|---|---|---|
| `language` | string (query) | no | `en` or `ar`. |

- **Request body:** none.
- **Which attempt:** the caller's `Completed` attempt with the latest `completedAt` (on a tie, the higher `attemptId`), of any quiz type, placement included. InProgress and Abandoned attempts have no result and are skipped, so starting a new quiz does not hide the last result.
- **Success:** `200 OK`. The body is a bare `QuizAttemptResultDto`, exactly what [`GET /api/quiz-attempts/{attemptId}/result`](#get-saved-result-recovery-and-essay-polling) returns for that attempt: same fields, same rules (essay grades re-read, committed `scorePercentage`, `retryQuestions` with the latest hints, `placement` for a placement attempt). See that section for the example and the field table.

- **Errors** (`QuizAttemptService.GetLatestResultAsync`):

| Status | When | Example message |
|---|---|---|
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | The caller has no completed attempt yet | `"لا توجد محاولات مكتملة بعد، أكمل اختبارًا لتظهر نتيجتك هنا"` (no completed attempts yet; complete a quiz to see your result here) |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

- **Frontend notes:**
  - A 404 is the normal state for a new user. Show an empty state inviting a first quiz, not an error. The body is the envelope, so branch on the status code.
  - Use the response's `attemptId` for the follow-ups: poll essays with `GET /api/quiz-attempts/{attemptId}/result` while `pendingEssayQuestions > 0`, or retry with `POST /api/quiz-attempts?quizId={quizId}&previousAttemptId={attemptId}` when `wrongAnswers > 0`.
  - Right after a submit returns, this returns that attempt's result: the submit commits before it responds.
  - No clash with `GET /api/quiz-attempts/{attemptId}`: that route only matches numeric ids.
  - Mocks: `mock_attempt_result.json` (200), `mock_attempt_latest_not_found.json` (404).

---

### Hint button

`POST /api/quiz-attempts/{attemptId}/questions/{questionId}/hint`: called by the child app when the child presses "Hint" on a question of a live attempt.

- **Auth:** Bearer token (any role). Only the caller's own attempts.
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`. The hint is generated and saved in the resolved language.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `attemptId` | long (path) | yes | One of **your** attempts. Must be InProgress, not expired, and not a placement attempt. |
| `questionId` | int (path) | yes | Must be a question of that attempt (any type, Essay included). |
| `language` | string (query) | no | `en` or `ar`. |

- **Request body:** none. The escalation level cannot be chosen by the client.
- **Success:** `200 OK`. The body is a bare `HintResponseDto`.

First press:
```json
{
  "questionId": 102,
  "attemptNumber": 1,
  "hint": "افتكر إن الوحدة اسمها على اسم عالم ألماني.",
  "hintsStatus": "Generated",
  "hintsRemaining": 1,
  "language": "ar"
}
```
Second press:
```json
{
  "questionId": 102,
  "attemptNumber": 2,
  "hint": "الوحدة دي مش بتقيس الجهد ولا شدة التيار — دي بتقيس اللي بيعاكس مرور التيار.",
  "hintsStatus": "Generated",
  "hintsRemaining": 0,
  "language": "ar"
}
```
No usable hint this time (the level is not used up):
```json
{
  "questionId": 102,
  "attemptNumber": 1,
  "hint": null,
  "hintsStatus": "Partial",
  "hintsRemaining": 2,
  "language": "ar"
}
```

| Field | Meaning |
|---|---|
| `attemptNumber` | The escalation level this press was for: `1` is a soft nudge, `2` is more direct. It equals the number of Hint-button hints already **saved** for this attempt and question (counted across **all languages**) plus 1. The maximum is `Assessment:MaxHintLevels` (default 2, clamped 1–5). |
| `hint` | The hint text (at most `MaxHintLength`, default 400 chars), or `null`. |
| `hintsStatus` | See the table below. |
| `hintsRemaining` | Levels still available for this question in this attempt **after** this press: `MaxHintLevels` minus the levels used, never below 0 (`HintService.HintsRemaining`). A `Generated` press used its level, so it is `MaxHintLevels − attemptNumber`. A `Partial` or `Unavailable` press used none, so it is `MaxHintLevels − attemptNumber + 1`, the same as before the press. `0` means the next press returns 409. |
| `language` | The language the hint was requested in. |

What each `hintsStatus` means, from `HintService.RequestHintAsync`:

| `hintsStatus` | `hint` | Saved and uses a level? | When |
|---|---|---|---|
| `Generated` | text | yes | The AI answered `Ok` with a hint that passed the checks: non-blank, not too long, and it does not name or nearly copy the correct option (TrueFalse: does not name either answer). Essays have no answer key, so no leak check applies. |
| `Partial` | `null` | **no** | The AI call **failed, timed out** (`AiHintTimeoutSeconds`, default 15 s), answered a non-`Ok` status, returned a blank or over-long hint, or a hint that gave the answer away. |
| `Unavailable` | `null` | **no** | The hint AI is **not configured**, or the question or its correct option has neither text nor an image description, so a hint could not be checked. |

**A press with no hint is not counted.** After `Partial` or `Unavailable` nothing is saved: no level is used, `hintsRemaining` does not change, and the next press asks for the same `attemptNumber` again. It never shows in `hintsUsed` of the progress map either, because only saved hints are counted and a hint is saved only when it is returned to the child. The client still cannot tell whether a `Partial` came from an AI failure or from a hint the checks refused.

- **Errors** (in check order):

| Status | When | Example message |
|---|---|---|
| 401 | Missing or invalid token | `"غير مصرح لك بالوصول"` |
| 404 | Attempt does not exist **or belongs to another user** | `"المحاولة رقم 42 غير موجودة"` |
| 410 | Attempt is Abandoned, or InProgress past the timeout | `"المحاولة رقم 42 انتهت صلاحيتها قبل تسليمها، برجاء بدء محاولة جديدة"` |
| 409 | Attempt already submitted | `"المحاولة رقم 42 تم تسليمها، ولا يمكن طلب تلميح بعد التسليم"` (attempt 42 was submitted; hints cannot be requested after submitting) |
| 409 | Placement attempt | `"اختبار تحديد المستوى لا يحتوي على تلميحات"` (the placement test has no hints) |
| 404 | `questionId` is not part of the attempt | `"السؤال رقم 102 ليس ضمن المحاولة رقم 42"` (question 102 is not part of attempt 42) |
| 409 | Both levels already used for this question in this attempt | `"لا توجد تلميحات إضافية للسؤال رقم 102 في هذه المحاولة"` (no more hints for question 102 in this attempt) |
| 404 | The question row was deleted (checked only when the AI is configured) | `"السؤال رقم 102 غير موجود"` |
| 409 | Two presses for the same question at the same moment, in the same language or in different ones. Both computed the same level; only one keeps it (`UQ_QuestionHints_AttemptId_QuestionId_AttemptNumber`, or `UQ_QuestionHints_AttemptId_QuestionId_Language_Sequence`). This press saved nothing and used no level. | `"تم طلب تلميح لنفس السؤال بالفعل، برجاء المحاولة مرة أخرى"` (a hint was already requested for this question; please try again) |
| 500 | Unexpected fault | `"حدث خطأ داخلي في الخادم"` |

- **Frontend notes:**
  - **Escalation UI:**
    1. Press 1 returns `attemptNumber: 1`, `hintsRemaining: 1`.
    2. Press 2 returns `attemptNumber: 2`, `hintsRemaining: 0`.
    3. Press 3 returns 409. Disable the button as soon as a response has `hintsRemaining: 0`, or when you receive that 409.
    - Only `Generated` uses up a level. After `Partial` or `Unavailable` the child can press again and gets the same `attemptNumber`; `hintsRemaining` stays the same. For `Unavailable` caused by missing AI configuration, pressing again will not help; consider hiding the button for the session (suggestion).
  - **Disable the button while a request is in flight.** Responses can take up to about 15 s.
  - **Two presses at once** (a double tap, or the same child on two devices) end with one 200 and one 409 `تم طلب تلميح لنفس السؤال بالفعل، برجاء المحاولة مرة أخرى`. Show the 200's hint and keep its `hintsRemaining`. If you only have the 409, the other press got the level: a later press returns the next level, or 409 when none is left.
  - A saved hint later shows as `currentHint` in `GET /api/quiz-attempts/{attemptId}`, as the latest hint per question. After submit it can appear in `GET …/result` and in the next retry's questions.
  - Hints never affect scoring. Every saved hint counts toward `hintsUsed` on the [progress map](#my-topic-statistics); a `Partial` or `Unavailable` press never does.
  - Asking again in another language does not grant new levels.
  - Mocks: `mock_hint_level1.json`, `mock_hint_level2.json`, `mock_hint_exhausted.json`, `mock_hint_partial.json` (what an AI failure or timeout returns), `mock_hint_unavailable.json`, `mock_hint_concurrent_press.json` (409 when two presses race).

---

### My topic statistics

`GET /api/user-topic-stats?language={en|ar}`: called by the child app for the progress map (the progress screen). Works for any signed-in user, but only returns the caller's own progress.

- **Auth:** Bearer token (any role). Class-level `[Authorize]` on `UserTopicStatController`.
- **Headers / language:** `Authorization`. **Localized** (`UserTopicStatController.GetMine` → `UserTopicStatService.GetMyProgressAsync`): `?language=` → `Accept-Language` → `ar`. Topic names, topic descriptions and category names fall back from the requested language to `en`, then to the base column. Every `message` is in English when the resolved language is `en`, and in Arabic otherwise (`TopicProgress`). There is no `languageFallbackApplied`.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `language` | string (query) | no | `en` or `ar`. Any other value resolves to `ar`. |

- **Request body:** none.
- **Success:** `200 OK`. The body is a bare `MyProgressResponseDto` **object**. It used to be an array of rows; see [Changes in this release](#changes-in-this-release-breaking-for-clients). It is never empty: a child who has done nothing gets every topic as `NotStarted` (`docs/mocks/mock_user_topic_stats_empty.json`).

```json
{
  "language": "ar",
  "totalXp": 23,
  "totalTopics": 6,
  "topicsStarted": 3,
  "topicsMastered": 1,
  "questionsAnswered": 26,
  "correctAnswers": 21,
  "accuracyPercentage": 81,
  "hintsUsed": 2,
  "message": "أحسنت! جمعت 23 من نقاط الخبرة وأتقنت 1 من أصل 6 من المواضيع. واصل التقدّم!",
  "categories": [
    {
      "categoryId": 1,
      "name": "أساسيات الكهرباء",
      "xp": 15,
      "totalTopics": 3,
      "topicsStarted": 2,
      "topicsMastered": 1,
      "topics": [
        {
          "topicId": 1,
          "name": "مفهوم الكهرباء",
          "description": "ما هي الكهرباء وأين نستخدمها في حياتنا.",
          "categoryId": 1,
          "categoryName": "أساسيات الكهرباء",
          "learningLevel": "Beginner",
          "mastery": "Mastered",
          "stars": 3,
          "xp": 13,
          "questionsAnswered": 13,
          "correctAnswers": 13,
          "wrongAnswers": 0,
          "accuracyPercentage": 100,
          "hintsUsed": 0,
          "lastPracticedAt": "2026-09-08T17:15:42.517",
          "message": "مذهل! لقد أتقنت هذا الموضوع، أنت بطل الكهرباء.",
          "difficulties": [
            { "difficulty": "Easy", "xp": 8, "questionsAnswered": 8, "correctAnswers": 8, "wrongAnswers": 0, "accuracyPercentage": 100, "hintsUsed": 0 },
            { "difficulty": "Medium", "xp": 5, "questionsAnswered": 5, "correctAnswers": 5, "wrongAnswers": 0, "accuracyPercentage": 100, "hintsUsed": 0 }
          ]
        },
        {
          "topicId": 2,
          "name": "الدائرة الكهربية",
          "description": "الدائرة المغلقة والمفتوحة ولماذا يضيء المصباح.",
          "categoryId": 1,
          "categoryName": "أساسيات الكهرباء",
          "learningLevel": "Beginner",
          "mastery": "Learning",
          "stars": 1,
          "xp": 2,
          "questionsAnswered": 3,
          "correctAnswers": 1,
          "wrongAnswers": 2,
          "accuracyPercentage": 33,
          "hintsUsed": 0,
          "lastPracticedAt": "2026-09-09T16:05:31.873",
          "message": "بداية رائعة! كل سؤال تجيب عنه يقرّبك من إتقان هذا الموضوع.",
          "difficulties": [
            { "difficulty": "Easy", "xp": 1, "questionsAnswered": 3, "correctAnswers": 1, "wrongAnswers": 2, "accuracyPercentage": 33, "hintsUsed": 0 },
            { "difficulty": "Medium", "xp": 1, "questionsAnswered": 0, "correctAnswers": 0, "wrongAnswers": 0, "accuracyPercentage": 0, "hintsUsed": 0 }
          ]
        },
        {
          "topicId": 3,
          "name": "السلامة الكهربية",
          "description": "كيف نتعامل مع الكهرباء بأمان في البيت والمدرسة.",
          "categoryId": 1,
          "categoryName": "أساسيات الكهرباء",
          "learningLevel": "Beginner",
          "mastery": "NotStarted",
          "stars": 0,
          "xp": 0,
          "questionsAnswered": 0,
          "correctAnswers": 0,
          "wrongAnswers": 0,
          "accuracyPercentage": 0,
          "hintsUsed": 0,
          "lastPracticedAt": null,
          "message": "موضوع جديد في انتظارك! ابدأ أول اختبار فيه لتجمع نقاط الخبرة.",
          "difficulties": []
        }
      ]
    },
    {
      "categoryId": 2,
      "name": "المكونات الإلكترونية",
      "xp": 7,
      "totalTopics": 3,
      "topicsStarted": 1,
      "topicsMastered": 0,
      "topics": [
        {
          "topicId": 4,
          "name": "الثنائي الباعث للضوء",
          "description": "كيف يعمل الـ LED ولماذا له طرف طويل وطرف قصير.",
          "categoryId": 2,
          "categoryName": "المكونات الإلكترونية",
          "learningLevel": "Intermediate",
          "mastery": "Practicing",
          "stars": 2,
          "xp": 7,
          "questionsAnswered": 10,
          "correctAnswers": 7,
          "wrongAnswers": 3,
          "accuracyPercentage": 70,
          "hintsUsed": 2,
          "lastPracticedAt": "2026-09-10T18:42:10.123",
          "message": "أنت تتقدّم بسرعة! راجع الأسئلة التي أخطأت فيها لتتقن هذا الموضوع.",
          "difficulties": [
            { "difficulty": "Easy", "xp": 6, "questionsAnswered": 8, "correctAnswers": 6, "wrongAnswers": 2, "accuracyPercentage": 75, "hintsUsed": 2 },
            { "difficulty": "Medium", "xp": 1, "questionsAnswered": 2, "correctAnswers": 1, "wrongAnswers": 1, "accuracyPercentage": 50, "hintsUsed": 0 }
          ]
        },
        {
          "topicId": 5,
          "name": "المقاومة",
          "description": "لماذا نحتاج المقاومة في الدائرة وكيف نقرأ قيمتها.",
          "categoryId": 2,
          "categoryName": "المكونات الإلكترونية",
          "learningLevel": "Intermediate",
          "mastery": "NotStarted",
          "stars": 0,
          "xp": 0,
          "questionsAnswered": 0,
          "correctAnswers": 0,
          "wrongAnswers": 0,
          "accuracyPercentage": 0,
          "hintsUsed": 0,
          "lastPracticedAt": null,
          "message": "موضوع جديد في انتظارك! ابدأ أول اختبار فيه لتجمع نقاط الخبرة.",
          "difficulties": []
        },
        {
          "topicId": 6,
          "name": "زر الضغط",
          "description": "كيف يفتح زر الضغط الدائرة ويغلقها.",
          "categoryId": 2,
          "categoryName": "المكونات الإلكترونية",
          "learningLevel": "Intermediate",
          "mastery": "NotStarted",
          "stars": 0,
          "xp": 0,
          "questionsAnswered": 0,
          "correctAnswers": 0,
          "wrongAnswers": 0,
          "accuracyPercentage": 0,
          "hintsUsed": 0,
          "lastPracticedAt": null,
          "message": "موضوع جديد في انتظارك! ابدأ أول اختبار فيه لتجمع نقاط الخبرة.",
          "difficulties": []
        }
      ]
    }
  ]
}
```

What the example shows, with the default settings (mastery at 80% over at least 5 answers):
- Topic 1 is `Mastered`: 13 of 13 answers correct.
- Topic 2 is `Learning`: 1 of 3 correct (33%). Its `Medium` entry has 1 XP and no answers. That point came from a graded essay: essays earn XP but are never counted as answered.
- Topic 4 is `Practicing`: 7 of 10 correct (70%), below the 80% needed for `Mastered`.
- Topics 3, 5 and 6 are `NotStarted`, and they are still listed.
- The topics' `xp` adds up to 22 (13 + 2 + 7), but `totalXp` is 23. The extra point came from a question that has no topic.
- `accuracyPercentage` 81 is 21 ÷ 26 = 80.77%, rounded.

**`MyProgressResponseDto`** (top level)

| Field | Meaning |
|---|---|
| `language` | The language names and messages were resolved in: `en` or `ar`. |
| `totalXp` | Every point the child has earned in submitted attempts: the frozen `points` of each correct MultipleChoice/TrueFalse answer, plus the `awardedPoints` of each `Graded` essay. Questions with no topic are included, so this can be **more than the sum of the topics' `xp`**. See *XP* below. |
| `totalTopics` | Topics on the map, across all categories. |
| `topicsStarted` | Topics whose `mastery` is not `NotStarted`. |
| `topicsMastered` | Topics whose `mastery` is `Mastered`. |
| `questionsAnswered` / `correctAnswers` | Sums over the topics on the map. MultipleChoice/TrueFalse answers only. |
| `accuracyPercentage` | `correctAnswers` ÷ `questionsAnswered` × 100 of those sums, as a whole number rounded half away from zero; `0` before any answer. It is not an average of the topics' percentages. |
| `hintsUsed` | Sum of the topics' `hintsUsed`. |
| `message` | The headline for the top of the screen (table below). |
| `categories` | Ordered by the category's `sortOrder`, then its id. |

**`CategoryProgressDto`** (`categories[]`)

| Field | Meaning |
|---|---|
| `categoryId` | `byte` (1–255). |
| `name` | Category name in `language`. |
| `xp` | Sum of its topics' `xp`. |
| `totalTopics` / `topicsStarted` / `topicsMastered` | As above, within this category. |
| `topics` | Ordered by `learningLevel` (`Beginner`, `Intermediate`, `Advanced`), then topic id. |

**`TopicProgressDto`** (`categories[].topics[]`, and the body of [One topic's progress](#one-topics-progress))

| Field | Meaning |
|---|---|
| `topicId` | Topic id. |
| `name` / `description` | In `language`. `description` can be `null`. |
| `categoryId` / `categoryName` | The topic's category; `categoryName` is in `language`. |
| `learningLevel` | `Beginner`, `Intermediate` or `Advanced`. |
| `mastery` | `NotStarted`, `Learning`, `Practicing` or `Mastered`. Computed on every read, never stored (see *Mastery and stars*). |
| `stars` | `0`–`3`, determined by `mastery`. |
| `xp` | XP earned in this topic: the sum of `difficulties[].xp`. |
| `questionsAnswered` / `correctAnswers` / `wrongAnswers` | **Counts, not points**, of MultipleChoice/TrueFalse answers in this topic over every submitted attempt, retries and placement included (a retried question counts again). Essays are never counted. `wrongAnswers` = answered − correct. |
| `accuracyPercentage` | `correctAnswers` ÷ `questionsAnswered` × 100, whole number, rounded half away from zero; `0` before any answer. |
| `hintsUsed` | Saved hints the child received on this topic's questions: Hint-button hints and post-submit hints alike. A Hint-button press that returned `Partial` or `Unavailable` saved nothing, so it is never counted. |
| `lastPracticedAt` | `completedAt` of the last submitted attempt that counted an answer in this topic (UTC, no offset). `null` when no answer was ever counted, even if a graded essay earned XP. |
| `message` | A sentence that matches `mastery` (table below). |
| `difficulties` | Only the difficulties the child has touched (counted answers, XP, or both), in the order `Easy`, `Medium`, `Hard`, `Advanced`. `[]` for a topic not started. |

**`DifficultyProgressDto`** (`difficulties[]`) has `difficulty` (`Easy` \| `Medium` \| `Hard` \| `Advanced`), `xp`, `questionsAnswered`, `correctAnswers`, `wrongAnswers`, `accuracyPercentage` and `hintsUsed`. Each means the same as the topic field, for that difficulty only. Topic and difficulty come from the attempt snapshot, so re-classifying a question later does not move past counts or XP.

**Which topics are listed** (`UserTopicStatService.GetMyProgressAsync`):
- Every active topic of an active category, practised or not.
- Every topic the child has counts or XP in, even after an admin deactivated the topic or its category. Earned progress never disappears from the map.
- A question with no topic is on no topic. Its answers are counted nowhere, and its XP counts only in `totalXp`.

**XP** (`UserTopicStatService.LoadXpAsync`). XP is not stored. It is read from the attempt history on every call:
- Each correct MultipleChoice/TrueFalse answer in a `Completed` attempt earns the `points` frozen for that attempt (`QuizAttemptQuestions.Points`).
- Each `Graded` essay earns its `awardedPoints`. `Pending` and `NotGraded` essays earn nothing, so XP grows when a pending essay is graded later.
- Every submitted attempt counts: retries, repeated attempts of the same quiz, and placement.
- `totalXp` is therefore the sum of `earnedPoints` over all of the child's submitted results.
- XP never decides mastery.

**Mastery and stars** (`TopicProgress.Mastery`, `TopicProgress.Stars`). The rows are checked in this order, on the topic's counts:

| `mastery` | `stars` | When |
|---|---|---|
| `NotStarted` | 0 | No answer counted, and the topic has no XP and no hint. |
| `Learning` | 1 | No answer counted, but the topic has XP (a graded essay) or a hint. Or fewer than 50% of the answers are correct. |
| `Mastered` | 3 | At least `Assessment:TopicMasteryPercentage` percent of the answers are correct (default 80, clamped 50–100), **and** at least `Assessment:TopicMasteryMinQuestions` answers were counted (default 5, clamped 1–50). |
| `Practicing` | 2 | Everything else: at least 50% correct, but below the mastery percentage or with too few answers. |

The thresholds are compared exactly on the counts (`correct × 100 ≥ percentage × answered`), not on the rounded `accuracyPercentage`. 79.5% is not 80%, even though `accuracyPercentage` shows `80`.

**Topic `message`** (`TopicProgress.TopicMessage`):

| When | `ar` | `en` |
|---|---|---|
| `Mastered` | `مذهل! لقد أتقنت هذا الموضوع، أنت بطل الكهرباء.` | `Amazing! You've mastered this topic. You're an electricity hero!` |
| `Practicing` and every answer correct (only more answers are missing) | `إجابات رائعة! أجب عن مزيد من الأسئلة في هذا الموضوع لتتقنه.` | `Perfect answers! Answer a few more questions in this topic to master it.` |
| `Practicing` with some wrong answers | `أنت تتقدّم بسرعة! راجع الأسئلة التي أخطأت فيها لتتقن هذا الموضوع.` | `You're making great progress! Review the questions you missed to master this topic.` |
| `Learning` | `بداية رائعة! كل سؤال تجيب عنه يقرّبك من إتقان هذا الموضوع.` | `Great start! Every question you answer brings you closer to mastering this topic.` |
| `NotStarted` | `موضوع جديد في انتظارك! ابدأ أول اختبار فيه لتجمع نقاط الخبرة.` | `A new topic is waiting for you! Take its first quiz to start earning XP.` |

**Headline `message`** (`TopicProgress.Headline`). The first matching row wins. `{xp}` is `totalXp`, `{mastered}` is `topicsMastered` and `{total}` is `totalTopics`:

| When | `ar` | `en` |
|---|---|---|
| Nothing started: `topicsStarted` is 0 and `totalXp` is 0 | `رحلتك في عالم الكهرباء تبدأ الآن! حُلّ أول اختبار لتجمع أولى نقاط الخبرة.` | `Your electricity adventure starts now! Take your first quiz to earn your first XP.` |
| Every topic on the map mastered | `بطل حقيقي! أتقنت كل المواضيع وجمعت {xp} من نقاط الخبرة.` | `True champion! You've mastered every topic and earned {xp} XP.` |
| At least one topic mastered | `أحسنت! جمعت {xp} من نقاط الخبرة وأتقنت {mastered} من أصل {total} من المواضيع. واصل التقدّم!` | `Well done! You've earned {xp} XP and mastered {mastered} of {total} topics. Keep going!` |
| Some XP, nothing mastered | `أنت على الطريق الصحيح! جمعت {xp} من نقاط الخبرة، واصل التعلّم لتتقن أول موضوع.` | `You're on the right track! You've earned {xp} XP. Keep learning to master your first topic.` |
| Started, but no XP yet (for example, every answer so far was wrong) | `كل محاولة تعلّمك شيئًا جديدًا! راجع أخطاءك وحاول مرة أخرى لتجمع نقاط الخبرة.` | `Every try teaches you something new! Review your mistakes and try again to earn XP.` |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 401 | Missing or invalid token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 500 | Unexpected fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - **Rendering.** Draw `stars` as filled stars out of 3, and use `mastery` for the badge or colour. Show `message` as it is. Do not work out mastery from `accuracyPercentage`: the thresholds are server settings and the comparison is exact.
  - **Show `NotStarted` topics.** They are listed on purpose, so the child can see what is still ahead. Show them as upcoming (0 stars), not as errors or blanks.
  - **Keep the server order** of categories and topics. It follows the category `sortOrder` and the topics' learning level.
  - **Show `totalXp` as it is.** Do not add up the topics' `xp`, because questions with no topic earn XP that belongs to no topic. A category's `xp`, on the other hand, is exactly the sum of its topics.
  - **When to refetch.** Counts are written in the same transaction as a submit, hint counts right after the post-submit hints, and XP is read live. Refetch after a submit returns. Refetch again when essay polling (`GET /api/quiz-attempts/{attemptId}/result`) shows a newly `Graded` essay, because its points add XP. Nothing changes while an attempt is in progress, so do not refetch then.
  - Send the same `language` as the rest of the app; names and messages come back in it.
  - A `difficulties` entry can have `xp` and no answers: that is essay XP.
  - There is intentionally **no** recalculate endpoint.
  - Mocks: `mock_user_topic_stats.json` (the example above) and `mock_user_topic_stats_empty.json` (a child who has done nothing yet).

---

### One topic's progress

`GET /api/user-topic-stats/{topicId}?language={en|ar}`: called by the child app for a topic detail screen.

- **Auth:** Bearer token (any role). Only the caller's own progress.
- **Headers / language:** `Authorization`. Localized exactly like [My topic statistics](#my-topic-statistics).
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `topicId` | int (path) | yes | Route constraint `:int`. Any existing topic, active or not. |
| `language` | string (query) | no | `en` or `ar`. |

- **Request body:** none.
- **Success:** `200 OK`. The body is a bare `TopicProgressDto`, with the same fields and rules as a topic of the progress map (`UserTopicStatService.GetTopicProgressAsync`). A topic the child has not practised yet is a **200** with `mastery: "NotStarted"`, zeros and `difficulties: []`, not a 404.

```json
{
  "topicId": 4,
  "name": "الثنائي الباعث للضوء",
  "description": "كيف يعمل الـ LED ولماذا له طرف طويل وطرف قصير.",
  "categoryId": 2,
  "categoryName": "المكونات الإلكترونية",
  "learningLevel": "Intermediate",
  "mastery": "Practicing",
  "stars": 2,
  "xp": 7,
  "questionsAnswered": 10,
  "correctAnswers": 7,
  "wrongAnswers": 3,
  "accuracyPercentage": 70,
  "hintsUsed": 2,
  "lastPracticedAt": "2026-09-10T18:42:10.123",
  "message": "أنت تتقدّم بسرعة! راجع الأسئلة التي أخطأت فيها لتتقن هذا الموضوع.",
  "difficulties": [
    { "difficulty": "Easy", "xp": 6, "questionsAnswered": 8, "correctAnswers": 6, "wrongAnswers": 2, "accuracyPercentage": 75, "hintsUsed": 2 },
    { "difficulty": "Medium", "xp": 1, "questionsAnswered": 2, "correctAnswers": 1, "wrongAnswers": 1, "accuracyPercentage": 50, "hintsUsed": 0 }
  ]
}
```

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 401 | Missing or invalid token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 404 | No topic with this id | `{"success":false,"message":"الموضوع رقم 9 غير موجود","data":null,"code":"NotFound"}` ("topic 9 does not exist") |
| 404 | `topicId` is not a number, or the path has an extra segment (such as the removed `/{topicId}/{difficulty}` route) | Empty body: no route matched |
| 500 | Unexpected fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - A 404 now means the topic does not exist (for example, a stale id). It never means "not practised yet", and it uses the envelope like the rest of Assessment.
  - The per-difficulty breakdown is in `difficulties`. The old `GET /api/user-topic-stats/{topicId}/{difficulty}` endpoint is removed.
  - For the whole map, prefer one call to `GET /api/user-topic-stats` over one call per topic. Both apply the same rules (`TopicProgress`), so a topic reads the same in both.
  - Mocks: `mock_user_topic_progress.json`, `mock_topic_not_found.json`.

---

### Level-skip status

✨ **New in this release.**

`GET /api/level-skip/{levelId}`: may this child try to skip a level, and on what terms?

**What the challenge is.** A child who already knows a level proves it once instead of sitting through every lesson: about ten questions drawn from the level's **own lesson quizzes**, spread round-robin across its lessons (so knowing only lesson one is not enough), against a three-minute clock and three hearts. Passing marks the level's lessons complete, which is what actually opens the next level.

- **Auth:** roles: `Child`.
- **Headers / language:** `Authorization`. Not localized.
- **Path parameters:** `levelId` — int, route constraint `:int`.
- **Request body:** none.
- **Success:** `200 OK`, a bare `LevelSkipStatusDto`:

```json
{
  "levelId": 2,
  "status": "Available",
  "quizId": 31,
  "questionCount": 10,
  "timeLimitSeconds": 180,
  "hearts": 3,
  "passPercentage": 80,
  "previousAttempts": 0
}
```

| Field | Meaning |
|---|---|
| `status` | `Available`: offer it. `InProgress`: a run is open — `start` resumes it, and `attemptId` is the one to resume. `Passed`: already skipped; hide the entry point. `Unavailable`: it cannot be taken now — `unavailableReason` says why. |
| `unavailableReason` | ✨ Only when `Unavailable`: `NoQuiz` (the level has no active level-skip quiz), `NoPublishedLessons` (no lesson of the level is visible to this learner — none published, or ✨ an archived chapter they never started), `NotEnoughQuestions` (the published lessons cannot fill a whole paper — see below). |
| `availableQuestions` / `requiredQuestions` | ✨ Only with `NotEnoughQuestions`: the answerable questions the level's published lessons hold now, and what a full paper needs — show "7 of 10". |
| `quizId` | The quiz the attempt will run against. ✨ Absent **only** for `NoQuiz`; present for the other `Unavailable` reasons. |
| `attemptId` | The open attempt. Present only when `InProgress`. |
| `questionCount` | The questions the challenge will ask: the full count when `Available`, the open attempt's count when `InProgress`, `0` otherwise. |
| `timeLimitSeconds`, `hearts`, `passPercentage` | The terms — show these **before** the child commits to a timed run. |
| `previousAttempts` | How many times this child has already tried (finished or abandoned runs). `0` the first time. |

```json
{ "levelId": 2, "status": "Unavailable", "quizId": 31, "questionCount": 0, "timeLimitSeconds": 180, "hearts": 3, "passPercentage": 80, "previousAttempts": 0, "unavailableReason": "NotEnoughQuestions", "availableQuestions": 7, "requiredQuestions": 10 }
```

**`Passed`** (`LevelSkipService.GetStatusAsync`) is judged on the same two conditions the submission applies: a **completed** attempt of the level's level-skip quiz that reached `passPercentage` **and** kept at least one heart (wrong answers fewer than `hearts`). A run lost on hearts is never reported as a pass, even with a high score. The checks run in this order: no quiz → `NoQuiz`; a passing attempt → `Passed`; an open run within its clock → `InProgress`; otherwise the paper decides (`NoPublishedLessons`, `NotEnoughQuestions` or `Available`).

- **Errors:** 401; 403 if not `Child`; 404 `"المستوى رقم 2 غير موجود"` (no such level); 500.

✨ **Not offered unless the published lessons can fill the whole paper** (`AssessmentBL/Services/LevelSkipEngine.cs`). The challenge draws **only** from the active lesson quizzes of the level's **published** lessons (auto-graded questions with a correct option; no essays), and it is `Available` only when they supply the full `Assessment:LevelSkipQuestionCount` (10 by default, clamped 3–50). Fewer than that is `Unavailable`, exactly like no questions at all: passing three questions is not evidence of a chapter. Draft and hidden lessons never contribute. So `questionCount` is always the full count when `Available`.

---

### Start or resume level-skip challenge

✨ **New in this release.**

`POST /api/level-skip/{levelId}/start`: starts the challenge, or resumes the open one.

- **Auth:** roles: `Child`.
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`.
- **Success:** `200 OK`, a `QuizAttemptResponseDto` — the same shape as any attempt, plus the timed fields:

```json
{
  "attemptId": 71,
  "quizId": 31,
  "startedAt": "2026-09-21T10:00:00.0000000Z",
  "resumed": false,
  "expiresAt": "2026-09-21T10:03:00.0000000Z",
  "timeLimitSeconds": 180,
  "hearts": 3,
  "language": "ar",
  "languageFallbackApplied": false,
  "removedQuestionIds": [],
  "questions": [ "…10 questions…" ]
}
```

- **Errors:** 400 ✨ `"اختبار تخطي المستوى رقم 2 غير متاح حاليًا: أسئلة الدروس المنشورة في المستوى أقل من 10 سؤال"` (the lessons this learner may see cannot fill the paper — ✨ also an archived chapter they never started; the last number is the configured question count); 401; 403; 404 `"لا يوجد اختبار تخطي متاح للمستوى رقم 2"`; 409 `"تعذّر بدء محاولة للاختبار رقم 31 بسبب طلب متزامن، برجاء إعادة المحاولة"` (rare; a concurrent start normally resumes); 500. An open challenge is resumed before the paper is checked.

- **Frontend notes:**
  - **Run the countdown from `expiresAt`, not from a local timer started at page load.** On a resumed attempt (`resumed: true`) `expiresAt` is the ORIGINAL deadline, so the child sees the time they have LEFT — closing and reopening the app does not hand them a fresh three minutes.
  - **Hearts are displayed by the client, decided by the server.** Nothing reports a heart lost mid-run: the client knows which answers are wrong only at submit. Show three hearts and, if you want live feedback, reveal correctness only after the whole run.
  - Submit with `POST /api/quiz-attempts/{attemptId}/submit` like any attempt. **Submitting after the clock runs out is a 410** — start again.
  - The result's `levelSkip` object carries the verdict:

    ```json
    { "levelId": 2, "passed": true, "heartsAllowed": 3, "heartsRemaining": 2, "wrongAnswers": 1, "scorePercentage": 90.00, "passPercentage": 80, "lessonsCompleted": 4 }
    ```

    `passed: true` means the level's lessons were marked complete (`lessonsCompleted`) and the next level is open.
  - A failed challenge can be taken again straight away; the next run draws a **different** sample from the same lessons.
  - Mocks: `mock_level_skip_status.json`, `mock_level_skip_start.json`, `mock_level_skip_result.json`.

---

## Assessment (admin)

These endpoints are how the Admin dashboard builds assessment content: a **quiz** holds **questions**, and a MultipleChoice or TrueFalse question holds **options**. A question can be classified under a **topic**, and topics are grouped in **categories**. The controllers are `QuizController`, `QuestionController` (file `QuestionController .cs`, with a space), `QuestionOptionController`, `AssessmentCategoryController` and `AssessmentTopicController`. ✨ **Changed on 2026-10-06:** `QuizController`, `QuestionController` and `QuestionOptionController` are now `[Authorize(Roles = AppRoles.AnyAdmin)]` — open to University admins, scoped ([below](#who-may-author-which-quiz)); `AssessmentCategoryController` and `AssessmentTopicController` stay `[Authorize(Roles = "Admin")]` (Platform admin only). The rules live in `AssessmentBL/Services/QuizService.cs`, `QuestionService.cs`, `QuestionOptionService.cs`, `CategoryService.cs` and `TopicService.cs` (shared name and translation checks in `TaxonomyInput.cs`).

- Success bodies are **bare DTOs** (`Ok(dto)`, `CreatedAtAction(..., dto)` or `NoContent()`). Errors use the envelope; the services raise them as exceptions, so they carry `"data": null` and a [`code`](#error-codes) (framework 400s: no `data` key).
- ✨ **Changed on 2026-10-07:** the category and topic **reads** (`GET` list and by id) are open to **any admin** (class-level `[Authorize(Roles = AppRoles.AnyAdmin)]`); their writes keep `[Authorize(Roles = AppRoles.Admin)]` on each action, so a University admin gets 403 `ليس لديك صلاحية` on them. The taxonomy is global — no university scope applies, and a University admin needs it to classify the questions of their own quizzes.
- Not localized: these endpoints read and write the base columns (`Quizzes.Title`, `Questions.QuestionText`, `QuestionOptions.OptionText`, `Categories.Name`, `Topics.Name` / `Description`). The category and topic endpoints also read and write their translations (`CategoryTranslations`, `TopicTranslations`) as a `translations` list. No endpoint manages `QuizTranslations`, `QuestionTranslations` or `QuestionOptionTranslations`.
- `imageDescription` is returned only by these admin DTOs. The child-facing projections (`LocalizedQuestionQuery`) never include it.
- Nothing here deletes a quiz, a question, a category or a topic. They are deactivated instead, which keeps attempt history, snapshots, wrong answers, essay answers, hints and statistics intact. Only options can be deleted, and only while no attempt references them.

### Who may author which quiz

✨ **New on 2026-10-06.** `AssessmentBL/Services/QuizAuthoringScope.cs` is checked before every read and write of a quiz, question or option:

| Quiz type | Bound to | Platform admin | University admin |
|---|---|---|---|
| `LessonQuiz`, `LessonReview` | a lesson | every one | only when the lesson is one they manage (their university's) |
| `LevelAssessment`, `LevelSkip` | a level (chapter) | every one | only when the level is one they manage |
| `Standalone`, `Placement` | nothing | every one | **never — 403** `اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس` |

A University admin who names **another university's** quiz, question or option — or one of the kids track — gets **404** with exactly the message a missing id gets (`الاختبار رقم 15 غير موجود`, `السؤال رقم 42 غير موجود`, `الاختيار رقم 7 غير موجود`; on create, `الدرس رقم 5 غير موجود` / `المستوى رقم 3 غير موجود` for the target). So a University admin can review and activate the quizzes their [imports](#content-import-admin) created, and nothing outside their university. `GET /api/quizzes` lists only their own lesson and chapter quizzes, and `?quizType=Standalone` or `Placement` is a 403.

---

### Assessment authoring concepts

**Quiz types** (`AssessmentBL/Services/Constants/QuizTypes.cs`, mirrors `CK_Quizzes_TypeMatchesReference`). Values are case-sensitive.

| `quizType` | Must have | Must NOT have | How children reach it | Active-slot rule |
|---|---|---|---|---|
| `LevelAssessment` | `levelId` | `lessonId` | `POST /api/quiz-attempts?quizId=…`. Its active auto-graded questions also feed the placement test (the newest active LevelAssessment quiz per level; up to `AssessmentSettings.PlacementQuestionsPerLevel` questions, in `displayOrder`). | Several can be active; placement uses the newest (highest id). |
| `LessonQuiz` | `lessonId` | `levelId` | `GET /api/quizzes/for-lesson/{lessonId}`, then an attempt. Only while the lesson is published. | **At most one active per lesson** (409 otherwise). |
| `LessonReview` | `lessonId` | `levelId` | By quiz id | No limit |
| `Standalone` | nothing | `levelId`, `lessonId` | By quiz id | No limit |
| `Placement` | nothing | `levelId`, `lessonId` | `/api/placement` | **At most one active overall** (409 otherwise). **Owns no questions**: adding one is refused. |

**Question types** (`QuestionTypes.cs`, case-sensitive): `MultipleChoice` (the default when blank on create), `TrueFalse`, `Essay`.

**Difficulty** (`QuestionDifficulties.cs`, case-sensitive): `Easy`, `Medium`, `Hard`, `Advanced`.

**Categories and topics.** A topic is what a question is about, and the unit of the child's progress map. Each topic belongs to one category and has a `learningLevel` (`TopicConstants.cs`: `Beginner`, `Intermediate`, `Advanced`; case-insensitive on input, stored in this casing). A question's `topicId` is **optional**. A question with no topic is asked, graded and earns XP like any other, but its answers count toward no topic. The topic is frozen per attempt like the difficulty, including "no topic". Manage them with [`/api/assessment/categories`](#list-assessment-categories) and [`/api/assessment/topics`](#list-assessment-topics).

**Activation rules for a question.** They are checked by `QuestionService.EnsureAnswerableAsync` both on `PATCH /api/questions/{id}/active?isActive=true` and on `PUT /api/questions/{id}` with `isActive: true`.

| Type | Options | Correct options |
|---|---|---|
| `MultipleChoice` | ≥ 2 | exactly 1 |
| `TrueFalse` | exactly 2 | exactly 1 |
| `Essay` | 0 | — |

In every case the question image, if any, needs a description, and every option image needs a description. New questions start **inactive** (DB default `IsActive = 0`). New quizzes start **active**.

**Points.** `points` is a `byte` (1–255). Sending `0` or omitting it stores **1** (`QuestionService.NormalizePoints`). Points are copied into `QuizAttemptQuestions.Points` when an attempt starts (`QuizAttemptService.LoadQuestionSnapshotsAsync` / `PersistAttemptAsync`), so editing points affects only attempts started afterwards.
- For MultipleChoice/TrueFalse, points weight `scorePercentage`.
- For an Essay, points are the most the AI can award. Essays count in `totalPoints`/`earnedPoints`, never in `scorePercentage`.

**Images.**
1. Upload first: `POST /api/content/media/images`, any admin, `multipart/form-data` with field `file`; a real PNG, JPEG or WebP (checked from the bytes); ≤ 5 MB. The returned URL is served only with an access token ([Protected media](#protected-media)). The response is the enveloped `{ "success": true, "message": "تم رفع الصورة بنجاح", "data": { "url": "/uploads/lessons/<guid>.png" } }` — see `docs/mocks/mock_image_upload.json`.
2. Send `data.url` as `imageUrl` together with a mandatory `imageDescription`: non-blank, ≤ 1000 characters after trimming, and saying in words what the image shows.

The AI never looks at images, only at this text. When `imageUrl` is null or blank, the description is silently discarded and stored as `null`.

---

### Get quiz by id

`GET /api/quizzes/{quizId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class-level `[Authorize(Roles = AppRoles.AnyAdmin)]`, no action-level attribute), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized; returns the base `title`/`description`.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `quizId` | int | yes | Route constraint `:int`. A non-integer does not match the route, so the response is 404 with no body. |

- **Request body:** none.
- **Success:** `200 OK`. Bare `QuizResponseDto`, no envelope.

```json
{
  "id": 15,
  "title": "اختبار الدائرة الكهربية",
  "description": "أسئلة على مقدمة الدوائر",
  "quizType": "LessonQuiz",
  "levelId": null,
  "lessonId": 5,
  "isActive": true,
  "createdAt": "2026-08-10T09:00:00.123",
  "updatedAt": null
}
```

| Field | Notes |
|---|---|
| `quizType` | One of the five quiz types above. |
| `levelId` / `lessonId` | Exactly as the type requires (see the quiz type table); the other one is `null`. Neither has a database foreign key: they point into the Content module. |
| `isActive` | Inactive quizzes cannot be started by children (`QuizAttemptService.StartAsync` → 400 `"الاختبار رقم {id} غير مفعّل"`, "quiz {id} is not active"). |
| `createdAt` / `updatedAt` | UTC. Values read from the database carry no `Z` suffix. `updatedAt` is `null` until the first update or activation change. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Signed in but not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | No quiz with this id (`QuizService.GetByIdAsync`) | `{"success":false,"message":"الاختبار رقم 15 غير موجود","data":null,"code":"NotFound"}` ("quiz 15 does not exist") |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:** A safe read that can be cached until the admin edits the quiz. Every mutating quiz endpoint returns (or implies) the new state, so update the cache from that response. The child-facing `GET /api/quizzes/for-lesson/{lessonId}` shares the `/api/quizzes` prefix but lives in `LessonQuizController`; the routes do not overlap.

---

### List quizzes (paged)

`GET /api/quizzes`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters** (bound from `QuizFilterDto`):

| Name | Type | Required | Rules |
|---|---|---|---|
| `quizType` | string | no | Exact match on `QuizType`. Not validated: an unknown value just filters to no rows. |
| `levelId` | int | no | Exact match. |
| `lessonId` | int | no | Exact match. |
| `isActive` | bool | no | `true` / `false`. Omit to get both. |
| `pageNumber` | int | no | Default `1`; values `< 1` become `1`. |
| `pageSize` | int | no | Default `20`; values `< 1` become `1`; values `> 100` become `100` (`QuizService.MaxPageSize`). |

A non-numeric `levelId`/`lessonId`/`pageNumber`/`pageSize` or a non-boolean `isActive` fails model binding → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`).

- **Request body:** none.
- **Success:** `200 OK`. Bare `PagedResult<QuizResponseDto>`, no envelope. Items are ordered by `id` descending (newest first).

```json
{
  "items": [
    {
      "id": 16,
      "title": "تقييم المستوى الأول",
      "description": null,
      "quizType": "LevelAssessment",
      "levelId": 1,
      "lessonId": null,
      "isActive": true,
      "createdAt": "2026-08-12T11:20:00",
      "updatedAt": "2026-09-01T14:05:00"
    },
    {
      "id": 15,
      "title": "اختبار الدائرة الكهربية",
      "description": "أسئلة على مقدمة الدوائر",
      "quizType": "LessonQuiz",
      "levelId": null,
      "lessonId": 5,
      "isActive": true,
      "createdAt": "2026-08-10T09:00:00",
      "updatedAt": null
    }
  ],
  "totalCount": 2,
  "pageNumber": 1,
  "pageSize": 20
}
```

| Field | Notes |
|---|---|
| `totalCount` | Number of quizzes matching the filters, across all pages. |
| `pageNumber` / `pageSize` | The values actually applied **after clamping**. Show these, not the ones you sent. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | A query value cannot be bound (e.g. `pageSize=abc`) | `بيانات الطلب غير صحيحة في الحقول: pageSize` (envelope; see `mock_validation_error.json`) |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - A page past the end returns `items: []` with the real `totalCount`, so compute the page count as `ceil(totalCount / pageSize)`.
  - There is no title search and no sort option.
  - Offer `quizType` as a fixed dropdown of the five values (case-sensitive when creating).
  - Mock: `docs/mocks/mock_admin_quizzes_paged.json` has the right shape (bare, no envelope).

---

### Create quiz

`POST /api/quizzes`: called by the Admin dashboard.

⚠️ **Changed in this release: a new quiz is a DRAFT.** It comes back with `isActive: false` and no child can reach it. Publish it with [`PATCH /api/quizzes/{quizId}/active?isActive=true`](#activate--deactivate-quiz) once it has its questions.

**Why.** Creation used to publish immediately, which collided head-on with "only one active placement test" and "only one active quiz per lesson": preparing a replacement meant taking the live quiz **down first** and leaving children with no quiz while the new one was written — or simply being refused with 409 at the moment of creation. Drafts occupy no slot, so an admin can prepare **any number** of them alongside the quiz that is running, and the one-active rule now applies only at the moment of publishing.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized. The title is stored as sent (trimmed).
- **Path / query parameters:** none.
- **Request body** (`CreateQuizDto`):

| Field | Type | Required | Rules |
|---|---|---|---|
| `title` | string | yes | Non-blank (implicit required); trimmed; ≤ 300 characters after trimming. |
| `description` | string \| null | no | Stored as sent (not trimmed); no length limit (`NVARCHAR(MAX)`). |
| `quizType` | string | yes | One of `LevelAssessment`, `LessonQuiz`, `LessonReview`, `Standalone`, `Placement`, ✨ `LevelSkip`. ⚠️ **Now case-insensitive** — `"lessonquiz"` works. The DTO property is a non-nullable `string`, so a missing or blank value is rejected by model validation (400). |
| `levelId` | int \| null | depends | Required for `LevelAssessment` and ✨ `LevelSkip`, and must be `null` for every other type. The level must exist (`ILevelCatalog.GetLevelsInOrderAsync`). |
| `lessonId` | int \| null | depends | Required for `LessonQuiz` / `LessonReview` and must be `null` for every other type. The lesson must exist; **it may be unpublished** (authoring before release is allowed). |

Validation order in `QuizService.CreateAsync`:
1. Title.
2. Type.
3. Type ↔ level/lesson match.
4. The referenced lesson/level exists.
5. Active slot is free (a new quiz is always created **active**).

```json
{
  "title": "اختبار الدائرة الكهربية",
  "description": "أسئلة على مقدمة الدوائر",
  "quizType": "LessonQuiz",
  "levelId": null,
  "lessonId": 5
}
```

- **Success:** `201 Created`. Header `Location: /api/quizzes/{id}`. Body is a bare `QuizResponseDto`:

```json
{
  "id": 17,
  "title": "اختبار الدائرة الكهربية",
  "description": "أسئلة على مقدمة الدوائر",
  "quizType": "LessonQuiz",
  "levelId": null,
  "lessonId": 5,
  "isActive": true,
  "createdAt": "2026-09-13T08:30:12.3456789Z",
  "updatedAt": null
}
```

| Field | Notes |
|---|---|
| `isActive` | Always `true` on create. |
| `createdAt` | Here it is the server clock value (`DateTime.UtcNow`), so it is serialized **with** a `Z` suffix and full precision. The same quiz read back later shows millisecond precision and no `Z`. Parse both as UTC. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Missing/blank `title` or `quizType`, or an unparsable JSON value | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Title longer than 300 characters | `{"success":false,"message":"عنوان الاختبار لا يتجاوز 300 حرف","data":null,"code":"Validation"}` ("title must not exceed 300 characters") |
| 400 | Unknown `quizType` (including a wrong case, e.g. `lessonquiz`) | `{"success":false,"message":"نوع الاختبار 'lessonquiz' غير صالح","data":null,"code":"Validation"}` ("quiz type … is invalid") |
| 400 | `levelId`/`lessonId` do not match the type (e.g. `LessonQuiz` without `lessonId`, or `Standalone` with `levelId`) | `{"success":false,"message":"نوع الاختبار 'LessonQuiz' لا يتوافق مع LevelId/LessonId المرسلة","data":null,"code":"Validation"}` ("quiz type does not match the LevelId/LessonId sent") |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | `lessonId` does not exist | `{"success":false,"message":"الدرس رقم 5 غير موجود","data":null,"code":"NotFound"}` ("lesson 5 does not exist") |
| 404 | `levelId` does not exist | `{"success":false,"message":"المستوى رقم 1 غير موجود","data":null,"code":"NotFound"}` ("level 1 does not exist") |
| 409 | `Placement`: another Placement quiz is already active | `{"success":false,"message":"يوجد اختبار تحديد مستوى مفعّل بالفعل، أوقفه أولًا","data":null,"code":"Conflict"}` ("an active placement quiz already exists, deactivate it first") |
| 409 | `LessonQuiz`: this lesson already has an active LessonQuiz | `{"success":false,"message":"يوجد اختبار مفعّل بالفعل للدرس رقم 5، أوقفه أولًا","data":null,"code":"Conflict"}` ("lesson 5 already has an active quiz, deactivate it first") |
| 409 | Lost a race on the filtered unique index (`UQ_Quizzes_OneActivePlacement` / `UQ_Quizzes_OneActiveLessonQuizPerLesson`) | `{"success":false,"message":"يوجد اختبار مفعّل آخر لنفس الغرض، أوقفه أولًا","data":null,"code":"Conflict"}` ("another active quiz serves the same purpose, deactivate it first") |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - **Not idempotent.** A double submit creates two quizzes (except for the slot-limited types, where the second gets 409). Disable the submit button while the request is in flight.
  - Because a new quiz is always active, you cannot create a second Placement quiz, or a second LessonQuiz for the same lesson, as a draft. Deactivate the live one first (`PATCH /api/quizzes/{id}/active?isActive=false`). While it is deactivated, children see no placement test or lesson quiz. Consider warning the admin.
  - `quizType`, `levelId` and `lessonId` **cannot be changed later**, so confirm them in the UI before submitting.
  - For the lesson and level pickers use the Content endpoints (`GET /api/content/levels`, `GET /api/content/levels/{levelId}/lessons`).
  - A new quiz has no questions. Children cannot start it until at least one active question exists: `StartAsync` → 400 `"الاختبار رقم {id} لا يحتوي على أسئلة مفعّلة"` ("quiz has no active questions").
  - For a `Placement` quiz, do not offer "add question" at all.

---

### Update quiz

`PUT /api/quizzes/{quizId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `quizId` | int | yes | Route constraint `:int`. |

- **Request body** (`UpdateQuizDto`). This is a **full replacement** of the editable fields:

| Field | Type | Required | Rules |
|---|---|---|---|
| `title` | string | yes | Non-blank; trimmed; ≤ 300 characters. |
| `description` | string \| null | no | Replaces the stored value; **omitting it clears the description**. |
| `isActive` | bool | effectively yes | **Omitting it binds `false` and deactivates the quiz.** Going from inactive to active runs the same active-slot check as create. |

`quizType`, `levelId` and `lessonId` are not part of this DTO. If sent, they are ignored: a quiz can never be re-pointed at another level or lesson (see the comment in `QuizService.UpdateAsync`). The slot check runs before the title check.

```json
{
  "title": "اختبار الدائرة الكهربية (مُحدَّث)",
  "description": "أسئلة على مقدمة الدوائر والمقاومة",
  "isActive": true
}
```

- **Success:** `200 OK`. Bare `QuizResponseDto`:

```json
{
  "id": 15,
  "title": "اختبار الدائرة الكهربية (مُحدَّث)",
  "description": "أسئلة على مقدمة الدوائر والمقاومة",
  "quizType": "LessonQuiz",
  "levelId": null,
  "lessonId": 5,
  "isActive": true,
  "createdAt": "2026-08-10T09:00:00.123",
  "updatedAt": "2026-09-13T08:41:03.1234567Z"
}
```

| Field | Notes |
|---|---|
| `updatedAt` | Always set to the server clock on PUT, even when nothing changed. It carries a `Z` in this response; `createdAt` (read from the database) does not. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Missing/blank `title`, or an unparsable value (e.g. `"isActive": "maybe"`) | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Title longer than 300 characters | `{"success":false,"message":"عنوان الاختبار لا يتجاوز 300 حرف","data":null,"code":"Validation"}` |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | No quiz with this id | `{"success":false,"message":"الاختبار رقم 15 غير موجود","data":null,"code":"NotFound"}` |
| 409 | Activating a Placement quiz while another is active | `{"success":false,"message":"يوجد اختبار تحديد مستوى مفعّل بالفعل، أوقفه أولًا","data":null,"code":"Conflict"}` |
| 409 | Activating a LessonQuiz while the lesson has another active one | `{"success":false,"message":"يوجد اختبار مفعّل بالفعل للدرس رقم 5، أوقفه أولًا","data":null,"code":"Conflict"}` |
| 409 | Lost the activation race at the database | `{"success":false,"message":"يوجد اختبار مفعّل آخر لنفس الغرض، أوقفه أولًا","data":null,"code":"Conflict"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Always send `isActive` explicitly, pre-filled from the loaded quiz. A form that forgets it silently takes the quiz offline.
  - Always send the current `description`, or it is cleared.
  - Idempotent in effect: repeating the same body gives the same state, only `updatedAt` moves.
  - Deactivating a quiz does not end attempts already in progress (submit does not re-check `Quiz.IsActive`), but new attempts and retries on it are refused.

---

### Activate / deactivate quiz

`PATCH /api/quizzes/{quizId}/active?isActive={true|false}`: called by the Admin dashboard. **This is the publish button.**

⚠️ **Changed in this release: publishing now retires the incumbent automatically.**

This is where the "only one active" rules apply — one Placement test overall, one quiz per lesson, ✨ one level-skip challenge per level. They used to be enforced by **refusing**: the admin was told to go and stop the old quiz first, which meant a gap with no quiz at all and two requests to get right. Publishing now **swaps**, in one transaction: the quiz holding the slot moves back to draft as this one goes live, so there is never an instant with two active quizzes or none.

Attempts already in progress on the retired quiz are unaffected — their questions and answer key were frozen when they started.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `quizId` | int | yes | Route constraint `:int`. |
| `isActive` | bool | effectively yes | `[FromQuery] bool`. **If omitted it binds `false`, so the call deactivates.** A non-boolean value → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `204 No Content`, empty body. If the quiz is already in the requested state, nothing is written (`updatedAt` does not move) and the response is still 204.
- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | `isActive` is not a boolean | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | No quiz with this id | `{"success":false,"message":"الاختبار رقم 15 غير موجود","data":null,"code":"NotFound"}` |
| 409 | **Only** when another admin published into the same slot at the same instant. Nothing was saved, so publishing again succeeds. | `{"success":false,"message":"تم تفعيل اختبار آخر لنفس الغرض في نفس اللحظة، برجاء إعادة المحاولة","data":null,"code":"Conflict"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Idempotent and safe to retry.
  - The body is empty, so after 204 either flip `isActive` locally or refetch `GET /api/quizzes/{quizId}` (which also gives the new `updatedAt`).
  - ⚠️ **The "deactivate the old one first" flow is gone.** A 409 no longer means "a slot is taken" — it only means two admins published at the same instant, and the fix is to retry. If your dashboard has a "stop the current quiz first" prompt, remove it.
  - **A quiz that was live may now silently become a draft** when a colleague publishes a replacement. Refetch the list after publishing (`GET /api/quizzes?quizType=…&isActive=true`) rather than assuming local state.
  - Activation does **not** check that the quiz has active questions.
  - Effects on children:
    - A deactivated LessonQuiz disappears from `GET /api/quizzes/for-lesson/{lessonId}` (404).
    - With no active Placement quiz, the placement status becomes `Unavailable`.
    - A deactivated LevelAssessment quiz stops feeding placement.

---

### List questions of a quiz

`GET /api/questions?quizId={quizId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized; returns the base `questionText` and `optionText`.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `quizId` | int | effectively yes | `[FromQuery] int`. If omitted it binds `0` → 404 `"الاختبار رقم 0 غير موجود"`. Non-numeric → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `200 OK`. Bare JSON array of `AdminQuestionResponseDto`, ordered by `displayOrder`. **Inactive questions are included.** Options are nested and ordered by `displayOrder`. A quiz with no questions returns `[]`.

```json
[
  {
    "id": 101,
    "quizId": 15,
    "topicId": 3,
    "questionText": "ما هو الجهد الكهربي؟",
    "questionType": "MultipleChoice",
    "imageUrl": null,
    "imageDescription": null,
    "difficulty": "Easy",
    "displayOrder": 1,
    "points": 1,
    "isActive": true,
    "createdAt": "2026-08-10T09:05:00",
    "options": [
      { "id": 1001, "optionText": "فرق الجهد بين نقطتين", "imageUrl": null, "imageDescription": null, "isCorrect": true, "displayOrder": 1 },
      { "id": 1002, "optionText": "مقاومة مرور التيار", "imageUrl": null, "imageDescription": null, "isCorrect": false, "displayOrder": 2 },
      { "id": 1003, "optionText": "شدة التيار المار", "imageUrl": null, "imageDescription": null, "isCorrect": false, "displayOrder": 3 }
    ]
  },
  {
    "id": 103,
    "quizId": 15,
    "topicId": 3,
    "questionText": "أي مكوّن يظهر في الصورة؟",
    "questionType": "MultipleChoice",
    "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
    "imageDescription": "صورة لمكوّن إلكتروني صغير أسطواني عليه أربعة أشرطة ملونة: أحمر، أحمر، بني، ذهبي.",
    "difficulty": "Medium",
    "displayOrder": 3,
    "points": 2,
    "isActive": true,
    "createdAt": "2026-09-11T09:00:00",
    "options": [
      { "id": 1006, "optionText": "مقاومة", "imageUrl": "/uploads/lessons/2c4e6a8b-1d3f-5a7c-9e1b-4f6a8c0e2d4f.png", "imageDescription": "رمز المقاومة: خط متعرّج بين طرفين.", "isCorrect": true, "displayOrder": 1 },
      { "id": 1007, "optionText": null, "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png", "imageDescription": "رمز المكثّف: خطان متوازيان قصيران بينهما فراغ.", "isCorrect": false, "displayOrder": 2 },
      { "id": 1008, "optionText": "مكثّف", "imageUrl": null, "imageDescription": null, "isCorrect": false, "displayOrder": 3 }
    ]
  },
  {
    "id": 104,
    "quizId": 15,
    "topicId": 3,
    "questionText": "اشرح بأسلوبك لماذا يضيء المصباح عند غلق الدائرة الكهربية.",
    "questionType": "Essay",
    "imageUrl": null,
    "imageDescription": null,
    "difficulty": "Hard",
    "displayOrder": 4,
    "points": 3,
    "isActive": false,
    "createdAt": "2026-09-12T10:00:00",
    "options": []
  }
]
```

| Field | Notes |
|---|---|
| `topicId` | `int \| null`. Classifies the question for topic statistics and the progress map. `null` when the question has no topic. |
| `imageUrl` | Server-relative path. Prefix it with the API origin to display it (served by `UseStaticFiles`). |
| `imageDescription` | Admin-only. Non-null exactly when `imageUrl` is non-null, except for legacy rows left by migration 001, which may have an image without a description; such questions were deactivated. |
| `displayOrder` | `short`. Unique within the quiz. Not required to start at 1 or be contiguous; `0` and negative values are accepted. |
| `points` | 1–255 (see Points above). |
| `isActive` | `false` = draft/hidden; never served in new attempts. |
| `options` | Always `[]` for `Essay`. For each option, `isCorrect` is the answer key; at most one option per question has `true`. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | `quizId` is not an integer | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The quiz does not exist, or `quizId` is omitted (binds 0) | `{"success":false,"message":"الاختبار رقم 15 غير موجود","data":null,"code":"NotFound"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - This is the main editor view: one call returns questions and options, with no N+1 queries.
  - Show draft/active badges, and warn on active questions whose options no longer satisfy the activation rules (they can only be in that state through legacy data).
  - Placement quizzes always return `[]`.
  - Mocks: `docs/mocks/mock_admin_questions.json`, `mock_admin_question_truefalse.json`, `mock_admin_question_essay.json`, `mock_admin_question_with_images.json`.

---

### Get question by id

`GET /api/questions/{questionId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `questionId` | int | yes | Route constraint `:int`. |

- **Request body:** none.
- **Success:** `200 OK`. Bare `AdminQuestionResponseDto` (same shape as one element of the list above):

```json
{
  "id": 102,
  "quizId": 15,
  "topicId": 3,
  "questionText": "التيار يسري من الطرف السالب إلى الطرف الموجب داخل الدائرة.",
  "questionType": "TrueFalse",
  "imageUrl": null,
  "imageDescription": null,
  "difficulty": "Medium",
  "displayOrder": 2,
  "points": 2,
  "isActive": true,
  "createdAt": "2026-09-11T09:00:00",
  "options": [
    { "id": 1004, "optionText": "صح", "imageUrl": null, "imageDescription": null, "isCorrect": false, "displayOrder": 1 },
    { "id": 1005, "optionText": "خطأ", "imageUrl": null, "imageDescription": null, "isCorrect": true, "displayOrder": 2 }
  ]
}
```

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | No question with this id | `{"success":false,"message":"السؤال رقم 102 غير موجود","data":null,"code":"NotFound"}` ("question 102 does not exist") |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Use this to refresh one question after option edits: the option endpoints return only the option, not the question's activation readiness.
  - The TrueFalse option texts are ordinary option texts. The API does not require them to be "صح"/"خطأ" ("true"/"false") and does not generate them.
  - Mock: `docs/mocks/mock_admin_question_truefalse.json`.

---

### Create question

`POST /api/questions`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body** (`CreateQuestionDto`):

| Field | Type | Required | Rules |
|---|---|---|---|
| `quizId` | int | yes | The quiz must exist (404 otherwise; omitted binds `0`). It **must not be a `Placement` quiz** (400). Any other type is fine, active or inactive. |
| `topicId` | int \| null | no | Omitted or `null` → the question has **no topic**. A given value must be an existing topic, active or not (404 otherwise; `0` is a value, so it is a 404 too). Pick it from `GET /api/assessment/topics`. |
| `questionText` | string | yes | Non-blank (implicit required); trimmed; no length limit. |
| `questionType` | string \| null | no | `MultipleChoice` \| `TrueFalse` \| `Essay` (case-sensitive). Null/blank → `MultipleChoice`. |
| `imageUrl` | string \| null | no | Use the `data.url` from `POST /api/content/media/images`. Trimmed; blank → no image. Not validated beyond that. The column is `NVARCHAR(500)`, and a longer value surfaces as a 500. |
| `imageDescription` | string \| null | **required when `imageUrl` is set** | Non-blank, trimmed, ≤ 1000 characters. Ignored and stored as `null` when there is no image. Never shown to children. |
| `difficulty` | string | yes | `Easy` \| `Medium` \| `Hard` \| `Advanced` (case-sensitive). The DTO property is a non-nullable `string`, so missing/blank is rejected by model validation (framework 400, `بيانات الطلب غير صحيحة في الحقول: …`). The service's "blank → `Medium`" fallback is not reachable over HTTP. |
| `displayOrder` | short | yes | −32768…32767; must be unused among this quiz's questions, **including inactive ones**. Omitted binds `0`. |
| `points` | byte | no | 0–255 (outside that range → framework 400). `0` or omitted → **1**. |

There is no `isActive` field: a new question is always created **inactive**.

Validation order in `QuestionService.CreateQuestionAsync`:
1. Quiz exists.
2. Not a Placement quiz.
3. Topic exists (only when `topicId` is given).
4. Text.
5. Difficulty.
6. Type.
7. Points.
8. Image + description.
9. `displayOrder` free.
10. Save.

```json
{
  "quizId": 15,
  "topicId": 3,
  "questionText": "أي مكوّن يظهر في الصورة؟",
  "questionType": "MultipleChoice",
  "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
  "imageDescription": "صورة لمكوّن إلكتروني صغير أسطواني عليه أربعة أشرطة ملونة: أحمر، أحمر، بني، ذهبي.",
  "difficulty": "Medium",
  "displayOrder": 3,
  "points": 2
}
```

- **Success:** `201 Created`. Header `Location: /api/questions/{id}`. The body is the bare `AdminQuestionResponseDto`, re-read from the database:

```json
{
  "id": 103,
  "quizId": 15,
  "topicId": 3,
  "questionText": "أي مكوّن يظهر في الصورة؟",
  "questionType": "MultipleChoice",
  "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
  "imageDescription": "صورة لمكوّن إلكتروني صغير أسطواني عليه أربعة أشرطة ملونة: أحمر، أحمر، بني، ذهبي.",
  "difficulty": "Medium",
  "displayOrder": 3,
  "points": 2,
  "isActive": false,
  "createdAt": "2026-09-13T08:45:00.512",
  "options": []
}
```

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Missing/blank `questionText` or `difficulty`; `points` outside 0–255; `displayOrder` outside the `short` range; malformed JSON | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | The quiz is a `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى يأخذ أسئلته من اختبارات تقييم المستويات، أضف السؤال إلى اختبار تقييم المستوى المناسب","data":null,"code":"Validation"}` ("the placement test takes its questions from the level assessment quizzes; add the question to the appropriate level assessment quiz") |
| 400 | Unknown `difficulty` | `{"success":false,"message":"مستوى الصعوبة 'hard' غير صالح","data":null,"code":"Validation"}` ("difficulty 'hard' is invalid") |
| 400 | Unknown `questionType` | `{"success":false,"message":"نوع السؤال 'Mcq' غير صالح","data":null,"code":"Validation"}` ("question type 'Mcq' is invalid") |
| 400 | `imageUrl` set but `imageDescription` null or blank | `{"success":false,"message":"السؤال الذي يحتوي على صورة يجب أن يحتوي على وصف للصورة حتى يتمكن النظام من فهم السؤال","data":null,"code":"Validation"}` ("a question with an image must have an image description so the system can understand the question") |
| 400 | `imageDescription` longer than 1000 characters after trimming | `{"success":false,"message":"وصف الصورة لا يتجاوز 1000 حرف","data":null,"code":"Validation"}` ("the image description must not exceed 1000 characters") |
| 400 | `displayOrder` already used in this quiz (pre-check) | `{"success":false,"message":"الترتيب 3 مستخدم بالفعل في الاختبار رقم 15","data":null,"code":"Validation"}` ("order 3 is already used in quiz 15") |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The quiz does not exist | `{"success":false,"message":"الاختبار رقم 15 غير موجود","data":null,"code":"NotFound"}` |
| 404 | `topicId` is given and the topic does not exist | `{"success":false,"message":"الموضوع رقم 3 غير موجود","data":null,"code":"NotFound"}` ("topic 3 does not exist") |
| 409 | Another admin took the same `displayOrder` between the pre-check and the save (`UQ_Questions_QuizId_DisplayOrder`) | `{"success":false,"message":"الترتيب 3 مستخدم بالفعل في الاختبار رقم 15","data":null,"code":"Conflict"}` |
| 500 | Unexpected server fault, e.g. `imageUrl` longer than 500 characters | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - **Display order: 400 vs 409.** Both carry the same message. 400 means the order was already taken when the request arrived. 409 means a concurrent request won the race. Handle both the same way: show the message, refetch `GET /api/questions?quizId=…`, and suggest `max(displayOrder) + 1`. Compute that over **all** questions, inactive ones included.
  - Not idempotent. A double submit either creates two questions (different orders) or gets 400/409 (same order). Disable the button while the request is in flight.
  - **Recommended flow:**
    1. Upload the image, if any.
    2. `POST /api/questions`.
    3. For MultipleChoice/TrueFalse, add options with `POST /api/question-options`.
    4. Publish with `PATCH /api/questions/{id}/active?isActive=true`.
  - For `Essay`, skip step 3. `points` is the essay's maximum grade.
  - Make `imageDescription` a required field in the form as soon as an image is attached, with a 1000-character counter. Explain that it is what the AI "sees".
  - Fill the topic picker from [`GET /api/assessment/topics?isActive=true`](#list-assessment-topics), and offer a "no topic" choice that sends `topicId: null`. A question with no topic is asked, graded and earns XP, but counts toward no topic on the [progress map](#my-topic-statistics).
  - Mocks: `docs/mocks/mock_admin_question_create_request.json`, `mock_admin_question_image_description_required.json`, `mock_admin_conflict.json` (the 409 race), `mock_admin_question_without_topic.json` (a question with `topicId: null`), `mock_topic_not_found.json`.

---

### Update question

`PUT /api/questions/{questionId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `questionId` | int | yes | Route constraint `:int`. |

- **Request body** (`UpdateQuestionDto`). This is a **full replacement**: every omitted field is overwritten with its default.

| Field | Type | Required | Rules |
|---|---|---|---|
| `topicId` | int \| null | no | **Null or omitted clears the topic** (full replacement, like every other field). A non-null value that differs from the current topic must exist (404); an unchanged value is not re-checked. |
| `questionText` | string | yes | Non-blank; trimmed. |
| `questionType` | string \| null | no | `MultipleChoice` \| `TrueFalse` \| `Essay`. **Null/blank keeps the current type.** Changing type is allowed; the new type is validated against the existing options only when `isActive` is `true`. |
| `imageUrl` | string \| null | no | **Null/blank removes the image, and its description is cleared too.** Send the current value to keep it. |
| `imageDescription` | string \| null | required when `imageUrl` is set | Same rules as create. |
| `difficulty` | string | yes | `Easy` \| `Medium` \| `Hard` \| `Advanced`. |
| `displayOrder` | short | yes | If changed, it must be free among the quiz's other questions. **Omitted binds `0`.** |
| `points` | byte | no | `0`/omitted → **resets to 1**. |
| `isActive` | bool | effectively yes | `true` runs the full activation check (see below) on every save, even if the question was already active. `false` or **omitted deactivates it** without any check. |

`quizId` is not part of the DTO: a question can never move to another quiz. When `isActive` is `true`, `EnsureAnswerableAsync` checks the **type being saved** against the options currently stored: counts, exactly one correct, no options for Essay, and every option image described.

```json
{
  "topicId": 3,
  "questionText": "أي مكوّن يظهر في الصورة؟",
  "questionType": "MultipleChoice",
  "imageUrl": "/uploads/lessons/8f1c2b3a-6b4d-4e2a-9c1f-3d7e5a2b1c0d.png",
  "imageDescription": "صورة لمقاومة كهربية أسطوانية عليها أربعة أشرطة ملونة: أحمر، أحمر، بني، ذهبي.",
  "difficulty": "Medium",
  "displayOrder": 3,
  "points": 3,
  "isActive": true
}
```

- **Success:** `200 OK`. Bare `AdminQuestionResponseDto` with its options, re-read from the database. It has the same shape as "Get question by id" and reflects the saved values (for example `"points": 3`, `"isActive": true`).
- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Missing/blank `questionText` or `difficulty`; values out of range; malformed JSON | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Unknown `difficulty` / `questionType` | `{"success":false,"message":"مستوى الصعوبة 'hard' غير صالح","data":null,"code":"Validation"}` / `{"success":false,"message":"نوع السؤال 'Mcq' غير صالح","data":null,"code":"Validation"}` |
| 400 | Image without description, or description > 1000 characters | `{"success":false,"message":"السؤال الذي يحتوي على صورة يجب أن يحتوي على وصف للصورة حتى يتمكن النظام من فهم السؤال","data":null,"code":"Validation"}` / `{"success":false,"message":"وصف الصورة لا يتجاوز 1000 حرف","data":null,"code":"Validation"}` |
| 400 | Changed `displayOrder` already used in this quiz | `{"success":false,"message":"الترتيب 2 مستخدم بالفعل في الاختبار رقم 15","data":null,"code":"Validation"}` |
| 400 | `isActive: true` and type `Essay` but options exist | `{"success":false,"message":"السؤال المقالي رقم 104 لا يجب أن يحتوي على اختيارات","data":null,"code":"Validation"}` ("essay question 104 must not have options") |
| 400 | `isActive: true`, `TrueFalse`, option count ≠ 2 | `{"success":false,"message":"سؤال الصح والخطأ رقم 102 يجب أن يحتوي على اختيارين بالضبط","data":null,"code":"Validation"}` ("true/false question 102 must have exactly two options") |
| 400 | `isActive: true`, `MultipleChoice`, fewer than 2 options | `{"success":false,"message":"السؤال رقم 101 يجب أن يحتوي على اختيارين على الأقل قبل تفعيله","data":null,"code":"Validation"}` ("question 101 must have at least two options before activation") |
| 400 | `isActive: true`, MultipleChoice/TrueFalse, correct options ≠ 1 | `{"success":false,"message":"السؤال رقم 101 يجب أن يحتوي على إجابة صحيحة واحدة بالضبط قبل تفعيله","data":null,"code":"Validation"}` ("question 101 must have exactly one correct answer before activation") |
| 400 | `isActive: true` and some option images have no description (legacy rows) | `{"success":false,"message":"لا يمكن تفعيل السؤال رقم 103: صور الاختيارات رقم 1006، 1007 بدون وصف، أضف وصفًا لكل صورة أولًا","data":null,"code":"Validation"}` ("cannot activate question 103: option images 1006, 1007 have no description; add one to each image first") |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The question does not exist | `{"success":false,"message":"السؤال رقم 103 غير موجود","data":null,"code":"NotFound"}` |
| 404 | A changed, non-null `topicId` does not exist | `{"success":false,"message":"الموضوع رقم 9 غير موجود","data":null,"code":"NotFound"}` |
| 409 | Lost the `displayOrder` race at the database | `{"success":false,"message":"الترتيب 2 مستخدم بالفعل في الاختبار رقم 15","data":null,"code":"Conflict"}` |
| 500 | Unexpected server fault (e.g. `imageUrl` > 500 characters) | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - **Always send the whole object**, pre-filled from `GET /api/questions/{id}`. Omitting any of these silently changes the question:
    - `isActive` → deactivates.
    - `points` → becomes 1.
    - `displayOrder` → 0.
    - `imageUrl` → the image is removed.
    - `topicId` → the topic is removed.
  - To swap two questions' orders, use three PUTs through a temporary free value (A → free, B → A's old value, A → B's old value). The unique constraint forbids a direct swap, and there is no swap endpoint for questions.
  - **Editing an active question is safe for children mid-quiz.** An attempt that has already started keeps its frozen `QuizAttemptQuestions` row (type, correct option, points, topic or no topic, difficulty). Changes to `points`, `questionType`, `topicId` or the answer key apply to attempts started afterwards.
  - The type can only be changed to one the existing options satisfy, or to anything while saving with `isActive: false`. To turn an option-based question into an Essay, all its options must be deleted first, and that is impossible once an attempt has referenced them (see "Delete option").
  - Replacing or removing an image does not delete the old file from the media folder (`uploads/lessons` under `Media:RootPath`).
  - Mocks: `docs/mocks/mock_truefalse_wrong_option_count.json`, `mock_admin_question_image_description_required.json`, `mock_admin_question_activation_undescribed_images.json`.

---

### Activate / deactivate question

`PATCH /api/questions/{questionId}/active?isActive={true|false}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `questionId` | int | yes | Route constraint `:int`. |
| `isActive` | bool | effectively yes | `[FromQuery] bool`. **If omitted it binds `false`, so the call deactivates.** A non-boolean value → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `204 No Content`, empty body. If the question is already in the requested state, nothing happens and no check runs (still 204). Deactivation never runs checks.
- **Errors** (activation checks run only when switching from inactive to active, against the **stored** image, type and options):

| Status | When | Example body |
|---|---|---|
| 400 | `isActive` is not a boolean | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | The stored question image has no description (legacy row, e.g. one deactivated by migration 001) | `{"success":false,"message":"لا يمكن تفعيل السؤال رقم 103: صورة السؤال بدون وصف، أضف وصفًا للصورة أولًا","data":null,"code":"Validation"}` ("cannot activate question 103: the question image has no description; add one first") |
| 400 | `Essay` with options | `{"success":false,"message":"السؤال المقالي رقم 104 لا يجب أن يحتوي على اختيارات","data":null,"code":"Validation"}` |
| 400 | `TrueFalse` without exactly 2 options | `{"success":false,"message":"سؤال الصح والخطأ رقم 102 يجب أن يحتوي على اختيارين بالضبط","data":null,"code":"Validation"}` |
| 400 | `MultipleChoice` with fewer than 2 options | `{"success":false,"message":"السؤال رقم 101 يجب أن يحتوي على اختيارين على الأقل قبل تفعيله","data":null,"code":"Validation"}` |
| 400 | MultipleChoice/TrueFalse without exactly one correct option | `{"success":false,"message":"السؤال رقم 101 يجب أن يحتوي على إجابة صحيحة واحدة بالضبط قبل تفعيله","data":null,"code":"Validation"}` |
| 400 | Option images without description (lists the option ids in display order) | `{"success":false,"message":"لا يمكن تفعيل السؤال رقم 103: صور الاختيارات رقم 1006، 1007 بدون وصف، أضف وصفًا لكل صورة أولًا","data":null,"code":"Validation"}` |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The question does not exist | `{"success":false,"message":"السؤال رقم 103 غير موجود","data":null,"code":"NotFound"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Idempotent and safe to retry.
  - After 204, flip the badge locally or refetch the question.
  - Show the activation rules as a checklist next to the "Publish" button: option count, one correct answer, every image described. Most 400s can then be prevented before the call.
  - To fix a legacy question whose image lacks a description, `PUT` it with the description. A PUT with `isActive: true` validates and activates in one step. Mock: `docs/mocks/mock_admin_question_activation_undescribed_images.json`.
  - **Effects on children:**
    - An active question is served in new attempts of its quiz.
    - Deactivating removes it from new attempts and from retries (`StartRetryAttemptAsync` filters `IsActive`).
    - Attempts already started keep it.
    - An active, non-Essay question with a correct option in the newest active `LevelAssessment` quiz of a level can be sampled by placement.

---

### List options of a question

`GET /api/question-options?questionId={questionId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized; returns the base `optionText`.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `questionId` | int | effectively yes | `[FromQuery] int`. Omitted binds `0` → 404 `"السؤال رقم 0 غير موجود"`. Non-numeric → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `200 OK`. Bare JSON array of `AdminQuestionOptionResponseDto`, ordered by `displayOrder`; `[]` for an Essay or a question with no options yet.

```json
[
  {
    "id": 1006,
    "optionText": "مقاومة",
    "imageUrl": "/uploads/lessons/2c4e6a8b-1d3f-5a7c-9e1b-4f6a8c0e2d4f.png",
    "imageDescription": "رمز المقاومة: خط متعرّج بين طرفين.",
    "isCorrect": true,
    "displayOrder": 1
  },
  {
    "id": 1007,
    "optionText": null,
    "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png",
    "imageDescription": "رمز المكثّف: خطان متوازيان قصيران بينهما فراغ.",
    "isCorrect": false,
    "displayOrder": 2
  }
]
```

| Field | Notes |
|---|---|
| `optionText` | `null` for an image-only option. |
| `imageDescription` | Admin-only; non-null whenever `imageUrl` is non-null (except unfixed legacy rows). |
| `isCorrect` | At most one `true` per question (`UQ_QuestionOptions_OneCorrectPerQuestion`). |
| (absent) | The option DTO has no `questionId` and no `createdAt`. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | `questionId` is not an integer | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The question does not exist, or `questionId` is omitted | `{"success":false,"message":"السؤال رقم 103 غير موجود","data":null,"code":"NotFound"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:** The same options already come nested in `GET /api/questions` and `GET /api/questions/{id}`, so this call is only needed to refresh one question's options. There is no "get single option" endpoint.

---

### Create option

`POST /api/question-options`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body** (`CreateQuestionOptionDto`):

| Field | Type | Required | Rules |
|---|---|---|---|
| `questionId` | int | yes | The question must exist (404). It must **not** be an `Essay`. For a `TrueFalse` question, it must currently have fewer than 2 options. |
| `optionText` | string \| null | one of text/image | Trimmed; blank → `null`. No length limit. |
| `imageUrl` | string \| null | one of text/image | From `POST /api/content/media/images`. Trimmed; blank → no image. Not validated beyond that (a value over 500 characters → 500). |
| `imageDescription` | string \| null | **required when `imageUrl` is set, even if `optionText` is also set** | Non-blank, trimmed, ≤ 1000 characters. Silently dropped when there is no image. |
| `isCorrect` | bool | no | Default `false`. `true` is refused if another option of the question is already correct. |
| `displayOrder` | short | yes | Must be unused among this question's options. Omitted binds `0`. |

The question may be active or inactive. Adding a non-correct option to an active MultipleChoice question is allowed.

Validation order in `QuestionOptionService.CreateOptionAsync`:
1. Question exists.
2. Text/image/description.
3. Question accepts options (not Essay; TrueFalse has < 2).
4. `displayOrder` free.
5. No other correct option (only if `isCorrect`).
6. Save.

```json
{
  "questionId": 103,
  "optionText": null,
  "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png",
  "imageDescription": "رمز المكثّف: خطان متوازيان قصيران بينهما فراغ.",
  "isCorrect": false,
  "displayOrder": 2
}
```

- **Success:** `201 Created`. The `Location` header points to the **list** endpoint `/api/question-options?questionId={questionId}`, not to the new option: there is no single-option GET. Body is a bare `AdminQuestionOptionResponseDto`:

```json
{
  "id": 1007,
  "optionText": null,
  "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png",
  "imageDescription": "رمز المكثّف: خطان متوازيان قصيران بينهما فراغ.",
  "isCorrect": false,
  "displayOrder": 2
}
```

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Malformed JSON / value out of range | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Neither text nor image | `{"success":false,"message":"الاختيار يجب أن يحتوي على نص أو صورة على الأقل","data":null,"code":"Validation"}` ("an option must have text or an image, at least one") |
| 400 | Image without description | `{"success":false,"message":"الاختيار الذي يحتوي على صورة يجب أن يحتوي على وصف للصورة حتى يتمكن النظام من تحليل إجابة الطالب","data":null,"code":"Validation"}` ("an option with an image must have an image description so the system can analyse the student's answer") |
| 400 | Description > 1000 characters | `{"success":false,"message":"وصف الصورة لا يتجاوز 1000 حرف","data":null,"code":"Validation"}` |
| 400 | The question is an Essay | `{"success":false,"message":"السؤال رقم 104 سؤال مقالي ولا يقبل اختيارات","data":null,"code":"Validation"}` ("question 104 is an essay question and does not accept options") |
| 400 | TrueFalse question already has 2 options | `{"success":false,"message":"سؤال الصح والخطأ رقم 102 له اختياران بالفعل","data":null,"code":"Validation"}` ("true/false question 102 already has two options") |
| 400 | `displayOrder` already used on this question (pre-check) | `{"success":false,"message":"الترتيب 2 مستخدم بالفعل في السؤال رقم 103","data":null,"code":"Validation"}` ("order 2 is already used in question 103") |
| 400 | `isCorrect: true` but another option is already correct (pre-check) | `{"success":false,"message":"السؤال رقم 103 له إجابة صحيحة بالفعل","data":null,"code":"Validation"}` ("question 103 already has a correct answer") |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The question does not exist | `{"success":false,"message":"السؤال رقم 103 غير موجود","data":null,"code":"NotFound"}` |
| 409 | Lost a race: same `displayOrder` (`UQ_QuestionOptions_QuestionId_DisplayOrder`) | `{"success":false,"message":"الترتيب 2 مستخدم بالفعل في السؤال رقم 103","data":null,"code":"Conflict"}` |
| 409 | Lost a race: a second correct option (`UQ_QuestionOptions_OneCorrectPerQuestion`) | `{"success":false,"message":"السؤال رقم 103 له إجابة صحيحة بالفعل","data":null,"code":"Conflict"}` |
| 500 | Unexpected server fault (e.g. `imageUrl` > 500 characters) | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Not idempotent. Disable the button while the request is in flight. On 400 or 409 about the order, refetch the options and suggest `max(displayOrder) + 1`. The 400 and 409 variants carry identical messages; treat them the same.
  - Adding the option does not activate the question. After the last option, call `PATCH /api/questions/{id}/active?isActive=true`.
  - For a TrueFalse question, stop offering "add option" once it has 2.
  - For an image option, require the description even when there is a text label ("A", "B"). The AI uses the description to understand what the child picked.
  - Mocks: `docs/mocks/mock_admin_option_create_request.json`, `mock_admin_option_image_description_required.json`, `mock_option_neither_text_nor_image.json`, `mock_option_on_essay_question.json`.

---

### Update option

`PUT /api/question-options/{optionId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `optionId` | int | yes | Route constraint `:int`. |

- **Request body** (`UpdateQuestionOptionDto`). This is a **full replacement**; the option always stays on its question.

| Field | Type | Required | Rules |
|---|---|---|---|
| `optionText` | string \| null | one of text/image | As on create. Null/blank removes the text. |
| `imageUrl` | string \| null | one of text/image | As on create. **Null/blank removes the image and clears its description.** |
| `imageDescription` | string \| null | required when `imageUrl` is set | Non-blank, trimmed, ≤ 1000 characters. |
| `isCorrect` | bool | effectively yes | **Omitted binds `false`.** Rules:<br>- Turning it `true` is refused if another option is correct.<br>- Turning the only correct option `false` is refused while the question is **active**. |
| `displayOrder` | short | yes | If changed, it must be free on this question. **Omitted binds `0`.** |

Validation order in `QuestionOptionService.UpdateOptionAsync`:
1. Option exists.
2. Text/image/description.
3. `displayOrder` free (only if changed).
4. No other correct option (only when changing to correct).
5. Not removing the only correct answer of an active question.
6. Save.

```json
{
  "optionText": "مكثّف",
  "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png",
  "imageDescription": "رمز المكثّف: خطان متوازيان قصيران بينهما فراغ.",
  "isCorrect": false,
  "displayOrder": 2
}
```

- **Success:** `200 OK`. Bare `AdminQuestionOptionResponseDto`:

```json
{
  "id": 1007,
  "optionText": "مكثّف",
  "imageUrl": "/uploads/lessons/9b1d3f5a-7c9e-4b2d-8f6a-1c3e5a7b9d0f.png",
  "imageDescription": "رمز المكثّف: خطان متوازيان قصيران بينهما فراغ.",
  "isCorrect": false,
  "displayOrder": 2
}
```

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Malformed JSON / value out of range | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Neither text nor image | `{"success":false,"message":"الاختيار يجب أن يحتوي على نص أو صورة على الأقل","data":null,"code":"Validation"}` |
| 400 | Image without description | `{"success":false,"message":"الاختيار الذي يحتوي على صورة يجب أن يحتوي على وصف للصورة حتى يتمكن النظام من تحليل إجابة الطالب","data":null,"code":"Validation"}` |
| 400 | Description > 1000 characters | `{"success":false,"message":"وصف الصورة لا يتجاوز 1000 حرف","data":null,"code":"Validation"}` |
| 400 | Changed `displayOrder` already used | `{"success":false,"message":"الترتيب 1 مستخدم بالفعل في السؤال رقم 103","data":null,"code":"Validation"}` |
| 400 | Setting `isCorrect: true` while another option is correct | `{"success":false,"message":"السؤال رقم 103 له إجابة صحيحة بالفعل","data":null,"code":"Validation"}` |
| 400 | Setting `isCorrect: false` (or omitting it) on the only correct option of an active question | `{"success":false,"message":"لا يمكن إلغاء الإجابة الصحيحة الوحيدة من السؤال رقم 103 وهو مفعّل","data":null,"code":"Validation"}` ("cannot unset the only correct answer of question 103 while it is active") |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The option does not exist | `{"success":false,"message":"الاختيار رقم 1007 غير موجود","data":null,"code":"NotFound"}` ("option 1007 does not exist") |
| 409 | Lost a race on `displayOrder` or on the one-correct index | `{"success":false,"message":"الترتيب 1 مستخدم بالفعل في السؤال رقم 103","data":null,"code":"Conflict"}` / `{"success":false,"message":"السؤال رقم 103 له إجابة صحيحة بالفعل","data":null,"code":"Conflict"}` |
| 500 | Unexpected server fault (e.g. `imageUrl` > 500 characters) | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - **Always send the whole option**, pre-filled from the loaded data. Omitting `isCorrect` unmarks it (or fails on an active question); omitting `imageUrl` removes the picture; omitting `displayOrder` moves it to `0`.
  - **Changing which option is correct:**
    1. Deactivate the question: `PATCH /api/questions/{id}/active?isActive=false`.
    2. Set the old correct option to `isCorrect: false`.
    3. Set the new one to `isCorrect: true`.
    4. Reactivate the question.

    Order matters, because at most one option may be correct at any moment. While the question is active, both single-step paths are refused (unset → "only correct answer", set → "already has a correct answer"). Offer this as one "change correct answer" action and warn that the question is hidden from new attempts while it runs.
  - Attempts already started keep their frozen correct option id (`QuizAttemptQuestions.CorrectOptionId`). Option text and images are **not** frozen per attempt, so past wrong answers that point at this option show the edited content wherever they are rendered from live options.
  - Swapping orders needs a temporary free value, as for questions.
  - Mocks: `docs/mocks/mock_admin_option_image_description_required.json`, `mock_option_neither_text_nor_image.json`.

---

### Delete option

`DELETE /api/question-options/{optionId}`: called by the Admin dashboard.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`; class level), scoped — see [who may author which quiz](#who-may-author-which-quiz).
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `optionId` | int | yes | Route constraint `:int`. |

- **Request body:** none.
- **Success:** `204 No Content`, empty body. The option and its translations (`ON DELETE CASCADE`) are removed permanently. The image file is not deleted from disk.
- **Errors** (checked in this order by `QuestionOptionService.DeleteOptionAsync`):

| Status | When | Example body |
|---|---|---|
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`ليس لديك صلاحية`, see [Roles](#roles-401-403-and-404)); or ✨ a University admin on a `Standalone` / `Placement` quiz | `{"success":false,"message":"اختبار تحديد المستوى والاختبارات العامة (Standalone) من صلاحيات أدمن المنصة بس","data":null,"code":"Forbidden"}` |
| 404 | The option does not exist (including a second DELETE of the same id) | `{"success":false,"message":"الاختيار رقم 1007 غير موجود","data":null,"code":"NotFound"}` |
| 400 | A child once picked this option as a **wrong** answer (`QuizAttemptMistakes.SelectedOptionId`) | `{"success":false,"message":"لا يمكن حذف الاختيار رقم 1007 لأنه مستخدم في محاولات سابقة","data":null,"code":"Validation"}` ("cannot delete option 1007 because it is used in previous attempts") |
| 400 | This option was the answer key frozen into any attempt (`QuizAttemptQuestions.CorrectOptionId`). Any attempt that included the question while this option was correct counts, whatever the child answered. | `{"success":false,"message":"لا يمكن حذف الاختيار رقم 1006 لأنه الإجابة الصحيحة المسجّلة في محاولات سابقة","data":null,"code":"Validation"}` ("cannot delete option 1006 because it is the correct answer recorded in previous attempts") |
| 400 | The question is active and has 2 or fewer options. This applies to MultipleChoice too. | `{"success":false,"message":"لا يمكن حذف الاختيار رقم 1004: السؤال رقم 102 مفعّل ويحتاج إلى اختيارين على الأقل","data":null,"code":"Validation"}` ("cannot delete option 1004: question 102 is active and needs at least two options") |
| 400 | The question is active and this is its only correct option | `{"success":false,"message":"لا يمكن حذف الإجابة الصحيحة الوحيدة من السؤال رقم 103 وهو مفعّل","data":null,"code":"Validation"}` ("cannot delete the only correct answer of question 103 while it is active") |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - **Why deletes are refused:** attempt history. Wrong answers point at the option the child chose, and every attempt freezes the correct option id. Deleting either would break past results, so those options can never be deleted. Editing them (`PUT`) is still allowed. Where the goal is to "remove" a wrong option from a question with history, change its text instead, or deactivate the question and author a new one.
  - While the question is active it must stay answerable, so deactivate it first to drop below 3 options or to remove the correct one.
  - A retry after a 204 returns 404. Treat 404 after a delete as "already gone" and remove the row from the UI.
  - Ask for confirmation: the delete cannot be undone.

---

### List assessment categories

`GET /api/assessment/categories?isActive={true|false}`: called by the Admin dashboard (the category list, and the category picker of the topic form).

- **Auth:** roles: ✨ **any admin** (`Admin` or `UniversityAdmin`; changed on 2026-10-07 — class-level `[Authorize(Roles = AppRoles.AnyAdmin)]` on `AssessmentTopicController`). Global, not scoped: a University admin reads every topic, like the Platform admin.
- **Headers / language:** `Authorization: Bearer <token>`. Not localized: `name` is the base column (`Categories.Name`), and `translations` lists every stored translation.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `isActive` | bool | no | `true` or `false` filters on the flag; omitted returns every category. A non-boolean value → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `200 OK`. Bare JSON array of `AdminCategoryResponseDto`, ordered by `sortOrder`, then `id` (`CategoryService.GetAllAsync`). `[]` when nothing matches. No paging.

```json
[
  {
    "id": 1,
    "name": "أساسيات الكهرباء",
    "sortOrder": 1,
    "isActive": true,
    "topicsCount": 3,
    "translations": [
      { "languageCode": "ar", "name": "أساسيات الكهرباء" },
      { "languageCode": "en", "name": "Electricity basics" }
    ]
  },
  {
    "id": 2,
    "name": "المكونات الإلكترونية",
    "sortOrder": 2,
    "isActive": true,
    "topicsCount": 3,
    "translations": [
      { "languageCode": "ar", "name": "المكونات الإلكترونية" },
      { "languageCode": "en", "name": "Electronic components" }
    ]
  }
]
```

| Field | Notes |
|---|---|
| `id` | `byte` (1–255), assigned by the server on create. |
| `name` | Base name, at most 100 characters, unique among categories. The child sees it when a language has no translation. |
| `sortOrder` | `short`. Position on the child's progress map, ascending. Not required to be unique or contiguous. |
| `isActive` | `false` takes the category's topics off the progress map of children who never practised them. |
| `topicsCount` | Topics in this category, active or not. |
| `translations` | At most one per language (`ar`, `en`), ordered by `languageCode`. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | `isActive` is not a boolean | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`Admin` / `UniversityAdmin`) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - A category is not a Content level (`/api/content/levels`): a level is where something is taught, a category is what questions are about. It groups topics on the child's progress map.
  - There is no delete endpoint. Deactivate instead; `FK_Topics_Categories` would refuse deleting a category that has topics anyway.
  - Mock: `docs/mocks/mock_admin_categories.json`.

---

### Get assessment category

`GET /api/assessment/categories/{categoryId}`: called by the Admin dashboard (category editor).

- **Auth:** roles: ✨ **any admin** (`Admin` or `UniversityAdmin`; changed on 2026-10-07 — class-level `[Authorize(Roles = AppRoles.AnyAdmin)]` on `AssessmentCategoryController`). Global, not scoped: a University admin reads every category, like the Platform admin.
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `categoryId` | byte (path) | yes | Route constraint `{categoryId:int:range(1,255)}`. A value outside 1–255, or not a number, matches no route: 404 with an empty body. |

- **Request body:** none.
- **Success:** `200 OK`. Bare `AdminCategoryResponseDto`, the same shape as one element of the list above.
- **Errors:**

| Status | When | Example body |
|---|---|---|
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`Admin` / `UniversityAdmin`) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 404 | No category with this id | `{"success":false,"message":"التصنيف رقم 9 غير موجود","data":null,"code":"NotFound"}` ("category 9 does not exist") |
| 404 | `categoryId` outside 1–255 or not a number | Empty body (no route matched) |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Pre-fill the edit form from this response: `PUT` replaces every field.

---

### Create assessment category

`POST /api/assessment/categories`: called by the Admin dashboard.

- **Auth:** roles: `Admin` (Platform admin only): `[Authorize(Roles = AppRoles.Admin)]` on the action, on top of the class-level any-admin rule. A University admin gets **403** `ليس لديك صلاحية`.
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body** (`CreateCategoryDto`):

| Field | Type | Required | Rules |
|---|---|---|---|
| `name` | string | yes | Non-blank (implicit required); trimmed; at most 100 characters after trimming. Must not be the name of another category (409). The comparison runs in the database, so its case sensitivity follows the collation. |
| `sortOrder` | short | no | −32768…32767. Omitted binds `0`. |
| `translations` | array \| null | no | Omitted, `null` or `[]` → no translations. Each item: `languageCode` (`ar` \| `en`, case-insensitive, trimmed and stored lower-case; at most once per language) and `name` (non-blank, trimmed, at most 100 characters). |

There is no `id` and no `isActive`. The id is the highest existing category id + 1 (`Categories.Id` is a `TINYINT`, not an identity), and a new category is always created **active**.

Validation order in `CategoryService.CreateAsync`:
1. Name.
2. Translations, in list order.
3. Name not taken.
4. Id limit.
5. Save.

```json
{
  "name": "القياسات الكهربية",
  "sortOrder": 3,
  "translations": [
    { "languageCode": "ar", "name": "القياسات الكهربية" },
    { "languageCode": "en", "name": "Electrical measurements" }
  ]
}
```

- **Success:** `201 Created`. Header `Location: /api/assessment/categories/{id}`. The body is the bare `AdminCategoryResponseDto`, re-read from the database:

```json
{
  "id": 3,
  "name": "القياسات الكهربية",
  "sortOrder": 3,
  "isActive": true,
  "topicsCount": 0,
  "translations": [
    { "languageCode": "ar", "name": "القياسات الكهربية" },
    { "languageCode": "en", "name": "Electrical measurements" }
  ]
}
```

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Missing/blank `name`, missing/blank `translations[].languageCode` or `translations[].name`, a wrong JSON type, `sortOrder` outside the `short` range, malformed JSON | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | `name` blank when it reaches the service (model validation normally answers first) | `{"success":false,"message":"اسم التصنيف مطلوب","data":null,"code":"Validation"}` ("the category name is required") |
| 400 | `name` longer than 100 characters after trimming | `{"success":false,"message":"اسم التصنيف لا يتجاوز 100 حرف","data":null,"code":"Validation"}` ("the category name must not exceed 100 characters") |
| 400 | A `null` item in `translations` | `{"success":false,"message":"قائمة الترجمات تحتوي على عنصر فارغ","data":null,"code":"Validation"}` ("the translations list contains an empty item") |
| 400 | Unsupported `languageCode` | `{"success":false,"message":"لغة الترجمة 'fr' غير مدعومة، اللغات المتاحة: en, ar","data":null,"code":"Validation"}` ("translation language 'fr' is not supported; available languages: en, ar") |
| 400 | The same language twice | `{"success":false,"message":"الترجمة بلغة 'en' مكررة","data":null,"code":"Validation"}` ("the 'en' translation is duplicated") |
| 400 | A translation name blank (when it reaches the service) or longer than 100 characters | `{"success":false,"message":"اسم الترجمة بلغة 'en' مطلوب","data":null,"code":"Validation"}` ("the 'en' translation name is required") / `{"success":false,"message":"اسم الترجمة بلغة 'en' لا يتجاوز 100 حرف","data":null,"code":"Validation"}` ("the 'en' translation name must not exceed 100 characters") |
| 400 | The highest category id is already 255 | `{"success":false,"message":"تم الوصول إلى الحد الأقصى لعدد التصنيفات (255)","data":null,"code":"Validation"}` ("the maximum number of categories (255) has been reached") |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not the Platform admin (a University admin included) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 409 | Another category has this name (pre-check, or `UQ_Categories_Name` when two requests race) | `{"success":false,"message":"يوجد تصنيف آخر بالاسم 'القياسات الكهربية'","data":null,"code":"Conflict"}` ("another category is named 'القياسات الكهربية'") |
| 409 | Another create took the same id at the same moment (`PK_Categories`) | `{"success":false,"message":"تم إنشاء تصنيف آخر في نفس اللحظة، برجاء إعادة المحاولة","data":null,"code":"Conflict"}` ("another category was created at the same moment, please try again") |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Not idempotent. A double submit with the same name gets 409 on the second request. Disable the button while the request is in flight.
  - The id race 409 is safe to retry as is: nothing was saved.
  - A new active category with no topics adds nothing to the progress map. Its topics appear once they exist.
  - Mocks: `docs/mocks/mock_admin_category_create_request.json`, `mock_validation_error.json` (framework 400).

---

### Update assessment category

`PUT /api/assessment/categories/{categoryId}`: called by the Admin dashboard.

- **Auth:** roles: `Admin` (Platform admin only): `[Authorize(Roles = AppRoles.Admin)]` on the action, on top of the class-level any-admin rule. A University admin gets **403** `ليس لديك صلاحية`.
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `categoryId` | byte (path) | yes | Route constraint `{categoryId:int:range(1,255)}`. |

- **Request body** (`UpdateCategoryDto`). This is a **full replacement** of the category's fields:

| Field | Type | Required | Rules |
|---|---|---|---|
| `name` | string | yes | Same rules as create. Uniqueness is checked only when the name changed (exact, case-sensitive comparison with the stored name). |
| `sortOrder` | short | effectively yes | **Omitted binds `0`.** |
| `isActive` | bool | effectively yes | **Omitted binds `false` and deactivates the category.** No check either way. |
| `translations` | array \| null | no | **`null` or omitted keeps the stored translations.** A list replaces them: a language in the list is updated or added, and a stored language missing from it is **deleted** (`[]` deletes every translation). Same item rules as create. |

Validation order in `CategoryService.UpdateAsync`:
1. Category exists.
2. Name.
3. Translations.
4. Name not taken (only when it changed).
5. Save.

```json
{
  "name": "أساسيات الكهرباء",
  "sortOrder": 1,
  "isActive": true,
  "translations": [
    { "languageCode": "ar", "name": "أساسيات الكهرباء" },
    { "languageCode": "en", "name": "Basics of electricity" }
  ]
}
```

- **Success:** `200 OK`. Bare `AdminCategoryResponseDto`, re-read from the database (same shape as "Get assessment category").
- **Errors:** every 400 and 409 of "Create assessment category" except the id limit and the id race, plus:

| Status | When | Example body |
|---|---|---|
| 404 | No category with this id | `{"success":false,"message":"التصنيف رقم 9 غير موجود","data":null,"code":"NotFound"}` |
| 404 | `categoryId` outside 1–255 or not a number | Empty body (no route matched) |

- **Frontend notes:**
  - **Always send the whole object**, pre-filled from `GET /api/assessment/categories/{categoryId}`. Omitting `isActive` takes the category off the map, and omitting `sortOrder` moves it to position 0.
  - Send `translations: null` to leave translations alone. Send the full list to change them; a list without `en` deletes the English name.
  - Renaming a category renames it on every child's progress map at once (names are read live).

---

### Activate / deactivate assessment category

`PATCH /api/assessment/categories/{categoryId}/active?isActive={true|false}`: called by the Admin dashboard.

- **Auth:** roles: `Admin` (Platform admin only): `[Authorize(Roles = AppRoles.Admin)]` on the action, on top of the class-level any-admin rule. A University admin gets **403** `ليس لديك صلاحية`.
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `categoryId` | byte (path) | yes | Route constraint `{categoryId:int:range(1,255)}`. |
| `isActive` | bool | effectively yes | `[FromQuery] bool`. **If omitted it binds `false`, so the call deactivates.** A non-boolean value → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `204 No Content`, empty body. If the category is already in the requested state, nothing is written (still 204).
- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | `isActive` is not a boolean | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not the Platform admin (a University admin included) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 404 | No category with this id | `{"success":false,"message":"التصنيف رقم 9 غير موجود","data":null,"code":"NotFound"}` |
| 404 | `categoryId` outside 1–255 or not a number | Empty body (no route matched) |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Idempotent and safe to retry.
  - **Effects on children.** An inactive category takes all its topics off the progress map of children who never practised them, even topics that are still active. A topic a child practised stays on that child's map. Nothing else changes: topics keep their own `isActive`, questions keep their topic and are still asked, and statistics are untouched.

---

### List assessment topics

`GET /api/assessment/topics?categoryId=&learningLevel=&isActive=`: called by the Admin dashboard (topic list, and the topic picker of the question form).

- **Auth:** roles: ✨ **any admin** (`Admin` or `UniversityAdmin`; changed on 2026-10-07 — class-level `[Authorize(Roles = AppRoles.AnyAdmin)]` on `AssessmentTopicController`). Global, not scoped: a University admin reads every topic, like the Platform admin.
- **Headers / language:** `Authorization: Bearer <token>`. Not localized: `name`, `description` and `categoryName` are base columns, and `translations` lists every stored topic translation.
- **Path / query parameters** (`TopicFilterDto`, every one optional and combined with AND):

| Name | Type | Required | Rules |
|---|---|---|---|
| `categoryId` | byte | no | Only topics of this category. An id with no category returns `[]`, not 404. A non-number or a value outside 0–255 → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |
| `learningLevel` | string | no | `Beginner` \| `Intermediate` \| `Advanced`, **case-insensitive**. Blank is ignored. Any other value → 400 with the envelope. |
| `isActive` | bool | no | `true` or `false`. A non-boolean value → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `200 OK`. Bare JSON array of `AdminTopicResponseDto`, ordered by the category's `sortOrder`, then `categoryId`, then `id` (`TopicService.GetAsync`). No paging.

```json
[
  {
    "id": 1,
    "name": "مفهوم الكهرباء",
    "description": "ما هي الكهرباء وأين نستخدمها في حياتنا.",
    "categoryId": 1,
    "categoryName": "أساسيات الكهرباء",
    "learningLevel": "Beginner",
    "isActive": true,
    "questionsCount": 8,
    "createdAt": "2026-08-01T10:00:00",
    "updatedAt": null,
    "translations": [
      { "languageCode": "ar", "name": "مفهوم الكهرباء", "description": "ما هي الكهرباء وأين نستخدمها في حياتنا." },
      { "languageCode": "en", "name": "What is electricity", "description": "What electricity is and where we use it." }
    ]
  },
  {
    "id": 4,
    "name": "الثنائي الباعث للضوء",
    "description": "كيف يعمل الـ LED ولماذا له طرف طويل وطرف قصير.",
    "categoryId": 2,
    "categoryName": "المكونات الإلكترونية",
    "learningLevel": "Intermediate",
    "isActive": true,
    "questionsCount": 10,
    "createdAt": "2026-08-01T10:00:00",
    "updatedAt": null,
    "translations": [
      { "languageCode": "ar", "name": "الثنائي الباعث للضوء", "description": "كيف يعمل الـ LED ولماذا له طرف طويل وطرف قصير." },
      { "languageCode": "en", "name": "The LED", "description": "How an LED works and why it has a long leg and a short leg." }
    ]
  }
]
```

(Two of the six topics in `docs/mocks/mock_admin_topics.json`.)

| Field | Notes |
|---|---|
| `id` | 32-bit integer (identity). |
| `name` | Base name, at most 200 characters, unique across **all** topics (not only within the category). |
| `description` | Base description or `null`. No length limit. |
| `categoryId` / `categoryName` | The topic's category. `categoryName` is the category's base name, not a translation. |
| `learningLevel` | `Beginner`, `Intermediate` or `Advanced`, always in this casing. It orders topics within a category on the progress map. |
| `isActive` | `false` takes the topic off the progress map of children who never practised it. Its questions keep the topic and are still asked. |
| `questionsCount` | Questions whose current `topicId` is this topic, active or not. |
| `createdAt` / `updatedAt` | UTC, read from the database (no offset, at most 3 fractional digits). `updatedAt` is `null` until the first `PUT` or active-flag change. |
| `translations` | At most one per language (`ar`, `en`), ordered by `languageCode`. `description` can be `null`. |

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | `categoryId` or `isActive` cannot be converted | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | Unknown `learningLevel` | `{"success":false,"message":"مستوى التعلّم 'Expert' غير صالح (Beginner \| Intermediate \| Advanced)","data":null,"code":"Validation"}` ("learning level 'Expert' is invalid") |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`Admin` / `UniversityAdmin`) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - **Topic picker of the question form:** call `GET /api/assessment/topics?isActive=true`, group the options by `categoryName`, and add a "no topic" choice that sends `topicId: null`. `QuestionService` accepts an inactive topic too, but a new question is rarely meant for a retired topic.
  - There is no delete endpoint. Deactivate instead; `FK_Questions_Topics`, `FK_QuizAttemptQuestions_Topics` and `FK_UserTopicStats_Topics` would refuse deleting a topic in use anyway.
  - Mock: `docs/mocks/mock_admin_topics.json`.

---

### Get assessment topic

`GET /api/assessment/topics/{topicId}`: called by the Admin dashboard (topic editor).

- **Auth:** roles: ✨ **any admin** (`Admin` or `UniversityAdmin`; changed on 2026-10-07 — class-level `[Authorize(Roles = AppRoles.AnyAdmin)]` on `AssessmentTopicController`). Global, not scoped: a University admin reads every topic, like the Platform admin.
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `topicId` | int (path) | yes | Route constraint `:int`. |

- **Request body:** none.
- **Success:** `200 OK`. Bare `AdminTopicResponseDto`, the same shape as one element of the list above.
- **Errors:**

| Status | When | Example body |
|---|---|---|
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not an admin (`Admin` / `UniversityAdmin`) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 404 | No topic with this id | `{"success":false,"message":"الموضوع رقم 9 غير موجود","data":null,"code":"NotFound"}` ("topic 9 does not exist") |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Pre-fill the edit form from this response: `PUT` replaces every field.
  - Mock: `docs/mocks/mock_topic_not_found.json` (404).

---

### Create assessment topic

`POST /api/assessment/topics`: called by the Admin dashboard.

- **Auth:** roles: `Admin` (Platform admin only): `[Authorize(Roles = AppRoles.Admin)]` on the action, on top of the class-level any-admin rule. A University admin gets **403** `ليس لديك صلاحية`.
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:** none.
- **Request body** (`CreateTopicDto`):

| Field | Type | Required | Rules |
|---|---|---|---|
| `name` | string | yes | Non-blank (implicit required); trimmed; at most 200 characters after trimming. Must not be the name of another topic in **any** category (409). The comparison runs in the database, so its case sensitivity follows the collation. |
| `description` | string \| null | no | Trimmed; blank → `null`. No length limit. |
| `categoryId` | byte | yes | The category must exist (404; omitted binds `0` → `التصنيف رقم 0 غير موجود`). An inactive category is accepted. A value outside 0–255 → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |
| `learningLevel` | string | yes | `Beginner` \| `Intermediate` \| `Advanced`, **case-insensitive** (`beginner` is stored as `Beginner`). Missing or blank → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |
| `translations` | array \| null | no | Omitted, `null` or `[]` → none. Each item: `languageCode` (`ar` \| `en`, case-insensitive, stored lower-case; at most once per language), `name` (non-blank, trimmed, at most 200 characters) and `description` (optional; trimmed; blank → `null`). |

There is no `isActive`: a new topic is always created **active**, with `createdAt` = the server clock and `updatedAt` = `null`.

Validation order in `TopicService.CreateAsync`:
1. Name.
2. Learning level.
3. Translations, in list order.
4. Category exists.
5. Name not taken.
6. Save.

```json
{
  "name": "الجرس الكهربي",
  "description": "كيف يُصدر الجرس صوتًا عندما يمر فيه التيار.",
  "categoryId": 2,
  "learningLevel": "Intermediate",
  "translations": [
    { "languageCode": "ar", "name": "الجرس الكهربي", "description": "كيف يُصدر الجرس صوتًا عندما يمر فيه التيار." },
    { "languageCode": "en", "name": "The buzzer", "description": "How a buzzer makes a sound when current flows through it." }
  ]
}
```

- **Success:** `201 Created`. Header `Location: /api/assessment/topics/{id}`. The body is the bare `AdminTopicResponseDto`, **re-read from the database**, so `createdAt` has no `Z` and millisecond precision:

```json
{
  "id": 7,
  "name": "الجرس الكهربي",
  "description": "كيف يُصدر الجرس صوتًا عندما يمر فيه التيار.",
  "categoryId": 2,
  "categoryName": "المكونات الإلكترونية",
  "learningLevel": "Intermediate",
  "isActive": true,
  "questionsCount": 0,
  "createdAt": "2026-09-14T08:30:12.345",
  "updatedAt": null,
  "translations": [
    { "languageCode": "ar", "name": "الجرس الكهربي", "description": "كيف يُصدر الجرس صوتًا عندما يمر فيه التيار." },
    { "languageCode": "en", "name": "The buzzer", "description": "How a buzzer makes a sound when current flows through it." }
  ]
}
```

- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | Missing/blank `name` or `learningLevel`, missing/blank `translations[].languageCode` or `translations[].name`, `categoryId` outside 0–255, a wrong JSON type, malformed JSON | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 400 | `name` blank when it reaches the service (model validation normally answers first) | `{"success":false,"message":"اسم الموضوع مطلوب","data":null,"code":"Validation"}` ("the topic name is required") |
| 400 | `name` longer than 200 characters after trimming | `{"success":false,"message":"اسم الموضوع لا يتجاوز 200 حرف","data":null,"code":"Validation"}` ("the topic name must not exceed 200 characters") |
| 400 | `learningLevel` blank when it reaches the service | `{"success":false,"message":"مستوى التعلّم مطلوب (Beginner \| Intermediate \| Advanced)","data":null,"code":"Validation"}` ("the learning level is required") |
| 400 | Unknown `learningLevel` | `{"success":false,"message":"مستوى التعلّم 'Expert' غير صالح (Beginner \| Intermediate \| Advanced)","data":null,"code":"Validation"}` ("learning level 'Expert' is invalid") |
| 400 | A `null` item in `translations` | `{"success":false,"message":"قائمة الترجمات تحتوي على عنصر فارغ","data":null,"code":"Validation"}` |
| 400 | Unsupported `languageCode` | `{"success":false,"message":"لغة الترجمة 'fr' غير مدعومة، اللغات المتاحة: en, ar","data":null,"code":"Validation"}` |
| 400 | The same language twice | `{"success":false,"message":"الترجمة بلغة 'en' مكررة","data":null,"code":"Validation"}` |
| 400 | A translation name blank (when it reaches the service) or longer than 200 characters | `{"success":false,"message":"اسم الترجمة بلغة 'en' مطلوب","data":null,"code":"Validation"}` / `{"success":false,"message":"اسم الترجمة بلغة 'en' لا يتجاوز 200 حرف","data":null,"code":"Validation"}` |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not the Platform admin (a University admin included) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 404 | The category does not exist (or `categoryId` omitted) | `{"success":false,"message":"التصنيف رقم 9 غير موجود","data":null,"code":"NotFound"}` ("category 9 does not exist") |
| 409 | Another topic has this name (pre-check, or `UQ_Topics_Name` when two requests race) | `{"success":false,"message":"يوجد موضوع آخر بالاسم 'الثنائي الباعث للضوء'","data":null,"code":"Conflict"}` ("another topic is named 'الثنائي الباعث للضوء'") |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Not idempotent. A double submit gets 409 on the second request. Disable the button while the request is in flight.
  - **Effect on children.** A new topic in an active category appears at once on every child's progress map as `NotStarted`. It raises `totalTopics`, so a child who had mastered every topic no longer gets the "every topic mastered" headline.
  - Mocks: `docs/mocks/mock_admin_topic_create_request.json`, `mock_admin_topic_conflict.json` (409).

---

### Update assessment topic

`PUT /api/assessment/topics/{topicId}`: called by the Admin dashboard.

- **Auth:** roles: `Admin` (Platform admin only): `[Authorize(Roles = AppRoles.Admin)]` on the action, on top of the class-level any-admin rule. A University admin gets **403** `ليس لديك صلاحية`.
- **Headers / language:** `Authorization: Bearer <token>`, `Content-Type: application/json`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `topicId` | int (path) | yes | Route constraint `:int`. |

- **Request body** (`UpdateTopicDto`). This is a **full replacement** of the topic's fields:

| Field | Type | Required | Rules |
|---|---|---|---|
| `name` | string | yes | Same rules as create. Uniqueness is checked only when the name changed (exact, case-sensitive comparison with the stored name). |
| `description` | string \| null | no | **Omitted or blank clears the description.** |
| `categoryId` | byte | yes | When it differs from the current category, the new one must exist (404). **Omitted binds `0`**, which differs and does not exist → 404. |
| `learningLevel` | string | yes | Same rules as create. |
| `isActive` | bool | effectively yes | **Omitted binds `false` and deactivates the topic.** No check either way. |
| `translations` | array \| null | no | **`null` or omitted keeps the stored translations.** A list replaces them: a language in the list is updated (name and description) or added, and a stored language missing from it is **deleted**. Same item rules as create. |

`updatedAt` is set to the server clock on every PUT, even when nothing changed.

Validation order in `TopicService.UpdateAsync`:
1. Topic exists.
2. Name.
3. Learning level.
4. Translations.
5. Category exists (only when it changed).
6. Name not taken (only when it changed).
7. Save.

```json
{
  "name": "الثنائي الباعث للضوء",
  "description": "كيف يعمل الـ LED ولماذا له طرف طويل وطرف قصير.",
  "categoryId": 2,
  "learningLevel": "Intermediate",
  "isActive": true,
  "translations": [
    { "languageCode": "ar", "name": "الثنائي الباعث للضوء", "description": "كيف يعمل الـ LED ولماذا له طرف طويل وطرف قصير." },
    { "languageCode": "en", "name": "The LED (light-emitting diode)", "description": "How an LED works and why it has a long leg and a short leg." }
  ]
}
```

- **Success:** `200 OK`. Bare `AdminTopicResponseDto`, re-read from the database (same shape as "Get assessment topic"), with `updatedAt` set, for example `"updatedAt": "2026-09-14T09:12:05.482"`.
- **Errors:** every 400, 404 and 409 of "Create assessment topic", plus:

| Status | When | Example body |
|---|---|---|
| 404 | No topic with this id | `{"success":false,"message":"الموضوع رقم 9 غير موجود","data":null,"code":"NotFound"}` |

- **Frontend notes:**
  - **Always send the whole object**, pre-filled from `GET /api/assessment/topics/{topicId}`. Omitting a field silently changes the topic:
    - `isActive` → deactivates.
    - `description` → cleared.
    - `categoryId` → 404.
  - Send `translations: null` to leave translations alone.
  - **Effects on children.** Names are read live, so a rename shows on every progress map at once and in AI requests. Moving a topic to another category moves the children's progress in it too, because statistics are kept per topic. Attempts that already started keep the topic id in their snapshot.

---

### Activate / deactivate assessment topic

`PATCH /api/assessment/topics/{topicId}/active?isActive={true|false}`: called by the Admin dashboard.

- **Auth:** roles: `Admin` (Platform admin only): `[Authorize(Roles = AppRoles.Admin)]` on the action, on top of the class-level any-admin rule. A University admin gets **403** `ليس لديك صلاحية`.
- **Headers / language:** `Authorization: Bearer <token>`. Not localized.
- **Path / query parameters:**

| Name | Type | Required | Rules |
|---|---|---|---|
| `topicId` | int (path) | yes | Route constraint `:int`. |
| `isActive` | bool | effectively yes | `[FromQuery] bool`. **If omitted it binds `false`, so the call deactivates.** A non-boolean value → framework 400 (`بيانات الطلب غير صحيحة في الحقول: …`). |

- **Request body:** none.
- **Success:** `204 No Content`, empty body. A change of state also sets `updatedAt`. If the topic is already in the requested state, nothing is written (still 204).
- **Errors:**

| Status | When | Example body |
|---|---|---|
| 400 | `isActive` is not a boolean | `بيانات الطلب غير صحيحة في الحقول: …` (envelope) |
| 401 | Missing, invalid or expired token | `{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}` |
| 403 | Not the Platform admin (a University admin included) | `{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}` |
| 404 | No topic with this id | `{"success":false,"message":"الموضوع رقم 9 غير موجود","data":null,"code":"NotFound"}` |
| 500 | Unexpected server fault | `{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}` |

- **Frontend notes:**
  - Idempotent and safe to retry.
  - **Effects on children.** An inactive topic leaves the progress map of children who never practised it; children who practised it keep seeing their progress. Its questions keep the topic, are still asked, and still count in its statistics. Deactivating does not remove it from `GET /api/user-topic-stats/{topicId}`.

---

### Set the correct option (atomic)

✨ **New in this release.**

`PATCH /api/questions/{questionId}/correct-option` — any admin, [scoped](#who-may-author-which-quiz).

**Why it exists.** Changing which option is correct used to take **four requests**: deactivate the question, clear `isCorrect` on the old option, set it on the new one, activate again. Four, because a question may never have two correct options (`UQ_QuestionOptions_OneCorrectPerQuestion`) and an active question may never have none.

Four requests means four chances to lose the connection. If the admin's network dropped at step 3, the question was left **deactivated and broken** — invisible to children, with no correct answer — and nothing in the dashboard said so. That is the classic partial-failure shape, and it was entirely avoidable.

This does the whole change inside **one database transaction**: either the answer moves, or nothing changed and the question is still answerable. The question is never deactivated on the way.

- **Auth:** roles: any admin (`Admin`, `UniversityAdmin`), [scoped](#who-may-author-which-quiz).
- **Request body:**

```json
{ "correctOptionId": 1005 }
```

- **Success:** `200 OK`, the question's options in display order (the same shape `GET /api/question-options?questionId=` returns):

```json
[
  { "id": 1004, "optionText": "الأوم", "isCorrect": false, "displayOrder": 1 },
  { "id": 1005, "optionText": "الفولت", "isCorrect": true, "displayOrder": 2 }
]
```

- **Errors:**

| Status | When | Example message |
|---|---|---|
| 400 | The question is an Essay (it has no answer key) | `"السؤال رقم 104 سؤال مقالي وليس له إجابة صحيحة"` |
| 401 / 403 | Not signed in / not `Admin` | — |
| 404 | No such question | `"السؤال رقم 102 غير موجود"` |
| 404 | The option exists but belongs to another question | `"الاختيار رقم 1005 لا يخص السؤال رقم 102"` |
| 409 | Lost a race with another admin; nothing was saved | `"السؤال رقم 102 له إجابة صحيحة بالفعل"` |

- **Frontend notes:**
  - **Idempotent.** Sending the option that is already the only correct one returns `200` and changes nothing.
  - **Attempts in flight are unaffected.** Every attempt is graded against the answer key frozen in its own snapshot when it started, so a child mid-quiz is neither helped nor harmed by this edit.
  - Use this instead of `PUT /api/question-options/{optionId}` for the "which answer is correct" radio button. `PUT` is still the right call for editing an option's *text*, image or order.

---

### Reorder questions

✨ **New in this release.** `PUT /api/questions/order?quizId={quizId}` — any admin, [scoped](#who-may-author-which-quiz).

### Reorder question options

✨ **New in this release.** `PUT /api/questions/{questionId}/options/order` — any admin, [scoped](#who-may-author-which-quiz).

Both take the absolute order and are **idempotent**, for the same reason the Content reorder endpoints are ([Reorder levels](#reorder-levels)): a pairwise swap applied twice reverts itself, so a retried request silently undid the admin's change.

- **Request body:** `{ "orderedIds": [103, 101, 102] }` — every id of the set, each once, first to last. The server renumbers `1..n` in one transaction (through a staging pass, so the unique `(quizId, displayOrder)` index is never violated part-way).
- **Success:** `200 OK`, the reordered questions (with their options) or the reordered options.
- **Errors:** `400` for a missing id (`"يجب إرسال ترتيب الأسئلة كاملة؛ العناصر الناقصة: 104"`), a duplicate, or an id from another quiz/question; `401`/`403`; `404` for an unknown quiz or question.

---

## Gamification

✨ **The whole module is new in this release.** Controller: `GamificationController` (`ElectroWorld/Controllers/Gamification`), backed by `GamificationBL`. Responses are bare DTOs, like Assessment.

**The loop.** A child studies, earns **Sparks**, builds a **streak**, and spends the Sparks protecting the streak (or on cosmetics). The streak is the engine: nobody wants to lose a 15-day run they worked for, and that loss aversion is what gets the app opened on a day the child would otherwise skip.

**Nothing in this section grants anything.** Sparks and streak days are earned by finishing lessons and quizzes, automatically, and arrive in the `rewards` field of those responses. These endpoints are where the child **sees** what they have and **spends** it.

### How Sparks are earned

| Activity | Sparks | Setting |
|---|---|---|
| Finish a lesson (`POST /api/content/lessons/{id}/progress`) | 5 | `Gamification:LessonCompletedSparks` |
| Submit any quiz attempt | 5 | `Gamification:QuizCompletedSparks` |
| …with **no wrong answers at all** (bonus, on top) | +10 | `Gamification:PerfectScoreBonusSparks` |
| Finish the placement test | 20 | `Gamification:PlacementCompletedSparks` |
| Pass a level-skip challenge | 25 | `Gamification:LevelSkipPassedSparks` |
| Keep a streak for 7 consecutive days (reward box) | 50 | `Gamification:StreakMilestoneDays` / `…Sparks` |
| ✨ Finish a game (`POST /api/games/sessions/{id}/finish`), played at least 20 s, at most 10 paid games a day | 3 | `Gamification:GameCompletedSparks`, `MinGameSecondsForReward`, `MaxRewardedGamesPerDay` |

**Every award is idempotent.** A replayed submit or a retried "mark lesson complete" pays **once** — the database enforces it on `(user, reason, reference)`, so it holds even against two simultaneous requests. A replayed activity also does not advance the streak: submitting the same attempt twice is not two days of learning.

### How the streak works

- It counts **days**, not sessions. Several activities on one day advance it once.
- Come back the next day → the streak grows.
- **Miss a day with a freeze in hand** → the freeze is spent automatically and the streak survives. Two missed days cost two freezes.
- **Miss more days than you have freezes** → the streak restarts at 1, and the freezes are **not** taken. Spending them on a rescue that did not happen would be the one thing more discouraging than losing the streak.
- A freeze is never "used" by the child: it is spent by the system on their return.

---

### My Sparks, streak and inventory

`GET /api/gamification/me`

- **Auth:** Bearer token (any role).
- **Headers / language:** `Authorization`. Localized: `?language=` → `Accept-Language` → `ar`.
- **Caching:** `PerLearner` — up to 15 s, keyed on the caller's token ([Response caching](#response-caching)).
- **Success:** `200 OK`, a bare `LearnerGamificationDto`:

```json
{
  "language": "ar",
  "sparksBalance": 145,
  "lifetimeSparks": 320,
  "currentStreakDays": 4,
  "longestStreakDays": 9,
  "lastActivityOn": "2026-09-21",
  "activeToday": true,
  "streakSafeForDays": 2,
  "streakFreezes": 1,
  "maxStreakFreezes": 2,
  "streakFreezesUsed": 3,
  "daysToNextMilestone": 3,
  "milestoneSparks": 50,
  "message": "‏4 أيام متتالية، واصل! باقي 3 أيام على صندوق المكافأة التالي.",
  "items": [
    { "itemId": 1, "code": "streak_freeze", "kind": "StreakFreeze", "name": "تجميد السلسلة", "quantity": 1, "isEquipped": false }
  ],
  "activeBoosts": []
}
```

| Field | Meaning |
|---|---|
| `sparksBalance` | Spendable now. `lifetimeSparks` never goes down, so spending cannot erase a record. |
| `lastActivityOn` | A **date** (`YYYY-MM-DD`), UTC. Absent before the first activity. |
| `activeToday` | Today already counted — the flame is lit. |
| `streakSafeForDays` | **The number the child cares about:** how many days the streak survives without doing anything, freezes included. `0` means it breaks unless they learn something today. |
| `daysToNextMilestone` | Days to the next reward box. |
| `message` | A ready-to-show sentence in the resolved language. |
| `items[]` | Everything owned. `isEquipped` applies to `Avatar` items only. |
| `activeBoosts[]` | Boosts running **right now**, each with `multiplier`, `expiresAt` and `secondsRemaining`. Empty when none is. |

- **Errors:** 401; 500. A learner who has earned nothing gets zeros, **not a 404**.
- **Frontend notes:** drive the reward bar from this. After a submit or a lesson completion you already have the fresh numbers in that response's `rewards` — no need to call this as well.
- **Mocks:** `mock_gamification_me.json`, `mock_gamification_me_empty.json`.

---

### The shop

`GET /api/gamification/shop`

- **Auth:** Bearer token (any role). Localized. Cached `PerLearner` (15 s).
- **Success:** `200 OK`, a bare array:

```json
[
  {
    "itemId": 1,
    "code": "streak_freeze",
    "kind": "StreakFreeze",
    "name": "تجميد السلسلة",
    "description": "بيحمي سلسلتك لو نسيت تدخل يوم. بيتستخدم لوحده أول ما ترجع.",
    "priceSparks": 200,
    "owned": 1,
    "maxOwned": 2,
    "canAfford": false,
    "atMaxOwned": false
  },
  {
    "itemId": 2,
    "code": "double_xp_15",
    "kind": "Boost",
    "name": "نقاط خبرة مضاعفة",
    "priceSparks": 120,
    "owned": 0,
    "boostMultiplier": 2,
    "boostMinutes": 15,
    "canAfford": true,
    "atMaxOwned": false
  }
]
```

| Field | Meaning |
|---|---|
| `kind` | `StreakFreeze`, `Avatar` or `Boost` — what buying it actually does. |
| `code` | Stable machine name; prefer it over `itemId` when your UI special-cases an item. |
| `owned` / `maxOwned` | How many the child has, and the cap (absent when there is none). |
| `canAfford` | Enough Sparks **and** not at the cap — the server has already done the arithmetic, so grey out the tile from this. |

- **Frontend notes:**
  - **The freeze cap is a design decision, not a limitation.** Two is the default: enough to survive a bad week, not enough to buy ten and disappear for ten days, which would make the streak stop measuring a habit at all.
  - **Mock:** `mock_gamification_shop.json`.

---

### Buy a shop item

`POST /api/gamification/shop/{itemId}/purchase`

- **Auth:** Bearer token (any role). Localized. Not cached.
- **Request body:** none.
- **Success:** `200 OK`:

```json
{
  "itemId": 1,
  "code": "streak_freeze",
  "name": "تجميد السلسلة",
  "pricePaid": 200,
  "sparksBalance": 45,
  "owned": 2,
  "message": "اشتريت تجميد السلسلة مقابل 200 شرارة."
}
```

Buying a **boost** also returns `activatedBoost` with its `expiresAt` and `secondsRemaining`.

- **Errors:**

| Status | When | Example message |
|---|---|---|
| 400 | Not enough Sparks | `"تحتاج 200 شرارة لشراء 'تجميد السلسلة'، ولديك 45 فقط"` |
| 400 | Already holding the maximum | `"لا يمكنك الاحتفاظ بأكثر من 2 من 'تجميد السلسلة' في نفس الوقت"` |
| 400 | The item is not for sale | `"العنصر 'X' غير متاح للشراء حاليًا"` |
| 400 | The child has never earned anything | `"لا توجد شرارات كافية، أكمل درسًا أو اختبارًا لتجمع شرارات"` |
| 401 | Missing or invalid token | — |
| 404 | No such item | `"العنصر رقم 9 غير موجود"` |
| 409 | A concurrent purchase spent the same Sparks first. **Nothing was charged.** | `"تم تغيير رصيد الشرارات في نفس اللحظة، برجاء إعادة المحاولة"` |

- **Frontend notes:**
  - **Not idempotent, and deliberately so:** buying two freezes is two purchases, not a replay of one. Disable the button while the request is in flight, and on a 409 refresh the balance before retrying — the balance is never left negative either way.
  - **Buying a boost starts its clock immediately.** A timed multiplier sitting unused in an inventory would only invite "why is my double XP gone?". Say so on the confirm dialog.
  - A freeze goes into the inventory and is spent by the system, automatically, on the child's return after a missed day.
  - Mocks: `mock_gamification_purchase.json`, `mock_gamification_purchase_too_poor.json`.

---

### Equip an avatar item

`POST /api/gamification/items/{itemId}/equip`

- **Auth:** Bearer token (any role). Localized.
- **Success:** `200 OK`, the whole `LearnerGamificationDto` again, so the app can redraw without a second call. One avatar item is worn at a time; the previous one is taken off in the same save.
- **Errors:** 400 `"هذا العنصر ليس من عناصر المظهر"` (not a cosmetic); 401; 404 `"لا تمتلك العنصر رقم 4"` (you do not own it).

---

### Games

✨ **New on 2026-10-05.** Controller: `GamesController` (`ElectroWorld/Controllers/Gamification/GamesController.cs`, route `api/games`), backed by `GamificationBL.Services.GameSessionService`. DTOs: `GamificationBL/DTOs/GameSessionDtos.cs`. Bare DTOs, like the rest of Gamification.

**Tell the server when a game starts and how it ended.** Two things depend on it: the AI recommendations (`GET /api/tutoring/game` and `/home`) read this history so they stop offering the game the child just played and know what was just practised, and a finished game **pays Sparks** — within a daily cap and above a minimum play time, measured by the **server's** clock.

The flow: `GET /api/tutoring/game` recommends a game → `POST /api/games/sessions` with its `gameType`, `targetConcept` and mode → the child plays → `POST /api/games/sessions/{id}/finish` with the result.

Common to the three endpoints: **Auth:** Bearer token (any role; the class has `[Authorize]`). **Headers / language:** `Authorization`; not localized (the `rewards.lines[].message` text is Arabic). Errors use the envelope; **401** `غير مصرح لك بالوصول`.

#### Start a game

`POST /api/games/sessions`

| Field | Type | Required | Rules |
|---|---|---|---|
| `gameType` | string | yes | `matching` \| `memory` \| `sort` \| `find_mistake` \| `component_catch` \| `circuit_builder` \| `drag_drop` — the list `GET /api/tutoring/game` recommends from. Any case. |
| `mode` | string | no | `game` (default) or `practice`. Send `practice` when the recommendation's `nextAction` was `practice`. |
| `concept` | string | no | The concept being drilled — the recommendation's `targetConcept`. ≤ 100 characters. |

```json
{ "gameType": "find_mistake", "mode": "practice", "concept": "المقاومة" }
```

- **Success:** `201 Created` (no `Location` header), a bare `GameSessionDto`:

```json
{
  "sessionId": 812,
  "gameType": "find_mistake",
  "mode": "practice",
  "concept": "المقاومة",
  "status": "InProgress",
  "startedAt": "2026-10-05T09:12:03.1234567Z",
  "sparksEarned": 0
}
```

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or `gameType` missing or blank. | `بيانات الطلب غير صحيحة في الحقول: gameType` |
| 400 | Unknown `gameType`. | `نوع اللعبة غير معروف. الأنواع المتاحة: matching، memory، sort، find_mistake، component_catch، circuit_builder، drag_drop` |
| 400 | `mode` is not `game` or `practice`. | `الوضع لازم يكون game أو practice` |
| 400 | `concept` longer than 100 characters. | `المفهوم لا يتجاوز 100 حرف` |

- **Frontend notes:** **One game at a time.** Starting a game **abandons** any session the child left open; an abandoned session can no longer be finished, so it can never pay. Not idempotent: start once per game actually played.

#### Finish a game

`POST /api/games/sessions/{sessionId}/finish` — own sessions only (`{sessionId:long}`).

Send `scorePercentage`, **or** `correctAnswers` and `totalQuestions` and the percentage is computed (rounded half away from zero). Play time is measured by the server, from start to this call.

| Field | Type | Required | Rules |
|---|---|---|---|
| `scorePercentage` | int | one of the two forms | 0–100. Wins over the counts when both are sent. |
| `correctAnswers` | int | | 0 … `totalQuestions`. |
| `totalQuestions` | int | | 1–500. |

```json
{ "correctAnswers": 8, "totalQuestions": 10 }
```

- **Success:** `200`, a bare `GameSessionResultDto`:

```json
{
  "session": {
    "sessionId": 812,
    "gameType": "find_mistake",
    "mode": "practice",
    "concept": "المقاومة",
    "status": "Finished",
    "startedAt": "2026-10-05T09:12:03.123",
    "finishedAt": "2026-10-05T09:14:41.5678901Z",
    "scorePercentage": 80,
    "correctAnswers": 8,
    "totalQuestions": 10,
    "durationSeconds": 158,
    "sparksEarned": 3
  },
  "rewards": {
    "sparksEarned": 3,
    "sparksBalance": 143,
    "currentStreakDays": 4,
    "longestStreakDays": 9,
    "streakExtendedToday": false,
    "freezesSpent": 0,
    "freezesAvailable": 1,
    "lines": [ { "reason": "GameCompleted", "sparks": 3, "message": "‏+3 شرارة لإنهاء اللعبة" } ]
  }
}
```

| Field | Meaning |
|---|---|
| `rewards` | The same shape lessons and quizzes return. **Always present**; all zeros with `lines: []` when nothing was paid. |
| `noRewardReason` | Present only when the game paid nothing: `TooShort` (finished sooner than `Gamification:MinGameSecondsForReward`, 20 s, after it started), `DailyCapReached` (already paid for `Gamification:MaxRewardedGamesPerDay`, 10, games today), `AlreadyFinished` (a replayed finish). The game is recorded either way: it still counts as history. |
| `session.durationSeconds` | Server-measured play time. |
| `session.status` | `InProgress` \| `Finished` \| `Abandoned`. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing or not JSON. | `صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة` |
| 400 | `totalQuestions` outside 1–500. | `عدد الأسئلة لازم يكون من 1 لـ 500` |
| 400 | `correctAnswers` negative or above `totalQuestions`. | `عدد الإجابات الصح لازم يكون بين 0 وعدد الأسئلة` |
| 400 | `scorePercentage` outside 0–100. | `النتيجة لازم تكون من 0 لـ 100` |
| 400 | Neither a score nor both counts. | `ابعت النتيجة (scorePercentage) أو عدد الإجابات الصح وعدد الأسئلة` |
| 404 | No such session, another learner's (reported identically), or ✨ one purged after `Gamification:GameSessionRetentionDays`. | `جلسة اللعب رقم 812 غير موجودة` |
| 410 | The session was abandoned (another game was started, or ✨ the background sweep closed it) or has been open longer than `Gamification:GameSessionMaxMinutes` (120). `code: "Gone"`. | `جلسة اللعب رقم 812 انتهت صلاحيتها، ابدأ لعبة جديدة` |

✨ **Housekeeping** (`ElectroWorld/BackgroundJobs/GameSessionSweepWorker.cs`, `GamificationBL/Services/GameSessionMaintenanceService.cs`, every `Gamification:GameSessionSweepIntervalMinutes`, 60):

- A session still `InProgress` longer than `Gamification:GameSessionMaxMinutes` (120) is closed as **`Abandoned`** — what starting another game or a late finish would have made it anyway — so it no longer shows as in progress in [the history](#game-history). Finishing it is a 410, as before.
- Sessions **started** more than `Gamification:GameSessionRetentionDays` ago (**365** by default; `0` keeps them forever, otherwise at least 7) are **purged**. The Sparks a game paid stay in the wallet. Finishing a purged session is a **404**.

- **Frontend notes:**
  - **Safe to send twice:** a second finish returns the saved session with `noRewardReason: "AlreadyFinished"` and pays nothing (the body is not re-validated). ✨ The same holds for two finishes of the same session **at the same moment**: the one that lost the race gets `200` with the session the winner saved, `noRewardReason: "AlreadyFinished"` and all-zero `rewards`.
  - ✨ **The daily cap is exact.** Claiming one of today's paid slots happens in one transaction under a per-learner lock (`sp_getapplock`), so two games finished at the same moment can never both take the last paid slot: the second gets `noRewardReason: "DailyCapReached"`.
  - The new balance is in `rewards`; no need to call `GET /api/gamification/me`. ✨ When the game paid something, a [`rewardsChanged`](#real-time-updates-signalr) push also goes to the learner's connections.
  - On 410, start a new game; nothing can be saved for the old one.

#### Game history

`GET /api/games/history?limit=` — the caller's recent games, newest first, abandoned and in-progress sessions included.

| Name | Type | Required | Rules |
|---|---|---|---|
| `limit` | int (query) | no | Default 20, clamped to 1–100. |

- **Success:** `200`, a bare array of `GameSessionDto` (fields as above; `finishedAt`, the score fields and `durationSeconds` are absent until finished).

```json
[
  { "sessionId": 812, "gameType": "find_mistake", "mode": "practice", "concept": "المقاومة", "status": "Finished", "startedAt": "2026-10-05T09:12:03.123", "finishedAt": "2026-10-05T09:14:41.567", "scorePercentage": 80, "correctAnswers": 8, "totalQuestions": 10, "durationSeconds": 158, "sparksEarned": 3 },
  { "sessionId": 811, "gameType": "matching", "mode": "game", "status": "Abandoned", "startedAt": "2026-10-05T09:05:40.010", "sparksEarned": 0 }
]
```

- **Errors:** 401.

---

## AI tutoring

✨ **The whole area is new in this release.** Controllers: `TutoringController` and
`TutoringAdminController` (`ElectroWorld/Controllers/Tutoring`), backed by
`TutoringBL` over the AI providers (the external FastAPI service, Claude, Gemini, and a
learner's [own key](#pro-mode-your-own-ai-keys) when they mapped one). Responses are bare DTOs, except
✨ [`POST /api/tutoring/circuit-attempts/{id}/outcome`](#report-fixed-circuit-faults) and the
✨ [circuit lab admin](#circuit-lab-admin) (`CircuitLabAdminController`), which use the envelope.
Tutoring texts (`answer`, `message`, `reason`, `title`) follow the requested language
(`?language=` → `Accept-Language` → `ar`); envelope messages stay Arabic. Errors are the
envelope with a [`code`](#error-codes); the learner endpoints raise them as exceptions, so
they carry `"data": null`.

### Read this first: outcomes, not error codes

Every learner-facing endpoint here answers **200 with an `outcome`** when the AI
cannot help. None of these are server errors, so none of them is a 5xx:

| `outcome` | Meaning | What the app does |
|---|---|---|
| `Answered` | A real answer. | Show it. |
| `Refused` | The question was unsafe or not about electronics. The text explains itself, kindly. | Show it **as the tutor speaking**, not as an error. |
| `Unavailable` | The model or the service failed. | Show the text; offer "ask again". |
| `QuotaExceeded` | The child has asked enough for now. `retryAfterSeconds` says how long. | Show the text; disable asking until then. |
| `NotConfigured` | The tutor is not set up in this deployment. | Hide the entry point. |

A **4xx** here means the *request* was wrong — a blank question, somebody else's
conversation — never that the AI was.

### What the app does NOT send

The AI service's own schemas also accept the child's **age, learning level, lesson
history, previous mistakes, XP and streak**. Those are absent from every request DTO
below on purpose: they are filled server-side from the learner's own record, keyed by
the access token. A client that could set them could rewrite who the model thinks it
is talking to — `age: 14` gets explanations pitched past a nine-year-old, and
`learning_level: 2` skips the scaffolding they need.

The same applies to the learner id. The service has a `learner_id` field; we fill it
with a **per-purpose pseudonym** (HMAC of the user id, different per feature), so the
third party never receives a real user id and cannot join a child's circuit attempts
to their game recommendations.

### Quotas

Each feature has its own per-learner budget: **6 calls a minute, 200 a day** by
default, plus a daily cap on safety refusals (`Tutoring:MaxRefusalsPerDay`, **25**; checked
first — once reached, `QuotaExceeded` until the next UTC midnight). Every response carries
`callsLeftToday`, so the app can warn before the wall rather than at it. ✨ The budgets apply
to a learner using their [own AI key](#pro-mode-your-own-ai-keys) too.

---

### Ask the tutor

`POST /api/tutoring/ask` — any signed-in user.

```json
{ "question": "ليه اللمبة مابتنورش؟", "lessonId": 6, "topic": "الدائرة الكهربية" }
```

| Field | Rules |
|---|---|
| `question` | Required, 1–2000 characters. The child's own words. |
| `lessonId` | Optional. **Send it whenever you have it** — the lesson's title, description and content blocks are loaded and given to the model as material, which is the single biggest lever on answer quality. A lesson the learner may not see (unknown, unpublished, ✨ or in an archived chapter they never started) is ignored, not an error. |
| `topic` | Optional. ✨ **Cut to 100 characters**, not refused. Sending it unlocks the service's follow-up exception, so a bare "اشرح تاني" is answered instead of refused as out of scope. |

- **Success:** `200`, `{ answer, outcome, confidence?, language, retryAfterSeconds?, callsLeftToday }`.
- **Errors:** `400` `"السؤال مطلوب"` / `"السؤال لا يتجاوز 2000 حرف"`; `401`.
- **Timeouts:** the server allows the model 45 s. Set the client above that.

---

### Start a tutoring dialogue

`POST /api/tutoring/conversations` — any signed-in user.

```json
{ "lessonId": 6, "topic": "المقاومة", "learningObjective": "يفهم علاقة المقاومة بالتيار" }
```

Send `lessonId`, or `topic` when there is no lesson — the AI requires a topic and
checks it against its electronics scope, so one of the two is mandatory.

| Field | Rules |
|---|---|
| `lessonId` | Optional. Must be a lesson **this learner may see**; its title becomes the dialogue's subject (and its topic when `topic` is not sent). |
| `topic` | Required without `lessonId`. ✨ **Cut to 100 characters**, not refused. |
| `learningObjective` | Optional. ✨ **Cut to 500 characters**, not refused. |

- **Success:** `200`, a `ConversationDto` whose `question` is the AI's opening question.
- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | Neither `topic` nor a lesson that gives one (`topic` blank after trimming). | `{"success":false,"message":"موضوع الحوار مطلوب (أو أرسل رقم الدرس)","data":null,"code":"Validation"}` |
| 401 | Token missing, invalid or expired. | — |
| 404 | ✨ `lessonId` is a lesson the learner may not see — missing, draft or hidden, in a draft subject / reference or a non-active university, or in an archived chapter they never started. | `الدرس رقم 6 غير موجود` |
| 409 | ✨ Two starts raced and the winner's dialogue could not be read back (rare; the normal outcome of a double start is the open dialogue). | `تعذّر بدء حوار جديد بسبب طلب متزامن، برجاء إعادة المحاولة` |

- **Frontend notes:**
  - A learner may have **one open dialogue at a time**. Calling this again while one is open returns **that one** rather than replacing it — a double-tapped Start is harmless and never throws away the thread the child is in.
  - A dialogue left untouched past the idle timeout (2 hours) is retired automatically, so yesterday's half-finished thread does not lock a child out today.
  - The dialogue is conducted in the language it was **started** in; a later turn cannot switch it, because that would hand the model a half-translated thread.

---

### Answer a dialogue turn

`POST /api/tutoring/conversations/{conversationId}/answer` — own dialogues only.

```json
{ "answer": "التيار هيقل" }
```

- **Success:** `200`, the `ConversationDto` again:

```json
{
  "conversationId": 51,
  "status": "Active",
  "topic": "المقاومة",
  "turnsTaken": 2,
  "maxTurns": 10,
  "question": "وايه اللي بيحصل لو شلنا المقاومة خالص؟",
  "feedback": "بالظبط! المقاومة الأكبر معناها تيار أقل.",
  "answerEvaluation": "correct",
  "nextAction": "follow_up",
  "conceptUnderstood": true,
  "outcome": "Answered",
  "language": "ar",
  "callsLeftToday": 198
}
```

| Field | Meaning |
|---|---|
| `status` | `Active` means there is another `question` to answer. Anything else means the dialogue is over. **This is what decides**, not `nextAction`. |
| `nextAction` | The AI's *suggestion*. It differs from `status` when the dialogue hits our turn cap: the AI would have carried on, and we stop, because the service has no stop of its own and each turn is a paid model call. |
| `answerEvaluation` | `correct` \| `partially_correct` \| `incorrect` \| `unclear` \| `off_topic` \| `not_answered`. |
| `maxTurns` | Our cap (10). |

- **Request body** (`AnswerConversationRequestDto`):

| Field | Rules |
|---|---|
| `answer` | Required, ✨ **1–2000 characters** after trimming — refused, not cut (an answer cut in half is not what the child said). |

- **Errors:** checked in this order.

| Status | When | Example |
|---|---|---|
| 400 | `answer` blank. | `الإجابة مطلوب` |
| 400 | ✨ `answer` longer than 2000 characters. | `الإجابة لا يتجاوز 2000 حرف` |
| 401 | Token missing, invalid or expired. | — |
| 404 | Not one of YOUR dialogues — another learner's, a missing one, or ✨ one you [deleted](#delete-your-tutoring-history), all reported identically. | `الحوار رقم 51 غير موجود` |
| 409 | The dialogue is over (`Finished` or `Abandoned`). | `الحوار رقم 51 انتهى بالفعل` |
| 410 | ✨ `code: "Gone"`. The dialogue sat idle past the timeout (2 hours); it is retired now. | `{"success":false,"message":"الحوار رقم 51 انتهت صلاحيته، برجاء بدء حوار جديد","data":null,"code":"Gone"}` |
| 409 | ✨ No question is waiting for an answer. | `الحوار رقم 51 ليس فيه سؤال في انتظار إجابة` |

✨ An idle dialogue is also retired by a background sweep (`TutoringRetentionService`, every few hours): after that it is `Abandoned` and an answer gets **409** `الحوار رقم {id} انتهى بالفعل` instead of 410 — treat both as "start a new dialogue".

- **Frontend notes:**
  - **Safe to send twice.** A double-tapped Send reports the turn that was saved instead of spending a second call.
  - **A failed turn costs nothing.** On `Unavailable` the dialogue stays open with its question intact, so the child simply tries again — an outage never burns one of their turns.

---

### Your open dialogue

`GET /api/tutoring/conversations/active` — `200` with the dialogue, or **`204`** when
there is none (the normal state, not an error). Call it when the app resumes, to
redraw a thread the child left mid-way.

`POST /api/tutoring/conversations/{id}/end` ends one early. Costs no AI call, and is
idempotent.

---

### Your past dialogues

✨ **New on 2026-10-05.** Re-read past dialogues. Neither endpoint costs an AI call. Bare DTOs (`TutoringBL/DTOs/TutorDtos.cs`). Both first retire the caller's idle dialogues, so a thread the child walked away from reads as `Abandoned`, not `Active`.

#### The list

`GET /api/tutoring/conversations?page=&pageSize=` — any signed-in user; their own dialogues only, **newest first**.

| Name | Type | Required | Rules |
|---|---|---|---|
| `page` | int (query) | no | From 1 (default 1; lower values become 1). |
| `pageSize` | int (query) | no | Default 20, clamped to 1–50. |

```json
{
  "items": [
    {
      "conversationId": 51,
      "status": "Finished",
      "lessonId": 5,
      "lessonTitle": "الدائرة الكهربية",
      "topic": "المقاومة",
      "turnsTaken": 4,
      "conceptUnderstood": true,
      "language": "ar",
      "startedAt": "2026-10-01T16:02:11",
      "completedAt": "2026-10-01T16:09:40",
      "deletesAt": "2026-12-30T16:09:40"
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1,
  "retentionDays": 90
}
```

| Field | Meaning |
|---|---|
| `status` | `Active` \| `Finished` \| `Abandoned`. |
| `lessonTitle` | The lesson title as it was when the dialogue started. `lessonId` is absent for a dialogue opened on a topic alone. |
| `language` | The language the dialogue was held in. |
| `completedAt` | Absent while `Active`. |
| `deletesAt` | When the dialogue will be deleted. Absent while `Active` (an active dialogue is never purged) and when the deployment keeps transcripts indefinitely. |
| `retentionDays` | Days a finished or abandoned dialogue is kept (`Tutoring:TranscriptRetentionDays`); `0` = kept indefinitely. |

**Privacy, by design:** finished and abandoned dialogues hold the child's own words, so they are **deleted `retentionDays` after they end**. An old thread disappearing from this list is the retention policy working, not data loss — say so in the UI rather than showing an error.

#### One dialogue, turn by turn

`GET /api/tutoring/conversations/{conversationId}` — own dialogues only (`{conversationId:long}`).

```json
{
  "conversation": { "conversationId": 51, "status": "Finished", "lessonId": 5, "lessonTitle": "الدائرة الكهربية", "topic": "المقاومة", "turnsTaken": 1, "conceptUnderstood": true, "language": "ar", "startedAt": "2026-10-01T16:02:11", "completedAt": "2026-10-01T16:09:40", "deletesAt": "2026-12-30T16:09:40" },
  "turns": [
    { "turnNumber": 1, "nextQuestion": "لو زوّدنا المقاومة، التيار هيزيد ولا هيقل؟", "conceptUnderstood": false, "isFallback": false, "createdAt": "2026-10-01T16:02:12" },
    { "turnNumber": 2, "question": "لو زوّدنا المقاومة، التيار هيزيد ولا هيقل؟", "answer": "هيقل", "feedback": "بالظبط!", "answerEvaluation": "correct", "conceptUnderstood": true, "isFallback": false, "createdAt": "2026-10-01T16:03:40" }
  ]
}
```

| Field | Meaning |
|---|---|
| `conversation` | The same summary as in the list. |
| `pendingQuestion` | The question still waiting for an answer — only while `Active`. Answer it with `POST …/{id}/answer`. |
| `turns[]` | Oldest first. The opening turn has no `question` / `answer`, only the tutor's first `nextQuestion`. |
| `turns[].answerEvaluation` | `correct` \| `partially_correct` \| `incorrect` \| `unclear` \| `off_topic` \| `not_answered`. |
| `turns[].isFallback` | The turn was a fallback message (the AI was unavailable), not a real exchange. |

- **Errors:** 401; 404 `الحوار رقم 51 غير موجود` — not yours (reported exactly like one that does not exist), already deleted by the retention policy, or ✨ deleted by the learner ([Delete your tutoring history](#delete-your-tutoring-history)).

---

### Delete your tutoring history

✨ **New on 2026-10-07.** The learner's own "delete my tutoring history", now, instead of waiting for the retention period (`TutoringController`, `TutoringBL/Services/TutoringHistoryService.cs`, DTO `TutoringHistoryDeletedDto` in `TutoringBL/DTOs/TutorDtos.cs`). A dialogue's turns are the one place the database keeps a child's own free text; this lets them remove it. Bare DTOs, like the other tutoring endpoints. **Cannot be undone.**

- **Auth:** Bearer token (any role); **the caller's own data only** — the user id comes from the token, and nobody else's dialogue or attempt is ever touched.
- **Headers / language:** `Authorization: Bearer <accessToken>`. No body. Not localized. No AI call.

#### Delete one dialogue

`DELETE /api/tutoring/conversations/{conversationId}` (`{conversationId:long}`) — removes the dialogue and **every turn of it**, the child's answers included. An `Active` dialogue can be deleted too; the next [`POST /api/tutoring/conversations`](#start-a-tutoring-dialogue) simply starts a new one.

- **Success:** `200`, `{ "conversationsDeleted": 1, "circuitAttemptsDeleted": 0 }` (`circuitAttemptsDeleted` is always 0 here).
- **Errors:** 401; **404** `{"success":false,"message":"الحوار رقم 51 غير موجود","data":null,"code":"NotFound"}` — no such dialogue, **another learner's**, or one already deleted (by the learner or by the retention policy); the same answer for all three, so an id never confirms that it exists. A repeated delete is therefore a 404: treat it as done.

#### Delete all of it

`DELETE /api/tutoring/history` — removes **every** dialogue of the caller (with all their turns) **and every circuit-lab attempt** they sent for hints (with the faults recorded on it), **in one transaction**: the learner never sees half a deletion.

- **Success:** always `200`; with nothing to delete, both counts are `0`.

```json
{ "conversationsDeleted": 12, "circuitAttemptsDeleted": 30 }
```

| Field | Meaning |
|---|---|
| `conversationsDeleted` | Dialogues deleted, each with all its turns. |
| `circuitAttemptsDeleted` | Circuit-lab attempts deleted, each with its recorded faults. Always `0` for a single dialogue. |

- **Errors:** 401.

**What is NOT deleted, on purpose:** the per-learner AI usage counters (`AiUsageCounters` — deleting them would hand back today's allowance, so `callsLeftToday` does not reset), the AI spend totals (they hold no learner id), and game sessions (they belong to Gamification and are not tutoring history).

- **Frontend notes:**
  - Confirm first: it cannot be undone.
  - Afterwards the tutor and the home cards know nothing of the deleted dialogues or lab mistakes: a [lab mission](#home-cards) that targeted a deleted attempt goes away, and [`POST …/circuit-attempts/{attemptId}/outcome`](#report-fixed-circuit-faults) for a deleted attempt is a 404.
  - [`GET /api/tutoring/conversations`](#the-list) is empty after the full delete; a dialogue deleted from another device reads as 404.

---

### Circuit hints

`POST /api/tutoring/circuit-hints?language=` — any signed-in user. Hints for a circuit the learner could not get working. Body `CircuitHintRequestDto` (`TutoringBL/DTOs/PracticeHelpDtos.cs`):

```json
{
  "concept": "polarity",
  "errors": [ { "code": "reversed_polarity" }, { "code": "led_too_bright" } ],
  "clientVersion": "sim-2.4.1"
}
```

| Field | Type | Required | Rules |
|---|---|---|---|
| `errors` | `{ code, message? }[]` | **yes**, at least one | What the simulator found. Hints with nothing to explain are generic advice, which teaches a child that the hint button says nothing useful. Each `code` is required (a missing one is a framework 400) and must come from the [catalogue](#circuit-error-catalogue): matched case-insensitively, with `-` and spaces read as `_`. At most 20 known and 20 unknown codes are used, and entries past the 100th are not read. `message` is accepted for compatibility and **ignored** — the model reads the catalogue's description, never client text. |
| `concept` | string | no | ✨ What they were building: a catalogue `concept` (from the same list) or the title of the lesson the learner is on. Anything else — or nothing — is **replaced** by the concept of the most severe reported fault: client text never reaches the prompt as fact. |
| `clientVersion` | string | no | ✨ The app's or simulator's build, e.g. `sim-2.4.1`. Letters, digits and `. _ + -`, at most 50; anything else is stripped. Stored with the attempt and with any unknown code, so the admin can tell which build is out of step with the catalogue. |

⚠️ **Changed on 2026-10-05: `errors[].code` must come from the server's catalogue**, [`GET /api/tutoring/circuit-errors`](#circuit-error-catalogue). ✨ **Unknown codes** are listed back in `unknownCodes` and counted for the Platform admin ([unknown codes](#circuit-lab-admin)); the hints cover the known ones. A request with **no** known code is a 400 whose `data.unknownCodes` lists them — and so is **any** unknown code when the deployment runs with `Tutoring:RejectUnknownCircuitCodes` on (off by default). A retired (inactive) catalogue code counts as unknown.

✨ **Every call is recorded** (codes and concept only) as a **circuit attempt**, `attemptId`. That is what lets a hint say "this one has caught you before" — or "this is still not fixed", which gets a different explanation — and what the home screen's [lab mission](#home-cards) targets. When the learner fixes a fault, report it with [`POST /api/tutoring/circuit-attempts/{attemptId}/outcome`](#report-fixed-circuit-faults); a later attempt on the same concept without the fault (within `Tutoring:CircuitResolutionWindowHours`, 48) also counts as fixed. Attempts are kept `Tutoring:CircuitAttemptRetentionDays` (180 days).

- **Success:** `200`, bare `CircuitHintsDto`:

```json
{
  "hints": ["بصّ على رجل اللمبة الأطول — دي الموجب."],
  "message": "",
  "outcome": "Answered",
  "confidence": 1,
  "language": "ar",
  "callsLeftToday": 195,
  "attemptId": 4012,
  "concept": "polarity",
  "conceptSource": "catalogue",
  "unknownCodes": ["led_too_bright"]
}
```

| Field | Meaning |
|---|---|
| `hints` | In display order. Empty for every outcome other than `Answered` (and for an `Answered` with nothing safe to show). |
| `message` | Show it when `hints` is empty — always present then (it may be `""` when there are hints). |
| `outcome`, `confidence`, `language`, `retryAfterSeconds`, `callsLeftToday` | As for every tutoring answer ([outcomes](#read-this-first-outcomes-not-error-codes), [quotas](#quotas)). |
| `attemptId` | ✨ The recorded circuit attempt, for the [outcome report](#report-fixed-circuit-faults). Absent only if the record could not be written. |
| `concept` | ✨ The concept the hints were written for. |
| `conceptSource` | ✨ `catalogue` or `lesson` — the request's `concept` was used; `derived` — it was blank or unknown and the faults decided. |
| `unknownCodes` | ✨ Always present: request codes the catalogue does not know (normalized). They were ignored for the hints. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or an `errors[]` entry without `code`. | `بيانات الطلب غير صحيحة في الحقول: Errors[0].Code` |
| 400 | `errors` missing or empty. | `{"success":false,"message":"لازم تبعت الأخطاء اللي ظهرت في الدائرة","data":null,"code":"Validation"}` |
| 400 | ✨ Not one known code. `data.unknownCodes` lists them. | `{"success":false,"message":"ولا كود من أكواد الأخطاء دي معروف (led_too_bright). القائمة المتاحة في GET /api/tutoring/circuit-errors","data":{"unknownCodes":["led_too_bright"]},"code":"Validation"}` |
| 400 | ✨ Strict mode (`Tutoring:RejectUnknownCircuitCodes`) and at least one unknown code. | `{"success":false,"message":"أكواد الأخطاء دي مش موجودة في الكتالوج: led_too_bright. القائمة المتاحة في GET /api/tutoring/circuit-errors","data":{"unknownCodes":["led_too_bright"]},"code":"Validation"}` |
| 401 | Token missing, invalid or expired. | — |

When the code list is empty (every entry blank after normalizing), the "no known code" message has no parentheses: `ولا كود من أكواد الأخطاء دي معروف. القائمة المتاحة في GET /api/tutoring/circuit-errors`. Drop the codes in `data.unknownCodes` and re-sync the catalogue rather than parsing the Arabic sentence.

---

### Report fixed circuit faults

✨ **New on 2026-10-06.** `POST /api/tutoring/circuit-attempts/{attemptId}/outcome` — any signed-in user, **own attempts only**. Which faults of a circuit attempt the learner has fixed. Fixed faults stop counting as unresolved, so the next hint will not treat them as "still stuck" and the [lab mission](#home-cards) stops targeting them.

- **Path:** `attemptId` (`{attemptId:long}`) — the one `POST /circuit-hints` returned, or a lab card's `targetAttemptId`.
- **Request body:** `CircuitOutcomeRequestDto`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `fixedCodes` | string[] | yes, at least one | Codes **of this attempt** that now work, in any spelling (normalized like `errors[].code`). A code that is not part of the attempt is a 400 — it would otherwise silently do nothing. |

```json
{ "fixedCodes": ["reversed_polarity"] }
```

- **Success:** `200`, **the envelope** (unlike the other tutoring endpoints), message `تم تسجيل الأخطاء اللي اتصلّحت`, `data` = `CircuitAttemptOutcomeDto`:

```json
{
  "success": true,
  "message": "تم تسجيل الأخطاء اللي اتصلّحت",
  "data": {
    "attemptId": 4012,
    "concept": "polarity",
    "errors": [
      { "code": "reversed_polarity", "position": 1, "resolved": true, "resolvedAt": "2026-10-05T10:02:11.000", "resolvedBy": "Learner", "hintGiven": true },
      { "code": "missing_resistor", "position": 2, "resolved": false, "hintGiven": true }
    ]
  }
}
```

| Field | Meaning |
|---|---|
| `errors[].position` | 1-based order the simulator reported it in. |
| `errors[].resolved` / `resolvedAt` | Fixed, and when (UTC). `resolvedAt` absent while unresolved. |
| `errors[].resolvedBy` | `Learner` (reported here) or `Inferred` (a later attempt showed it gone). Absent while unresolved. |
| `errors[].hintGiven` | Hints were produced for the attempt. |

- **Safe to send twice:** a fault already fixed keeps its first resolution.
- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 | `fixedCodes` missing or empty. | `لازم تبعت أكواد الأخطاء اللي اتصلّحت` |
| 400 | A code that is not part of this attempt. | `الأكواد دي مش من أخطاء المحاولة رقم 4012: open_circuit` |
| 401 | Token missing, invalid or expired. | — |
| 404 | No such attempt, **another learner's**, or one purged after the retention period — all reported the same way. ✨ Or one the learner [deleted](#delete-your-tutoring-history). | `{"success":false,"message":"محاولة الدائرة رقم 4012 غير موجودة","code":"NotFound"}` |

---

### Circuit error catalogue

✨ **New on 2026-10-05; ⚠️ changed on 2026-10-06.** `GET /api/tutoring/circuit-errors?language=` — any signed-in user. The fault codes `POST /api/tutoring/circuit-hints` understands, with a child-readable label in the requested language (`?language=` → `Accept-Language` → `ar`; `en` gives the English labels). No AI call.

⚠️ **The catalogue is no longer static.** It is managed by the Platform admin ([circuit lab](#circuit-lab-admin)): codes are added, edited and retired at run time. Active entries only, ordered by code.

- **Success:** `200`, a bare array of `CircuitErrorTypeDto`:

```json
[
  { "code": "open_circuit", "label": "الدائرة مفتوحة، التيار مش لاقي طريق يكمّل فيه", "concept": "closed loop", "severity": "Medium" },
  { "code": "reversed_polarity", "label": "فيه قطعة متوصّلة بالعكس (الموجب مكان السالب)", "concept": "polarity", "severity": "Medium" }
]
```

| Field | Meaning |
|---|---|
| `code` | What to send in `errors[].code`. |
| `label` | A short description in the requested language, safe to show next to the hint. |
| `concept` | ✨ The concept the fault exercises — a value `concept` on circuit-hints accepts as is. |
| `severity` | ✨ `Low` \| `Medium` \| `High`. |

**Sync at start-up, cheaply.** Every response carries `ETag` (per language, `"<version>-ar"` / `"<version>-en"`), `X-Circuit-Catalogue-Version` (16 hex characters, the same for both languages; it changes exactly when the catalogue does), `Cache-Control: private, no-cache` and `Vary: Accept-Language`. Send `If-None-Match` with the last ETag: **`304 Not Modified`** (empty body) means your copy is current. An edit shows at once on the server that made it and within `Tutoring:CircuitCatalogueCacheSeconds` (300) on the others.

- **Errors:** 401.

---

### Project help

`POST /api/tutoring/project-help` — any signed-in user.

```json
{
  "question": "اللمبة مش بتنور، أفحص إيه؟",
  "projectGoal": "دايرة LED بمفتاح",
  "currentStep": "توصيل اللمبة",
  "components": ["LED", "مقاومة 220 أوم", "بطارية 9 فولت", "مفتاح"],
  "previousAttempts": ["غيّرت البطارية"]
}
```

`previousAttempts` is what stops the answer repeating advice that already failed. The
child's own history of mistakes is added server-side — do not send it.

- **Success:** `200`, `{ answer, outcome, confidence?, language, callsLeftToday }`.
- **Limits** (`PracticeHelpService`): `question` is required, 1–2000 characters after trimming — refused, not cut. The rest is **cut, never refused**: `projectContext` to 4000 characters, `projectGoal` and `currentStep` to 500, the first 30 `components` (100 characters each) and the latest 10 `previousAttempts` (300 characters each).
- **Errors:** `400` `"السؤال مطلوب"` / `"السؤال لا يتجاوز 2000 حرف"` (`code: Validation`); `401`.

---

### Home cards

`GET /api/tutoring/home?language=` — any signed-in user. Takes the token and, ✨ optionally, the language (`?language=` → `Accept-Language` → `ar`): `title` and `reason` are written in it.

```json
{
  "continueLearning": {
    "action": "continue_learning",
    "title": "الدائرة الكهربية",
    "targetConcept": "المقاومة",
    "activityType": "lesson",
    "reason": "كمّل من حيث توقفت: 3/5.",
    "nextAction": "continue",
    "lessonId": 6
  },
  "dailyMission": {
    "action": "daily_mission",
    "title": "مهمة النهارده: المقاومة",
    "targetConcept": "المقاومة",
    "activityType": "game",
    "reason": "دي بتشتغل على حاجة كنت بتغلط فيها.",
    "nextAction": "play_game"
  },
  "isFallback": false,
  "language": "ar"
}
```

- **It always returns cards.** If the AI service is unreachable, unconfigured or out of quota, they come from our own implementation of the same rules and `isFallback` is `true`. The home screen of a learning app must never be empty, and a child who simply opened the app has done nothing to deserve an error.
- **`title` and `reason` are written by us**, in the child's language. The AI service's home endpoint has no language field and returns hard-coded English; what we keep is its machine-readable decision (`targetConcept`, `activityType`, `nextAction`).
- **`lessonId` is resolved by us** and present only when the card opens a lesson — the service deals in concept names and knows nothing of our ids.
- `activityType`: `lesson` \| `practice` \| `challenge` \| `game` \| `lab`. `nextAction`: `continue` \| `start_challenge` \| `practice` \| `play_game` \| ✨ `start_lab`. ✨ `nextAction` **always follows from `activityType`** (lesson → `continue`, practice → `practice`, challenge → `start_challenge`, game → `play_game`, lab → `start_lab`), whichever path produced the card; a card the AI got wrong is replaced by our own, one card at a time, with `isFallback` still `false`.
- ✨ **Lab missions.** The daily mission becomes `lab` only when a recent circuit fault is relevant enough (frequency, recency, severity, still unresolved, closeness to the current lesson — `Tutoring:LabErrorRelevanceThreshold`, over the last `Tutoring:LabErrorWindowDays`, 7). A lab card names the fault:

```json
{
  "action": "daily_mission",
  "title": "مهمة النهارده: ارجع للمعمل",
  "targetConcept": "polarity",
  "activityType": "lab",
  "reason": "دايرتك لسه فيها المشكلة دي: فيه قطعة متوصّلة بالعكس (الموجب مكان السالب). يلا نصلّحها.",
  "nextAction": "start_lab",
  "targetErrorCode": "reversed_polarity",
  "targetErrorTitle": "فيه قطعة متوصّلة بالعكس (الموجب مكان السالب)",
  "targetErrorSeverity": "Medium",
  "targetAttemptId": 4012
}
```

  `targetErrorCode` (a [catalogue](#circuit-error-catalogue) code), `targetErrorTitle` (its label, localized), `targetErrorSeverity` (`Low` \| `Medium` \| `High`) and `targetAttemptId` (the learner's latest attempt with it — reopen it in the simulator, and report the fix to [`POST /api/tutoring/circuit-attempts/{id}/outcome`](#report-fixed-circuit-faults)) appear on lab cards only; `targetConcept` is the fault's concept.

---

### Game suggestion

`GET /api/tutoring/game?language=` — any signed-in user. `reason` follows the language (`?language=` → `Accept-Language` → `ar`).

```json
{
  "gameType": "find_mistake",
  "targetConcept": "المقاومة",
  "reason": "لعبة سريعة تتدرب بيها على المقاومة.",
  "nextAction": "play_game",
  "isFallback": false,
  "language": "ar"
}
```

`gameType` is one of `matching`, `memory`, `sort`, `find_mistake`,
`component_catch`, `circuit_builder`, `drag_drop` — **validated before it reaches
you**. The AI service's selection logic is undocumented, so an unrecognised value
falls back to our own choice rather than arriving as a game the app has no screen for.
Like the home cards, this always returns something. `nextAction` is `play_game` or `practice`.

---

### AI service status (Admin)

`GET /api/tutoring/admin/status` — Admin.

```json
{
  "isConfigured": true,
  "isHealthy": true,
  "checkedAt": "2026-09-28T09:15:00.0000000Z",
  "callsPerMinute": 6,
  "callsPerDay": 200,
  "maxConversationTurns": 10,
  "provider": "FastApi",
  "failoverProvider": "Direct",
  "circuitState": "Closed",
  "consecutiveFailures": 0,
  "seams": [
    { "seam": "tutoring", "provider": "FastApi", "failoverProvider": "Direct", "circuitState": "Closed", "consecutiveFailures": 0 },
    { "seam": "assessment-hints", "provider": "FastApi", "failoverProvider": "Direct", "circuitState": "Open", "consecutiveFailures": 3 },
    { "seam": "assessment-essays", "provider": "FastApi", "failoverProvider": "Direct", "circuitState": "Closed", "consecutiveFailures": 0 }
  ]
}
```

Probes the primary path's `/health` live — a diagnostic, not something to poll on a timer. `isConfigured: false` means **neither** path
can answer: no usable `Ai:TutorBaseUrl` *and* no `Ai:Direct:ApiKey`. The logs say why
if a base URL was set but rejected (it must be absolute, and https unless loopback).

✨ **The tutoring features run over two interchangeable AI paths** — the external
FastAPI service and a direct Claude client — and a failure of one is answered by the
other without the learner ever seeing an error. That is deliberate, and it is why
these four fields exist: an outage the failover is quietly absorbing is otherwise
invisible to everybody.

| Field | Meaning |
|---|---|
| `provider` | Which path answers first: `FastApi` or `Direct`. Set in `Ai:Provider`. |
| `failoverProvider` | Where a failure falls back to, or `null` when automatic failover is off. |
| `circuitState` | **The field to watch.** `Closed` = normal. `Open` = the primary has failed repeatedly and every call is going straight to the failover path *right now*. `HalfOpen` = the window has elapsed and the next request will probe the primary again. |
| `consecutiveFailures` | Primary-path failures since its last success. |
| `seams[]` | ✨ **Every AI seam, each with its own provider plan and circuit breaker** (`AiSeamStatusDto`: `seam`, `provider`, `failoverProvider`, `circuitState`, `consecutiveFailures`). `seam` is `tutoring` (the top-level fields above, repeated), `assessment-hints` (both hint tasks) or `assessment-essays`. They are separate upstreams on the FastAPI path, so one can be `Open` while the others are `Closed` — in the example the hint endpoint is down and hints are being written by Claude while tutoring and grading run normally. Draw one row per seam; the top-level `circuitState` describes `tutoring` only. `failoverProvider` is absent for a seam that does not fail over. |

→ [`mock_ai_status_dual.json`](mocks/mock_ai_status_dual.json) shows an open circuit. (The mock predates `seams` and does not include it; the example above is from the controller's Swagger example.)

`isHealthy` is true when **either** path is answering, and the probe stops at the
first yes. The direct path has no free health endpoint — the only way to learn that
Claude is answering is to send a billable request — so for it "healthy" means
"configured", and `circuitState` is the honest liveness signal.

The service's URL is deliberately **not** in the response: an admin endpoint that
echoes internal hostnames is a map of the internal network, one authorization slip
away from leaking.

**Nothing about the two paths is visible to a learner.** Every tutoring response has
the same shape whichever path produced it, and there is no field on any learner-facing
DTO that says which one it was. Clients need no changes for this.

---

### AI spend (Admin)

✨ **New on 2026-10-05.** `GET /api/tutoring/admin/ai-spend?from=&to=` — Admin (Platform admin; `[Authorize(Roles = "Admin")]` on `TutoringAdminController`). What the AI cost, per day, provider, feature and model. Bare DTO (`TutoringBL/DTOs/AiSpendDtos.cs`).

| Name | Type | Required | Rules |
|---|---|---|---|
| `from` | date (query, `yyyy-MM-dd`) | no | UTC day, inclusive. Default: six days before `to`. |
| `to` | date (query, `yyyy-MM-dd`) | no | UTC day, inclusive. Default: today (UTC). |

At most **92 days** per request.

```json
{
  "from": "2026-09-28",
  "to": "2026-10-04",
  "currency": "USD",
  "rows": [
    { "date": "2026-10-04", "provider": "Direct", "feature": "tutor", "model": "claude-opus-5-5", "calls": 412, "refusals": 3, "inputTokens": 801200, "outputTokens": 96400, "cacheReadTokens": 1650000, "cacheWriteTokens": 41000, "estimatedCostUsd": 5.6858 },
    { "date": "2026-10-04", "provider": "FastApi", "feature": "Hints", "model": "FastApi", "calls": 930, "refusals": 0, "inputTokens": 0, "outputTokens": 0, "cacheReadTokens": 0, "cacheWriteTokens": 0, "estimatedCostUsd": 0 }
  ],
  "byFeature": [
    { "key": "tutor", "calls": 412, "refusals": 3, "inputTokens": 801200, "outputTokens": 96400, "cacheReadTokens": 1650000, "cacheWriteTokens": 41000, "estimatedCostUsd": 5.6858, "unpricedCalls": 0 },
    { "key": "Hints", "calls": 930, "refusals": 0, "inputTokens": 0, "outputTokens": 0, "cacheReadTokens": 0, "cacheWriteTokens": 0, "estimatedCostUsd": 0, "unpricedCalls": 0 }
  ],
  "byProvider": [
    { "key": "Direct", "calls": 412, "refusals": 3, "inputTokens": 801200, "outputTokens": 96400, "cacheReadTokens": 1650000, "cacheWriteTokens": 41000, "estimatedCostUsd": 5.6858, "unpricedCalls": 0 },
    { "key": "FastApi", "calls": 930, "refusals": 0, "inputTokens": 0, "outputTokens": 0, "cacheReadTokens": 0, "cacheWriteTokens": 0, "estimatedCostUsd": 0, "unpricedCalls": 0 }
  ],
  "total": { "key": "total", "calls": 1342, "refusals": 3, "inputTokens": 801200, "outputTokens": 96400, "cacheReadTokens": 1650000, "cacheWriteTokens": 41000, "estimatedCostUsd": 5.6858, "unpricedCalls": 0 }
}
```

| Field | Meaning |
|---|---|
| `from` / `to` | The range actually applied (dates, `YYYY-MM-DD`). |
| `currency` | Always `USD`. |
| `rows[]` | One row per (day, provider, feature, model), newest day first. `provider` is `FastApi`, `Direct`, ✨ `Gemini` (the platform's free-tier key) or ✨ `UserKey` (a learner's own key, [Pro mode](#pro-mode-your-own-ai-keys) — billed to the learner, so always `$0` here). |
| `byFeature[]` / `byProvider[]` | The same rows summed per feature (most expensive first) and per provider — `byProvider` is the traffic split between the two paths, and a failover quietly moving everything onto the paid one shows up there first. |
| `total` | The whole range (`key: "total"`). |
| `estimatedCostUsd` | **An estimate** from `Tutoring:AiPrices` (keep it in step with the provider's price list). ✨ The free paths are priced at exactly **0** — `FastApi` and the Gemini free-tier models — and every `UserKey` row (`Tutoring:ZeroCostProviders`) is `0` whatever its model. **Absent** only for a model with no configured price, and on a sum where no row had a price. **Tokens are exact**: every direct call reports its own usage. |
| `unpricedCalls` | ✨ On every summary (`byFeature`, `byProvider`, `total`): calls whose model has no configured price. `0` = the cost is complete; otherwise `estimatedCostUsd` covers only the priced calls. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | `from` / `to` not a date. | `بيانات الطلب غير صحيحة في الحقول: from` |
| 400 | `from` after `to`. | `{"success":false,"message":"تاريخ البداية لازم يكون قبل تاريخ النهاية","data":null,"code":"Validation"}` |
| 400 | More than 92 days. | `{"success":false,"message":"أقصى مدة للتقرير 92 يوم","data":null,"code":"Validation"}` |
| 401 / 403 | No valid token / not the Platform admin. | `غير مصرح لك بالوصول` / `ليس لديك صلاحية` |

- **Frontend notes:**
  - **`FastApi` rows count calls only**: the external service does not report its model or tokens.
  - Spend is aggregated in memory and written every `Tutoring:AiSpendFlushSeconds` (60 by default), so the last minute may not be in the report yet.
  - **There is no learner in this report, by design**: a per-child cost table would be a profile of how much help each child needed.
  - ✨ **Old days are rolled up.** Daily rows older than `Tutoring:AiSpendDailyRetentionMonths` (6 whole months by default) are summed into monthly rows by the retention worker and deleted, so this report returns nothing for those days: read them from [the monthly report](#ai-spend-per-month-admin).

---

### AI spend per month (Admin)

✨ **New on 2026-10-06.** `GET /api/tutoring/admin/ai-spend/monthly?from=&to=` — Admin (Platform admin; same controller and role as [AI spend](#ai-spend-admin)). The long-term history, one row per (month, provider, feature, model). Bare DTO `AiSpendMonthlyReportDto`.

| Name | Type | Required | Rules |
|---|---|---|---|
| `from` | date (query, `yyyy-MM-dd`) | no | **Any day** in the first month. Default: eleven months before `to` (twelve months in all). |
| `to` | date (query, `yyyy-MM-dd`) | no | Any day in the last month. Default: the current month (UTC). |

At most **60 months** per request. Months are whole, inclusive.

```json
{
  "from": "2025-11-01",
  "to": "2026-10-01",
  "currency": "USD",
  "dailyRowsKeptFrom": "2026-04-01",
  "rows": [
    { "month": "2026-10-01", "provider": "Direct", "feature": "tutor", "model": "claude-opus-5-5", "calls": 2310, "refusals": 11, "inputTokens": 4512000, "outputTokens": 540300, "cacheReadTokens": 9200000, "cacheWriteTokens": 230000, "estimatedCostUsd": 32.1338 },
    { "month": "2026-10-01", "provider": "UserKey", "feature": "hints", "model": "gpt-4.1-mini", "calls": 85, "refusals": 0, "inputTokens": 120400, "outputTokens": 30100, "cacheReadTokens": 0, "cacheWriteTokens": 0, "estimatedCostUsd": 0 }
  ],
  "byMonth": [
    { "key": "2026-10", "calls": 2395, "refusals": 11, "inputTokens": 4632400, "outputTokens": 570400, "cacheReadTokens": 9200000, "cacheWriteTokens": 230000, "estimatedCostUsd": 32.1338, "unpricedCalls": 0 }
  ],
  "byProvider": [
    { "key": "Direct", "calls": 2310, "refusals": 11, "inputTokens": 4512000, "outputTokens": 540300, "cacheReadTokens": 9200000, "cacheWriteTokens": 230000, "estimatedCostUsd": 32.1338, "unpricedCalls": 0 },
    { "key": "UserKey", "calls": 85, "refusals": 0, "inputTokens": 120400, "outputTokens": 30100, "cacheReadTokens": 0, "cacheWriteTokens": 0, "estimatedCostUsd": 0, "unpricedCalls": 0 }
  ],
  "total": { "key": "total", "calls": 2395, "refusals": 11, "inputTokens": 4632400, "outputTokens": 570400, "cacheReadTokens": 9200000, "cacheWriteTokens": 230000, "estimatedCostUsd": 32.1338, "unpricedCalls": 0 }
}
```

| Field | Meaning |
|---|---|
| `from` / `to` | The first and last month applied, as `yyyy-MM-01`. |
| `dailyRowsKeptFrom` | Months **before** this were rolled up from daily rows (and are now only here); later ones are summed live from the daily rows — the report reads the same either way. Absent when daily rows are kept forever (`Tutoring:AiSpendDailyRetentionMonths` = 0). |
| `rows[]` | Newest month first, then provider and feature. `month` is `yyyy-MM-01`. Same fields and cost rules as the daily `rows[]`. |
| `byMonth[]` | Summed per month (`key` = `yyyy-MM`), most expensive first. |
| `byProvider[]` / `total` | As in the daily report, with `unpricedCalls`. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | `from` / `to` not a date. | `بيانات الطلب غير صحيحة في الحقول: from` |
| 400 | `from`'s month after `to`'s month. | `{"success":false,"message":"شهر البداية لازم يكون قبل شهر النهاية","data":null,"code":"Validation"}` |
| 400 | More than 60 months. | `{"success":false,"message":"أقصى مدة للتقرير الشهري 60 شهر","data":null,"code":"Validation"}` |
| 401 / 403 | No valid token / not the Platform admin. | — |

---

### Circuit lab (Admin)

✨ **New on 2026-10-06.** Controller: `CircuitLabAdminController` (`ElectroWorld/Controllers/Tutoring/CircuitLabAdminController.cs`, route `api/admin/circuit-lab`), backed by `TutoringBL/Services/CircuitLab/CircuitCatalogueAdminService.cs` and `CircuitLabAdminService.cs`. DTOs: `TutoringBL/DTOs/CircuitLabDtos.cs`. The circuit lab's fault **catalogue**, the codes the simulator sends that the catalogue does not know, the recorded **attempts**, and what goes wrong over time.

- **Auth:** roles: `Admin` (**Platform admin only**, on every endpoint — `[Authorize(Roles = AppRoles.Admin)]`). The catalogue is global (one entry is prompt text for every learner on every track), and attempts carry no university or track to scope a University admin by. A University admin, a parent or a learner gets **403**. A code or an attempt that does not exist is a 404.
- **Headers / language:** `Authorization: Bearer <accessToken>`, `Content-Type: application/json` on bodies. Not localized. Bodies use **the envelope** (unlike the other tutoring endpoints); failures are mapped by result code.
- Learners appear **by id only**.

#### The catalogue

`GET /api/admin/circuit-lab/catalogue` — every entry, active and retired, ordered by code, with how often each was recorded.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "version": "9f2c41d07a3b5e18",
    "items": [
      {
        "code": "led_too_bright",
        "modelDescription": "An LED is driven with more current than it is rated for, so it glows too brightly and will fail.",
        "labelAr": "اللمبة منوّرة زيادة عن اللزوم — التيار فيها كبير",
        "labelEn": "The LED is too bright: too much current.",
        "concept": "current limiting",
        "severity": "High",
        "isActive": true,
        "occurrences": 0,
        "createdAt": "2026-10-05T09:00:00",
        "updatedAt": "2026-10-05T09:00:00"
      }
    ]
  }
}
```

| Field | Meaning |
|---|---|
| `version` | What learners' apps currently see (`X-Circuit-Catalogue-Version` on [`GET /api/tutoring/circuit-errors`](#circuit-error-catalogue)): 16 lower-case hex characters, a hash of the active entries. |
| `items[].modelDescription` | English text **the model reads** — prompt text, written as a plain description of the fault. |
| `items[].labelAr` / `labelEn` | Shown to learners. |
| `items[].concept` | What the fault exercises; a value `concept` on circuit-hints accepts. |
| `items[].severity` | `Low` \| `Medium` \| `High`; weighs the fault in the lab-mission score. |
| `items[].isActive` | `false` = retired: the simulator stops getting it and a hint request that sends it treats it as unknown. |
| `items[].occurrences` | Recorded faults that reference this code. Above 0, delete retires it instead. |

`GET /api/admin/circuit-lab/catalogue/{code}` — one entry (`data` = one item as above). The code is matched in any spelling (normalized). **404** `كود الخطأ {code} غير موجود`.

#### Add a catalogue entry

`POST /api/admin/circuit-lab/catalogue` — body `CircuitErrorTypeWriteDto`:

| Field | Type | Required | Rules |
|---|---|---|---|
| `code` | string | yes (create only) | Lower-case English letters, digits and `_`, not starting or ending with `_`, at most 40 — exactly what the simulator will send. It must already be in that form (it is trimmed and lower-cased, never otherwise rewritten). |
| `modelDescription` | string | yes | At most 500, English: what the AI is told the fault is. |
| `labelAr` / `labelEn` | string | yes | At most 200 each. |
| `concept` | string | yes | At most 100. |
| `severity` | string | yes | `Low` \| `Medium` \| `High`. |
| `isActive` | bool | no | Default `true`. |

```json
{ "code": "led_too_bright", "modelDescription": "An LED is driven with more current than it is rated for, so it glows too brightly and will fail.", "labelAr": "اللمبة منوّرة زيادة عن اللزوم — التيار فيها كبير", "labelEn": "The LED is too bright: too much current.", "concept": "current limiting", "severity": "High" }
```

- **Success:** `200`, message `تمت إضافة كود الخطأ`, `data` = the entry (`occurrences: 0`). Takes effect at once on this server, within `Tutoring:CircuitCatalogueCacheSeconds` (300) on the others.
- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | Body missing, or a required text field missing or blank. | `بيانات الطلب غير صحيحة في الحقول: LabelAr` |
| 400 | `code` missing. | `كود الخطأ مطلوب` |
| 400 | `code` not in canonical form or too long. | `كود الخطأ لازم يكون حروف إنجليزي صغيرة وأرقام و _ بس، ولا يبدأ أو ينتهي بـ _، ولا يتجاوز 40 حرف` |
| 400 | A text too long (or blank). | `وصف الخطأ للنموذج لا يتجاوز 500 حرف` / `الوصف بالعربي مطلوب` / `الوصف بالإنجليزي لا يتجاوز 200 حرف` / `المفهوم لا يتجاوز 100 حرف` |
| 400 | Unknown severity. | `درجة الخطورة لازم تكون Low أو Medium أو High` |
| 409 | The code exists (re-activate a retired one with PUT). | `{"success":false,"message":"كود الخطأ open_circuit موجود بالفعل (لو متقفل، فعّله بالتعديل)","code":"Conflict"}` |
| 409 | Two admins added it at the same moment. | `كود الخطأ open_circuit موجود بالفعل` |

#### Edit a catalogue entry

`PUT /api/admin/circuit-lab/catalogue/{code}` — the same body; **every field but `code` is replaced** (`code` in the body is ignored). `isActive` is optional and **kept when omitted**; `false` retires the code, `true` brings it back.

- **Success:** `200`, message `تم تعديل كود الخطأ`, `data` = the entry.
- **Errors:** the field errors above (400); 404 `كود الخطأ {code} غير موجود`.

#### Delete (or retire) a catalogue entry

`DELETE /api/admin/circuit-lab/catalogue/{code}` — a code no recorded fault references is **deleted**; one that attempts reference is **deactivated** instead, so the history keeps meaning what it meant.

```json
{ "success": true, "message": "الكود مستخدم في محاولات سابقة، فاتقفل بدل ما يتحذف", "data": { "code": "reversed_polarity", "deleted": false, "deactivated": true } }
```

The message is `تم حذف كود الخطأ` when it was deleted (`deleted: true`, `deactivated: false`).

- **Errors:** 404 `كود الخطأ {code} غير موجود`.

#### Unknown codes

`GET /api/admin/circuit-lab/unknown-codes?page=&pageSize=` — codes the simulator sent that the catalogue does not know, **most recently seen first**. One row per (normalized code, client version). Paged: `page` from 1, `pageSize` 1–100 (default 20), out-of-range values clamped.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "items": [ { "code": "led_too_bright", "clientVersion": "sim-2.4.1", "firstSeenAt": "2026-10-03T08:11:00", "lastSeenAt": "2026-10-05T09:40:12", "seenCount": 57, "catalogueStatus": "Missing" } ],
    "page": 1,
    "pageSize": 20,
    "totalCount": 1
  }
}
```

| Field | Meaning |
|---|---|
| `clientVersion` | The build that sent it (`clientVersion` on circuit-hints); absent when the requests carried none. |
| `seenCount` | How many times. |
| `catalogueStatus` | `Missing` (add it), `Inactive` (it was retired but is still being sent), `Active` (added since — nothing left to do). |

Rows not seen within `Tutoring:CircuitAttemptRetentionDays` (180) are purged.

- **Errors:** 400 (framework) for a non-numeric `page` / `pageSize`.

#### Recorded attempts

`GET /api/admin/circuit-lab/attempts?learnerId=&code=&concept=&from=&to=&resolved=&page=&pageSize=` — recorded circuit attempts, **newest first**, with each fault and whether it was fixed. Every filter is optional:

| Name | Type | Rules |
|---|---|---|
| `learnerId` | GUID | One learner's attempts. |
| `code` | string | Attempts that reported this code (any spelling). |
| `concept` | string | Attempts whose concept equals this (case-insensitive). |
| `from` / `to` | date (`yyyy-MM-dd`) | UTC days, inclusive. |
| `resolved` | bool | `false`: at least one fault (of `code`, when given) is unresolved. `true`: all of them are resolved. |
| `page` / `pageSize` | int | From 1; 1–100, default 20; clamped. |

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "items": [
      {
        "id": 4012,
        "learnerId": "5f0c6a3e-9a51-4d4e-9b8e-3c1f2a7d9e10",
        "concept": "polarity",
        "hintsGiven": true,
        "clientVersion": "sim-2.4.1",
        "createdAt": "2026-10-05T09:58:40",
        "errors": [ { "code": "reversed_polarity", "position": 1, "resolved": true, "resolvedAt": "2026-10-05T10:02:11", "resolvedBy": "Learner", "hintGiven": true } ]
      }
    ],
    "page": 1,
    "pageSize": 20,
    "totalCount": 1
  }
}
```

`errors[]` fields are those of [Report fixed circuit faults](#report-fixed-circuit-faults).

- **Errors:** 400 `تاريخ البداية بعد تاريخ النهاية`; 400 `كود الخطأ غير صالح` (a `code` that normalizes to nothing); 400 (framework) for a malformed GUID, date, bool or number.

#### Analytics

`GET /api/admin/circuit-lab/analytics?from=&to=&top=` — what goes wrong in the lab over a date range. `from` / `to` are UTC days, inclusive (`yyyy-MM-dd`); default the last 30 days; **at most 92 days**. `top` (1–50, default 10, clamped) caps each ranked list.

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "from": "2026-09-06",
    "to": "2026-10-05",
    "totals": { "attempts": 812, "errors": 1290, "learners": 214, "resolved": 701, "resolvedByLearner": 388, "resolvedInferred": 313, "resolutionRate": 0.543, "resolutionRateWithHints": 0.611, "resolutionRateWithoutHints": 0.402 },
    "mostCommonErrors": [ { "code": "reversed_polarity", "concept": "polarity", "severity": "Medium", "occurrences": 301, "learners": 122, "resolved": 170, "resolutionRate": 0.565 } ],
    "mostProblematicConcepts": [ { "concept": "polarity", "errors": 301, "unresolved": 131, "attempts": 290, "learners": 122, "unresolvedRate": 0.435 } ],
    "mostRepeated": [ { "learnerId": "5f0c6a3e-9a51-4d4e-9b8e-3c1f2a7d9e10", "code": "reversed_polarity", "occurrences": 6, "unresolved": 2, "firstSeenAt": "2026-09-20T15:01:00", "lastSeenAt": "2026-10-04T16:22:00" } ],
    "perLearner": [ { "learnerId": "5f0c6a3e-9a51-4d4e-9b8e-3c1f2a7d9e10", "attempts": 14, "errors": 21, "distinctCodes": 5, "unresolved": 4, "lastAttemptAt": "2026-10-04T16:22:00" } ],
    "daily": [ { "date": "2026-10-05", "attempts": 31, "errors": 44, "learners": 19 } ]
  }
}
```

| Field | Meaning |
|---|---|
| `totals` | Attempts, faults (`errors`), learners, faults fixed (`resolved` = `resolvedByLearner` + `resolvedInferred`), and the resolution rate (0–1, 3 decimals; 0 when there were no faults) overall, **with** hints and **without** them — the hint-effectiveness signal. |
| `mostCommonErrors` | Codes by occurrences. `concept` / `severity` absent for a code no longer in the catalogue. |
| `mostProblematicConcepts` | Catalogue concepts by unresolved faults, then by faults. |
| `mostRepeated` | The same learner hitting the same code at least twice, most repeats first. |
| `perLearner` | Learners by faults. |
| `daily` | One bucket per UTC day of the range, zeros included. |

- **Errors:**

| Status | When | Example |
|---|---|---|
| 400 (framework) | `from` / `to` / `top` malformed. | `بيانات الطلب غير صحيحة في الحقول: from` |
| 400 | `from` after `to`. | `تاريخ البداية بعد تاريخ النهاية` |
| 400 | More than 92 days. | `{"success":false,"message":"أقصى مدة للتقرير 92 يوم","code":"Validation"}` |
| 401 / 403 | No valid token / not the Platform admin. | — |

---

## Real-time updates (SignalR)

✨ **New in this release.**

**Endpoint:** `/hubs/learner` (SignalR). **Authenticated**, same JWT as the REST API.

**Why it exists.** A submission now returns before the AI has written its hints or graded its essays. Without a push, the only way to find out they were done was to ask every couple of minutes — a battery-expensive guess that is usually wrong in both directions. The hub tells the app the moment the work lands.

**It is one-way.** The hub only sends; it never takes a command. Everything it announces also has an ordinary endpoint, so a dropped connection can only ever cost a notification, never a result.

### Connecting

The handshake cannot send an `Authorization` header over a browser WebSocket, so the hub — **and only the hub** — also accepts the token in the query string:

```
wss://<host>/hubs/learner?access_token=<accessToken>
```

The SignalR Dart/JS clients do this for you when you supply an access-token factory. Each connection joins a group named after the caller's own user id, taken from the token: a client cannot ask to listen to anybody else.

### Messages

| Method | Payload | What to do |
|---|---|---|
| `hintsReady` | `{ attemptId, hintsStatus, endpoint }` | The hints for that attempt's wrong answers are written. Fetch [`GET /api/quiz-attempts/{attemptId}/retry-questions`](#get-retry-questions). |
| `essaysGraded` | `{ attemptId, gradedCount, pendingCount, endpoint }` | Essay grades landed. Refresh [`GET /api/quiz-attempts/{attemptId}/result`](#get-saved-result-recovery-and-essay-polling). |
| `rewardsChanged` | `{ sparksBalance, sparksEarned, currentStreakDays, freezesAvailable, streakExtendedToday, freezesSpent, message, endpoint }` | Refresh the reward bar (from the payload, or from [`GET /api/gamification/me`](#my-sparks-streak-and-inventory), which is `endpoint`). ✨ **Sent since 2026-10-07** by `GamificationBL/Services/LearningRewardsService.AnnounceAsync` after **every reward grant that paid something** — reward lines, or freezes spent — whoever triggered it: a lesson completion, a quiz submit, placement, a level-skip pass, a game, including rewards granted by background work. A replayed activity that pays nothing sends nothing, and a failed push never fails the reward. `message` is the reward lines' messages joined with `" · "` (`null` when only freezes were spent). The screen that caused the reward already has the same numbers in its response's `rewards`; the push is for the learner's other screens and devices. (`Tests/Integration.Tests/RewardsNotificationTests.cs`.) |
| ✨ `importStatusChanged` | `{ importId, status, error, endpoint }` | **Admin dashboard.** An import changed status in the background. Refresh [`GET /api/admin/imports/{importId}`](#the-preview) (that is `endpoint`). Sent only to the admin who **started** the import (`SignalRLearnerNotifier.ImportStatusChangedAsync`): by `ImportProcessor` when reading ends (`ReadyForReview`, or `Failed` with `error`); ✨ by `DriveFetcher` when a Drive import's download ends (`Queued`, or `Failed` with `error`); ✨ and after an automatic Drive sync's approval (`Approved`, or `ReadyForReview` with the reason in `error` when it could not be approved). Not sent for approve or cancel requested from the dashboard. |
| ✨ `driveChangesDetected` | `{ sourceId, folderName, pendingChanges, endpoint }` | **Admin dashboard.** The daily check of a connected [Google Drive folder](#import-from-google-drive-admin) found `pendingChanges` new or changed files. `endpoint` is `/api/admin/drive-sources/{sourceId}/check` — call it (POST) to see the list, then [import](#import-the-folder). Sent by the `DriveSyncWorker` (`DriveSourceService.RunDueSyncsAsync` → `SignalRLearnerNotifier.DriveChangesDetectedAsync`) to the admin who **connected** the folder, only for a `Manual` folder with `dailyNotification: true`, at most about once every 20 hours, and not while an import of that folder is still in progress. |

Every payload carries `endpoint`: the REST call that returns the same information. Use it rather than trusting the payload alone.

```json
{ "sparksBalance": 150, "sparksEarned": 5, "currentStreakDays": 4, "freezesAvailable": 1, "streakExtendedToday": true, "freezesSpent": 0, "message": "‏+5 شرارة لإنهاء الدرس", "endpoint": "/api/gamification/me" }
```

```json
{ "importId": 7, "status": "ReadyForReview", "error": null, "endpoint": "/api/admin/imports/7" }
```

```json
{ "sourceId": 3, "folderName": "Electric Circuits 1", "pendingChanges": 2, "endpoint": "/api/admin/drive-sources/3/check" }
```

All five method names live in `LearnerHubEvents` (`ElectroWorld/Realtime/LearnerHub.cs`): `hintsReady`, `essaysGraded`, `rewardsChanged`, `importStatusChanged`, `driveChangesDetected`.

Hub payloads are serialized by SignalR's own JSON protocol, which `Program.cs` does not configure (`AddSignalR()` with defaults): property names are camelCase like the REST API, but **unlike the REST API a `null` is written**, so `error` arrives as `null` rather than absent on success.

✨ **The hub is not only for learners.** Despite its name, `/hubs/learner` accepts any authenticated user and groups connections by the token's user id, so the Admin dashboard connects to it exactly like the app does (with `?access_token=` from a browser) to receive `importStatusChanged` and `driveChangesDetected`.

### What a client must still do

**Treat the hub as an optimisation, never as the source of truth.** A push is missed whenever the app is backgrounded, offline, reconnecting, or simply started after the work finished.

- Always **re-read the relevant endpoint when a screen opens**, and on pull-to-refresh.
- Keep polling as the fallback while `pendingEssayQuestions > 0` or `hintsStatus == "Pending"`, just at a relaxed cadence (1–2 minutes) rather than an aggressive one.
- Nothing is lost by ignoring the hub entirely: every state it announces is reachable from REST.

---

## Typical frontend flows

**First run.** ⚠️ Two steps changed shape.
1. `POST /api/auth/guest` or `/register` → tokens.
   - ✨ If `accountTypeRequired` is `true`: show "Child or University Student" and `PUT /api/users/me/account-type`. A university student then follows **A university student's first run** below instead of step 2.
2. ✨ `GET /api/content/learner-type` → the chooser. Child, or university student + which course. `PUT /api/content/learner-type` saves it. **Placement cannot start before this** — there is nothing to place them within.
3. `GET /api/placement` → `Required` (or `TrackNotChosen` if step 2 was skipped) → `POST /api/placement/start`.
4. ✨ **Loop:** show the stage's `questions`, then `POST /api/placement/attempts/{id}/stages/{n}/answer`, until `isComplete`. About six stages, ≤ 20 questions.
5. `result.levelId` is where to start them. **The levels the test probed and passed are already marked complete** (`result.lessonsCompleted`), so the map reads as done and the lesson gate lets them straight in.
6. Placement rewards land through the normal reward path (+20 Sparks, streak = 1) — read them from `GET /api/gamification/me`, or from the ✨ `rewardsChanged` push that follows.

**A university student's first run.** ✨
1. Sign in → `accountTypeRequired: true` → `PUT /api/users/me/account-type` with `UniversityStudent` (once; only Support can change it).
2. `GET /api/academics/me` → no `profile` yet.
3. `GET /api/academics/universities` → `…/universities/{id}/faculties` → `…/faculties/{id}/years` → (only if `hasDepartments`) `…/years/{id}/departments` → `PUT /api/academics/me/profile`.
4. `GET /api/academics/years/{id}/subjects?departmentId=` → pick a subject.
5. `GET /api/academics/subjects/{id}/references` → ask only the questions whose lists have more than one entry (source type, academic year, instructor) → `PUT /api/academics/me/subjects/{id}` with `referenceId`.
6. `GET /api/content/chapters?trackId={subjectId}` → the chapter map; open the chosen reference's tab. From here it is the same lesson / quiz / level-skip loop as below.
7. Next launches: `GET /api/academics/me` → `current` → straight to the chapter map. If `isAvailable` is `false`, keep showing the progress and offer to choose again.

**Images.** ✨ Every `/uploads/...` URL needs `Authorization: Bearer <accessToken>` — in Flutter pass `headers` to `Image.network` (or `httpHeaders` to a cached-image widget). See [Protected media](#protected-media).

**Importing a course (Admin dashboard).** ✨
1. `POST /api/admin/imports` (multipart, `acknowledgeRights=true`, `universityId` or `trackId`, the files and their `paths`) → `status: "Queued"`.
2. Wait for `importStatusChanged` on `/hubs/learner` (or poll `GET /api/admin/imports/{id}`) → `ReadyForReview` or `Failed`.
3. Review side by side: `GET …/{id}` (preview), `…/files/{fileId}/original` (the PDF), `…/files/{fileId}/pages/{n}` (text + word boxes), `…/questions`. Fix with the file, chapter and question edits.
4. `POST …/{id}/approve` → Draft subjects, references, chapters, lessons, inactive quizzes.
5. Publish: the lessons (✨ a chapter at a time with `PATCH /api/content/levels/{levelId}/lessons/publish`, or one by one with `PATCH /api/content/lessons/{id}/publish`), and, when new, the reference and the subject (`PATCH /api/admin/academics/references/{id}/status`, `…/subjects/{id}/status` with `Published`). Check `isVisibleToStudents` on the subject.

**A child stuck on a lesson.** ✨
1. `POST /api/tutoring/ask` with the question **and `lessonId`** — the lesson's text is what makes the answer good.
2. Branch on `outcome`, not the status code. `Refused` is the tutor answering, not a failure.
3. For something bigger, `POST /api/tutoring/conversations` opens a dialogue: loop `.../answer` while `status == "Active"`.

**A lesson.**
1. `GET /api/content/levels/{levelId}/access` → draw the list with padlocks.
2. Open an unlocked lesson: `GET /api/content/lessons/{id}` (403 means it is locked — you should not have offered it).
3. `POST /api/content/lessons/{id}/progress` when finished → `rewards` (+5 Sparks, streak advanced).
4. `GET /api/quizzes/for-lesson/{id}` → the card → `POST /api/quiz-attempts?quizId=` → answer → `submit`.
5. Passing the quiz unlocks the next lesson.

**A wrong answer.**
1. `submit` → `wrongAnswers > 0`, `hintsStatus: "Pending"`.
2. Wait for `hintsReady`, or just wait for the child to tap "try again".
3. `GET /api/quiz-attempts/{id}/retry-questions` → show the mistakes with their hints. `notice` explains any question that has since been removed.
4. `POST /api/quiz-attempts?quizId=&previousAttemptId=` → render from **that** response → `submit`.

**Skipping a level the child already knows.**
1. `GET /api/level-skip/{levelId}` → `Available`, with the terms.
2. Show the terms, get a deliberate confirmation (it is timed).
3. `POST /api/level-skip/{levelId}/start` → run the countdown from `expiresAt`.
4. `submit` → `result.levelSkip.passed` → the level's lessons are complete and the next level is open.

**Protecting a streak.**
1. `GET /api/gamification/me` → `streakSafeForDays: 0` → warn the child.
2. `GET /api/gamification/shop` → `canAfford` on `streak_freeze`.
3. `POST /api/gamification/shop/{itemId}/purchase` → it sits in the inventory.
4. Next time they miss a day, it is spent automatically and `rewards.freezesSpent` on their next activity says so.

---

## Changes in this release (breaking for clients)

Ordered by how likely they are to break an existing client.

### 1. Placement is adaptive, staged, and per track

Three changes that arrive together:

* **`POST /api/placement/start` returns ONE stage**, not the whole test, and there is a new `POST /api/placement/attempts/{id}/stages/{n}/answer` to loop on. The old flow asked 4 questions per level — 160 for a forty-level track — which nobody finishes. It is now ~6 stages and a hard `maxQuestions` cap of 20.
* **A placement attempt can no longer be started or submitted through `/api/quiz-attempts`.** Both return 400 pointing at the placement endpoints.
* **A track must be chosen first.** `GET /api/placement` returns the new status `TrackNotChosen` until the learner has been through `GET`/`PUT /api/content/learner-type`. Existing learners with progress were enrolled in the seeded "kids" track by migration 006, so they are unaffected.

`result.levels[]` now lists only the levels the test **probed**, plus the placed one — not every level. Read the new `probed` flag. Any placement test in progress when 006 runs is abandoned; the learner starts a fresh, short one.

### 2. `null` fields are omitted from responses

An optional field with no value is now **absent** from the JSON instead of present as `null`. Treat an absent key exactly as you treated `null`. Dart's `json['x']` already returns `null` for a missing key, so subscript access is unaffected; generated models with non-nullable fields, `containsKey` checks and `!`-assertions need relaxing. Collections are still always written.

### 3. `submit` takes `answers`, not `mistakes`

`POST /api/quiz-attempts/{id}/submit` renamed the request list. An un-migrated client gets `400 "يجب الإجابة على كل أسئلة الاختبار…"` listing every MCQ/TF question, because a missing list binds as empty.

### 4. `retryQuestions` left the result

Both `submit` and `GET …/result` dropped it. Fetch [`GET /api/quiz-attempts/{attemptId}/retry-questions`](#get-retry-questions) instead. A fresh submission reports `hintsStatus: "Pending"`.

### 5. `GET /api/quizzes/for-lesson/{lessonId}` dropped `questions`

It is a summary now (`totalQuestions`, `totalPoints`). Render the quiz from `POST /api/quiz-attempts`, which is the only place the questions are frozen.

### 6. Validation errors use the envelope

`ValidationProblemDetails` (`title`/`status`/`errors`, no `success`) is gone. Model-binding 400s now return `{ success, message, data }` like every other error. If you special-cased that shape, delete the special case.

### 7. `placement.levels` no longer lists every level

It used to omit levels with no placement questions, which handed the app a ladder with missing rungs. Now that placement is adaptive it lists only the levels the test actually **probed**, plus the placed one — listing forty with zeros would suggest the learner failed thirty-nine, when the search simply never asked. Read `probed` and `assessed`.

### 8. Lesson access is gated

`GET /api/content/lessons/{id}` returns **403** for a `Child` who has not passed the previous lesson's quiz. Call [`GET /api/content/levels/{levelId}/access`](#level-access-the-whole-lesson-list-at-once) to draw the list correctly and avoid offering a locked lesson at all. Admins and parents are not gated.

✨ **On a university track the gate runs per chapter source.** A level there is a chapter taught three ways — book, section, lecture — so lesson 3 of the book is unlocked by lesson 2 of the book, and the first lesson of *each* source is open. There is also a new access reason, `ChapterAlreadyComplete`: the chapter is finished by another route, so the lesson is open for revision but not required. Existing clients keep working — a track that does not use chapters behaves exactly as before — but a client that assumes one linear queue per level will draw the wrong padlocks on a university course. See [Chapters](#chapters-university-tracks).

### 9. A new quiz is a draft (Admin dashboard)

`POST /api/quizzes` returns `isActive: false`. Publishing is a separate call, and publishing now retires the incumbent automatically — the "stop the old quiz first" prompt should be removed, and a 409 there now only means two admins clicked at the same instant.

### 10. Starting an attempt resumes instead of duplicating

A second `POST /api/quiz-attempts` for the same quiz returns the attempt that is already open, with `resumed: true`, rather than creating an orphan.

### 11. Enum-shaped strings are case-insensitive

`quizType`, `questionType`, `difficulty` and friends now accept any casing. Responses still carry the canonical spelling, which is what to compare against. Nothing breaks; requests that used to fail now succeed.

### 12. Uploaded images require the access token

`GET /uploads/...` answers **401** without `Authorization: Bearer <accessToken>`. The URLs are unchanged; add the header to every image request. ✨ Since 2026-10-07 an image a lesson shows is served only to someone who may open that lesson (404 otherwise). See [Protected media](#protected-media).

### 13. Drafts are invisible, and published lessons cannot be deleted

Lessons are `Draft` / `Published` / `Hidden`. Learners (and anyone who does not manage a lesson) no longer receive drafts or hidden lessons: the lesson list leaves them out and the lesson detail is a 404. `GET /api/content/levels` lists only levels with a published lesson. Deleting a lesson that was ever published or that a learner started, or a level with learner progress, is a **409** — hide or archive instead.

### 14. Content "not found" on writes is a 404

Creating, updating, publishing, deleting or swapping a missing (or out-of-scope) level, lesson or content item now answers **404** instead of 400.

### 15. Account types and age ranges

Every learner account chooses `Child` or `UniversityStudent` once (`accountTypeRequired` in `AuthResponse` and `GET /api/users/me`). Age limits follow the type (6–15 / 16+, 6–100 before a choice) instead of the old 7–18.

### 16. Level skip needs a full paper; circuit hints need catalogue codes

The level-skip challenge is `Unavailable` unless the level's published lessons supply the whole question count. `POST /api/tutoring/circuit-hints` ignores unknown `errors[].code` values and rejects a request made only of them.

### 17. Every failure has a `code`; 401 and 403 have a body (2026-10-07)

Every error envelope now carries a machine-readable `code` ([Error codes](#error-codes)) — switch on it instead of the Arabic `message`. Token and role failures (401 / 403) carry the envelope (`Unauthorized` / `Forbidden`). Both are additive for a client that decides on the status code. The `data` key of a failure may be absent or `null`: treat both the same.

### Additions that break nothing

Gamification (`/api/gamification`), **AI tutoring** (`/api/tutoring` — ask, dialogues, circuit hints, project help, home cards, game suggestion), the **learner-type chooser and tracks** (`/api/content/learner-type`), the **chapter map and the self-declared chapter skip** (`/api/content/chapters`), the level-skip challenge (`/api/level-skip`), `GET /api/quizzes/for-level/{levelId}`, the lesson-access endpoints, idempotent reorder endpoints for levels/lessons/contents/questions/options, the atomic `PATCH /api/questions/{id}/correct-option`, the SignalR hub at `/hubs/learner`, and a `rewards` object on submit and lesson-completion responses. The `swap-order` endpoints still work but are deprecated. ✨ Since 2026-10-05 also: the account-type endpoints, the university journey (`/api/academics`) and its admin side (`/api/admin/academics`), content import (`/api/admin/imports`), level admin list and archive, games (`/api/games`), past tutoring dialogues, the circuit-error catalogue, the AI spend report, `seams` on the AI status, and the `importStatusChanged` hub event — see the [Changelog](#changelog--2026-10-05).

**The dual AI architecture needs no client changes at all.** Tutoring now runs over two interchangeable model paths with automatic failover between them, and every learner-facing response has the same shape whichever one answered — there is no field that says which. Only the admin status endpoint exposes it (`provider`, `failoverProvider`, `circuitState`, `consecutiveFailures`). Being invisible is the point: a learner whose request crossed a dead service and was answered by the other path sees an answer, not an error.

---
