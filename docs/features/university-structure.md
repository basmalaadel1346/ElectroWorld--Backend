# University structure

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 1: the university hierarchy, Platform and University admins with scoped permissions, the content statuses, the student's academic journey, and chapter completion by any one reference.

## Why

A university course does not fit the single kids ladder. A student studies *Electric Circuits 1* in the First year of Engineering at one university, from the 2026 book by the Doctor or from the TA's slides. Several universities must be managed side by side, each by its own admin, without seeing each other's content.

The design keeps the existing engine. A **subject is a track** and a **chapter is a level**, so placement, level skip, quizzes, chapter completion and the tutor all keep working. The one new concept is the **Reference**.

## Who can do what

| | Platform admin (role `Admin`) | University admin (role `UniversityAdmin`) |
|---|---|---|
| Create, rename or delete a university; change its status | yes | 403 |
| List, appoint or remove a university's admins | yes | 403 |
| List universities | all | their own only |
| Faculties, years, departments, subjects, references | every university | own university only; anything else is **404** |
| Chapters and lessons of a subject (`api/content/levels`, `api/content/lessons`) | everything | their own subjects only |
| Kids track and the original non-university courses | yes | no: these belong to no university |

The rules:

- **Out of scope is 404, never 403.** A University admin who asks about an id in another university gets the same answer as for a missing row. Saying 403 would confirm that the id exists, which is already seeing outside their own university.
- **Lesson and level writes keep their older status codes.** Endpoints such as `POST /api/content/lessons` answered a missing id with 400 before this feature. An out-of-scope id gets that same answer.

## How it works

### The tree

```text
University (Active | Suspended | Archived)
 └─ Faculty (Active | Archived)                  name unique per university
     └─ Study year (Active | Archived)            Preparatory, First … Seventh, once each per faculty
         └─ Department (Active | Archived)       only if the year HasDepartments
             └─ Subject = Track (Draft | Published | Archived)
                 └─ Reference (Draft | Published | Archived)   via SubjectReferences, many-to-many
                     └─ Chapter = Level (archivable)
                         └─ Lesson (Draft | Published | Hidden), points at its ReferenceId
```

A subject with no department is shared by the whole year. A Preparatory year usually has no departments.

`AcademicAdminService.CreateSubjectAsync` creates a subject with `LearnerType = UniversityStudent`, `UsesChapters = true`, `AllowsSelfDeclaredSkip = true` and `Status = Draft`, and copies `UniversityId` from the year's faculty. `Tracks.UniversityId` is denormalised so that "is this in the admin's university?" is one column.

A **Reference** is one teaching source for one academic year by one instructor. Its fields are `SourceType` (`book`, `slides` or `section`), `Title`, an optional `AcademicYear` (2000–2100), `InstructorName`, and `InstructorRole` (`Doctor` or `TA`). A reference is unique within a subject by (source type, title, academic year, instructor). A duplicate is a 409 that names the existing reference.

A reference used by two universities is stored once and linked to both subjects. When a link spans more than one university, `OwnerUniversityId` becomes NULL, and from then on only the Platform admin can edit that reference.

### Admin scope (`ContentAccess`, `AdminScope`)

`ContentActor.From(User, userId)` reads the roles from the token. `ContentAccess.ScopeAsync` turns them into an `AdminScope`:

- A Platform admin covers everything.
- A University admin covers the university ids returned by `IAdminDirectory.GetManagedUniversityIdsAsync`. That list is read from `Users.UniversityAdminAssignments`, and only while the user's role in the database is still `UniversityAdmin` and the account is active.

`AdminScope.Covers(null)` is true only for the Platform admin, which keeps the kids track out of University admins' hands. Every admin read or write that names an id calls one of the `CanManage*Async` checks (track, level, lesson, lesson content, reference, faculty, year, department). A reference passes only if its owner **and** every university it is linked to are in scope.

