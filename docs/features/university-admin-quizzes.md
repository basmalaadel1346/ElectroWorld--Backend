# University admin quizzes

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 1 scoped admin permissions, applied to assessments; phase 2 import review (the admin who imports a book reviews and activates its questions).

## Why

A University admin can import a book for their university. Approval creates an **inactive** lesson quiz of **inactive** questions (see [Content import](content-import.md)). Until now every Assessment admin endpoint was `[Authorize(Roles = "Admin")]`, so the admin who imported the book could not review or activate its questions. Someone with Platform rights had to do it. They also could not write a quiz for their own chapters.

The quiz, question and option endpoints are now open to both kinds of admin. A University admin manages a quiz exactly when they manage the lesson or chapter it belongs to.

## Who can do what

| | Platform admin (role `Admin`) | University admin (role `UniversityAdmin`) |
|---|---|---|
| Lesson quizzes (`LessonQuiz`, `LessonReview`): read, create, edit, activate | every lesson | lessons of their own university; anything else is **404** |
| Chapter quizzes (`LevelAssessment`, `LevelSkip`): read, create, edit, activate | every chapter (level) | chapters of their own university; anything else is **404** |
| Questions and options of those quizzes | yes | same scope as the quiz |
| Quizzes on the kids track and the original non-university courses | yes | **404**: these belong to no university |
| `Standalone` and `Placement` quizzes, and their questions | yes | **403** |
| Categories and topics: read (`GET /api/assessment/categories…`, `GET /api/assessment/topics…`) | yes | yes: they are global, and the question form's topic picker needs them |
| Categories and topics: create, edit, activate | yes | **403** |
| Students | 403 on every endpoint here | |

The rules:

- **Out of scope is 404, never 403**, with the same message as a missing row. This is the rule of the whole university structure (see [University structure](university-structure.md)).
- **Platform-only quizzes are 403.** A `Standalone` or `Placement` quiz is bound to no lesson or chapter, so it belongs to no university. It stays the Platform admin's, and a University admin gets the 403 their role always got for it. Its existence is not another university's secret, so 403 gives nothing away.

## How it works

### The scope comes from the Content module

Quizzes point at lessons and levels by id, with no foreign key, because they live in another module. So Assessment asks Content who owns them, through a Shared contract:

- **`Shared/Content/IContentScope.cs`** has three methods:
  - `CanManageLessonAsync(actor, lessonId)`;
  - `CanManageLevelAsync(actor, levelId)`;
  - `GetManagedContentAsync(actor)`, which returns every lesson and level id the actor manages, or `ManagedContent.Everything` for the Platform admin.

  The actor is a `ContentScopeActor`, built by the controller from the token (`ContentScopeActor.From(User, userId)`).
- **`ContentBL/Services/ContentScopeService.cs`** implements it on top of `ContentAccess`, so the answer is exactly the one the Content endpoints give. The University admin's universities are read from the database on every call. A revoked admin is therefore out of scope at once, even with an old token.

### Every admin method asks first (`QuizAuthoringScope`)

`AssessmentBL/Services/QuizAuthoringScope.cs` decides. Each quiz type is bound to something (`QuizAuthoringScope.BindingOf`):

| Quiz type | Bound to | A University admin needs |
|---|---|---|
| `LessonQuiz`, `LessonReview` | the lesson (`LessonId`) | `CanManageLessonAsync` |
| `LevelAssessment`, `LevelSkip` | the level (`LevelId`) | `CanManageLevelAsync` |
| `Standalone`, `Placement`, and any type added later | the platform | nothing: 403 |

Every admin method of `IQuizService`, `IQuestionServiceForAdmin` and `IQuestionOptionServiceForAdmin` takes the actor and calls the scope **before** it reads or writes anything:

- `EnsureCanManageQuizAsync`, `EnsureCanManageQuestionAsync` and `EnsureCanManageOptionAsync` resolve the row to its quiz, and the quiz to its lesson or level.
- `EnsureCanCreateAsync` checks the **target** of a new quiz: its type and the lesson or level it names. A new question is checked against the quiz it names, and a new option against the question it names. Nothing can be planted in another university's content.
- `RestrictAsync` filters the quiz list to the caller's lesson and level ids.

For the Platform admin each check returns at once, with no extra query, so their behaviour is unchanged.

Out-of-scope rows throw `KeyNotFoundException` (404). Platform-only types throw the new `Shared.Common.Exceptions.ForbiddenException`, which `ExceptionMiddleware` maps to 403.

