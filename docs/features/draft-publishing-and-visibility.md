# Draft publishing and visibility

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 1: drafts never leak, lesson states Draft/Published/Hidden, partial publishing, archiving instead of deleting, and progress that is never lost (part of the phase-1 acceptance gate).

## Why

Before this feature, "is this lesson published?" was answered in many places, and some places never asked. Drafts could leak through the lesson list, opening a lesson by id, the progress write (which paid Sparks and could complete a chapter), the access check, the chapter counters, the home feed and the tutor's lesson material.

The approved rule: a draft is visible only to the admins responsible for it. To everyone else it behaves as if it does not exist, in lists, detail, counters, locking and progress. Deleting published content would also delete learners' progress, so published lessons are hidden and chapters are archived instead of deleted.

## Who can do what

| | Sees drafts and hidden lessons | Publishes, hides, deletes |
|---|---|---|
| Platform admin | everything | everything |
| University admin | their own university's subjects | their own university's subjects |
| University admin, another university's lesson | no: gets the learner view, 404 on a draft | no: same answer as for a missing lesson |
| Learner, parent | no: learner view only | no (403 by role) |

"Responsible" is decided by `ContentAccess.CanManageLevelAsync` / `CanManageLessonAsync` (see [University structure](university-structure.md)).

## How it works

### Lesson states (`LessonPublishing`, `ContentBL/Services/LessonService.cs`)

```text
create ──► Draft ──publish──► Published ──withdraw──► Hidden ──publish──► Published
             ▲                    │
             └──withdraw (only if never published; PublishedAt is null)
```

- **`LessonPublishing` is the only code that changes a lesson's state.** It always sets `Status` and `IsPublished` together. `CK_Lessons_StatusMatchesIsPublished` rejects any row where they disagree.
- **Creation is always a Draft.** `POST /api/content/lessons` and import approval both call `LessonPublishing.MakeDraft`. Nothing is ever published automatically.
- **Publishing.** `PATCH /api/content/lessons/{id}/publish` with `{ "isPublished": true }` sets `Published`. `PublishedAt` is stamped the first time and never cleared.
- **Withdrawing.** `{ "isPublished": false }` turns a lesson back into `Draft` if it was never published, otherwise into `Hidden`. The response's `affectedLearners` says how many learners have progress in the lesson that was just hidden.
- **Deleting a published lesson is not possible.** `DELETE /api/content/lessons/{id}` answers 409 when `PublishedAt` is set or any learner has progress: `"مينفعش تمسح درس اتنشر قبل كده أو فيه طلاب بدأوه. اخفيه بدل ما تمسحه (PATCH .../publish بـ false)."` The response's `code` is `Published` or `HasLearners` (see *Error codes* below).

### Publishing a whole chapter (`LessonService.PublishLevelAsync`)

`PATCH /api/content/levels/{levelId}/lessons/publish` publishes every **Draft** lesson of the chapter in one call. Send `{ "referenceId": 7 }` to publish only that reference's drafts, or `{}` for the whole chapter.

- **Same rules as the single publish.** Each lesson goes through `LessonPublishing.Publish`, so `Status`, `IsPublished` and the first `PublishedAt` move together. All of them are saved in one `SaveChanges`.
- **Same scope.** The caller must manage the chapter (`ContentAccess.CanManageLevelAsync`); otherwise 404 with `"المستوى غير موجود"`, exactly like a missing chapter. Learners and parents get 403 by role.
- **Hidden lessons stay hidden.** A Hidden lesson was withdrawn on purpose, so a bulk publish never brings it back. The answer's `hiddenLessonsLeft` says how many were left alone; publish one on its own to bring it back.
- **A reference the chapter's subject does not use** is a 400 (`"المرجع المحدد مش مربوط بمادة الشابتر ده"`), the same check a lesson's own reference goes through.
- **Idempotent.** A second call publishes nothing new: `publishedCount: 0`.
- The answer: `{ levelId, referenceId, publishedCount, publishedLessonIds, hiddenLessonsLeft }`, the ids in teaching order.

### Error codes (`ElectroWorld/Api/ResultResponses.cs`)

