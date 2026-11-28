# Content Import

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-07
> **Spec:** 5.2 import pipeline (upload → security checks → structure reading and matching → text extraction → chapter splitting → question extraction → editable preview with split-screen → approve as Draft). Import v2 (migration 017, 2026-10-06): Arabic reading order, OCR of scanned pages (12.3), resumable uploads, AI-generated questions (phase 3), quiz retry, and Google Drive as a source.

## Why

Typing a university course in by hand (subject, references, chapters, lessons, questions) takes days per subject. An admin already has the material as PDFs: the book, the Doctor's slides, the TA's section sheets. The import reads those files and proposes the whole structure. The admin reviews it next to the original pages, fixes what the machine got wrong, and approves.

Approval only ever creates **Draft** content. Nothing an import does is visible to a student until an admin publishes it (see [Draft publishing](draft-publishing-and-visibility.md)).

Import v2 closed the gaps the first version listed. Arabic PDFs now read in the right order. Scanned pages are read by OCR. Uploads of any size arrive in resumable chunks. The admin can ask for AI-generated questions next to the printed ones. A failed quiz step is retried. A Google Drive folder can be the source (see [Google Drive import](google-drive-import.md)).

## Who can do what

| | Platform admin | University admin |
|---|---|---|
| Import into a university | every university | own university only |
| Import into the kids track | yes | no (404) |
| See, edit, approve, cancel an import, retry its quizzes | every import | imports of their own university |
| Download an original PDF | yes | own university's imports |
| Resumable upload (open, send, complete, abort) | own uploads only | own uploads only |
| Connect and import a Drive folder | see [Google Drive import](google-drive-import.md) | same, own university only |
| Students | no access to any import endpoint (403) | |

An import that belongs to another university reads as **404**, the same as one that does not exist. That is the rule for the whole university structure (see [University structure](university-structure.md)).

A resumable upload belongs to the admin who opened it. Any other admin, a Platform admin included, gets 404 for it.

## How it works

```
POST /api/admin/imports ──────────────────┐
POST …/uploads/{id}/complete ─────────────┤
                                          ▼
Drive import ──► Fetching ──(worker)──► Queued ──(worker)──► Processing ──► ReadyForReview ──(approve)──► Approved
                    │                                            │                │
                    └──► Failed                                  └──► Failed      └──(cancel)──► Cancelled
```

`Fetching` exists only for a Drive import, while its files are downloaded in the background. Every other import starts at `Queued`.

### 1. Upload (request thread, returns at once)

`ImportService.CreateAsync`:

1. **Rights.** `acknowledgeRights=true` is required. Who acknowledged and when is stored on the import (`RightsAcknowledgedAt`, `CreatedByUserId`).
2. **Target and scope.** One of these is required:
   - a university, optionally narrowed to a faculty, year and department;
   - a `trackId`, which is a known subject or the kids track.

   Every id is checked against the admin's scope. The import's `UniversityId` is taken from the subject when a `trackId` is given, so the import is visible to exactly the admins who can see that subject.
3. **Limits.** File count, total bytes, and for a ZIP the expanded bytes and compression ratio are all limited (see Configuration).
4. **Type from content.** A file is a PDF because it starts with `%PDF-`, and a ZIP because it starts with `PK\x03\x04`. The extension and the client's Content-Type are ignored. A file that is not a PDF is kept in the list as **Skipped** with its reason.
5. **ZIP safety** (`UploadInspector.InspectZip`). The ZIP's directory is checked before anything is extracted. Any of the following rejects the **whole** upload, because none of them happens by accident:
   - an entry path that leaves the upload (`../`, absolute paths, drive letters);
   - too many entries;
   - too many expanded bytes;
   - an entry with a decompression-bomb ratio.

   During extraction, the byte budget is enforced on the bytes actually written, not on the sizes the ZIP declares.
6. **Storage.** Originals go to `{Media:RootPath}/originals/{import guid}/{file guid}.pdf`, with a SHA-256 hash of each. The path the admin uploaded is kept separately (`RelativePath`), so two files with the same name never collide. They are never under `/uploads`, so a student can never fetch the book (see [Protected media](protected-media.md)).
7. **Placement from the path** (`ImportPathParser`). The file's path inside the upload says where it goes:

   ```
   [University/Faculty/Year/Department/] Subject / Books|Slides|Sections / Reference folder / file.pdf
   ```

   - The **type folder** is the anchor. It accepts English or Arabic names: Books / كتب, Slides / Lectures / محاضرات, Sections / سكاشن.
   - The folder before it is the **subject**. The folder after it is the **reference**, whose name carries the year and instructor: `Circuit Analysis (2026, Dr Ahmed Samy)` or `2027 - م. سارة علي`.
   - Instructor markers: `Dr` / `Prof` / `د.` / `دكتور` mean **Doctor**. `Eng` / `TA` / `م.` / `مهندس` / `معيد` mean **TA**.
   - The form fields (`subjectTitle`, `sourceType`, `referenceTitle`, `academicYear`, `instructorName`, `instructorRole`) fill in whatever the path did not say. That is how a single loose PDF gets placed.
8. **Options.** `chapterCount`, `lessonPages` (default 4), `extractImages` (default true) and `generateQuestions` (default false, see step 2.5) are stored on the import.

### 1b. Resumable upload (large files)

The multipart endpoint makes ASP.NET buffer the whole body to disk before any check runs. For a scanned book or a whole course, `ImportUploadService` takes the file in chunks instead, written straight to private storage:

1. **Open.** `POST /api/admin/imports/uploads` with `{ fileName, totalBytes }`. A size above `Import:MaxUploadMegabytes` is refused (400) before a byte is sent: `"حجم الرفع أكبر من المسموح (300 ميجا)"`. The answer has the upload `id`, `receivedBytes`, `chunkBytes` (`Import:UploadChunkMegabytes`), `status` (`Open`) and `expiresAt`.
2. **Send.** `PUT /api/admin/imports/uploads/{id}?offset=N`, body the raw bytes as `application/octet-stream`, at most `chunkBytes`. The chunk is written at that offset into `{Media:RootPath}/originals/uploads/{id}.part`.
   - `offset` must equal `receivedBytes`. Anything else is 409, and the message names the offset expected: `"الجزء لازم يبدأ من {receivedBytes} — كمّل من آخر جزء اتسجل"`. A chunk sent twice (a retry after a lost response) gets this 409, so nothing is written twice or out of order.
   - The counter moves through a conditional update on the offset. If two copies of the same chunk race, only one moves it, and the other gets 409 `"الجزء ده اتسجل قبل كده"`.
3. **Resume.** After a dropped connection, `GET …/uploads/{id}` returns `receivedBytes`. The client continues from there, so a drop costs one chunk.
4. **Complete.** `POST …/uploads/{id}/complete` with the usual import fields as JSON (`CreateImportRequest`). It is 409 until every byte has arrived.
   - The upload is claimed first, by closing it in one conditional update. Of two completes at once (a double tap, a retried request), one creates the import and the other gets 409 `"الرفع ده اتقفل"`. A file never becomes two imports.
   - The finished file then goes through `ImportService.CreateAsync`, so it gets every check a normal upload gets: rights, scope, type from the bytes, ZIP safety, limits, SHA-256.
   - If the import cannot be created (a refused field, an error), the upload is reopened, so the admin can fix the request and complete again.
   - On success the upload is `Complete` and records `importId`, and the `.part` file is deleted. The import keeps its own copy.
5. **Abort or expire.** `DELETE …/uploads/{id}` marks it `Expired` and deletes its bytes. An upload not completed within `Import:UploadSessionHours` is expired the same way by `ImportProcessingWorker` (`ImportUploadService.ExpireAsync`, up to 100 per tick).

One upload carries one file. A folder has to be zipped first.

### 2. Processing (background, `ImportProcessor` + `ImportProcessingWorker`)

On every tick (`Import:ProcessingIntervalSeconds`), `ElectroWorld/BackgroundJobs/ImportProcessingWorker.cs` does the following:

- It runs `DriveFetcher.FetchNextAsync` (Drive imports, see [Google Drive import](google-drive-import.md)) and then `ImportProcessor.ProcessNextAsync`, in a fresh scope each round, until neither finds work.
- It then runs `ImportProcessor.RetryFailedQuizzesAsync` (step 5) and `ImportUploadService.ExpireAsync` (step 1b).

The processor claims one queued import at a time, using a conditional update so that two API instances never take the same import. An import left in `Processing` for longer than `Import:StuckProcessingMinutes` (default 30) is taken to be abandoned by a crashed instance and is requeued. Its partial rows are removed when it is picked up again.

For each PDF:

1. **Text** page by page, in reading order (`ContentBL/Import/PdfReader.cs`, PdfPig, Apache-2.0).
   - **Arabic pages are rebuilt from glyph positions** (`ContentBL/Import/BidiText.cs`). A PDF may store right-to-left text in visual order, which a left-to-right extractor reads as reversed words. So a page with any Arabic letter is rebuilt from where each glyph is drawn, not from the order it was stored in:
     - glyphs are grouped into lines by baseline, top to bottom;
     - a line is right-to-left when it has more Arabic glyphs than Latin ones;
     - a line is split into words at spaces and gaps;
     - an Arabic word reads right to left, and a number (Arabic-Indic digits included) or a Latin word reads left to right;
     - the words of a right-to-left line are ordered right to left;
     - presentation forms (U+FB50–U+FEFF) are folded back to ordinary letters (NFKC).

     So `الفصل الثالث` is found as a chapter heading, `أ)` as an option marker and `الإجابات` as an answer key, whichever order the PDF used. If the rebuild throws, the extractor's text is kept.
   - A page with an image and fewer than `ScannedPageCharThreshold` characters is flagged **scanned**. It is never silently treated as empty.
   - A damaged or password-protected PDF fails that file only, with a readable reason. The rest of the import continues.