**Nothing moves between lessons or universities.** `UpdateQuizDto` has no `quizType`, `levelId` or `lessonId`; `UpdateQuestionDto` has no `quizId`; an option update has no `questionId`. A quiz, question or option therefore stays where it was created, and naming another lesson in an update body is ignored. If a "move" is ever added, it must call `EnsureCanCreateAsync` for the target as well as the existing check for the source.

### Activation is unchanged

The rules are the same for both admins:

- A multiple-choice question needs at least two options and exactly one correct option.
- A true/false question needs exactly two options and one correct.
- An essay question has no options.
- Every image, the question's and each option's, needs a description.
- The only correct answer of an active question cannot be removed.
- A level-skip quiz owns no questions.
- Publishing a quiz retires the active quiz in the same slot (one per lesson, one level-skip per chapter). That slot is the same lesson or chapter, so it is in the caller's scope too.

### An imported quiz is created once (`ImportKey`)

The approver writes the quizzes after its own transaction commits (see [Content import](content-import.md)), so that step may need a retry. `IImportedQuestionWriter.CreateDraftLessonQuizAsync(lessonId, title, questions, importKey, ct)` is idempotent by `importKey`:

- `ImportApprover` passes `import:{jobId}:lesson:{lessonId}`.
- When a quiz with that key exists, the writer creates nothing. It returns that quiz's id and its question ids in display order.
- Two retries racing each other are settled by `UQ_Quizzes_ImportKey`. The loser forgets its unsaved rows and returns the winner's quiz.
- The same key with a different lesson id throws `InvalidOperationException`. That is a caller bug, and answering with the other lesson's quiz would file questions under the wrong lesson.
- Without a key (null or blank), every call creates a quiz, as before.

## API

Payloads are unchanged: see [docs/FRONTEND_API.md](../FRONTEND_API.md).

| Method | Path | Before | Now |
|---|---|---|---|
| GET | `/api/quizzes/{quizId}` | Admin | AnyAdmin, scoped |
| GET | `/api/quizzes?quizType=&levelId=&lessonId=&isActive=` | Admin | AnyAdmin. A University admin's page holds only their lesson and chapter quizzes. `quizType=Standalone` or `Placement` is 403 for them. |
| POST | `/api/quizzes` | Admin | AnyAdmin. A University admin may create lesson and chapter types only, on their own lesson or chapter. |
| PUT | `/api/quizzes/{quizId}` | Admin | AnyAdmin, scoped |
| PATCH | `/api/quizzes/{quizId}/active?isActive=` | Admin | AnyAdmin, scoped |
| GET | `/api/questions?quizId=` | Admin | AnyAdmin, scoped by the quiz |
| GET | `/api/questions/{questionId}` | Admin | AnyAdmin, scoped |
| POST | `/api/questions` | Admin | AnyAdmin, scoped by the target quiz |
| PUT | `/api/questions/{questionId}` | Admin | AnyAdmin, scoped |
| PUT | `/api/questions/order?quizId=` | Admin | AnyAdmin, scoped by the quiz |
| PATCH | `/api/questions/{questionId}/active?isActive=` | Admin | AnyAdmin, scoped |
| GET | `/api/question-options?questionId=` | Admin | AnyAdmin, scoped by the question |
| POST | `/api/question-options` | Admin | AnyAdmin, scoped by the target question |
| PUT | `/api/question-options/{optionId}` | Admin | AnyAdmin, scoped |
| PATCH | `/api/questions/{questionId}/correct-option` | Admin | AnyAdmin, scoped |
| PUT | `/api/questions/{questionId}/options/order` | Admin | AnyAdmin, scoped |
| DELETE | `/api/question-options/{optionId}` | Admin | AnyAdmin, scoped |
| GET | `/api/assessment/categories`, `/api/assessment/categories/{id}`, `/api/assessment/topics`, `/api/assessment/topics/{id}` | Admin | AnyAdmin (2026-10-06). Topics and categories are global, so there is nothing to scope. |
| POST · PUT · PATCH | `/api/assessment/categories…`, `/api/assessment/topics…` | Admin | Admin (unchanged): one university's admin must not rename or retire what every university's questions use. |

The learner endpoints are unchanged: `/api/quizzes/for-lesson/{id}`, `/api/quizzes/for-level/{id}`, `/api/quiz-attempts…`, `/api/level-skip…`, `/api/placement…` and `/api/user-topic-stats…`.

## Data

[`db/migrations/014_assessment_university_scope.sql`](../../db/migrations/014_assessment_university_scope.sql):

- **`Assessment.Quizzes.ImportKey`** `NVARCHAR(100) NULL`.
- **`UQ_Quizzes_ImportKey`**: a unique index on `ImportKey`, filtered `WHERE ImportKey IS NOT NULL`, so quizzes made by hand are never keyed.
- **No schema change for the scope.** `Quizzes.LessonId` and `LevelId` stay plain columns with no foreign key. Content answers who owns them at run time.