Endpoints that predate this feature stayed Platform-only (`[Authorize(Roles = "Admin")]`) until each one was opened on purpose with `AppRoles.AnyAdmin` and a scope check.

### Appointing University admins (`AdminDirectoryService`)

- **Appoint.** `POST /api/admin/academics/universities/{id}/admins` with `{ email }`. The account must already exist. It cannot be a Platform admin, and it cannot already administer another university: one university per admin. The account's role becomes `UniversityAdmin`.
- **Remove.** Removing the last assignment turns the role back to `Parent`.
- **When it takes effect.** The role travels in the access token, so a new admin needs to sign in again before the role applies.
- **Revocation is immediate for scope.** The scope query also checks the role stored in the database, so a revoked admin has an empty scope at once and gets 404s, even before their old token expires.

### The student journey (`AcademicCatalogService`)

Only for `UniversityStudent` accounts. A Child account gets 403. An account with no type gets 409 (see [Account types](account-types.md)).

1. **Choose where you study.** University → faculty → year → department (skipped when `hasDepartments` is false). Each list shows only Active items and counts the subjects a new student could choose.
2. **Save the profile.** `PUT /api/academics/me/profile` saves the chain in `LearnerAcademicProfiles`. Every link must be Active and belong to the one above it. A department is required exactly when the year has departments.
3. **Pick a subject.** `GET /api/academics/years/{id}/subjects?departmentId=` returns the department's own subjects plus the year-wide ones. It lists:
   - subjects open to new learners (`OpenToNewLearners`);
   - plus any subject the student is already enrolled in that is not a Draft.
4. **Pick a reference.** `GET /api/academics/subjects/{id}/references` returns the Published references that have a visible lesson in this subject, plus the Archived reference the student already chose. It also returns `sourceTypes`, `academicYears` and `instructors`, so the app asks only the questions that have more than one answer.
5. **Study.** `PUT /api/academics/me/subjects/{id}` with `{ referenceId }` enrols the student or reopens an earlier enrolment, makes it current, and records `LearnerEnrollments.ReferenceId`. Calling it again switches reference or subject. The student then studies with `GET /api/content/chapters?trackId={subjectId}`.

### Chapter completion by any one reference

A chapter's lessons form parallel paths, one per reference. Lessons with no reference are grouped by their 007 `ChapterSource` instead (`ChapterOrdering.PathsOf`). Gating happens only *within* a path.

When a lesson is completed, `LearningProgressService.TryCompleteChapterAsync` checks `ChapterOrdering.FirstCompletedPath`, which uses only lessons visible to learners. Finishing every visible lesson of **any one** path completes the chapter. The completion is written as `ChapterCompletions` with `CompletedVia = 'reference'` and the `ReferenceId`.

Progress is kept per lesson and per chapter, never per reference. Switching reference, subject or university therefore never loses progress.

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md).