Every failure envelope from a service `Result` now carries a machine-readable `code` next to the Arabic `message`, so the dashboard can act without parsing text:

- The category, from `Result.Code`: `NotFound` (404), `Conflict` (409), `Forbidden` (403), or `Validation` for a plain 400.
- A specific reason when the service gives one (`Result.Reason`, `Shared/Common/Results/Result.cs`). The refused deletes use them:
  - `Published`: the lesson was published once. Offer **hide** (`PATCH .../publish` with `false`).
  - `HasLearners`: learners started it (a lesson, a chapter, a reference; also a subject or reference that cannot go back to Draft). Offer **hide** for a lesson, **archive** for anything else.
  - `InUse`: structure or content still belongs to it (a university, faculty, year, department or subject with something under it, a reference with lessons). Offer **archive**.
- The exception middleware and the model-binding failures use the same vocabulary: `NotFound`, `Forbidden`, `Conflict`, `Gone`, `Validation`, and `ServerError` for a 500.
- **Additive.** `code` is absent on every success (and on the few endpoints that still build their envelope by hand). A client that never reads it sees the old envelope.

### Partial publishing

Publishing is per lesson (the chapter call above is a shortcut for publishing its drafts, one lesson state at a time), so a chapter can go live with some lessons published and the rest still drafts. The rules that make this safe:

- **A chapter appears** as soon as it has one visible lesson. It is not archived, and its subject and university are open.
- **Drafts in the middle of a chapter do not lock anything.** Locking (`BuildLevelAccessAsync`) and chapter completion (`TryCompleteChapterAsync`) use only visible lessons. A draft therefore neither locks the lesson after it nor counts toward completing a path.
- **A subject opens to new students** (`OpenToNewLearners`) only when it is Published, its university is Active, and at least one Published reference has a published lesson in a non-archived chapter of that subject.

### The single definition (`ContentDA/Queries/LearnerVisibility.cs`)

An archived chapter disappears for anyone who has not started it and stays for everyone who has (`ContentDA/Entities/Level.cs`). So the definition has a shared view and a per-learner view. "Started" is the admin's own "students started it" test (`LevelRepository.CountLearnersAsync`): any lesson progress in the chapter, or a chapter completion.

| Query | Visible when |
|---|---|
| `IQueryable<Lesson>.PublishedContent()` | `IsPublished`, **and** its subject is not `Draft`, **and** its university (if any) is `Active`, **and** its reference (if any) is not `Draft`. The lesson's own publication only; the chapter's archive state is not checked. For existence checks and the cached quiz header, never the final gate on a learner's action. |
| `IQueryable<Lesson>.VisibleToLearners()` | `PublishedContent()` **and** its chapter is not archived. What **any** learner sees: shared (cached) reads, and anyone with no history. |
| `IQueryable<Lesson>.VisibleToLearner(learnerId)` | `PublishedContent()` **and** (its chapter is not archived **or** this learner started it). Every read that knows who is asking. |
| `IQueryable<Level>.VisibleToLearners()` | Not `IsArchived`, **and** it has a published lesson whose reference is not `Draft`, **and** its subject is not `Draft`, **and** its university (if any) is `Active`. |
| `IQueryable<Level>.VisibleToLearner(learnerId)` | The same, except that an archived level is visible to a learner who started it. |
| `IQueryable<Track>.OpenToNewLearners()` | `Published` and `IsActive`, its university (if any) is `Active`, and (university subjects only) a Published reference has a published lesson in a non-archived chapter of this subject. |

`VisibleTo(learnerId?)` picks the per-learner view when the learner is known and the shared view when not. The repositories take the learner id (`ILessonRepository`, `ILevelRepository`), and so does the Shared contract other modules use (`ILessonAvailability.IsVisibleToAsync`, `GetPublishedLessonsAsync(levelId, learnerId)`, `GetPublishedLessonsAsync(learnerId)`, `ILessonMaterial.GetAsync(lessonId, learnerId)`).

Archived subjects and references stay visible on purpose, so that students who started can continue.

### Where it is applied