Entity and model: `AssessmentDA/Entities/Quiz.cs` (`ImportKey`) and `AssessmentDA/Configurations/QuizConfiguration.cs` (the index and the max length).

## Configuration

None of its own. As for every University admin permission, `Jwt:AccessTokenExpirationMinutes` decides when a newly appointed admin's token carries the role (see [University structure](university-structure.md)).

## Rules and edge cases

- **The 404 messages are the missing-row messages:**
  - `الاختبار رقم {id} غير موجود` for a quiz;
  - `السؤال رقم {id} غير موجود` for a question;
  - `الاختيار رقم {id} غير موجود` for an option;
  - on creation, `الدرس رقم {id} غير موجود` or `المستوى رقم {id} غير موجود`.
- **A list filter naming another university's lesson or chapter** returns an empty page, not a 404. The list holds only the caller's quizzes either way.
- **A revoked University admin** gets 404 on every quiz and an empty list at once, even before their token expires.
- **Topics.** A University admin may set a question's `topicId` to any existing topic, because topics are global, and lists them with `GET /api/assessment/topics` (filters `categoryId`, `learningLevel`, `isActive`) and the categories with `GET /api/assessment/categories`. They cannot create, edit or deactivate either.
- **How the split is enforced.** The controllers are `[Authorize(Roles = AnyAdmin)]`, and each write action adds `[Authorize(Roles = Admin)]`. ASP.NET Core requires both, so the writes stay Platform-only.
- **Students** see a quiz only when it is active and its lesson is visible to learners, whoever activated it. For a university lesson that means the lesson is published, its reference and subject are no longer Drafts, and the university is Active (see [Draft publishing](draft-publishing-and-visibility.md)).

## Tests

- [`Tests/Integration.Tests/UniversityAdminQuizTests.cs`](../../Tests/Integration.Tests/UniversityAdminQuizTests.cs) (5 tests, real HTTP against SQL Server):
  - `AUniversityAdminActivatesTheQuizTheirImportCreated_AndAStudentThenTakesIt`: import → approve → the admin's list holds exactly that quiz → an unanswered question is refused, then answered and activated → quiz activated → a student cannot start it while the lesson is a draft → the admin publishes lesson, reference and subject → the student finds, starts and submits it. It also checks the quiz's `ImportKey`, and that a writer retry with that key returns the same quiz.
  - `AnotherUniversitysQuizIs404_ForReadingWritingActivatingAndPlanting`: every read, write, activation and reorder on another university's quiz, question or option, and on a kids-track quiz, is a 404 with the missing-row message. Planting a quiz, question or option in another university is a 404. An update naming another lesson moves nothing. Lists hold only the admin's own quizzes. A revoked admin is out of scope at once.
  - `StandaloneAndPlacementQuizzesAndTaxonomyWritesStayThePlatformAdmins`: 403 for creating, reading, editing, activating and listing Standalone and Placement quizzes. Categories and topics: a University admin lists and reads them (200, filtered by category), but creating, editing and deactivating either is 403; a learner gets 403 for the reads too.
  - `AUniversityAdminActivatesUnderEveryExistingRule`: options, the correct answer, image descriptions, a level-skip quiz owning no questions, and the one-active-quiz-per-lesson swap.
  - `TheImportedQuizWriterCreatesOneQuizPerImportKey`: the same key twice, two racing calls, no key, and a key reused for another lesson.
- [`Tests/Assessment.Tests/QuizAuthoringScopeTests.cs`](../../Tests/Assessment.Tests/QuizAuthoringScopeTests.cs):
  - `QuizAuthoringScopeTests` (21 cases): the binding of every quiz type; creation for both admins; list filtering; a Platform-only type filter.
  - `ImportedQuizKeyTests` (5 cases): the EF model declares the filtered unique index; the key is trimmed and limited to 100 characters.

## Known limits and next steps

- **Fixed 2026-10-06: University admins list topics and categories.** The read endpoints of `/api/assessment/topics` and `/api/assessment/categories` are open to `AppRoles.AnyAdmin`; the writes stay Platform-admin only.
- **A University admin's quiz list loads their lesson and level ids** from Content (two queries) and filters with one parameterised list. This is fine for a university's syllabus. At tens of thousands of lessons per university, a cached scope or a denormalised university id on quizzes would be better.
- **Each scoped call costs a few extra queries** for a University admin: their universities, then the lesson or level. The Platform admin pays nothing.
- **The import key returns the quiz as it is now.** If an admin reordered its questions between the first run and a retry, the returned question ids follow the new order.