Admin endpoints (`AcademicsAdminController`, route prefix `/api/admin/academics`, `[Authorize(Roles = AnyAdmin)]`):

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/universities` | any admin | All universities, or the admin's own. |
| POST · PUT · PATCH · DELETE | `/universities`, `/universities/{id}`, `/universities/{id}/status`, `/universities/{id}` | Platform | Create, rename, set status, delete. Delete only when the university has no faculties, subjects or students; otherwise 409. |
| GET · POST · DELETE | `/universities/{id}/admins`, `/universities/{id}/admins/{userId}` | Platform | List, appoint by email, remove. |
| GET · POST | `/universities/{id}/faculties` | any admin, in scope | List or add faculties. |
| PUT · PATCH · DELETE | `/faculties/{id}`, `/faculties/{id}/status`, `/faculties/{id}` | any admin, in scope | Edit, Active/Archived, delete when unused (else 409). |
| GET · POST | `/faculties/{id}/years` | any admin, in scope | List or add years (`kind`, `hasDepartments`). |
| PUT · PATCH · DELETE | `/years/{id}`, `/years/{id}/status`, `/years/{id}` | any admin, in scope | Edit, status, delete when unused. |
| GET · POST | `/years/{id}/departments` | any admin, in scope | Only allowed for a year with departments. |
| PUT · PATCH · DELETE | `/departments/{id}`, `/departments/{id}/status`, `/departments/{id}` | any admin, in scope | Edit, status, delete when unused. |
| GET · POST | `/years/{id}/subjects` (`?departmentId=`) | any admin, in scope | List with `isVisibleToStudents`, `chapterCount`, `referenceCount` and `enrolledLearners`, in one query however many subjects there are; create as Draft. |
| PUT · PATCH · DELETE | `/subjects/{id}`, `/subjects/{id}/status`, `/subjects/{id}` | any admin, in scope | Edit, Draft/Published/Archived, delete when unused. |
| GET · POST | `/subjects/{id}/references` | any admin, in scope | List; create as Draft and link. |
| POST · DELETE | `/subjects/{id}/references/{referenceId}` | any admin, in scope | Link an existing reference, or unlink one (409 if this subject has lessons from it). |
| PUT · PATCH · DELETE | `/references/{id}`, `/references/{id}/status`, `/references/{id}` | any admin, in scope | Edit, status, delete when unused. |

Student endpoints (`AcademicsController`, route prefix `/api/academics`, any signed-in user, gated by account type):

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/universities`, `/universities/{id}/faculties`, `/faculties/{id}/years`, `/years/{id}/departments` | University Student | Browse what is open. |
| GET | `/years/{id}/subjects?departmentId=` | University Student | Subjects for this year and department. |
| GET | `/subjects/{id}/references` | University Student | References and the questions worth asking. |
| GET | `/me` | anyone | Account type, profile, current enrolment and all enrolments, with `isAvailable`, `chaptersCompleted` and `chapterCount`. |
| PUT | `/me/profile` | University Student | Save or change university, faculty, year and department. |
| PUT | `/me/subjects/{id}` | University Student | Study, or switch, a subject and reference. |

Chapters and lessons use `/api/content/levels` (send `trackId` = the subject id) and `/api/content/lessons` (send `referenceId`). See [Draft publishing](draft-publishing-and-visibility.md).

## Data

[`db/migrations/011_university_structure.sql`](../../db/migrations/011_university_structure.sql) creates:

- **New tables:** `LearningContent.Universities`, `Faculties`, `StudyYears`, `Departments`, `[References]`, `SubjectReferences` and `LearnerAcademicProfiles`.
- **`Tracks` gains:** `UniversityId`, `StudyYearId`, `DepartmentId` and `Status`, with these constraints and indexes:
  - `CK_Tracks_Status`;
  - `CK_Tracks_Placement`: a university subject must have both a university and a year;
  - `UQ_Tracks_Subject`: title unique per year and department;
  - `IX_Tracks_UniversityId`.
- **`Lessons` gains:** `ReferenceId`, and `slides` as an allowed `ChapterSource`.
- **`ChapterCompletions` gains:** `ReferenceId`, `'reference'` as an allowed `CompletedVia`, and `CK_ChapterCompletions_ReferenceMatchesVia`.
- **`LearnerEnrollments` gains:** `ReferenceId`.

Existing tracks became `Published` with no university, so they behave exactly as before.

[`db/migrations/010_account_type_and_university_admins.sql`](../../db/migrations/010_account_type_and_university_admins.sql) adds:

- the `UniversityAdmin` value in `CK_Users_Role`;
- the `Users.UniversityAdminAssignments` table, with primary key (`UserId`, `UniversityId`). `UniversityId` has no foreign key, because references across modules carry none.

Entities: `ContentDA/Entities/University.cs` (University, Faculty, StudyYear, Department and their status lists), `Reference.cs` and `LearnerAcademicProfile.cs`.

## Configuration

| Setting key | Default | Meaning |
|---|---|---|
| `Jwt:AccessTokenExpirationMinutes` | 15 | How long an issued token keeps the role it was issued with. A new University admin gets the role at their next sign-in. This is the only setting that affects the feature; it has no settings of its own. |