2. **OCR of scanned pages** (`ImportProcessor.ReadScannedPagesAsync`). This runs before chapters and questions, so they are found in the OCR text too.
   - The largest picture on the page (a scanner's JPEG as-is, otherwise PNG, `PdfReader.ScanImage`) goes to `IImportAiServices.ReadPageAsync` (`Shared/Content/IImportAiServices.cs`).
   - The AI integration implements it in `AIIntegration/Routing/ImportAiServices.cs`. It tries the providers in `Ai:Import:Providers` order (`Gemini`, then `Direct`, which is Claude). Each reply goes through the verify-and-fix loop. The model is told to copy the text exactly, keep Arabic lines in logical order, and keep numbering and option markers.
   - A page that was read gets `TextSource = 'Ocr'` and its `OcrProvider`. A page no provider could read gets `TextSource = 'None'`: it stays scanned and empty, exactly as before OCR existed.
   - At most `Import:MaxOcrPagesPerImport` pages per import are sent. A page counts once it is sent, even if the call fails. `Import:OcrEnabled = false` turns OCR off. When no provider in the route is configured, or without the AI integration (`NullImportAiServices`), there is no OCR.
   - The file's `error` says what happened, for example `"3 صفحة متصورة اتقرت بالـ OCR — راجعها جنب الأصل"` or `"2 صفحة متصورة من غير نص — محتاجة كتابة يدوي"`.
3. **Chapters** (`ChapterSplitter`), in this order:
   1. the admin's `chapterCount`. If the book's bookmarks or headings agree with that count, their titles and boundaries are kept. Otherwise the book is divided evenly.
   2. the PDF's **bookmarks**;
   3. **headings** at the top of a page: "Chapter 3 …", "Unit 2", "الفصل الثالث", "الباب الأول". A mention in the middle of a page ("see Chapter 3") is ignored.
   4. a fixed **size** (`DefaultChapterPages`).

   Pages before the first chapter (cover, contents, preface) belong to no chapter. The preview reports how many there are.
4. **Printed questions** (`QuestionExtractor`, fixed rules, no AI). They are stored with `Origin = 'Printed'`:
   - numbered multiple-choice questions with 2–6 lettered options (`a)` … or `أ)` …);
   - true/false statements marked `(T/F)`, `True or False` or `صح أم خطأ`;
   - an **answer key** section headed `Answers`, `Answer key`, `الإجابات` or `الحلول`, with entries like `1. b`, `2) ج`, `3- True`.

   A numbered line without options is a list item, not a question. A question takes its answer from the first key after it, which handles books that restart their numbering in every chapter.
5. **Generated questions**, only when the import has `generateQuestions = true` (`ImportProcessor.GenerateQuestionsAsync`):
   - Chapter by chapter, the text of its pages is joined and cut to its first 16,000 characters. A chapter with fewer than 400 characters (a cover, a figure-only chapter) gets none.
   - `IImportAiServices.GenerateQuestionsAsync` asks for `Import:GeneratedQuestionsPerChapter` questions, or fewer when `Import:MaxGeneratedQuestionsPerImport` is nearly used up. They are written in the text's language (`ar` when it has Arabic), for university students, or for children aged 6 to 15 on the kids track.
   - **Grounding.** `GeneratedQuestionRules` (in `AIIntegration/Routing/ImportAiServices.cs`) checks every reply before anyone sees it. Each question must quote, in `source_quote`, the sentence of the chapter that answers it. The quote must be at least 8 characters without spaces, and it must appear in the chapter text, with spaces and letter case ignored. A question made up from general knowledge is sent back.
   - The other rules: a question has text of at most 1000 characters; there are no repeated questions; true/false has exactly 2 options and multiple choice 3–6; there are no empty or identical options; `correct_index` is inside the options; and there are no more questions than asked for.
   - A reply that breaks a rule gets a fix turn (`Ai:VerifyFix:MaxAttempts`). If it is still wrong, the next provider is tried. If none passes, that chapter gets no generated questions.
   - A generated question is stored as a Draft with `Origin = 'Generated'` and `AnswerSource = 'Ai'` (the model's answer). It is placed on the page where its quote is found, or on the chapter's first page.
6. **Matching** (`ImportMatcher`). Matching means a second upload *adds to* what exists instead of duplicating it:
   - **Subject:** same year and department, with the title compared loosely (case, punctuation, and Arabic letter variants أ/ا/إ, ة/ه, ى/ي are ignored).
   - **Reference:** same subject, source type, title, academic year and instructor. So the 2027 edition, or another Doctor's slides, is a **new** reference and never replaces the old one.
   - **Chapter:** by title, or by chapter number ("Chapter 3", "CHAPTER III", "الفصل الثالث", "3. Basic laws"). The new reference's chapter 3 joins the subject's existing chapter 3. Finishing it from either reference completes the same chapter. "I-V characteristics", "3.5 Superposition" and "2026 edition" are not read as chapter numbers.

OCR and question generation are optional layers. If either one fails, the import is exactly what it would have been without it.

The import becomes **ReadyForReview** if at least one file was read. Otherwise it becomes **Failed**. Either way the uploader gets the SignalR event `importStatusChanged` on `/hubs/learner` (`ElectroWorld/Realtime/LearnerHub.cs`), with payload `{ importId, status, error, endpoint }`.

A Drive file that could not be downloaded keeps its own reason (status `Failed`) and is not read. A Drive import from a folder in fully automatic sync has `AutoApprove = true` and is approved as soon as it is ReadyForReview (see [Google Drive import](google-drive-import.md)).

### 3. Review and edit (only while ReadyForReview)

`GET /api/admin/imports/{id}` is the preview. For each file it returns:

- where the file goes, with an action for each level: `subjectAction` and `referenceAction` are `AddTo` or `Create` (`None` for references on the kids track);
- the split method used;
- the number of unassigned pages;
- question counts: `questionCount`, and `questionsWithoutAnswer`;
- each chapter with its action (`AddTo` an existing chapter or `Create`) and the **lessons it will become**. Lessons are cut at sub-headings ("3.1 Ohm's law"), plus an introduction lesson for any pages before the first sub-heading. Without sub-headings, lessons are `lessonPages` pages each.

For the whole import, the preview also returns:

- **`unansweredQuestions`**: the first 200 draft questions that have no correct answer yet, each with its file and page. These are the questions that block activation. The screen can open the original beside each one and set the answer there (`PATCH …/questions/{id}` with `correctIndex`).
- `generateQuestions`;
- for a Drive import, `driveSourceId`, `updateMode` and `progress` (`fetchedFiles`, `totalFiles`, `fetchedBytes`, `totalBytes`);
- after a failed quiz step, `quizCreationError` and `quizCreationFailedAt`.

`GET …/questions` filters by `fileId`, by `unanswered=true` (draft questions with no correct answer), and by `origin=Printed|Generated`. Each question carries `origin`, `answerSource` (`Key`, `Admin`, `Ai` or `None`) and, after approval, `targetLessonId`.

**Split-screen.** `…/files/{fileId}/pages/{n}` returns the page text and every word with its box (PDF points, origin top-left), so the screen can highlight where an item came from. It also returns `textSource` (`Text`, `Ocr` or `None`) and `ocrProvider`, so the screen can say "read by OCR, check it". `…/files/{fileId}/original` streams the PDF itself.

**Edits** (each returns the updated preview):

- fix a file's placement; matching re-runs afterwards;
- rename a chapter, move its pages, point it at an existing chapter, or force a new one;
- split a chapter at a page, merge neighbouring chapters, reorder chapters, or drop a chapter;
- edit a question, set its answer "next to the page", or discard it. Generated questions are edited, answered and discarded the same way as printed ones. Setting an answer makes `answerSource` `Admin`.

### 4. Approve (`ImportApprover`)

1. **Validate everything first.** Every file needs a known subject, or a known study year plus a subject title, inside the admin's scope. If any file is incomplete, nothing is created, and the 400 names the files.
2. **One transaction for the content.** The import is claimed first through its `RowVersion`, so a concurrent second approval fails with **409** instead of creating everything twice. Then the following are created:

   | Created | Status | Notes |
   |---|---|---|
   | Subject (new only) | Draft | Two files naming the same new subject create it once. |
   | Reference (new only) | Draft | Linked to the subject. None on the kids track. |
   | Chapter (Level) | (new or joined) | Two files proposing the same new chapter make one chapter. |
   | Lesson | Draft | Keeps `SourceFileId` and `SourceStartPage`/`SourceEndPage`. |
   | Text block (one per page) | — | Keeps `SourcePage`. An OCR page gives its OCR text. |
   | Image block | — | When `extractImages` is set. Pictures of at least 120 px are saved as protected lesson images. |

   A Drive import in `Overwrite` mode updates the lessons of a changed file in place instead (`lessonsUpdated`, `lessonsHidden`). `UpdateMode` and `AutoApprove` exist only for Drive imports. See [Google Drive import](google-drive-import.md).
3. **Quizzes after the commit.** The quizzes live in the Assessment module's tables, so they are written after the content is committed:
   - Each question is placed in the lesson whose pages hold it. Its `TargetLessonId` is saved **before** any quiz is written, so a retry later knows which questions still need a quiz.
   - Each lesson's questions become one **inactive** lesson quiz of **inactive** questions, through `Shared.Assessment.IImportedQuestionWriter`, under the import key `import:{jobId}:lesson:{lessonId}`.
   - If a lesson's quiz fails, the lessons stay intact. The response has the warning `"أسئلة درس "…" ماتعملتش — هتتعاد تلقائياً، أو اضغط "إعادة إنشاء الأسئلة""` and `quizCreationFailed: true`. The import records `QuizCreationError` and `QuizCreationFailedAt`.
   - A question with no answer cannot be activated until an admin sets one, because activation keeps its existing rule that a question needs exactly one correct option.
4. **Warnings and counts.** The response has the counts, `questionsWithoutAnswer`, and warnings for:
   - scanned pages that still have no text: `"{n} صفحة متصورة (scanned) من غير نص — محتاجة OCR أو كتابة يدوي"`;
   - pages OCR read, which are worth a check before publishing: `"{n} صفحة اتقرت بالـ OCR — راجع نصها قبل النشر"`;
   - questions on pages outside any chapter;
   - unanswered questions: `"{n} سؤال من غير إجابة صحيحة — مش هيتفعّل لحد ما تحددها"`;
   - an unknown source type that was recorded as `book`.

`GET /api/content/lessons/{id}/source` gives the split-screen for an approved lesson: its blocks with their source pages, and the import and file to open beside them.

### 5. Retry the quiz step

- **By hand.** `POST /api/admin/imports/{id}/retry-quizzes`. It works only on an Approved import. Otherwise it is 409: `"إعادة إنشاء الأسئلة بتكون بعد الموافقة بس"`. `ImportApprover.RetryQuizzesAsync` takes every draft question that has a `TargetLessonId` and no created question yet, groups them by lesson, and writes each lesson's quiz under the same import key. The answer is `{ questionsCreated, questionsStillPending, completed }`. `completed` means no lesson's quiz failed this time. A lesson deleted since approval is skipped, and its questions stay in `questionsStillPending`, because no retry can create them. If the automatic retry (or another admin) saves the same import at that moment, the manual retry is 409 `"فيه محاولة تانية شغالة على نفس الاستيراد — جرّب كمان شوية"`. Nothing is lost, because quiz writes are idempotent, so the admin just tries again.
- **Automatically.** On every tick, `ImportProcessingWorker` retries approved imports whose quiz step failed more than 5 minutes ago and whose `QuizRetryCount` is below `Import:MaxAutomaticQuizRetries`. It takes the oldest first, 5 imports per tick.
- Every retry, by hand or automatic, adds one to `QuizRetryCount`. A retry with no failures clears `QuizCreationError` and `QuizCreationFailedAt`.
- **Never twice.** `AssessmentBL/Services/ImportedQuestionWriter.cs` returns the existing quiz when its import key is already there (`Quizzes.ImportKey`, migration 014). If two retries race past that lookup, the unique index `UQ_Quizzes_ImportKey` rejects the second save. The loser now detaches what it tried to save and returns the winner's quiz and question ids, instead of failing.

### 6. Cancel

Cancelling is allowed in any state except Approved and Cancelled, `Fetching` included: the Drive fetch stops before its next file. The originals are deleted with the import.

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). Every endpoint is `[Authorize(Roles = AppRoles.AnyAdmin)]` in `ElectroWorld/Controllers/Content/ImportsAdminController.cs`; the university scope is checked in the service.

| Method | Path | Who | Purpose |
|---|---|---|---|
| POST | `/api/admin/imports` | AnyAdmin | Multipart upload (`files`, optional `paths[]`, form fields above, `generateQuestions`). Returns the import, `Queued`. 413 (`code: "TooLarge"`) when `Content-Length` is over the limit. |
| POST | `/api/admin/imports/uploads` | AnyAdmin | Open a resumable upload: `{ fileName, totalBytes }`. 400 if too large. |
| GET | `/api/admin/imports/uploads/{uploadId}` | AnyAdmin (owner) | Where it stands: `receivedBytes`, `chunkBytes`, `status`, `expiresAt`, `importId`. |
| PUT | `/api/admin/imports/uploads/{uploadId}?offset=N` | AnyAdmin (owner) | One chunk, raw bytes, `application/octet-stream`, at most `chunkBytes`. 409 for a wrong offset or a closed upload. |
| POST | `/api/admin/imports/uploads/{uploadId}/complete` | AnyAdmin (owner) | Body: the import fields (`CreateImportRequest`). Becomes an import through every upload check. 409 until complete, and 409 for the loser of two completes at once. Reopened if the import is refused. |
| DELETE | `/api/admin/imports/uploads/{uploadId}` | AnyAdmin (owner) | Abandon it; its bytes are deleted. |
| GET | `/api/admin/imports?status=` | AnyAdmin | Imports in scope, newest first. |
| GET | `/api/admin/imports/{id}` | AnyAdmin | The preview, with `unansweredQuestions`, fetch `progress` and quiz-step state. |
| GET | `/api/admin/imports/{id}/questions?fileId=&unanswered=&origin=` | AnyAdmin | Found and generated questions with their answers. `unanswered=true`: only draft questions with no correct answer. `origin`: `Printed` or `Generated`. |
| GET | `/api/admin/imports/{id}/files/{fileId}/pages/{n}` | AnyAdmin | Page text, word boxes, `textSource`, `ocrProvider`. |
| GET | `/api/admin/imports/{id}/files/{fileId}/original` | AnyAdmin | The original PDF (`private, no-store`). |
| PUT | `/api/admin/imports/{id}/files/{fileId}` | AnyAdmin | Fix placement; re-matches. |
| PUT | `/api/admin/imports/{id}/chapters/{chapterId}` | AnyAdmin | Title, pages, `levelId` / `clearLevel`. |
| POST | `/api/admin/imports/{id}/chapters/{chapterId}/split` | AnyAdmin | `{ atPage, newTitle? }`. |
| POST | `/api/admin/imports/{id}/chapters/merge` | AnyAdmin | `{ chapterIds }`, neighbours of one file. |
| PUT | `/api/admin/imports/{id}/files/{fileId}/chapters/order` | AnyAdmin | `{ orderedIds }`, every chapter once. |
| DELETE | `/api/admin/imports/{id}/chapters/{chapterId}` | AnyAdmin | Drop a chapter. |
| PATCH | `/api/admin/imports/{id}/questions/{questionId}` | AnyAdmin | `{ text?, options?, correctIndex?, discard? }`. |
| POST | `/api/admin/imports/{id}/approve` | AnyAdmin | Create Drafts. 409 if already approved. |
| POST | `/api/admin/imports/{id}/retry-quizzes` | AnyAdmin | Create the quizzes a failed quiz step left out. Idempotent. 409 unless Approved, or while another retry is saving the same import. |
| POST | `/api/admin/imports/{id}/cancel` | AnyAdmin | Cancel and delete originals. |
| GET | `/api/content/lessons/{lessonId}/source` | AnyAdmin | Split-screen for an approved lesson. |

The Drive endpoints (`/api/admin/drive-sources/…`) are in [Google Drive import](google-drive-import.md).

**Errors.** Every failure is the usual envelope `{ success: false, message, code }`, where `message` is Arabic and `code` is machine-readable. A client decides what to do from `code`, never from the message:

- `Validation` (400);
- `NotFound` (404);
- `Conflict` (409);
- `TooLarge` (413, an upload over `Import:MaxUploadMegabytes`);
- `Forbidden` (403, a student or parent);
- `Unauthorized` (401);
- `ServerError` (500).

The 401 and 403 bodies are this envelope too (`ElectroWorld/Program.cs`, `OnChallenge` / `OnForbidden`). A success has no `code`. See `Shared/Common/Api/ApiResponse.cs` and `ResultCodes` in `Shared/Common/Results/Result.cs`.

Real-time: `importStatusChanged` on `/hubs/learner`, sent to the admin who created the import, with `{ importId, status, error, endpoint }`. It is sent when processing ends (`ReadyForReview` or `Failed`), when a Drive fetch ends (`Queued` or `Failed`), and after an automatic approval (`Approved`, or `ReadyForReview` with the reason it was not approved).

## Data

Migration [`db/migrations/012_content_import.sql`](../../db/migrations/012_content_import.sql), schema `LearningContent`:

| Table | Holds |
|---|---|
| `ImportJobs` | One upload: status, target, options, rights acknowledgement, who/when, `RowVersion`. |
| `ImportFiles` | One file: relative path, stored path, SHA-256, page counts, placement, matches, split method, status. |
| `ImportPages` | Text of every page, scanned flag. The right-hand side of the split-screen. |
| `ImportChapters` | Proposed chapters (page ranges), matched level, created level. |
| `ImportQuestions` | Found questions, options (JSON), answer and its source, created question id. |

012 also adds `Lessons.SourceFileId / SourceStartPage / SourceEndPage` and `LessonContents.SourceFileId / SourcePage`.

Migration [`db/migrations/017_import_v2_and_drive.sql`](../../db/migrations/017_import_v2_and_drive.sql) adds the following. Each part is one transaction and every step is guarded, so it is safe to re-run. It touches the `LearningContent` schema only.

| Table | Added by 017 |
|---|---|
| `ImportJobs` | `GenerateQuestions`. Quiz retry: `QuizCreationError`, `QuizCreationFailedAt`, `QuizRetryCount`. Drive: `DriveSourceId` (`FK_ImportJobs_DriveSources`, `IX_ImportJobs_DriveSourceId`), `UpdateMode` (`CK_ImportJobs_UpdateMode`: NULL, `AddDrafts` or `Overwrite`), `AutoApprove`. Fetch progress: `FetchTotalFiles`, `FetchTotalBytes`, `FetchedFiles`, `FetchedBytes`. `CK_ImportJobs_Status` gains `Fetching`; `CK_ImportJobs_SourceKind` gains `drive`. |
| `ImportFiles` | `DriveFileId`, `DriveRevision`, `DriveMimeType`, `ChangeKind` (`New` or `Changed`, `CK_ImportFiles_ChangeKind`), `PreviousImportFileId`. Filtered index `IX_ImportFiles_DriveFileId`. |
| `ImportPages` | `TextSource` (`Text` by default, `Ocr` or `None`; `CK_ImportPages_TextSource`) and `OcrProvider`. |
| `ImportQuestions` | `Origin` (`Printed` by default or `Generated`; `CK_ImportQuestions_Origin`) and `TargetLessonId` (filtered index `IX_ImportQuestions_TargetLessonId`). `CK_ImportQuestions_AnswerSource` gains `Ai`: `Key`, `Admin`, `Ai` or `None`. |
| `ImportUploads` (new) | One resumable upload: `Id` (guid), `CreatedByUserId`, `FileName`, `TotalBytes`, `ReceivedBytes`, `Status` (`Open`, `Complete` or `Expired`), `StoredPath`, `ImportJobId`, `ExpiresAt`. `CK_ImportUploads_Bytes` keeps `0 ≤ ReceivedBytes ≤ TotalBytes`. Indexes `IX_ImportUploads_Owner_Status` and `IX_ImportUploads_Status_ExpiresAt`. |

`DriveSources` and `DriveSourceFiles` are described in [Google Drive import](google-drive-import.md). The from-scratch script `db/schema/02_LearningContent.sql` builds the same tables. Migration 014 added `Assessment.Quizzes.ImportKey` and its filtered unique index `UQ_Quizzes_ImportKey`.

EF mapping: `ContentDA/Context/ContentDbContext.Import.cs` and `ContentDbContext.Drive.cs` (which maps `ImportUploads`). Entities: `ContentDA/Entities/Import.cs` and `ContentDA/Entities/Drive.cs` (`ImportUpload`).

Files under `Media:RootPath`:

| Path | Holds |
|---|---|
| `originals/{import guid}/{file guid}.pdf` | Uploaded PDFs, including the file of a completed resumable upload. |
| `originals/drive-{importId}/{guid}.pdf` | Files fetched from Drive. |
| `originals/uploads/{uploadId}.part` | An unfinished resumable upload. Deleted on complete, abort or expiry. |
| `uploads/lessons/{guid}.png` | Images extracted at approval (protected lesson media). |

Nothing under `originals/` is reachable through `/uploads`.

## Configuration

Section `Import` in `ElectroWorld/appsettings.json`, bound to `ImportSettings` in `ContentBL/Import/UploadInspector.cs`. A numeric value outside its range is clamped to the nearest end.

| Key | Default | Range | Meaning |
|---|---|---|---|
| `MaxUploadMegabytes` | 300 | 1–2048 | Largest single upload (PDF, ZIP or folder). For Drive, the largest file fetched and the most bytes one Drive import takes. |
| `MaxFiles` | 200 | 1–2000 | Most files in one upload, ZIP or Drive import. |
| `MaxUncompressedMegabytes` | 1024 | 1–8192 | Most bytes a ZIP may expand to. |
| `MaxCompressionRatio` | 100 | 5–1000 | Highest ratio for a ZIP entry over 1 MB. |
| `MaxPagesPerFile` | 2000 | 1–10000 | Longest PDF accepted. |
| `DefaultChapterPages` | 20 | 1–500 | Chapter size when nothing else splits a book. |
| `ScannedPageCharThreshold` | 25 | not clamped | Fewer characters than this, plus an image, means a scanned page. |
| `ProcessInBackground` | true | — | Whether this instance runs the processing worker, and with it the Drive fetch, the quiz retries and the upload expiry. |
| `ProcessingIntervalSeconds` | 10 | 1–3600 | How often the worker looks for work. |
| `StuckProcessingMinutes` | 30 | 5–1440 | How long an import may stay in `Processing` (or a Drive fetch stay claimed) before it is taken to be abandoned and picked up again. |
| `OcrEnabled` | true | — | Read scanned pages with the OCR provider chain. |
| `MaxOcrPagesPerImport` | 300 | 0–5000 | Most scanned pages one import sends to OCR. |
| `GeneratedQuestionsPerChapter` | 5 | 1–20 | AI-generated questions asked for per chapter, when the import wants them. |
| `MaxGeneratedQuestionsPerImport` | 150 | 0–1000 | Most AI-generated questions per import. |
| `UploadChunkMegabytes` | 8 | 1–64 | Largest chunk of a resumable upload. |
| `UploadSessionHours` | 24 | 1–168 | How long an unfinished resumable upload is kept. |
| `MaxAutomaticQuizRetries` | 5 | 0–20 | Automatic retries of a failed quiz step. 0 turns them off; the admin can always retry by hand. |

Other settings the import uses:

| Key | Default | Meaning |
|---|---|---|
| `Ai:Import:Providers` | `["Gemini", "Direct"]` | Providers for OCR and generated questions, in order (`AIIntegration/AiSettings.cs`, `ImportAiSettings`). The FastAPI service is never in this route. |
| `Ai:VerifyFix:MaxAttempts` | 1 | Fix turns before a reply that breaks the rules counts as failed (0–3). |
| `Media:RootPath` | `App_Data/media` | Where originals, upload parts and extracted images are stored. |

The `GoogleDrive` section is in [Google Drive import](google-drive-import.md).

## Rules and edge cases

- **Idempotent and safe to retry.** Reprocessing an import first deletes its own earlier pages, chapters and questions. A second approval is a 409. A quiz is created once per import and lesson, however often the quiz step runs.
- **All or nothing.** Approval validates every file before creating anything, and writes all content in one transaction. Images saved during a rolled-back approval are deleted. Only the quizzes come after the commit, and their failure is recorded and retried, never a lost approval.
- **Never a student leak.** Subjects, references and lessons are Draft. Quizzes and questions are inactive, generated questions included. The integration tests check this through the student endpoints and the quiz rows.
- **AI is optional.** OCR and generated questions run only when a provider is configured. When one fails, the page stays unread (`TextSource = 'None'`) or the chapter gets no generated questions. The import never fails because of them.
- **A generated question must be grounded.** Its `source_quote` must be in the chapter text. The answer the model gave is marked `Ai` and is reviewed like any other.
- **Kids track.** Only the Platform admin can import into it, and it has no references. Lessons there have neither a reference nor a chapter source. Generated questions there are written for children.
- **Edits are frozen** while an import is not ReadyForReview (409): while it is fetching, queued or being read, and once it is approved, cancelled or failed.
- **Cancelling while the import is being read wins.** The processor checks the status before it starts and saves its result through the import's `RowVersion`. A cancellation that lands mid-read stands, and the processor's result is discarded. The same holds for a Drive fetch.
- **An Archived university is closed to new content.** Uploading into it, connecting a Drive folder to it, starting a Drive import for it (manual or scheduled), or approving an import for it after it was archived answers 409: `"الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول"`.
- **A slow import can be read twice.** An import still running after `Import:StuckProcessingMinutes` is requeued as abandoned. Raise the setting for very large scanned books with OCR rather than lower it.
- **Resumable chunks arrive in order.** Each chunk must start at `receivedBytes`. A repeated chunk is 409 and is not counted again.

## Tests

- [`Tests/Content.Tests/ImportPipelineTests.cs`](../../Tests/Content.Tests/ImportPipelineTests.cs) (34 cases) covers:
  - placement from paths (English and Arabic, Doctor and TA);
  - chapter splitting by bookmarks, headings, admin count and size;
  - lesson splitting;
  - question and answer-key extraction (English and Arabic);
  - type sniffing, unsafe paths, zip slip, decompression bomb, file and byte limits;
  - chapter-number matching;
  - reading a real PDF: bookmarks, word boxes with a flipped y-axis, scanned page, image extraction, page limit.
- [`Tests/Content.Tests/BidiTextTests.cs`](../../Tests/Content.Tests/BidiTextTests.cs) (9 cases) lays Arabic lines out by position and hands them over in both storage orders. It proves that:
  - a line reads the same in visual and logical order (`AnArabicLineReadsTheSameWhicheverOrderThePdfStoredIt`);
  - Western and Arabic-Indic digits stay left to right;
  - presentation forms fold back to ordinary letters;
  - lines come out top to bottom, and options keep their marker;
  - a Latin line stays left to right, and text without Arabic is left alone;
  - the rebuilt text is what the heading and question rules need (`TheRebuiltTextIsWhatTheHeadingAndQuestionRulesNeed`).
- [`Tests/Content.Tests/MediaStorageTests.cs`](../../Tests/Content.Tests/MediaStorageTests.cs) (8 cases): an `/uploads` URL resolves inside the uploads folder, and no other URL (`../` tricks, `/originals/…`, another host, an empty one) reaches anything outside it, `originals/` included.
- [`Tests/Integration.Tests/ImportAcceptanceTests.cs`](../../Tests/Integration.Tests/ImportAcceptanceTests.cs) runs against SQL Server through HTTP:
  - `AZipBecomesAnEditablePreviewThenDraftContentThatNoStudentSees`: a University admin uploads a ZIP (book, slides and a non-PDF); processing, the preview and the split-screen endpoints; split, merge and answer edits; approval (one subject, two references, the slides joining the book's chapters, six lessons, one image, three inactive questions); no student visibility and 409s after approval; a second upload matching `AddTo`, then cancel.
  - `UploadsAreRefusedWithoutRightsOutsideScopeOrWhenUnsafe`: no rights acknowledgement, another university, the kids track as a University admin, a fake PDF, and zip slip.
  - `CancellingAnImportWhileItIsBeingReadWins`.
- [`Tests/Integration.Tests/ImportV2Tests.cs`](../../Tests/Integration.Tests/ImportV2Tests.cs), with a scripted AI and a quiz writer that fails on demand:
  - `OcrGeneratedQuestionsUnansweredListAndQuizRetry`: a scanned page comes back with `textSource: Ocr` and its provider; a generated question is listed under `origin=Generated` with `answerSource: Ai`; the unanswered printed question is in `unansweredQuestions` with its page and under `unanswered=true`; approval with a failing quiz step reports `quizCreationFailed` and `questionsWithoutAnswer`, and the preview shows `quizCreationError`; `retry-quizzes` creates both questions once, and a second retry creates nothing; exactly one inactive quiz exists for the import.
  - `ALargeFileArrivesInChunks_ResumesAfterAGap_AndBecomesAnImport`: an oversized upload is refused before a byte is sent; another university's admin gets 404; a repeated chunk is 409; `receivedBytes` says where to resume; completing early is 409. Two completes sent at once give exactly one 409 and one `Queued` import, and the upload records that import's id.
- [`Tests/Integration.Tests/UniversityAdminQuizTests.cs`](../../Tests/Integration.Tests/UniversityAdminQuizTests.cs): `TheImportedQuizWriterCreatesOneQuizPerImportKey`, and the regression test `LosingTheImportKeyRaceReturnsTheWinnersQuiz`. It commits the same key from another request just before the loser saves, and checks that the loser returns the winner's quiz and question ids, leaves nothing tracked, and that only one quiz has the key.
- [`Tests/Integration.Tests/DriveImportTests.cs`](../../Tests/Integration.Tests/DriveImportTests.cs): the Drive source, see [Google Drive import](google-drive-import.md).
- [`Tests/Integration.Tests/SchemaScriptsTests.cs`](../../Tests/Integration.Tests/SchemaScriptsTests.cs) re-runs every migration, 017 included, on a from-scratch database and checks that nothing changes.
- [`Tests/TestSupport/TestPdf.cs`](../../Tests/TestSupport/TestPdf.cs) builds real PDFs (pages with pictures for scanned pages), PNGs and ZIPs for these tests.
- Integration tests are skipped unless `VOLT_TEST_SQL` points at a throwaway SQL Server.

## Known limits and next steps

- **Fixed 2026-10-06: Arabic text keeps its word order.** A page with Arabic is rebuilt from glyph positions by `ContentBL/Import/BidiText.cs`, used by `PdfReader.Read`. Presentation forms are normalised, lines are ordered right to left, and digits stay left to right. Headings, option markers and answer keys in Arabic are found whichever order the PDF stored.
- **Fixed 2026-10-06: scanned pages are read by OCR.** `IImportAiServices.ReadPageAsync`, implemented by `AIIntegration/Routing/ImportAiServices.cs` over `Ai:Import:Providers` (default `Gemini`, then `Direct`). `ImportPages.TextSource` (`Text`, `Ocr`, `None`) and `OcrProvider` tell the review screen what to check. Controlled by `Import:OcrEnabled` and `Import:MaxOcrPagesPerImport`.
- **Fixed 2026-10-06: University admins activate their imported quizzes.** In place since 2026-10-05. The quiz, question and option endpoints are open to both kinds of admin, scoped to the admin's own university. See [University admin quizzes](university-admin-quizzes.md).
- **Fixed 2026-10-06: large uploads go straight to storage.** Resumable chunked uploads (`ContentBL/Import/ImportUploadService.cs`, table `LearningContent.ImportUploads`): open, status, `PUT` chunk at `?offset` as `application/octet-stream`, complete, cancel. Sized by `Import:UploadChunkMegabytes`. Unfinished uploads are expired after `Import:UploadSessionHours` by `ImportProcessingWorker`.
- **Fixed 2026-10-06: AI-derived questions.** `generateQuestions` on the upload. Generated questions have `ImportQuestions.Origin = 'Generated'` and `AnswerSource = 'Ai'`. They must be grounded: `GeneratedQuestionRules` sends back any question whose quote is not in the chapter text. Sized by `Import:GeneratedQuestionsPerChapter` and `Import:MaxGeneratedQuestionsPerImport`. A chapter needs at least 400 characters of text.
- **Fixed 2026-10-06: a failed quiz step is retried.** `QuizCreationError`, `QuizCreationFailedAt` and `QuizRetryCount` on the import, `POST …/retry-quizzes`, and automatic retries up to `Import:MaxAutomaticQuizRetries`. Quiz writes are idempotent through `Assessment.Quizzes.ImportKey` (migration 014, `AssessmentBL/Services/ImportedQuestionWriter.cs`). Losing a concurrent retry now returns the winner's quiz (`LosingTheImportKeyRaceReturnsTheWinnersQuiz`).
- **Fixed 2026-10-06: unanswered questions are surfaced.** `GET …/questions?unanswered=true&origin=…`, the `unansweredQuestions` list (with pages) on the preview, `questionsWithoutAnswer` per file, and `questionsWithoutAnswer` on approval.
- **Fixed 2026-10-06: the stuck-import timeout is a setting.** `Import:StuckProcessingMinutes` (default 30) in `ContentBL/Import/ImportProcessor.cs`, also used for abandoned Drive fetches.
- **Fixed 2026-10-06: the approval's page warnings say what happened.** Pages OCR read get their own warning, `"{n} صفحة اتقرت بالـ OCR — راجع نصها قبل النشر"`. The scanned-page warning counts only scanned pages that still have no text. Before, it counted every scanned page, OCR-read ones included, and said they had no text.
- **Fixed 2026-10-06: every failure carries a machine-readable `code`.** The 413 of `POST /api/admin/imports` is `TooLarge`, and 401 and 403 answers are the standard envelope (see API).
- **Fixed 2026-10-07: completing an upload is claimed atomically.** Of two concurrent completes, one creates the import and the other gets 409 `"الرفع ده اتقفل"`. If the import cannot be created, the upload is reopened. Covered by `ALargeFileArrivesInChunks_ResumesAfterAGap_AndBecomesAnImport`.
- **Fixed 2026-10-07: a manual quiz retry racing the automatic one is a 409, not a 500:** `"فيه محاولة تانية شغالة على نفس الاستيراد — جرّب كمان شوية"`.
- **Mixed lines follow the majority script.** A line with more Latin than Arabic glyphs is ordered left to right, so a short Arabic phrase inside an English line keeps left-to-right word order.
- **Generated questions see only the first 16,000 characters of a chapter.** A long chapter's later pages give no generated questions.
- **One file per resumable upload.** A folder has to be zipped first.
- **No automated test covers the stuck-import requeue** (`Import:StuckProcessingMinutes`).