| Reader | Code | Learner sees |
|---|---|---|
| Lessons of a level | `LessonService.GetByLevelIdAsync` → `GetVisibleByIdAsync(levelId, userId)` / `GetVisibleByLevelIdAsync(levelId, userId)` | The lessons this learner may see. A hidden or missing level, or an archived chapter they never started, gives an empty list, not a 404. |
| Lesson detail | `LessonService.GetDetailAsync` → `GetVisibleWithContentsAsync(id, userId)` | 404 for a draft or hidden lesson, and for a lesson of an archived chapter they never started. |
| Progress read and write | `LearningProgressService.GetLessonProgressAsync` / `MarkLessonCompleteAsync` → `IsVisibleAsync(id, userId)` | 404: no completion, no Sparks, no chapter completion. |
| Lesson access, level access | `GetLessonAccessAsync` / `BuildLevelAccessAsync` | Lesson access: 404 for a draft. Level access: drafts are left out, so they neither lock a lesson nor appear as "the lesson to pass first". The same per-learner view. |
| Levels list and detail | `LevelService.GetAllAsync` / `GetByIdAsync` → `GetVisibleAsync(null)` / `GetVisibleByIdAsync(id, null)` | Output-cached for everyone, so the shared view: no archived chapter for anyone (a learner who started one keeps it on their chapter map). 404 by id. |
| Home feed | `LessonService.GetPublishedAsync` → `LessonRepository.GetPublishedAsync(userId)` | This learner's visible lessons. |
| Chapter map | `ChapterService.GetMapAsync` | Built from this learner's visible lessons, so an archived chapter appears only for learners who started it. A draft subject or a suspended university is 404. |
| Declaring a chapter done | `ChapterService.DeclareCompleteAsync` → `GetVisibleByIdAsync(levelId, userId)` | 404 for a chapter this learner cannot see. |
| Counts | `TrackService.LevelCountsAsync(userId)`, `AcademicCatalogService.VisibleChapterCountsAsync(…, userId)` | This learner's visible chapters, so an archived chapter they finished is still in the total next to their completed count. |
| Quizzes, tutor, level skip, placement | `LessonAvailabilityService` (`IsVisibleToAsync`, `GetPublishedLessonsAsync(…, learnerId)`, `ILessonMaterial.GetAsync(lessonId, learnerId)`) | Starting a lesson's quiz, the tutor's lesson material, level-skip sampling and crediting, placement crediting: all per learner. A hidden lesson's quiz is closed, and so is the quiz of an archived chapter they never started (see [Level skip](level-skip-rule.md)). |
| Quiz header | `GET /api/quizzes/for-lesson/{id}` → `ILessonAvailability.IsPublishedAsync` | Output-cached for everyone, so it follows the lesson's own publication (`PublishedContent`) and ignores the archive. Starting the quiz applies the learner's rule. |
| Lesson images | `ProtectedMediaController` → `LessonMediaAccess` | An image a lesson shows is served only to someone who may see that lesson (see [Protected media](protected-media.md)). |

### Chapters are archived, not deleted (`LevelService`)

- **Delete.** `DELETE /api/content/levels/{id}` answers 409 when any learner has lesson progress or a chapter completion in the level (`CountLearnersAsync`).
- **Archive.** `PATCH /api/content/levels/{id}/archive` with `{ "isArchived": true }` sets `IsArchived` and `ArchivedAt`. It can be reversed with `false`.
- **Effect on learners.** For a learner who never started it, an archived chapter is gone everywhere: lists, the chapter map, the home feed, its lessons by id, progress, its quizzes, level skip, the tutor's lesson material and its images. For a learner who did start it (any lesson progress in it, or a chapter completion), it stays whole: on their map with its progress, and every lesson in it opens as before (`LearnerVisibility.VisibleToLearner`). The publicly cached level list (`GET /api/content/levels`) cannot depend on who asks, so it leaves archived chapters out for everyone.
- **Admin view.** `GET /api/content/levels/admin?trackId=` lists every level, with `isArchived` and `learnerCount`.

### Progress is kept

Progress rows (`LearningProgresses`, `ChapterCompletions`) are never touched by any of these actions:

- hiding a lesson, which leaves its completions in `GET /api/content/progress`;
- archiving a chapter;
- moving a lesson to another level or reference, where the response reports `affectedLearners`;
- switching reference, subject or university (see [University structure](university-structure.md)).

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md).

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/content/levels/{levelId}/lessons` | any signed-in user | Admin view (with `status`) for the responsible admins; learner view for everyone else. |
| GET | `/api/content/lessons/{id}` | any signed-in user | Detail. 404 on a draft unless you are a responsible admin. Learners also get the lock (403). |
| GET | `/api/content/lessons/published` | any signed-in user | Home feed: visible lessons in order. |
| POST · PUT | `/api/content/lessons`, `/api/content/lessons/{id}` | any admin, in scope | Create (always Draft) or edit. |
| PATCH | `/api/content/lessons/{id}/publish` | any admin, in scope | Publish, or withdraw to Draft or Hidden. |
| PATCH | `/api/content/levels/{levelId}/lessons/publish` | any admin, in scope | Publish every Draft lesson of the chapter, or only `referenceId`'s. Hidden lessons stay hidden. 200, 400, 403, 404. |
| DELETE | `/api/content/lessons/{id}` | any admin, in scope | Only a never-published lesson with no progress; otherwise 409 with `code` `Published` or `HasLearners`. |
| GET | `/api/content/levels`, `/api/content/levels/{id}` | any signed-in user | Visible chapters. Output-cached for 60 s. |
| GET | `/api/content/levels/admin?trackId=` | any admin, in scope | Every level, with `isArchived` and `learnerCount`. |
| PATCH | `/api/content/levels/{id}/archive` | any admin, in scope | Archive or restore. |
| DELETE | `/api/content/levels/{id}` | any admin, in scope | Only a level no learner started; otherwise 409 with `code: "HasLearners"`. |
| GET | `/api/content/lessons/{id}/access`, `/api/content/levels/{id}/access` | any signed-in user | Locking, computed over visible lessons. |

## Data

From [`db/migrations/011_university_structure.sql`](../../db/migrations/011_university_structure.sql):

- **Part 4, `Lessons`:**
  - `Status NVARCHAR(10) NOT NULL`, default `Draft`, with `CK_Lessons_Status`: Draft, Published or Hidden.
  - `PublishedAt DATETIME2(3) NULL`.
  - `CK_Lessons_StatusMatchesIsPublished`.
  - Existing rows were backfilled: `Status` from `IsPublished`, and `PublishedAt = CreatedAt` for published rows.
- **Part 5, `Levels`:** `IsArchived BIT NOT NULL DEFAULT 0` and `ArchivedAt DATETIME2(3) NULL`.

Status values in code: `ContentDA.Entities.LessonStates`. The subject and reference statuses (`ContentStatuses`) are covered in [University structure](university-structure.md).

## Rules and edge cases

- **"Published" in method names means visible to learners.** That is true of `GetPublishedAsync`, `GetPublishedLessonsAsync` and `IsPublishedAsync`. A bare `IsPublished` filter is not enough.
- **Re-publishing a Hidden lesson** keeps its original `PublishedAt`.
- **Moving a lesson to another level** puts it at the end of that level. The lesson row is the same, so progress stays.
- **The lesson lock (403) applies only to role `Child`.** For a draft, the lock check returns not-found and the request then falls through to the 404 from detail.
- **`GET /api/content/levels` is shared across users** (output cache, `ResponseCachingPolicies.PublicContent`, 60 s). A publish or archive can take up to a minute to appear there. For the same reason it shows no archived chapter to anyone, and `GET /api/quizzes/for-lesson/{id}` ignores the archive (starting the quiz does not).
- **"Started" is broad on purpose.** Any progress in any lesson of the chapter (even one now hidden) or a chapter completion counts. It is the same test that makes the chapter undeletable, so "the admin cannot delete it because learners started it" and "those learners still see it" are always the same set of people.
- **Bulk publish never touches Hidden lessons**, and never publishes a lesson outside the caller's scope: the scope is checked once for the chapter, and every lesson in a chapter belongs to its subject's university.

## Tests

`Tests/Integration.Tests/Phase1AcceptanceTests.cs`:

- `AStudentDoesNotSeeADraft_InAnyListAnyCountOrAnyWrite`. A student or parent cannot see a draft through:
  - the level's lesson list;
  - lesson detail;
  - progress read and write;
  - lesson access and level access;
  - the levels list and detail, where a draft-only chapter is hidden;
  - the home feed;
  - the chapter map's per-reference `lessonCount`.

  The Platform admin sees the draft with `status: "Draft"`.
- `ADraftSubjectAndASuspendedUniversityAreInvisibleToStudents`: Draft subject → lessons 404; republish → 200; suspend the university → 404.
- `StudentProgressIsNeverLost_AcrossReferenceUniversityAndContentChanges`:
  - hiding gives `status: "Hidden"` and `affectedLearners: 1`, and the completion is kept;
  - deleting the hidden lesson is 409, and deleting the chapter is 409;
  - the archived chapter stays complete on the starter's map and is gone for a newcomer.

`Tests/Integration.Tests/KnownLimitsContentTests.cs`:

- `AnArchivedChapterIsGoneForNewcomers_AndStaysWholeForTheLearnersWhoStartedIt`: after the archive, a newcomer gets 404 for the chapter's lessons (detail, access, progress read and write), an empty lesson list and level access, no lesson in the home feed, no chapter on the map, 404 starting its quiz, and level skip `NoPublishedLessons`; the cached quiz header stays 200. The learner who started it opens every lesson, lists them, sees them in the feed and on the map, completes the next one and starts the quiz; their chapter count keeps the archived chapter, the newcomer's does not.
- `AChaptersDraftsArePublishedInOneCall_ScopedLikeTheSinglePublish_AndHiddenOnesStayHidden`: 403 for a learner, 404 (`code: "NotFound"`) for another university's admin, 400 (`code: "Validation"`) for a reference the subject does not use; one reference's drafts, then the rest, then nothing; the Hidden lesson stays Hidden; `IsPublished` and `PublishedAt` are set.
- `FailuresCarryAMachineReadableCode_AndTheRefusedDeletesSayWhatToOfferInstead`: `Published`, `HasLearners` and `InUse` on refused deletes; `NotFound` and `Validation` from a `Result`, the model binder and the exception middleware; no `code` on a success.

`Tests/Content.Tests/ChapterOrderingTests.cs` pins the per-path gating and the completion rules.

## Known limits and next steps

- **Fixed 2026-10-06: lesson visibility checks whether the chapter is archived, per learner.** An archived chapter's lessons no longer open by id, appear in the home feed, take progress, start quizzes, feed the tutor or level skip, or serve their images for a learner who never started the chapter. A learner who started it keeps all of it (`LearnerVisibility.VisibleToLearner`). The two output-cached reads (the level list and the quiz header) cannot know who asks: the level list leaves archived chapters out for everyone, and the quiz header follows the lesson's own publication.
- **Fixed 2026-10-06: a chapter is published in one call.** `PATCH /api/content/levels/{levelId}/lessons/publish` publishes every Draft lesson of the chapter, or one reference's, through `LessonPublishing`, scoped like the single publish. Hidden lessons stay hidden.
- **Fixed 2026-10-06: write status codes are consistent.** A missing or out-of-scope id on lesson and level writes (create, update, publish, delete, archive) is a 404, like on every newer endpoint.
- **Fixed 2026-10-06: failures carry a machine-readable `code`.** The envelope's new `code` field is the result's category (`NotFound`, `Conflict`, `Forbidden`, `Validation`) or a specific reason; the refused deletes say `Published`, `HasLearners` or `InUse`, so the dashboard can offer hide or archive. The field is absent on successes.
- **A chapter's own quizzes and the placement test's level list do not ask about the chapter's visibility.** A `LevelAssessment` quiz is gated on its quiz being active, not on its level being visible, and placement orders every level of the track (`ILevelCatalog`). So a chapter-level quiz of an archived chapter — or of a chapter with only drafts — can still be started by id. This predates the archive rule (it holds for draft-only chapters too); the lesson quizzes, which are what level skip and lesson gating use, are gated per learner.
- A few older endpoints still build their failure envelope by hand (for example `GET /api/content/levels/{id}`), so their failures have no `code` yet. Moving them to `ResultResponses` adds it.