## Rules and edge cases

- **Statuses and what students see:**
  - A Suspended or Archived university hides all of its content from students at once. Their progress is kept and comes back when the university is Active again.
  - An Archived subject or reference is hidden from new students. Students who already started can continue.
  - An Archived faculty, year or department disappears from browsing. Enrolled students keep their lessons.
- **Draft is one-way once students exist.** A subject with enrolments cannot go back to Draft (409). Neither can a reference with learners, meaning an enrolment on it, progress on its lessons, or a completion by it.
- **Delete is only for structure nobody has used.** Anything with children or students answers 409 and tells the admin to archive instead.
- **A study year with departments cannot be switched to "no departments"** (409).
- **Editing a reference's `SourceType`** also rewrites `ChapterSource` on its lessons, so the two stay in step.
- **A lesson may point only at a reference linked to its chapter's subject.**
- **`isAvailable: false`** on an enrolment in `GET /api/academics/me` means the subject is a Draft or its university is not Active. The app should offer to choose again.

## Tests

- `Tests/Integration.Tests/Phase1AcceptanceTests.cs`:
  - `AUniversityAdminDoesNotGoOutsideTheirUniversity_EvenKnowingTheIds`: the admin is appointed through the API and has full access to their own university. Every read or write of the other university is 404 or fails. The kids track and the Platform-only endpoints are refused.
  - `ADraftSubjectAndASuspendedUniversityAreInvisibleToStudents`
  - `StudentProgressIsNeverLost_AcrossReferenceUniversityAndContentChanges`: completion by reference, switching reference, moving university.
- `Tests/Integration.Tests/KnownLimitsContentTests.cs`, `TheAdminSubjectListCostsTheSameQueriesForOneSubjectOrMany_AndItsCountsAreRight`: a command counter on the Content context shows the subject list runs the same number of queries for one subject and for five; the counts and the visibility flag are right for an open, enrolled subject and for drafts with and without chapters.
- `Tests/Content.Tests/ChapterOrderingTests.cs` covers the parallel paths: `TwoBooksOfTheSameSourceTypeAreTwoParallelPaths`, `FinishingAnyOneReferenceCompletesTheChapter_AndSaysWhichReference`, `PathsListReferencesFirstThenLegacySources_EachOnce` and `AnEmptyChapterIsNeverCompleted`.

## Known limits and next steps

- **Fixed 2026-10-05: "Archived = closed to new content" is now enforced.** Creating a faculty, year, department, subject or reference, linking a reference, uploading an import, or approving one under an Archived university answers **409**. Suspended stays open, so content can be prepared while it is hidden. Covered by `Tests/Integration.Tests/HardeningTests.cs`.
- **Fixed 2026-10-05: appointment checks the account.** Only a `Parent` account (or one that is already a University admin) can be appointed, and inactive accounts are refused. A learner's account is never converted, which also makes "removal returns the account to `Parent`" correct.
- **Fixed 2026-10-05: a missing faculty, year or department is 404 for everyone.** For the Platform admin, a missing row used to read as "in scope" and fail later with a 500.
- **Fixed 2026-10-05: out-of-scope writes are 404.** Lesson, chapter (level) and content-block writes in another university answered 400. They now answer 404, like every other endpoint.
- **One university per admin** is enforced in code, not by a database constraint (the primary key is (`UserId`, `UniversityId`)).
- **Fixed 2026-10-05: University admins author quizzes** for their own university's lessons and chapters, the level-skip quiz included. See [University admin quizzes](university-admin-quizzes.md).
- **Fixed 2026-10-06: the admin subject list is one query.** `AcademicAdminService.GetSubjectsAsync` projects every subject with its chapter, reference and enrolment counts and its "visible to students" flag as correlated subqueries of a single statement (`DescribeSubjects`), plus the scope check: a constant number of queries, whatever the length of the list. The single-subject reads use the same projection.
