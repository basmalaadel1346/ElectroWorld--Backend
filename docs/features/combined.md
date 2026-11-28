# Account types

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 1: the learner account type (Child or University Student), chosen once at first login, the admin override, and the migration of existing students. Follow-up (migration 013): the change history, what a change does to enrolments, the Platform admin's user list, and the closed age gap.

## Why

The app serves two separate products. Children get a gamified ladder with child-safety rules. University students get a syllabus per subject (see [University structure](university-structure.md)). Before migration 010, the learner type was stored on each enrolment (006), so one person could pick "child" on one screen and "university student" on the next.

The approved decision is that the type belongs to the account. The learner chooses it once. Every later login enters as the same type. A child cannot switch themselves into the university track, and a university student cannot switch into the kids track. Only Support can change it, through a Platform admin. Every change is kept in the account's history, and a change moves the learner off the old type's track without losing any progress.

## Who can do what

A learner of either kind has the role `Child` (`AppRoles.Child`). The account type says which kind.

| Action | Learner (role `Child`) | Parent | University admin | Platform admin (`Admin`) |
|---|---|---|---|---|
| Choose own account type, first time | yes | 400 (not a learner) | 400 | 400 |
| Send the same type again | 200, no change | — | — | — |
| Change own type after choosing | 409 | — | — | — |
| Switch back to an old track of the other type | 409 | — | — | — |
| Change any learner's type | 403 | 403 | 403 | yes, with a reason |
| Read any account's type history | 403 | 403 | 403 | yes |
| List and filter accounts | 403 | 403 | 403 | yes |

The admin endpoints span every account on the platform, not one university, so a University admin gets 403 for the whole endpoint (not a 404 per account).

## How it works

1. **The app learns that a choice is needed.** Every auth response (`AuthResponse`) and `GET /api/users/me` include `accountType` and `accountTypeRequired`. `accountTypeRequired` is `true` only when the role is `Child` and `AccountType` is NULL. When it is true, the app shows the "Child or University Student" screen before anything else.
2. **The learner chooses.** `PUT /api/users/me/account-type` with `{ "accountType": "UniversityStudent" }` calls `LearnerAccountService.ChooseAsync`, which checks in this order:
   - The value is normalised, case-insensitive, to `Child` or `UniversityStudent` (`LearnerTypeNames.Normalize`). Anything else is `Invalid`.
   - The user exists (`NotFound`) and has the role `Child` (`NotALearner`).
   - If the account already has the same type, the outcome is `AlreadyThis` (success). If it has the other type, the outcome is `AlreadyOther` (409).
   - The learner's age, when known, must fit the chosen type (`AgeNotAllowed`).
   - On success `AccountTypeWriter.TryWriteAsync` saves `AccountType`, `AccountTypeChosenAt` (now) and `AccountTypeSetByUserId` (the learner) with a conditional update (`WHERE AccountType IS NULL`), and writes the history row (`SelfChoice`) **in the same transaction**.
   - Then any current enrolment of the other learner type stops being current (see *What a type change does to enrolments*). This matters for learners from before 010: migration 006 put everyone with progress on the kids ladder, so one who now chooses University Student is asked for a track instead of being sent there.
3. **The start screen can also fix it.** `PUT /api/content/learner-type` (`TrackService.ChooseAsync`) calls the same `ILearnerAccount.ChooseAsync` before enrolling. A learner's first choice there also fixes the account type (and writes the same history row), and choosing the other type later is a 409. For parents and admins the outcome is `NotALearner`, which the start screen ignores, so they keep enrolling as before.
4. **The type decides what is offered.**
   - `GET /api/content/learner-type` lists both options while the type is NULL. Once a type is chosen, it lists only that type's option. The response also carries `accountType` and `trackSelectionRequired`.
   - The university catalogue (`/api/academics/*`, `AcademicCatalogService.GateAsync`) is open only to `UniversityStudent`. A `Child` account gets 403 with `"المسار الجامعي لحسابات الطلاب الجامعيين بس"`. An account with no type gets 409 with `"اختار نوع الحساب الأول (PUT /api/users/me/account-type)"`.
   - `GET /api/academics/me` has no gate and reports the type and `trackSelectionRequired` to everyone.
   - `PUT /api/content/learner-type/current/{trackId}` refuses (409) an enrolment whose learner type is not the account's: a learner cannot switch back into the other product.
5. **Support changes it through a Platform admin.** `PUT /api/admin/users/{userId}/account-type` with `{ accountType, reason }` (`UserService.AdminSetAccountTypeAsync`):
   - It validates the type and requires a reason (trimmed, 1–500 characters), finds the user (404 if missing), requires a learner account, and checks the age against the **new** type.
   - If the account already has that type, nothing changes and no history row is written. The enrolment step still runs, because it is idempotent and lets Support repair a learner whose enrolment step failed.
   - Otherwise `AccountTypeWriter.TryWriteAsync` overwrites `AccountType`, sets `AccountTypeChosenAt` to now and `AccountTypeSetByUserId` to the admin, and writes the history row (`AdminOverride`, previous type, new type, reason, admin) in **one transaction**. The update is conditional on the type still being what was read; if another request changed it meanwhile, nothing is written and the answer is 409.
   - It writes one Information log line: admin id, user id, previous type, new type, and the reason clipped to 200 characters.
   - **After** the commit, the learner's current enrolment of the old type stops being current. A failure there is logged as an error and never undoes the override.
6. **Support can see the history and find the learner.** `GET /api/admin/users/{userId}/account-type/history` returns every change, newest first (`AdminUserService.GetAccountTypeHistoryAsync`). `GET /api/admin/users` lists accounts with filters and paging (`AdminUserService.ListAsync`).

### What a type change does to enrolments

The account type lives in the Users module and enrolments in Content, so the Users side calls the Shared contract `ILearnerTypeTransition` (`Shared/Content/ILearnerTypeTransition.cs`), implemented by `ContentBL/Services/LearnerTypeTransitionService.cs`:

- `EndOtherTypesAsync(userId, accountType)` sets `IsCurrent = 0` on every current enrolment whose `LearnerType` is not the new type, in one `UPDATE`. That is the only change. No enrolment, chosen reference, placement, chapter completion or lesson progress is deleted.
- It runs after the type change has committed (`AccountTypeWriter.MoveEnrolmentsAsync`), never cancelled by the client, best effort and logged.
- **The read path heals itself.** Every endpoint that reports the current track applies the same rule, `LearnerTypeTransitionRules.CountsAsCurrent`: a current enrolment counts only if its learner type is the account's (an account with no type keeps whatever is current). So even if the enrolment step failed, the learner is asked to choose:
  - `GET /api/content/learner-type`: `current` is absent and `trackSelectionRequired` is `true`.
  - `GET /api/content/learner-type/enrollments`: every enrolment is listed, but none of the other type has `isCurrent: true`.
  - `GET /api/academics/me`: `trackSelectionRequired` is `true`, and the university enrolments are still listed with their progress.
  - `GET /api/content/chapters` without `trackId`: 400 "choose a track first", not the old track's map.
  - `ILearnerEnrollment.GetCurrentAsync` (placement, the tutor, the AI context): no current track.
- **Switching back loses nothing.** After a second override back to the original type, the learner chooses the old track again (it shows `isEnrolled: true`) and continues where they were: the enrolment row is reused, and completions and progress were never touched. The old track is not made current automatically; the learner confirms it on the chooser.

### How existing students were migrated

Migration 010 adds the three columns as nullable, and **every existing user gets NULL on purpose**. Nothing is inferred from past enrolments: a parent account that once tried the kids track is not a child. Because the value is NULL, `accountTypeRequired` is true at the first login after the update, and each existing learner chooses for themselves. The `LearnerType` column on each existing enrolment stays as a record of what that enrolment was.

Migration 013 then:

- gives every account that already has a type one history row, dated `AccountTypeChosenAt`. If the type was set by the learner (`AccountTypeSetByUserId` is their own id) the row is a `SelfChoice`. Otherwise it is an `AdminOverride` whose previous type was never stored, and its `reason` says so: `"اتغيّر قبل ما سجل التغييرات يتعمل (013)، فالنوع اللي قبله والسبب موجودين في لوج السيرفر بس."`;
- applies the enrolment transition once to accounts changed before 013: a current enrolment whose `LearnerType` differs from the account's type stops being current.

### Age rules per type

The age limit is set per account type, not as one global range (`UsersSettings`):

- **Child:** `ChildMinAge`–`ChildMaxAge`, 6–15 by default.
- **University student:** `UniversityMinAge`–`MaxAge`, 16–100 by default.
- **No type yet** (registration): the union of both ranges, 6–100 by default. The type's own range is checked when the type is chosen.
- `PUT /api/users/me` and the set-age call (`SetAgeAsync`) check a new age against the range of the account's current type.

Registration accepts the union, so the two ranges must leave no age out. Otherwise a learner of that age registers and then fits neither type. **The application refuses to start** when they do, or when a range is inverted (`UsersSettings.ConfigurationErrors`, checked by `UsersSettingsValidator` with `ValidateOnStart` in `UsersModule`). For example, `ChildMaxAge = 14` stops startup with "Age 15 fits no account type (Child 6–14, University Student 16–100), yet registration accepts it …".

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md).

| Method | Path | Who | Purpose |
|---|---|---|---|
| POST | `/api/auth/login`, `/register`, `/google`, `/guest` | anyone | Each returns an `AuthResponse` that includes `accountType` and `accountTypeRequired`. |
| GET | `/api/users/me` | any signed-in user | Profile, including `accountType` and `accountTypeRequired`. |
| PUT | `/api/users/me/account-type` | learner (role `Child`) | The first-login choice. 200, 400, 404 or 409. |
| PUT | `/api/admin/users/{userId}/account-type` | Platform admin | Support's change. `reason` is required (≤ 500). 200, 400, 403, 404 or 409 (changed by another request at the same moment). |
| GET | `/api/admin/users/{userId}/account-type/history` | Platform admin | The account's type changes, newest first. 200, 403 or 404. |
| GET | `/api/admin/users` | Platform admin | Accounts, filtered and paged, newest first. 200, 400 or 403. |
| GET | `/api/content/learner-type` | any signed-in user | Start-screen options, filtered by account type, with `trackSelectionRequired`. |
| PUT | `/api/content/learner-type` | any signed-in user | Enrol in a track. Also fixes the account type on a learner's first choice. |
| GET | `/api/content/learner-type/enrollments` | any signed-in user | Every enrolment; one of the other type is never `isCurrent`. |
| PUT | `/api/content/learner-type/current/{trackId}` | any signed-in user | Switch the current track. 409 for an enrolment of the other type. |
| GET | `/api/academics/me` | any signed-in user | The university home, with `trackSelectionRequired`. |

**History row** (`AccountTypeChangeResponse`): `id`, `previousType` (absent for a first choice), `newType`, `source` (`SelfChoice` | `AdminOverride`), `reason` (absent for a self choice), `changedByUserId`, `changedByName` (absent if that account no longer exists), `changedAt`.

**List query** (`AdminUserQuery`), every filter optional and combined:

- `accountType` is `Child`, `UniversityStudent` or `none`, in any letter case. `none` means no type: learners who have not chosen, plus every parent and admin.
- `role` is `Parent`, `Child`, `Admin` or `UniversityAdmin`, in any letter case.
- `search` matches part of the name or email, case-insensitive, up to 100 characters.
- `isActive` filters on the account state.
- `page` starts at 1. `pageSize` is 1–100 (default 20). Paging values out of range are clamped.

The answer is `{ items, page, pageSize, totalCount }`, newest first. Each item has `id`, `email`, `fullName`, `role`, `accountType`, `accountTypeChosenAt`, `age`, `isActive` and `createdAt`. An unknown `accountType` or `role` is a 400, not an empty page.

Refusal messages, quoted from the code:

- **409:** `"نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق. تواصل مع الدعم لو محتاج تغييره."`
- **409, switching to an old track of the other type:** `"المسار ده لنوع حساب تاني، فمينفعش يتفتح من حسابك. اختار مسار من شاشة البداية."`
- **409, two overrides at once:** `"نوع الحساب اتغيّر في نفس اللحظة من طلب تاني. حدّث البيانات وحاول تاني."`
- **400, not a learner:** `"نوع الحساب بيتحدد لحسابات المتعلمين بس"`
- **400, age:** `"سن حساب الطفل لازم يكون بين 6 و 15 سنة"` or `"سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر"`, with the numbers taken from settings.
- **400, admin override without a reason:** `"سبب التغيير مطلوب"`. **Reason too long:** `"سبب التغيير لازم ميزيدش عن 500 حرف"`.
- **400, list filters:** `"نوع الحساب غير صالح (Child | UniversityStudent | none)"`, `"الدور غير صالح (Parent | Child | Admin | UniversityAdmin)"`, `"كلمة البحث لازم متزيدش عن 100 حرف"`.

## Data

Created by [`db/migrations/010_account_type_and_university_admins.sql`](../../db/migrations/010_account_type_and_university_admins.sql), Part 1, and [`db/migrations/013_account_type_audit_and_transitions.sql`](../../db/migrations/013_account_type_audit_and_transitions.sql). Both can be re-run safely.

| Column (`Users.Users`) | Type | Meaning |
|---|---|---|
| `AccountType` | `NVARCHAR(20) NULL` | `Child` or `UniversityStudent`. NULL until chosen. `CK_Users_AccountType` enforces the two values. |
| `AccountTypeChosenAt` | `DATETIME2(3) NULL` | When it was last set, by the learner or by an admin. |
| `AccountTypeSetByUserId` | `UNIQUEIDENTIFIER NULL` | Who set it last. It equals the user's own id for a first choice and the admin's id for an override. |

`IX_Users_CreatedAt` (013) serves the admin list, newest first.

| Column (`Users.AccountTypeChanges`, 013) | Type | Meaning |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | `PK_AccountTypeChanges`. |
| `UserId` | `UNIQUEIDENTIFIER` | Whose type. `FK_AccountTypeChanges_Users` → `Users.Users`, `ON DELETE CASCADE`. |
| `PreviousType` | `NVARCHAR(20) NULL` | NULL for a first choice. |
| `NewType` | `NVARCHAR(20)` | `Child` or `UniversityStudent`. |
| `Source` | `NVARCHAR(20)` | `SelfChoice` or `AdminOverride`. |
| `Reason` | `NVARCHAR(500) NULL` | Required for `AdminOverride`, NULL for `SelfChoice`. |
| `ChangedByUserId` | `UNIQUEIDENTIFIER` | The learner or the admin. No foreign key, so the record outlives the admin's account. |
| `ChangedAt` | `DATETIME2(3)` | `DF_AccountTypeChanges_ChangedAt` = `SYSUTCDATETIME()`. |

Constraints: `CK_AccountTypeChanges_PreviousType`, `CK_AccountTypeChanges_NewType`, `CK_AccountTypeChanges_Source`, `CK_AccountTypeChanges_Reason` (an override has a non-blank reason), and `CK_AccountTypeChanges_SelfChoice` (a self choice has no previous type and was made by the learner). Index `IX_AccountTypeChanges_UserId_ChangedAt (UserId, ChangedAt DESC)`.

013 also contains the one-time enrolment transition (Part 3). It is the only statement that spans two schemas: it reads `Users.Users` and updates `LearningContent.LearnerEnrollments.IsCurrent`. It is DML only, and no foreign key crosses modules.

Parts 2 and 3 of migration 010 add the `UniversityAdmin` role and `Users.UniversityAdminAssignments` (see [University structure](university-structure.md)). EF mapping: `UsersDA/Context/UsersDbContext.Accounts.cs`, entity `UsersDA/Entities/AccountTypeChange.cs`.

## Configuration

| Setting key | Default | Meaning |
|---|---|---|
| `Users:ChildMinAge` | 6 | Lowest age for a Child account. |
| `Users:ChildMaxAge` | 15 | Highest age for a Child account. |
| `Users:UniversityMinAge` | 16 | Lowest age for a University Student account. |
| `Users:MaxAge` | 100 | Sanity ceiling for any age. This is not a policy. |

The settings are bound in `UsersBL/UsersModule.cs` and set in `ElectroWorld/appsettings.json`. They are validated at startup: a minimum below 1, an inverted range, or any age between the two ranges stops the application with an `OptionsValidationException` that names the settings.

## Rules and edge cases

- The type is read case-insensitively and stored in its canonical spelling.
- An unknown age (NULL) fits either type.
- Sending the type the account already has returns 200 and changes nothing (`AlreadyThis`). The same holds for the admin override: no new history row.
- Parents and admins never have an account type, and `accountTypeRequired` is always false for them. Their enrolments are never affected by the transition rule.
- The type on an enrolment and the type on the account are separate checks. `PUT /api/content/learner-type` requires the track's `LearnerType` to equal the requested type, **and** the requested type must match the account's type.
- The admin override also works on an account that never chose. It then acts as the first choice, but is recorded as an `AdminOverride` with its reason.
- The override changes the `Users` row, adds one history row, and turns off the current flag of the old type's enrolment. It deletes nothing: enrolments, completions and progress all stay.
- The history row and the change are one transaction. A change without a row, or a row without a change, cannot happen.
- Two simultaneous changes cannot both win. A first choice is conditional on `AccountType IS NULL`, and an override is conditional on the type it read. The loser writes nothing.

## Tests

- `Tests/Integration.Tests/Phase1AcceptanceTests.cs`, `TheAccountTypeIsChosenOnce_AndDecidesTheTrack`. It proves that:
  - a new learner gets `accountTypeRequired: true`;
  - the university catalogue answers 409 until a type is chosen and 200 after;
  - choosing the same type again is fine;
  - choosing the other type is 409, both through `/api/users/me/account-type` and through `/api/content/learner-type`;
  - a Child account gets 403 from the catalogue;
  - a 9-year-old cannot choose University Student (400);
  - a Platform admin can change the type with a reason.
- `Tests/Integration.Tests/AccountTypeTests.cs` proves that:
  - a 15-year-old can choose Child, a 15-year-old cannot choose University Student, and a 16-year-old cannot choose Child;
  - a host configured with an age gap does not start;
  - the self choice (through the start screen) and the override (with its trimmed reason) each write one history row, newest first. A blank or over-long reason and a same-type override write none;
  - an override turns off the old track's current flag in the database, sets `trackSelectionRequired` on both screens, refuses switching back (409) and the map without `trackId` (400), and leaves every progress, completion and enrolment row. Switching back and choosing the subject again finds the chapter still complete;
  - a stale current enrolment of the other type (the transition "never ran") reads as no track on every endpoint;
  - `GET /api/admin/users` filters by account type (including `none`), role, search and `isActive`, orders newest first, and pages without gaps or repeats. A bad filter value is 400;
  - a University admin, a parent and a learner get 403 from all three admin endpoints.
- `Tests/Tutoring.Tests` (unit, no database):
  - `PromptEngineeringTests.AFifteenYearOldChildIsTaughtAsFifteen_ThoughTheWireCarriesFourteen`: a 15-year-old Child account reaches the direct-path prompt as `Age: 15`, while `AiPayloadLimits.Age(15)` is 14 for the FastAPI wire.
  - `PromptEngineeringTests.TheChildProfileCoversTheWholeChildAccountRange`: the child profile names the 14–15 band, speaks to them as teenagers, and still forbids symbols and algebra.
  - `PseudonymAndPayloadTests.AgeIsClampedIntoTheRangeTheServiceAccepts` includes 15 → 14.
- `Tests/Users.Tests` (unit, no database):
  - `AgeRuleTests`: `AgeRange`, `AgeFits` and `AgeMessage` at 5, 6, 15, 16, 100, 101, a NULL age and no type, and that every age registration accepts fits a type.
  - `AgeSettingsValidationTests`: the gap check, inverted ranges, the validator, `ValidateOnStart` through `AddUsersModule`, and the shipped `appsettings.json`.
  - `AdminUserFilterTests`: the list query's parsing and clamping.
  - `LearnerTypeTransitionRuleTests`: `LearnerTypeTransitionRules.CountsAsCurrent`.
- The test helper `VoltApp.SignInAsync(role, accountType, …)` (`Tests/Integration.Tests/VoltApi.cs`) seeds `AccountType` directly in the database, so such an account has no history row.
- Integration tests are skipped unless `VOLT_TEST_SQL` points at a throwaway SQL Server.

## Known limits and next steps

- **Fixed 2026-10-05: age 15 now fits the Child type.** The product decision is Child 6–15 and University Student 16+ (`Users:ChildMaxAge` = 15). The application refuses to start with any configuration that leaves an age between the two ranges, or inverts one.
- **Fixed 2026-10-05: the audit trail is a table.** `Users.AccountTypeChanges` keeps every change with its previous type, source, reason, who and when. It is written in the same transaction as the change and read through `GET /api/admin/users/{userId}/account-type/history`.
- **Fixed 2026-10-05: "once" holds under concurrency.** `ChooseAsync` now writes with a conditional update (`WHERE AccountType IS NULL`). Of two simultaneous first choices, only one changes the row; the other reads back what was saved and reports it as `AlreadyThis` or `AlreadyOther`. The override is conditional the same way (409 for the loser).
- **Fixed 2026-10-05: the override moves the learner off the old track.** The old type's enrolment stops being current and the app is told `trackSelectionRequired: true`. Nothing is deleted, and the read path applies the same rule if the enrolment step failed.
- **Fixed 2026-10-05: Parents and admins get 403 from `/api/academics/*`,** with "المسار الجامعي لحسابات الطلاب الجامعيين بس". Only a learner who has not chosen yet gets the 409 that tells them to choose (`ILearnerAccount.IsLearnerAsync`).
- **Fixed 2026-10-05: there is an admin list of accounts** (`GET /api/admin/users`, filter by account type, role, text and state), and unit tests for `UsersSettings.AgeRange` / `AgeFits` / `AgeMessage` (`Tests/Users.Tests`).
- Overrides made before migration 013 have no previous type or reason in the history (only in that day's server log). The backfilled row says so.
- Switching back does not make the old track current again by itself. The learner picks it on the chooser, and it resumes with all its progress. This is deliberate: the app always confirms the track after a type change.
- **Fixed 2026-10-06: the child AI audience is 6–15, like the Child account.** The direct path's child profile (`AIIntegration/Prompts/AudiencePromptProfile.cs`, `Child`) now has an age band for 14–15: a relation may be said in words with whole numbers ("double the resistance, half the current"), a component may be named with what it does in a real device, and they are spoken to plainly as teenagers — still no symbols and no algebra. The direct path reads the real age from `AiAudienceHint.LearnerAge`, so a 15-year-old is taught as 15. The FastAPI path still receives at most 14 (`AiPayloadLimits.MaxAge`), because that is the cap its schema documents (AI integration contract, section 11); raising it there needs the service's schema to change first.
- The list's `search` is a contains-match on name and email without a full-text index. That is fine at the current number of accounts. Revisit it if the list becomes slow.
# AI Assessment Seam

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase A (assessment AI seam) of the 2026-09-28 AI-seam proposal, moved onto the per-audience AI routing on 2026-10-06 (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)).

## Why

Three assessment features use AI: hints after a submission (task `Hints`), the Hint button during an attempt (task `Hint`), and essay grading (task `EssayEvaluation`). Until 2026-10-05 they had one path, an HTTP call to the FastAPI service. In a FastAPI outage every hint and every essay grade stopped.

The 2026-10-05 version added a second path (Claude called directly) with failover between the two. The 2026-10-06 version replaces that with the same **routing** the tutor uses: the path depends on who the learner is.

- **Children:** the FastAPI service, then the free Gemini model when it fails.
- **University students:** the free Gemini model only. They never reach the FastAPI service, which is built for children.
- **A learner with their own key** mapped to `hints` or `essay_grading`: their key first, then the route above.

Failover is automatic, every path has its own circuit breaker per seam, and every model answer goes through the [verify-and-fix loop](ai-verify-and-fix.md).

## Who can do what

| Actor | What they touch |
|---|---|
| Learner | Uses the seam indirectly: submitting a quiz (hints and essay grading run on background workers) and pressing Hint. They never see which path answered. A university student may add their own key for `hints` and `essay_grading` (Pro mode). |
| Admin | Reads `GET /api/tutoring/admin/status` (`seams[]`) and `GET /api/tutoring/admin/ai-spend` to see which paths are serving and what they cost. |
| Operator | Configures the routes (`Ai:Routing`), the FastAPI endpoints, and the Gemini and Claude keys. A change needs a restart. |

## How it works

### 1. One interface, a routed implementation

AssessmentBL resolves `IAiHintGenerator`, `IAiHintButton` and `IAiEssayEvaluator`. All three wrap the internal `IExternalAiProvider` (`AIIntegration/IExternalAiProvider.cs`). `AIIntegration/DependencyInjection.cs` registers `AIIntegration/Routing/RoutedExternalAiProvider.cs` behind it (transient). For each call it builds the learner's route from these paths:

| Path | Implementation | Usable for a task when |
|---|---|---|
| `UserKey` | `Assessment/DirectExternalAiProvider` over the learner's own Claude, OpenAI or Gemini key | the learner mapped a key to `hints` (both hint tasks) or `essay_grading`, and Pro mode allows them |
| `FastApi` | `HttpExternalAiProvider`. `Hints` and `Hint` share `Ai:HintsEndpoint`; essays use `Ai:EssayEvaluationEndpoint`. | that endpoint is non-blank |
| `Gemini` | `Assessment/DirectExternalAiProvider` over `Llm/GeminiConnection` (platform key) | `Ai:Gemini:ApiKey` or `GEMINI_API_KEY` is set |
| `Direct` | `Assessment/DirectExternalAiProvider` over `Claude/ClaudeConnection` (platform key) | an operator lists it in the children's route, and `Ai:Direct:ApiKey` or `ANTHROPIC_API_KEY` is set |

`SupportsHints` and `SupportsEssayEvaluation` are true when **any** path of either audience's route supports the task. A deployment with no FastAPI essay endpoint but a Gemini key therefore still grades essays.

### 2. The route for one call

`RoutedExternalAiProvider.RouteAsync` asks `AiCallerResolver` who the call is for (the account type decides; see [AI routing and Pro mode](ai-routing-and-pro-mode.md), section 1), then:

1. puts the learner's own key for the task first, if there is one;
2. adds the audience's route from `AiRoutePlan` (`Ai:Routing:Child`, default `FastApi → Gemini`; `Ai:Routing:University`, default `Gemini`, and nothing else is allowed);
3. throws `AiTutorServiceException` when no path of the route is usable for the task.

Background work sets the caller itself: `AttemptFollowUpWorker` (hints and the first essay grading after a submit) and `EssayEvaluationService` (each attempt's essays) wrap their AI calls in `AiCaller.Begin(learnerId)`.

### 3. Down the route (`AiChainPolicy`)

`AIIntegration/Routing/AiChainPolicy.cs`, the same rules as the tutor:

1. Try the paths in order. A path whose breaker is open is skipped, unless it is the last usable one.
2. A thrown exception is that path's failure. Its breaker counts it, and the **same request** goes to the next path.
3. A result is never a failure. `Skipped` and a refusal are answers, so the route stops there.
4. **Except an answer the backend would only drop.** On every path but the last, `RoutedExternalAiProvider` checks the answer: a hint that leaks the answer (or is empty or over 400 characters), a hint for a question that was not asked, or an `Ok` grade that is missing or outside `0…maxPoints`. Such an answer moves on to the next path **without** counting against the breaker. On the last path the answer is returned, and the backend's checks deal with it.
5. Caller cancellation is rethrown. It is not counted and not retried.
6. **Every path but the last has its own deadline.** A learner's own key gets `Ai:Assessment:UserKeyHintTimeoutSeconds` (10 s) for both hint tasks and `Ai:Assessment:UserKeyEssayTimeoutSeconds` (20 s) for essays. The platform paths get `Ai:Assessment:PrimaryHintTimeoutSeconds` (5 s) and `Ai:Assessment:PrimaryEssayTimeoutSeconds` (10 s). The FastAPI client has no timeout of its own, so without this a hanging path would use the caller's whole budget. Running out of it is a counted failure, and the next path answers in what is left of the caller's budget.
7. With `Ai:EnableAutomaticFailover` off, only the first usable path is called.

### 4. One breaker per seam and path (`AiCircuitBreakerRegistry`, `AiSeams`)

| Seam | Covers | Breaker keys |
|---|---|---|
| `assessment-hints` | `Hints` and `Hint` (one FastAPI endpoint) | `assessment-hints:FastApi`, `assessment-hints:Gemini`, … and `assessment-hints:userkey:{keyId}` |
| `assessment-essays` | `EssayEvaluation` | `assessment-essays:FastApi`, `assessment-essays:Gemini`, … and `assessment-essays:userkey:{keyId}` |
| `tutoring` | the tutoring endpoints | `tutoring:{path}` |

All breakers share `Ai:CircuitBreakerFailureThreshold` and `Ai:CircuitBreakerOpenSeconds`. After that many consecutive failures, calls skip that path for the open window. After the window, exactly one call probes it (half-open). A hint outage does not divert tutoring or essays, Gemini being down says nothing about FastAPI, and one learner's broken key opens a breaker for that key only.

### 5. The model paths (`DirectExternalAiProvider`)

`DirectExternalAiProvider` returns the same wire contracts as FastAPI, so the backend's own checks (`HintSafety`, essay range and shape checks) run unchanged on its output. One instance runs per connection: Claude or Gemini with the platform key, or a learner's own key.

- **Connections** (`ILlmConnection`): `Claude/ClaudeConnection` (structured output against a JSON schema, adaptive thinking, SDK retries 0, a cache breakpoint on the stable preamble), `Llm/GeminiConnection` (REST, `responseSchema` in Gemini's dialect) and, for learners' keys only, `Llm/OpenAiConnection`. Each sets its own per-call deadline. See [AI routing and Pro mode](ai-routing-and-pro-mode.md), section 6.
- **Effort and size:** `Hints` and `Hint` ask for low effort. Essays use the connection's default (`Ai:Direct:Effort` for Claude; Gemini and OpenAI send no effort setting). The output ceiling asked for is `min(Ai:Assessment:MaxTokens, 1024 + 768 × items)`. Claude uses it as given; Gemini and OpenAI use the larger of it and their own ceiling (`Ai:Gemini:MaxTokens`, `Ai:UserKeys:MaxTokens`).
- **Verify-and-fix:** every reply is parsed and checked (`AiOutputVerifiers.HintBatch`, `SingleHint`, `EssayGrades`, with the Assessment module's own leak rule through `IHintLeakCheck`). A reply that fails gets `Ai:VerifyFix:MaxAttempts` (1) fix turns; one that still fails is a failed call. See [AI verify-and-fix](ai-verify-and-fix.md).
- **Prompts** (`AssessmentPromptBuilder`): pure functions with no I/O. Each prompt has the task rules (escalation by press for `Hint`, never repeat an `earlier_hint`, a target of about 300 characters), the audience voice, and a language rule. Only `en` gives English; anything else gives Arabic. Hints carry the learner's age when known. Essay grading carries no learner context.
- **Guardrails** (`AssessmentGuardrails`), most binding first: answer secrecy (hints only), untrusted input, privacy and safety, output format. Every piece of learner or content text is fenced in tags. Any copy of those tags inside the text is neutralised, so a learner cannot close the fence around their own answer.
- **Schemas** (`AssessmentJsonSchemas`): `HintBatch`, `SingleHint` and `EssayGrades`. Every object is closed (`additionalProperties: false`). No `minimum`/`maximum`/length/item-count keywords are used, because structured outputs reject them (`Claude/SchemaRules.Unsupported`). Ranges are stated in the prompt and enforced by the verify step and the backend. `GeminiSchema` converts the same schemas for Gemini.

### 6. Audience

Two different things use the learner's audience:

- **The route** uses the learner's **account type** (`AiCallerResolver`). A university student is routed as one whatever their enrolment says.
- **The prompt's voice** uses the request's `Audience`, which `AssessmentBL/Services/AiRequestBuilder.ResolveAudienceAsync` takes from the learner's current enrolment (`LearnerType` → `child` or `university_student`). With no enrolment, or on a read error, it is `null`, and the prompt treats `null` as a child. `HintService`, `QuizAttemptService` (batch hints) and `EssayEvaluationService` fill it. The property is `[JsonIgnore]` on `GenerateHintsRequest`, `HintRequest` and `EssayEvaluationRequest`, so the FastAPI wire is unchanged. When no caller is known, this request audience also decides the route.

### 7. Refusals and odd output

- A refusal (Claude `stop_reason: refusal`, a Gemini safety block, an OpenAI `refusal` or `content_filter`) becomes `Skipped` with the reason "Declined by the model's safety classifier.". It is not an exception, so the route stops there. The design does not shop for a second provider to answer what the first declined.
- When a **batch** of essays is refused, they are re-graded one at a time. Only the essay that caused the refusal ends `Skipped`.
- Results for ids that were not asked about, and duplicate results, are dropped.
- An unknown status, a missing result, an empty or leaking hint, or a grade off the scale is a verification problem: the model gets a fix turn. If it is still wrong, the call throws. For essays that means `Pending` and a retry, never a final `Skipped`; on the Hint button the press does not use up a level.
- Points pass through unclamped (the verify step and the backend reject out-of-range points). `confidence` is clamped to 0–1, because out of range it would make the whole result unusable.
- Transport errors, 5xx, 429, timeouts and truncation (`max_tokens`, `MAX_TOKENS`, `length`) throw `AiTutorServiceException` at once.

## API

No endpoints of its own. It serves these (payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md)):

| Method | Path | Who | Purpose |
|---|---|---|---|
| POST | `/api/quiz-attempts/{attemptId}/submit` | Learner (own attempt) | Commits the score. `Hints` and the first `EssayEvaluation` then run on the background worker. |
| POST | `/api/quiz-attempts/{attemptId}/questions/{questionId}/hint` | Learner (own attempt) | Hint button (`Hint` task). |
| GET | `/api/tutoring/admin/status` | Admin | `seams[]`: one row per (seam, audience, path), for example `seam: "assessment-hints:child"`, `provider: "FastApi"`, `failoverProvider: "Gemini"`, `circuitState`, `consecutiveFailures`. |
| GET | `/api/tutoring/admin/ai-spend` | Admin | Calls and tokens per provider and feature, including `Hints`, `Hint`, `EssayEvaluation`. See [AI spend](ai-spend.md). |
| GET, POST, PATCH, DELETE | `/api/users/me/ai-keys…` | University student | Pro mode: map their own key to `hints` or `essay_grading`. See [AI routing and Pro mode](ai-routing-and-pro-mode.md). |

## Data

No tables of its own. Hints and essay grades go to the existing Assessment tables. Each call's usage is added to `Tutoring.AiSpend` under `FastApi`, `Gemini`, `Direct` or `UserKey` (migrations `db/migrations/008_ai_spend_circuit_attempts_retention.sql` and `016_ai_routing_user_keys_spend_history.sql`).

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Ai:Routing:Child` | `["FastApi", "Gemini"]` | The children's route, for every seam. A configured list replaces the default (it may drop or reorder entries). |
| `Ai:Routing:University` | `["Gemini"]` | The university students' route. Anything but `Gemini` is dropped at startup. |
| `Ai:EnableAutomaticFailover` | `true` | Off: only the first usable path is called. |
| `Ai:CircuitBreakerFailureThreshold` | `3` (1–100) | Consecutive failures before a path's breaker opens. |
| `Ai:CircuitBreakerOpenSeconds` | `60` (5–3600) | How long it stays open before one probe. |
| `Ai:HintsEndpoint` / `Ai:EssayEvaluationEndpoint` | `""` | FastAPI URLs. Blank means that task is not configured on the FastAPI path. |
| `Ai:Assessment:MaxTokens` | `6000` (512–32000) | Output ceiling for one direct hint or grading call. |
| `Ai:Assessment:PrimaryHintTimeoutSeconds` | `5` (1–60) | Deadline of every platform hint path except the last. |
| `Ai:Assessment:PrimaryEssayTimeoutSeconds` | `10` (2–120) | Deadline of every platform essay path except the last. |
| `Ai:Assessment:UserKeyHintTimeoutSeconds` | `10` (1–60) | Deadline of a learner's own key on hints when a path follows it. Code default; not in `appsettings.json`. |
| `Ai:Assessment:UserKeyEssayTimeoutSeconds` | `20` (2–120) | The same for essays. Code default; not in `appsettings.json`. |
| `Ai:Gemini:ApiKey` / `Ai:Gemini:Model` | `""` / `gemini-3.8-flash` | The free path. The key comes from user-secrets, `Ai__Gemini__ApiKey` or `GEMINI_API_KEY`. |
| `Ai:Direct:ApiKey` | `""` | The platform's Claude key: user-secrets, `Ai__Direct__ApiKey`, else `ANTHROPIC_API_KEY`. On this seam it is used only if `Direct` is in the children's route. (The content import's route, `Ai:Import:Providers`, uses it after Gemini.) |
| `Ai:Direct:Model` | `claude-opus-5-5` | Blank also means this model. |
| `Ai:Direct:Effort` | `medium` | Used for Claude essay grading. Hints always ask for `low`. |
| `Ai:Direct:TimeoutSeconds` | `30` (5–180) | Per platform Claude call. |
| `Ai:Direct:BaseUrl` / `Ai:Direct:MaxRetries` | `""` / `0` | Gateway override. SDK retries (kept at 0 on purpose). |
| `Ai:VerifyFix:MaxAttempts` | `1` (0–3) | Fix turns per model call. |
| `Assessment:AiHintTimeoutSeconds` / `Assessment:EssayEvaluationTimeoutSeconds` | `15` / `30` | Caller deadlines. They bound the whole call, every path of the route included. |

`Ai:Provider`, `Ai:Assessment:Provider` and `Ai:Assessment:EnableAutomaticFailover` no longer exist; the routes replace them. Learners' keys are configured under `Ai:UserKeys` (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)).

## Rules and edge cases

- Route changes need a restart. The plan is resolved once, at startup.
- `Skipped` closes an essay for good. Every retry-worthy failure is therefore an exception, on every path.
- With failover off, the first usable path's failure reaches the caller, and the caller degrades as before: hints `Partial` or `Unavailable`, essays retried.
- A university student with no own key and no usable Gemini path has no route. The call throws: the Hint button answers `Partial`, batch hints are missing, and essays use attempts until the grading deadline's keyword fallback settles them.
- Image bytes go to the model path only when `Assessment:AiSendImageContent` is on. Each image is preceded by a caption saying what it belongs to. The Claude connection drops a media type its API does not accept and keeps the image's description.
- No prompt or answer text is ever logged. Logs carry only provider, feature, model, token counts, stop reason and sizes.

## Tests

- `Tests/Tutoring.Tests/AssessmentSeamFailoverTests.cs` (children's route, FastApi → Gemini): `AWorkingPrimaryMeansTheSecondaryIsNeverCalled`, `AThrowingPrimaryIsReplacedSilently_SoTheEssayIsGradedInsteadOfWaiting`, `ASkippedResultIsADecision_NotAFailure`, `TheCallerCancellingIsNotCountedAndNotRetried`, `AnUnconfiguredPrimaryGoesStraightToTheSecondary`, `NeitherPathConfiguredIsUnavailable_NotASilentEmptyAnswer`, `HintsAndEssaysHaveIndependentBreakers`, `AnOpenCircuitSkipsThePrimaryWhileThereIsASecondary`, `SupportFollowsEitherPath_PerTask`, `TheHintButtonFailsOverToo`, `AHungPrimaryRunsOutOfItsOwnDeadline_AndTheSecondaryStillAnswers`.
- `Tests/Tutoring.Tests/AiRoutingTests.cs`: `AKeyMappedToEssaysIsNotUsedForHints`, `AFastApiHintThatLeaksTheAnswerGoesToTheNextPath`, and the audience and own-key rules shared with tutoring.
- `Tests/Tutoring.Tests/AiChainDeadlineTests.cs`: `APathWithItsOwnDeadlineIsGivenItsFullTime` (a learner's key keeps its longer deadline), `APathWithoutOneIsCutAtTheSharedDeadline_AndTheNextPathAnswers`.
- `Tests/Tutoring.Tests/DirectAssessmentProviderTests.cs`: model and schema on the wire, no unsupported keyword; image blocks with a caption; invented ids dropped; confidence clamped; an unknown status that is never fixed fails the call; a grade off the scale is sent back for a fix; a leaking hint is rewritten; a batch refusal is retried one essay at a time; a refusal is `Skipped`, not thrown; 5xx and truncation throw; every reply is recorded as spend, refusals included; every schema passes `SchemaRules`.
- `Tests/Tutoring.Tests/AssessmentPromptTests.cs`: answer secrecy comes first; grading has no secrecy rule but keeps the injection rule; escalation by press; the fence cannot be closed by the learner; university vs child voice; stable preamble.
- `Tests/Assessment.Tests/AiProviderContractTests.cs`: the exact FastAPI wire (camelCase v2, no user id, auth header, failure modes), and `AudienceStaysOffTheWireTests`.

## Known limits and next steps

- **Fixed 2026-10-06: university students no longer reach the FastAPI service.** Their route is the free Gemini model only, enforced in code (`AiAudiencePolicy`); a settings file cannot add `FastApi` or `Direct` to it.
- **Fixed 2026-10-06: the fallback is free.** A FastAPI outage moves children onto Gemini, not onto the platform's paid Claude key. Claude is used only if an operator lists `Direct` in the children's route.
- **Fixed 2026-10-06: a FastAPI answer the backend would drop gets a second chance.** A leaking hint, or a grade off the scale, goes to the next path instead of costing the child the hint or the essay an attempt.
- **Fixed 2026-10-06: a near miss on a model path is fixed by the model.** Unparseable JSON, a missing result, a grade off the scale or a leaking hint gets one fix turn before it counts as a failure.
- **Fixed 2026-10-05: a hung primary fails over.** Every path but the last has its own deadline, so a hang is a counted failure with time left for the next path. Since 2026-10-06 the platform paths' deadlines are 5 s for hints and 10 s for essays (they were 7 s and 15 s).
- **Fixed 2026-10-06: a learner's own key gets its own deadline.** It was cut at the platform paths' 5 s / 10 s, which a large model writing a batch often missed. It now gets `Ai:Assessment:UserKeyHintTimeoutSeconds` (10 s) and `UserKeyEssayTimeoutSeconds` (20 s), which leave 5 s and 10 s of the caller's budget for the free path behind it (`AiCandidate.Timeout`; `AiChainDeadlineTests.APathWithItsOwnDeadlineIsGivenItsFullTime`).
- **Fixed 2026-10-05:** `AudienceStaysOffTheWireTests` pins that `audience` is never serialized on any of the three requests, under web, snake-case and default JSON settings.
- Breaker state is per process. Instances do not share it, and a platform path's breaker is shared by children and university students.
- After a batch refusal, essays are re-graded one by one, inside the same caller deadline. A large batch may run out of time and be handled as a timed-out call.
- The FastAPI path does not report refusals or tokens. See [AI spend](ai-spend.md).
- Related: [AI routing and Pro mode](ai-routing-and-pro-mode.md), [AI verify-and-fix](ai-verify-and-fix.md), [AI spend](ai-spend.md), [Circuit lab errors](circuit-lab-errors.md), [Game sessions](game-sessions.md), [Tutoring history and retention](tutoring-history-and-retention.md), [Content import](content-import.md).
# AI Routing and Pro Mode

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** The AI routing rules as they are stated in code (`AiAudiencePolicy`): children are served by the FastAPI service with a free Gemini fallback, university students get free platform models only, and a learner may bring their own API key ("Pro mode"). Migration 016, part 1.

## Why

Before this change one setting, `Ai:Provider` (`FastApi` or `Direct`), chose the AI path for every learner, and failover went to the other one. That had two problems:

- **University students reached the FastAPI service.** That service is built for children. Its prompts, limits and schema (for example `age` capped at 14) are a child's.
- **The fallback was the platform's paid Claude key.** A FastAPI outage moved every learner, of either kind, onto a path the platform pays for.

Now every AI call goes down a **route**: an ordered list of paths chosen by **who is asking**. Children get the FastAPI service first and the free Gemini model behind it. University students get the free Gemini model only. A learner who wants a stronger model can add their own Claude, OpenAI or Gemini key and map it to tasks; their key is then tried first, at their own expense.

TutoringBL, AssessmentBL and ContentBL still see one interface each (`IAiTutorClient`, `IExternalAiProvider`, `IImportAiServices`). Only `AIIntegration` knows there is more than one path.

## Who can do what

| Who | Platform route (defaults) | Own key (Pro mode) |
|---|---|---|
| Child account (`AccountType = Child`) | `FastApi` → `Gemini` | No, unless `Ai:UserKeys:AllowChildAccounts` is `true` (default `false`). |
| University student (`AccountType = UniversityStudent`) | `Gemini` only. Never the FastAPI service, never the platform's Claude key. | Yes. Up to 5 keys; each task uses at most one key. |
| A learner who has not chosen a type, a parent, an admin, or an unknown caller | The audience the request itself carries (from the current enrolment). Unknown means `child`. | No. `options` answers `allowed: false` and adding a key is a 403. |
| Platform admin (`Admin`) | — | Reads the routes and breakers in `GET /api/tutoring/admin/status`, and the spend per provider in [AI spend](ai-spend.md). |
| Operator | Sets `Ai:Routing`, `Ai:Gemini`, `Ai:UserKeys` and `Ai:Import`. A change needs a restart. | Can turn Pro mode off (`Ai:UserKeys:Enabled`) or open it to children. |

## How it works

### 1. Who is calling (`AiCaller`, `AiCallerResolver`)

The AI request contracts carry only a pseudonym, on purpose. So the learner's identity travels beside the request, never in it:

- `Shared/Common/Ai/AiCaller.cs` holds the current caller in an `AsyncLocal`. `AiCaller.Begin(userId)` sets it until the returned scope is disposed, then restores the previous one.
- `ElectroWorld/Middleware/AiCallerMiddleware.cs` sets it for every authenticated HTTP request, from the JWT `sub` claim. It runs right after `UseAuthentication()` in `ElectroWorld/Program.cs`. An anonymous request has no caller.
- Background work that calls the AI for a learner sets it itself:
  - `ElectroWorld/BackgroundJobs/AttemptFollowUpWorker.cs`, around the hints and the first essay grading after a submit;
  - `AssessmentBL/Services/EssayEvaluationService.cs`, around each attempt's essays.

`AIIntegration/Routing/AiCallerResolver.cs` (scoped, with a small per-request cache) turns the caller into an `AiCallerRoute`:

1. **Audience.** The learner's account type (`ILearnerAccount.GetAccountTypeAsync`) is authoritative: `UniversityStudent` becomes `university_student`, `Child` becomes `child`. A university student is routed as one whatever track or request they are in. When there is no caller, the account type is NULL, or the read fails (logged as a warning), the request's own audience decides. `AiAudiences.Normalize` reads anything unknown as `child`.
2. **Own key.** Looked up only when `Ai:UserKeys:Enabled` is on and the audience is `university_student`, or `Ai:UserKeys:AllowChildAccounts` is on. `IUserAiKeyStore.GetForTaskAsync(userId, task)` returns the active key mapped to that task, decrypted. A read failure is logged and treated as "no key".

### 2. The routes (`AiRoutePlan`, `AiAudiencePolicy`)

`AiRoutePlan.From` (`AIIntegration/Routing/AiRoutePlan.cs`) reads `Ai:Routing` **once, at startup**. A change takes a restart, so a dialogue never continues on a different route than it started on.

`AiAudiencePolicy.Allowed` is the product rule, in code:

| Audience | May use |
|---|---|
| `university_student` | `Gemini` only |
| `child` | `FastApi`, `Gemini`, `Direct` (the platform's Claude key, only if an operator lists it) |

Each configured entry is normalised without case. An unknown name, or a provider the audience may not use, is **dropped** and added to `Problems`. Repeated entries are ignored. A route left empty adds the problem `"… has no usable provider: AI features are unavailable for this audience."`

`AIIntegration/Routing/AiRoutingStartupValidator.cs` (a hosted service) logs, once at startup:

- every problem, as an error (`"AI routing: {Problem}"`);
- the routes, for example `AI routes — children: FastApi → Gemini; university students: Gemini. Automatic failover: on.`;
- a warning when the Gemini path has no key while the university route lists it ("university students have no platform AI, and children have no fallback when the FastAPI service is down");
- a warning when no tutoring path is configured, and when hints or essay grading are not configured.

It only logs. The app still starts, because lessons, quizzes and games need no AI.

### 3. One call's route (`RoutedAiTutorClient`, `RoutedExternalAiProvider`)

`IAiTutorClient` is `AIIntegration/Routing/RoutedAiTutorClient.cs` and `IExternalAiProvider` is `AIIntegration/Routing/RoutedExternalAiProvider.cs`. Both are registered as transient in `AIIntegration/DependencyInjection.cs`. For each call they:

1. resolve the caller (step 1);
2. put the learner's own key **first**, when they have one for this task and it can be used (`IAiPathCatalog.UserTutor` / `UserAssessment` return null for an OpenAI key with no model);
3. add the paths of the audience's route, in order;
4. mark each path usable or not for this task;
5. throw `AiTutorServiceException("No AI path is configured for {audience} …")` when no path is usable. Callers degrade exactly as for any failed call;
6. run the route with `AiChainPolicy` (section 4).

| Seam | Features | Own-key task | Breaker key | Per-path deadline |
|---|---|---|---|---|
| `tutoring` | `tutor`, `conversation`, `circuit-hints`, `project-help`, `home-recommendation`, `game-recommendation` | `tutor` | `tutoring:{path}` | none |
| `assessment-hints` | `Hints` (after a submit), `Hint` (the Hint button) | `hints` | `assessment-hints:{path}` | `Ai:Assessment:PrimaryHintTimeoutSeconds` (5 s) |
| `assessment-essays` | `EssayEvaluation` | `essay_grading` | `assessment-essays:{path}` | `Ai:Assessment:PrimaryEssayTimeoutSeconds` (10 s) |
| `import` | `ocr`, `question-generation` | none (admin work) | `import:{provider}` | none |

When a path is usable:

| Path | Usable when |
|---|---|
| `FastApi` | Tutoring: `Ai:TutorBaseUrl` resolves. Hints: `Ai:HintsEndpoint` is set. Essays: `Ai:EssayEvaluationEndpoint` is set. |
| `Gemini` | `Ai:Gemini:ApiKey` or `GEMINI_API_KEY` is set and `Ai:Gemini:BaseUrl` is valid. |
| `Direct` | `Ai:Direct:ApiKey` or `ANTHROPIC_API_KEY` is set. |
| `UserKey` | Claude and Gemini keys always; an OpenAI key only with a model. |

The routed client reports a task as configured (`IsConfigured`, `SupportsHints`, `SupportsEssayEvaluation`) when **any** path of **either** route can serve it.

Where the clients come from:

- `AIIntegration/Routing/AiPathCatalog.cs` maps a provider name to a client: `FastApi` to the typed HTTP clients `HttpAiTutorClient` / `HttpExternalAiProvider`, `Gemini` and `Direct` to the model clients built in `AiPaths`.
- `AIIntegration/Routing/AiPaths.cs` (singleton) builds the platform's `ClaudeConnection` and `GeminiConnection` once, and a `DirectAiTutorClient` and a `DirectExternalAiProvider` on each. For a learner's key, `ForUserKey` builds a new connection **per call**, because the key is looked up per call.
- `AIIntegration/Routing/AiHttp.cs` is the one `HttpClient` shared by Gemini, OpenAI and learners' Claude keys: a 5-minute pooled connection lifetime and no timeout of its own (every call sets its own deadline).

### 4. Down the route (`AiChainPolicy`)

`AIIntegration/Routing/AiChainPolicy.cs` runs one call down the usable paths:

1. **An open breaker skips the path**, unless it is the last usable one ("try anyway" beats "fail outright").
2. **A thrown exception is that path's failure.** Its breaker counts it, the failure is logged as a warning, and the next path gets the **same request**. On the last path the exception reaches the caller.
3. **A result is never a failure.** `fallback_required`, a refusal or `Skipped` is an answer, and it is returned. Asking another provider would mean shopping for one willing to answer what this one declined.
4. **Except a result that fails the caller's check.** On the assessment seam, an answer the backend would only reject (a hint that gives the answer away, a grade off the scale) moves on to the next path. This is **not** counted as a failure: the breaker records a success, because the path is up. On the last path the answer is returned as it is, and the backend's own checks deal with it. See [AI verify-and-fix](ai-verify-and-fix.md).
5. **The caller cancelling is nobody's failure.** Rethrown, not counted, not retried.
6. **Every path but the last can have its own deadline.** A path's own `AiCandidate.Timeout` wins; otherwise the call's shared per-path deadline applies. On the assessment seam a learner's own key gets `Ai:Assessment:UserKeyHintTimeoutSeconds` / `UserKeyEssayTimeoutSeconds` (10 s / 20 s), and the platform paths get `Ai:Assessment:PrimaryHintTimeoutSeconds` / `PrimaryEssayTimeoutSeconds` (5 s / 10 s). A path that hangs then ends as a counted failure with time left for the next one, instead of using up the caller's whole budget.
7. **Failover off** (`Ai:EnableAutomaticFailover: false`): only the first usable path is ever called.

A learner's key also reports each outcome to `IUserAiKeyStore.RecordOutcomeAsync` (section 6).

### 5. Circuit breakers

`AiCircuitBreakerRegistry` (`AIIntegration/Tutoring/AiCircuitBreakerRegistry.cs`) keeps one breaker per key, all with `Ai:CircuitBreakerFailureThreshold` and `Ai:CircuitBreakerOpenSeconds`:

- `{seam}:{path}` for a platform path: `tutoring:FastApi`, `assessment-hints:Gemini`, `assessment-essays:FastApi` …;
- `{seam}:userkey:{keyId}` for a learner's key, so one learner's broken key never opens a breaker for anyone else.

A hint outage does not divert tutoring or essays. A platform path's breaker is shared by both audiences: `assessment-hints:Gemini` is the same breaker for children and university students.

`GET /api/tutoring/admin/status` reads them through `AIIntegration/Tutoring/AiProviderDiagnostics.cs` (it reads the state; it never claims the half-open probe):

- `provider`, `failoverProvider`, `circuitState` and `consecutiveFailures` at the top level describe the **children's tutoring route**: its first path and the path after it;
- `seams[]` has one row per (seam, audience, path). `seam` is `{seam}:{audience}`, for example `assessment-hints:child` or `tutoring:university_student`. Learner-key breakers are not listed.

### 6. The model paths

All three model providers sit behind `ILlmConnection` (`AIIntegration/Llm/LlmContracts.cs`): send one structured call, enforce the deadline, map the outcome to an answer, a decline or an `AiTutorServiceException`, and record the spend. They never parse the reply; `LlmCompletion` does that for every provider (see [AI verify-and-fix](ai-verify-and-fix.md)). No prompt, reply or key is ever logged.

| Connection | Used for | Request | Decline | Spend provider |
|---|---|---|---|---|
| `AIIntegration/Llm/GeminiConnection.cs` | The platform's free path (`Ai:Gemini`), and learners' Gemini keys | `POST {BaseUrl}/v1beta/models/{model}:generateContent`, key in the `x-goog-api-key` header. The system prompt goes in `systemInstruction` as two parts (stable preamble, then context). `responseMimeType: application/json`, and `responseSchema` converted by `GeminiSchema`. `maxOutputTokens` is the larger of the call's ceiling and `Ai:Gemini:MaxTokens`, because Gemini's thinking counts against it. | `promptFeedback.blockReason`, or a finish reason of `SAFETY`, `PROHIBITED_CONTENT`, `BLOCKLIST`, `SPII`, `RECITATION` or `IMAGE_SAFETY`. Both count as refusals in the spend table. `MAX_TOKENS` is a failure. | `Gemini` (platform key), `UserKey` (learner's key) |
| `AIIntegration/Claude/ClaudeConnection.cs` | The platform's Claude key (`Ai:Direct`), and learners' Claude keys | Anthropic SDK, structured output, adaptive thinking, SDK retries 0. A learner's key uses the shared `HttpClient`, `Ai:UserKeys:TimeoutSeconds`, `Ai:UserKeys:MaxTokens` and `Ai:Direct:Effort`, and never a base-URL override. | `stop_reason: refusal`. `max_tokens` is a failure. | `Direct` (platform key), `UserKey` (learner's key) |
| `AIIntegration/Llm/OpenAiConnection.cs` | **Learners' keys only.** The platform has no OpenAI account. | `POST {Ai:UserKeys:OpenAiBaseUrl}/v1/chat/completions`, `Authorization: Bearer`, `response_format: json_schema` with `strict: false`, `max_completion_tokens`. | A `refusal`, or `finish_reason: content_filter`. `length` is a failure. | `UserKey` |

`GeminiSchema` (`AIIntegration/Llm/GeminiSchema.cs`) turns the shared JSON Schemas into Gemini's dialect: upper-case type names (`OBJECT`, `STRING`), `["string","null"]` becomes `nullable: true`, keywords Gemini rejects (`additionalProperties`, `$schema`, `title`) are dropped, and `propertyOrdering` keeps the declared order.

Every connection maps 429, 5xx and other failures to `AiTutorServiceException`. **A refused API key** is named as such, so a learner's screen can say "your key was refused":

- `ClaudeConnection` catches `AnthropicUnauthorizedException` / `AnthropicForbiddenException`: `"The {Provider} path refused the API key (401|403) for {feature}."`;
- `GeminiConnection` treats a 401, or a 400/403 whose body says `API_KEY_INVALID` or "API key not valid", as `"The Gemini path refused the API key ({status}) for {feature}."` (Gemini answers a wrong key with a 400);
- `OpenAiConnection` puts the status in the message: `"… rejected the {feature} request (401)."`.

`AiOutcomes.Describe` (in `RoutedAiTutorClient.cs`) reads "refused the API key", `(401)` or `(403)` as `rejected`.

### 7. Pro mode: a learner's own key

`ElectroWorld/Controllers/Users/UserAiKeysController.cs` serves the screen. `UsersBL/Services/UserAiKeyService.cs` stores the keys and is also the routing's `IUserAiKeyStore` (registered in `UsersBL/UsersModule.cs`).

- **Who may.** `UserAiKeyService.IsAllowedAsync`: a user with role `Child` whose account type is `UniversityStudent`, or `Child` when `Ai:UserKeys:AllowChildAccounts` is on. `options` and `POST` also require `Ai:UserKeys:Enabled`.
- **Every local check first.** `POST` runs `UserAiKeyService.CheckCanAddAsync` (who may, provider, key shape, model, tasks, the 5-key limit) and `PATCH` runs `CheckCanUpdateAsync` (the key exists and is the caller's, key shape, model, tasks) **before** anything else. A request refused there never reaches the provider, and a refused change saves nothing.
- **Then checked with the provider, before it is saved.** `AIIntegration/Routing/AiKeyVerifier.cs` makes one tiny structured call (feature `key-check`, a 64-token ceiling, no fix turn) with the key and the model. A key the provider rejects is not saved. Rotating a key (`PATCH` with `apiKey`) checks the new key the same way. The result, `AiKeyCheck`, carries `outcome`: `rejected`, `rate_limited`, `timeout`, `unusable_reply` or `failed` from `AiOutcomes`, or `invalid` (unknown provider, blank key, or an OpenAI key with no model).
- **Stored encrypted.** ASP.NET Core Data Protection, purpose `"Volt.UserAiKeys.v1"`, in `EncryptedKey`. Only `GetForTaskAsync` (the routing, at the moment of a call) and `RevealForTestAsync` (the rotate and test endpoints) ever decrypt it. No endpoint returns it: responses show `keyHint`, `"…"` plus the last four characters.
- **The key ring is persisted.** `ElectroWorld/Program.cs` calls `AddDataProtection().SetApplicationName("ElectroWorld").PersistKeysToFileSystem(…)` at `DataProtection:KeysPath` (default `App_Data/dp-keys`, relative to the content root). `.gitignore` excludes `**/App_Data/dp-keys/`. A host without it (a test, a tool) gets the in-memory `EphemeralDataProtectionProvider` from `UsersModule`.
- **A key that cannot be decrypted** (the key ring was lost) is logged as a warning and treated as no key: the platform route answers, and the learner must enter the key again.
- **One key per task.** `Users.UserAiTaskRoutes` has the primary key (UserId, Task). Mapping a task to a key takes it from whichever key had it. One key may serve several tasks.
- **Default models** when the learner names none: Claude `Ai:UserKeys:ClaudeModel`; OpenAI `Ai:UserKeys:OpenAiModel` (blank, so the learner must name one); Gemini `Ai:UserKeys:GeminiModel` (blank means the platform's Gemini model).
- **Outcomes.** After each call through the key, `RecordOutcomeAsync` sets `LastUsedAt` on success, or `LastErrorAt` and `LastError` on failure. `LastError` is one of `rejected`, `rate_limited`, `timeout`, `unusable_reply` or `failed` (`AiOutcomes.Describe` in `RoutedAiTutorClient.cs`), never the provider's own message. `POST …/{id}/test` records the check's own `outcome`, which can also be `invalid`. It never throws.
- **Spend.** Every call through a learner's key is recorded as `UserKey` and priced at $0 (`Tutoring:ZeroCostProviders`). See [AI spend](ai-spend.md).

### 8. The content import's route (`ImportAiServices`)

`AIIntegration/Routing/ImportAiServices.cs` reads scanned pages (`ocr`) and writes suggested questions (`question-generation`) for the [content import](content-import.md). It is admin-triggered, so no learner key and no audience policy apply. Its route is `Ai:Import:Providers` (default `Gemini`, `Direct`); `FastApi` has no such endpoints and is ignored if listed. Every reply goes through the verify-and-fix loop. A failure on every path returns null (OCR) or an empty list (questions), never an exception.

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). Every response uses the usual `ApiResponse` envelope.

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/users/me/ai-keys/options` | any signed-in user | `{ allowed, providers, tasks, defaultModels, maxKeys }`. `allowed` is false for anyone who may not use their own key. |
| GET | `/api/users/me/ai-keys` | any signed-in user | The caller's own keys, oldest first. Never the key itself. |
| POST | `/api/users/me/ai-keys` | allowed learner | `{ provider, apiKey, model?, tasks[] }`. Local checks, then the provider check, then saved. 200, 400, 403 or 409. |
| PATCH | `/api/users/me/ai-keys/{id}` | the key's owner | `{ apiKey?, model?, tasks?, isActive? }`. Rotate (checked first), change the model (`""` clears it), replace the task set, or pause. All or nothing: an invalid part saves nothing. 200, 400 or 404. |
| DELETE | `/api/users/me/ai-keys/{id}` | the key's owner | Delete. Its tasks go back to the platform route. 200 or 404. |
| POST | `/api/users/me/ai-keys/{id}/test` | the key's owner | One tiny call now. 200 with `{ ok, model, error, outcome }` (message `"المفتاح شغال"` or `"المفتاح مش شغال"`), or 404. The real outcome is recorded on the key. |
| GET | `/api/tutoring/admin/status` | Admin | Routes and breaker states (section 5). |

**A key** (`UserAiKeyResponse`): `id`, `provider` (`Claude` | `OpenAI` | `Gemini`), `keyHint`, `model`, `tasks` (`hints` | `essay_grading` | `tutor`), `isActive`, `createdAt`, `lastUsedAt`, `lastErrorAt`, `lastError`.

Refusal messages, quoted from the code:

- **403, Pro mode off:** `"مفاتيح الـ AI الخاصة مقفولة حالياً"`.
- **403, not allowed:** `"مفاتيح الـ AI الخاصة متاحة لحسابات الطلاب الجامعيين بس"`.
- **400, the provider check failed** (`AiKeyVerifier`):
  - `"المفتاح اترفض من المزوّد — اتأكد إنه صحيح وإن حسابك مفعّل"` (rejected);
  - `"المزوّد رفض الطلب بسبب الحدود — جرّب بعد شوية"` (rate limited);
  - `"المزوّد مردّش في الوقت المحدد — جرّب تاني"` (timeout);
  - `"مقدرناش نتواصل مع المزوّد بالمفتاح ده — اتأكد من المفتاح واسم الموديل"` (anything else);
  - `"نوع المزوّد أو المفتاح غير صحيح"` (unknown provider or blank key);
  - `"لازم تحدد اسم الموديل لمفتاح OpenAI"` (an OpenAI key with no model).
- **400, validation** (`UserAiKeyService`): `"المزوّد لازم يكون واحد من: Claude, OpenAI, Gemini"`, `"المفتاح لازم يكون من 20 لـ 400 حرف"`, `"المفتاح مينفعش يكون فيه مسافات"`, `"اسم الموديل فيه حروف غير مسموحة"` (allowed: `^[A-Za-z0-9._:/\-]{1,100}$`), `"اختار مهمة واحدة على الأقل من: hints, essay_grading, tutor"`.
- **409, too many keys:** `"أقصى عدد مفاتيح 5"` (`UserAiKeyService.MaxKeysPerUser`).
- **404:** `"المفتاح غير موجود"`. Someone else's key is a 404 too.

## Data

Created by [`db/migrations/016_ai_routing_user_keys_spend_history.sql`](../../db/migrations/016_ai_routing_user_keys_spend_history.sql), part 1. It can be re-run safely. Entities: `UsersDA/Entities/UserAiKey.cs` (`UserAiKey` and `UserAiTaskRoute`, mapped by attributes).

| Column (`Users.UserAiKeys`) | Type | Meaning |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | `PK_UserAiKeys`. |
| `UserId` | `UNIQUEIDENTIFIER` | `FK_UserAiKeys_Users` → `Users.Users`, `ON DELETE CASCADE`. Index `IX_UserAiKeys_UserId`. |
| `Provider` | `NVARCHAR(20)` | `CK_UserAiKeys_Provider`: `Claude`, `OpenAI` or `Gemini`. |
| `EncryptedKey` | `NVARCHAR(MAX)` | The Data Protection payload. Never the key in clear. |
| `KeyHint` | `NVARCHAR(12)` | `"…"` plus the last four characters. |
| `Model` | `NVARCHAR(100) NULL` | The learner's model, or NULL for the configured default. |
| `IsActive` | `BIT`, default 1 | False pauses the key. |
| `CreatedAt`, `UpdatedAt` | `DATETIME2(3)` | Default `SYSUTCDATETIME()`. |
| `LastUsedAt`, `LastErrorAt` | `DATETIME2(3) NULL` | Set by `RecordOutcomeAsync`. |
| `LastError` | `NVARCHAR(40) NULL` | `rejected` \| `rate_limited` \| `timeout` \| `unusable_reply` \| `failed`, or `invalid` from a test. |

| Column (`Users.UserAiTaskRoutes`) | Type | Meaning |
|---|---|---|
| `UserId`, `Task` | `UNIQUEIDENTIFIER`, `NVARCHAR(30)` | `PK_UserAiTaskRoutes` (one key per task). `CK_UserAiTaskRoutes_Task`: `hints`, `essay_grading`, `tutor`. |
| `KeyId` | `BIGINT` | `FK_UserAiTaskRoutes_UserAiKeys`, `ON DELETE CASCADE`. Index `IX_UserAiTaskRoutes_KeyId`. |

The task routes cascade from the key, and the key from the user. A second cascade path straight to `Users.Users` would be refused by SQL Server. Parts 2 and 3 of the same migration change the AI spend tables: see [AI spend](ai-spend.md).

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Ai:Routing:Child` | `["FastApi", "Gemini"]` | The children's route, in order. A configured list replaces the default; it may hold `FastApi`, `Gemini` and `Direct`. |
| `Ai:Routing:University` | `["Gemini"]` | The university students' route. Anything but `Gemini` is dropped. |
| `Ai:EnableAutomaticFailover` | `true` | Off: only the first usable path of each route is called. |
| `Ai:CircuitBreakerFailureThreshold` | `3` (1–100) | Consecutive failures before a path's breaker opens. |
| `Ai:CircuitBreakerOpenSeconds` | `60` (5–3600) | How long it stays open before one probe. |
| `Ai:Gemini:ApiKey` | `""` | The platform's Gemini key. User-secrets or `Ai__Gemini__ApiKey`, else `GEMINI_API_KEY`. With neither, the Gemini path is unconfigured and every route skips it. |
| `Ai:Gemini:Model` | `gemini-3.8-flash` | A free-tier model. Blank means this model. |
| `Ai:Gemini:BaseUrl` | `https://generativelanguage.googleapis.com` | https, or loopback over http. |
| `Ai:Gemini:TimeoutSeconds` | `30` (5–180) | Per call. |
| `Ai:Gemini:MaxTokens` | `8192` (512–65536) | Output ceiling; thinking counts against it. |
| `Ai:UserKeys:Enabled` | `true` | Off: keys may stay stored, but no call uses them and no key can be added. |
| `Ai:UserKeys:AllowChildAccounts` | `false` | Whether Child accounts may use their own keys. |
| `Ai:UserKeys:ClaudeModel` | `claude-opus-5-5` | Model for a Claude key with none named. |
| `Ai:UserKeys:OpenAiModel` | `""` | Model for an OpenAI key with none named. Blank: the learner must name one. |
| `Ai:UserKeys:GeminiModel` | `""` | Model for a Gemini key with none named. Blank: `Ai:Gemini:Model`. |
| `Ai:UserKeys:OpenAiBaseUrl` | `https://api.openai.com` | |
| `Ai:UserKeys:TimeoutSeconds` | `45` (5–180) | Per call through a learner's key. |
| `Ai:UserKeys:MaxTokens` | `6000` (512–32000) | Output ceiling for a learner's key. |
| `Ai:Import:Providers` | `["Gemini", "Direct"]` | The import's route, in order. A configured list replaces the default. |
| `Ai:Assessment:PrimaryHintTimeoutSeconds` | `5` (1–60) | Deadline of every platform hint path but the last. |
| `Ai:Assessment:PrimaryEssayTimeoutSeconds` | `10` (2–120) | Deadline of every platform essay path but the last. |
| `Ai:Assessment:UserKeyHintTimeoutSeconds` | `10` (1–60) | Deadline of a learner's own key on hints, when a path follows it. Leaves 5 s of the 15 s hint budget for the free path. |
| `Ai:Assessment:UserKeyEssayTimeoutSeconds` | `20` (2–120) | The same for essays: 20 s of the 30 s budget. |
| `DataProtection:KeysPath` | `App_Data/dp-keys` | Where the key ring that encrypts learners' keys is kept. On a server farm it must be shared storage. |

The platform's Claude key and the FastAPI endpoints are described in [AI assessment seam](ai-assessment-seam.md) and the [AI service contract](../AI_INTEGRATION_CONTRACT.md). The defaults are in `AIIntegration/AiSettings.cs`. `ElectroWorld/appsettings.json` repeats them, except the two `UserKey*TimeoutSeconds`, which only have their code defaults. No settings file holds a key.

**A configured list replaces the default.** `AiRoutingSettings.Child` / `University` and `ImportAiSettings.Providers` stay null until a settings file sets them. The defaults apply only then, through `ChildRoute`, `UniversityRoute` and `ProvidersInOrder`. So `Ai:Routing:Child: ["Gemini"]` routes children to Gemini only, and a list can drop or reorder entries (the audience policy still filters it). `Tests/Architecture.Tests/ConfigurationTests.NoSettingsListIsPreFilled` fails the build if any settings class pre-fills a list again: the .NET binder **appends** to a list that already holds items.

## Rules and edge cases

- A university student never reaches the FastAPI service, even when the request says `child`: the account type wins. With the Gemini path down or unconfigured, they get no platform answer rather than the FastAPI one.
- A child falls back to Gemini when the FastAPI service fails or times out, or while its breaker is open. They never see which path answered.
- A Support change of account type takes effect on the next request: the resolver caches only within one request or job scope.
- After an admin changes a university student to `Child`, their stored keys stay but are not used (unless `AllowChildAccounts` is on). The key endpoints still list, test and delete them.
- A paused key (`isActive: false`) is never returned for a task. Deleting a key returns its tasks to the platform route.
- **Failover off and an own key:** the own key is the first path, so it is the only one tried for that task.
- **An own key on the assessment seam** is never the last path while Gemini is configured. It gets its own deadline, 10 s for hints and 20 s for essays, and the free path answers in what is left of the budget. When it is the last usable path, only `Ai:UserKeys:TimeoutSeconds` and the caller's budget limit it.
- A university student with no own key and no usable Gemini path has no route. The call throws, and the caller degrades as for any failure: the tutor shows its fallback, the Hint button reports `Partial`, and essays use attempts until the grading deadline's keyword fallback settles them.
- The `key-check` call costs the learner one tiny call on their own account. It is recorded as `UserKey` at $0.
- No log line contains a key. Adding a key logs the learner id, the provider and the tasks; a key that cannot be decrypted logs its id.

## Tests

- `Tests/Tutoring.Tests/AiRoutingTests.cs`: `AUniversityRouteCannotListTheFastApiServiceOrAPaidPlatformModel`, `TheDefaultsAreFastApiThenGeminiForChildren_AndGeminiForUniversityStudents`, `AnEmptyRouteIsReportedAsAProblem`, `AUniversityStudentIsNeverRoutedToTheFastApiService_EvenWhenTheRequestSaysChild`, `AUniversityStudentWhoseFreeModelIsDownGetsNoAnswer_NotTheFastApiService`, `AChildFallsBackToTheFreeModelWhenTheFastApiServiceIsDown`, `WithoutAKnownCallerTheRequestsOwnAudienceDecides`, `AUniversityStudentsOwnKeyIsTriedFirst_ForTheTaskTheyMappedItTo`, `AFailingOwnKeyFallsBackToTheFreeRoute_AndTheKeyLearnsItFailed`, `AChildsOwnKeyIsNotUsed_UnlessThePlatformAllowsIt`, `AKeyMappedToEssaysIsNotUsedForHints`, `WithFailoverOffOnlyTheFirstPathIsEverCalled`, `AFastApiHintThatLeaksTheAnswerGoesToTheNextPath`.
- `Tests/Tutoring.Tests/FailoverClientTests.cs`: the tutoring seam down the children's route (FastApi → Gemini): no failover on `fallback_required` or on the learner walking away, an open breaker skips the first path unless it is the last, health checks.
- `Tests/Tutoring.Tests/AssessmentSeamFailoverTests.cs`: the same for hints and essays, including independent breakers and `AHungPrimaryRunsOutOfItsOwnDeadline_AndTheSecondaryStillAnswers`.
- `Tests/Tutoring.Tests/LlmConnectionTests.cs`: `GeminiGetsTheKeyInAHeader_TheSystemPromptSeparately_AndASchemaInItsOwnDialect`, `AGeminiSafetyBlockIsADecline_NeverAFailure`, `ATruncatedGeminiReplyIsAFailure_SoTheRouteMovesOn`, `WithoutAKeyGeminiIsUnconfigured`, `OpenAiGetsABearerKey_AndAJsonSchemaResponseFormat` (recorded as `UserKey`), `AnOpenAiRefusalIsADecline`, `AnOpenAiKeyWithoutAModelIsUnusable`.
- `Tests/Tutoring.Tests/AiRoutingTestKit.cs`: builds the routed clients over scripted paths, so the rules are tested with no network.
- `Tests/Tutoring.Tests/AiChainDeadlineTests.cs`: `APathWithItsOwnDeadlineIsGivenItsFullTime` (a learner's key keeps its longer deadline), `APathWithoutOneIsCutAtTheSharedDeadline_AndTheNextPathAnswers`, `ARefusedKeyIsReportedAsRejected` (the Claude, Gemini and OpenAI messages), `OtherFailuresKeepTheirOwnNames`.
- `Tests/Tutoring.Tests/CircuitBreakerTests.cs`: the breaker itself.
- `Tests/Integration.Tests/AiKeysAndSpendTests.cs` (they replace `IAiKeyVerifier` with a counting fake; need `VOLT_TEST_SQL`):
  - `AUniversityStudentAddsAKey_ItIsEncrypted_NeverReturned_AndRoutedForItsTaskOnly`: a child gets `allowed: false` and 403; a rejected key is not saved (400); the saved key shows `"…fXYZ"`, the column never holds it, and the routing finds it for its task only; re-mapping and pausing; someone else's key is a 404; delete.
  - `ARequestRefusedHereNeverReachesTheProvider_AndARefusedChangeSavesNothing`: a sixth key (409) and an unknown task (400) never reach the verifier; a `PATCH` with a bad task list is refused whole, its new key is not tested, and the stored key is unchanged.
- `Tests/Architecture.Tests/ConfigurationTests.cs`: `TheShippedAiRoutesKeepTheAudienceRules`, `TheAudienceRulesAreCodeNotConfiguration`, `NoSettingsListIsPreFilled`, `AConfiguredRouteReplacesTheDefault`, `ChildrenCannotBringTheirOwnAiKeyByDefault`, `TheDataProtectionKeyRingIsPersisted`, `NoSettingsFileHoldsASecret`.

## Known limits and next steps

- **Fixed 2026-10-06: a settings list replaces its default.** The list settings used to be pre-filled, and the binder appended to them, so `Ai:Routing:Child: ["Gemini"]` still routed `FastApi → Gemini` and no list could drop or reorder its defaults. They are now null until configured (`ChildRoute`, `UniversityRoute`, `ProvidersInOrder`, `EffectiveZeroCostProviders` supply the defaults). Pinned by `ConfigurationTests.NoSettingsListIsPreFilled` and `AConfiguredRouteReplacesTheDefault`.
- **Fixed 2026-10-06: a refused key is reported as `rejected`.** Claude's 401/403 and Gemini's `API_KEY_INVALID` now produce "refused the API key", which `AiOutcomes` reads as `rejected`. So the add screen says "المفتاح اترفض…" and `lastError` says `rejected` (`AiChainDeadlineTests.ARefusedKeyIsReportedAsRejected`).
- **Fixed 2026-10-06: `POST …/{id}/test` records the real outcome** (`AiKeyCheck.outcome`), not `rejected` for every failure.
- **Fixed 2026-10-06: every local check runs before the provider call, and a refused change saves nothing.** `CheckCanAddAsync` and `CheckCanUpdateAsync` run first; a `PATCH` with an invalid task list no longer saves its other changes (`AiKeysAndSpendTests.ARequestRefusedHereNeverReachesTheProvider_AndARefusedChangeSavesNothing`).
- **Fixed 2026-10-06: a learner's own key gets its own deadline** on the assessment seam (`Ai:Assessment:UserKeyHintTimeoutSeconds` 10, `UserKeyEssayTimeoutSeconds` 20) instead of the platform paths' 5 s / 10 s.
- **Fixed 2026-10-06: the status endpoint's Swagger remarks and example** on `TutoringAdminController.Status` now show the `{seam}:{audience}` rows and the Gemini fallback.
- An unreadable key (lost key ring) makes `test` and a rotation answer 404 `"المفتاح غير موجود"` although the row still exists. The learner has to delete it and add it again.
- Breaker state is per process, and a platform path's breaker is shared by both audiences.
- `Gemini` at $0 assumes a free-tier key. If the platform's Gemini key is billed, the spend report under-reports it.
- `AiKeyVerifier`, `AiCallerMiddleware` and `ImportAiServices`' route have no automated test of their own. The integration tests replace the verifier with a fake.
- Problems in `Ai:Import:Providers` (an unknown name, `FastApi`) are ignored silently. The startup validator checks only the two learner routes.
- Related: [AI verify-and-fix](ai-verify-and-fix.md), [AI assessment seam](ai-assessment-seam.md), [AI spend](ai-spend.md), [Account types](account-types.md), [AI service contract](../AI_INTEGRATION_CONTRACT.md).
# AI Spend

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase C (AI spend) of the 2026-09-28 AI-seam proposal. Extended on 2026-10-06 with the routing's providers (`Gemini`, `UserKey`) and the monthly history (migration 016, parts 2 and 3).

## Why

Until this change, token counts were logged once at Debug level and then discarded. "What did the tutor cost last week" meant grepping the logs. With several AI paths and automatic failover, the bill can also move without anyone noticing: an outage quietly shifts traffic from one path to another.

`Tutoring.AiSpend` keeps running totals for each (UTC day, provider, feature, model), and an admin report reads them. By design it has **no learner column**. A per-learner cost table would be a profile of how much help each child needed.

Since 2026-10-06 there are four providers: the FastAPI service, the platform's Claude key, the platform's free Gemini model, and learners' own keys (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)). Daily rows older than six months are rolled up into `Tutoring.AiSpendMonthly`, so the table stops growing while the history stays.

## Who can do what

| Actor | Can |
|---|---|
| Admin (`Admin` role) | Read the reports: `GET /api/tutoring/admin/ai-spend` (per day) and `GET /api/tutoring/admin/ai-spend/monthly` (per month). |
| Everyone else | Nothing. The endpoints answer 401/403. |

## How it works

1. **Record (hot path, in memory).** Every AI client reports each call to `IAiSpendRecorder` (`Shared/Common/Ai/IAiSpendRecorder.cs`) as an `AiSpendSample`: provider, feature, model, refused flag, input/output/cache-read/cache-write tokens. The contract is that the recorder never throws and never blocks.
   - The real implementation is `TutoringBL/Services/AiSpendRecorder.cs`, a singleton registered in `TutoringModule`. It adds the sample to a dictionary keyed by `(UTC day, provider, feature, model)` under a short lock.
   - **A provider outside `AiSpendProviders.All` (`FastApi`, `Direct`, `Gemini`, `UserKey`, compared without case) is dropped at the door**, with one warning per provider name per process: `"AI spend from provider '{Provider}' was dropped: it is not one of FastApi, Direct, Gemini, UserKey. Fix the caller that records it."` The table's CHECK constraint would refuse it anyway.
   - When the Tutoring module is absent, Shared registers `NullAiSpendRecorder`, which does nothing.
2. **Flush (background).** `ElectroWorld/BackgroundJobs/AiSpendFlushWorker.cs` runs every `Tutoring:AiSpendFlushSeconds`, and once more on graceful shutdown. It calls `Drain()` and hands the batch to `TutoringBL/Services/AiSpendStore.AddAsync`.
3. **Write (MERGE).** `AiSpendStore.AddAsync` merges the whole batch in one transaction. For each key it runs `MERGE Tutoring.AiSpend WITH (HOLDLOCK)`: a matching row gets the increments added; otherwise a new row is inserted. Two instances flushing the same key both land. Neither overwrites the other, and neither fails on the unique index.
4. **Failed write.** The worker calls `Restore(batch)`. The batch merges back into memory and is retried at the next tick.
5. **Report.** `AiSpendStore.GetReportAsync` reads the daily rows in the range. It returns them newest day first, plus per-feature and per-provider sums and a total. Each row gets `estimatedCostUsd` (see *Cost estimate*).
6. **Roll-up (retention).** On every sweep of `ElectroWorld/BackgroundJobs/TutoringRetentionWorker.cs` (every `Tutoring:RetentionSweepIntervalMinutes`), after the transcript purge, `AiSpendStore.RollUpOldDailyRowsAsync` moves old daily rows into `Tutoring.AiSpendMonthly`:
   - The cutoff is the first day of the current UTC month minus `Tutoring:AiSpendDailyRetentionMonths` months, so only whole months move.
   - In **one transaction**, it takes `sp_getapplock` on `Tutoring.AiSpendRollup` (exclusive, owned by the transaction, 30 s timeout), MERGEs the daily rows before the cutoff, grouped by (month, provider, feature, model), into `Tutoring.AiSpendMonthly` (adding to an existing month), and deletes those daily rows. A crash half-way leaves both or neither. The lock stops two instances from counting the same rows twice.
   - It returns the number of daily rows rolled up; the worker logs `"AI spend: rolled {Rows} daily row(s) up into monthly totals."` when it is more than 0. A failure is logged with the sweep's error and retried at the next sweep.
   - `AiSpendDailyRetentionMonths` = 0 turns the roll-up off.
7. **Monthly report.** `AiSpendStore.GetMonthlyReportAsync` combines the rolled-up months from `Tutoring.AiSpendMonthly` with the recent months summed from the daily rows on the fly, so the report is the same either way.

### What is recorded, by whom

| Source | Provider / Model | Tokens | When |
|---|---|---|---|
| `Claude/ClaudeConnection`, platform key | `Direct` / the model id (e.g. `claude-opus-5-5`) | yes, from the response's `usage` | As soon as a response exists, including refusals, `max_tokens` truncation and unparseable replies, which are all billed. |
| `Llm/GeminiConnection`, platform key | `Gemini` / the model id (e.g. `gemini-3.8-flash`) | yes, from `usageMetadata`: input = prompt − cached, output = candidates + thoughts, cache read = cached | After a 2xx body is read, before it is checked for a block or truncation. A blocked prompt (`promptFeedback.blockReason`) and a reply stopped for safety (`finishReason` `SAFETY`, `PROHIBITED_CONTENT`, `BLOCKLIST`, `SPII`, `RECITATION`, `IMAGE_SAFETY`) both count as refusals. |
| A learner's own key: `ClaudeConnection`, `GeminiConnection` or `Llm/OpenAiConnection` | `UserKey` / the model id | yes (OpenAI: input = prompt − cached, cache read = cached) | As above for each connection. |
| `Tutoring/HttpAiTutorClient` | `FastApi` / `FastApi` | no (0) | After a 2xx response only. |
| `HttpExternalAiProvider` (assessment) | `FastApi` / `FastApi` | no (0) | After a 2xx response only. |

Every fix turn of the [verify-and-fix loop](ai-verify-and-fix.md) is a separate call and is recorded as one.

Feature names as stored:

- Tutoring: `tutor`, `conversation`, `circuit-hints`, `project-help`, `home-recommendation` (FastAPI only; the model paths run no model for it) and `game-recommendation`.
- Assessment: `Hints`, `Hint` and `EssayEvaluation` (the `AiTasks` constants).
- Content import: `ocr` and `question-generation` (`Gemini` or `Direct`).
- Pro mode: `key-check`, the one tiny call that checks a learner's key (`UserKey`).

### Cost estimate

`AiSpendStore.EstimateCost`, for each row:

1. A provider listed in `Tutoring:ZeroCostProviders` (default `UserKey`, through `TutoringSettings.EffectiveZeroCostProviders`) costs **$0**, whatever the model: the learner pays their own provider.
2. Otherwise, a model with an entry in `Tutoring:AiPrices` costs `(input × InputPerMillion + output × OutputPerMillion + cacheRead × CacheReadPerMillion + cacheWrite × CacheWritePerMillion) / 1,000,000`, rounded to 4 decimals, half away from zero. `FastApi` and the Gemini models are priced at exactly $0, so they sum correctly.
3. Any other model gets `estimatedCostUsd: null`, never a guess.

A summary's cost is the sum of its priced rows, and it is `null` only when none of its rows is priced. Every summary also has **`unpricedCalls`**: the calls of its unpriced rows. When it is not 0, `estimatedCostUsd` covers only part of the group.

## API

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/tutoring/admin/ai-spend?from=yyyy-MM-dd&to=yyyy-MM-dd` | Admin | Spend per day, provider, feature and model, with `byFeature`, `byProvider`, `total`, and `currency: "USD"`. |
| GET | `/api/tutoring/admin/ai-spend/monthly?from=yyyy-MM-dd&to=yyyy-MM-dd` | Admin | Spend per month, provider, feature and model, with `byMonth` (key `yyyy-MM`), `byProvider`, `total`, `currency: "USD"` and `dailyRowsKeptFrom`. |

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). The Swagger example on `TutoringAdminController.AiSpend` shows the daily shape.

**Daily report:**

- `from`/`to` are UTC days, inclusive. With neither set, the report covers the last 7 days ending today. With only `to` set, it covers the 7 days ending on `to`.
- `from` after `to` is a 400 with `"تاريخ البداية لازم يكون قبل تاريخ النهاية"`. A range longer than 92 days (`AiSpendStore.MaxReportDays`) is a 400 with `"أقصى مدة للتقرير 92 يوم"`.
- It reads only `Tutoring.AiSpend`. Days that were rolled up into months are no longer in it.

**Monthly report:**

- `from`/`to` are any day in the first and last month; the response's `from` and `to` are the first days of those months. With neither set, it covers the last 12 months ending this month.
- `from` after `to` is a 400 with `"شهر البداية لازم يكون قبل شهر النهاية"`. More than 60 months (`AiSpendStore.MaxReportMonths`) is a 400 with `"أقصى مدة للتقرير الشهري 60 شهر"`.
- Each row has `month`, `provider`, `feature`, `model`, the counts and `estimatedCostUsd`.
- `dailyRowsKeptFrom` is the first day still held as daily rows (`null` when the roll-up is off). For older months, this report is the only place the spend still exists.

## Data

`Tutoring.AiSpend`, created by `db/migrations/008_ai_spend_circuit_attempts_retention.sql` (Part 1). Entity `TutoringDA/Entities/AiSpend`.

| Column | Type | Notes |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | PK |
| `SpendDate` | `DATE` | UTC day |
| `Provider` | `NVARCHAR(20)` | `CK_AiSpend_Provider`: `FastApi`, `Direct`, `Gemini` or `UserKey` (widened by migration 016, part 2; it was `FastApi` or `Direct`) |
| `Feature` | `NVARCHAR(40)` | see the feature names above |
| `Model` | `NVARCHAR(80)` | the model id, or `FastApi` |
| `Calls`, `Refusals`, `InputTokens`, `OutputTokens`, `CacheReadTokens`, `CacheWriteTokens` | `BIGINT`, default 0 | `CK_AiSpend_NonNegative` |
| `UpdatedAt` | `DATETIME2(3)` | last MERGE |

Unique key `UQ_AiSpend_Day_Provider_Feature_Model`. The table grows with the number of distinct features and models per day, not with traffic, and only up to the retention window.

`Tutoring.AiSpendMonthly`, created by [`db/migrations/016_ai_routing_user_keys_spend_history.sql`](../../db/migrations/016_ai_routing_user_keys_spend_history.sql) (part 3). Entity `TutoringDA/Entities/AiSpendMonthly.cs`, configured in `TutoringDA/Configurations/TutoringConfigurations.cs`.

| Column | Type | Notes |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | `PK_AiSpendMonthly` |
| `SpendMonth` | `DATE` | The first day of the month. `CK_AiSpendMonthly_FirstOfMonth`. |
| `Provider` | `NVARCHAR(20)` | `CK_AiSpendMonthly_Provider`: the same four values |
| `Feature`, `Model` | `NVARCHAR(40)`, `NVARCHAR(80)` | as in `AiSpend` |
| `Calls`, `Refusals`, `InputTokens`, `OutputTokens`, `CacheReadTokens`, `CacheWriteTokens` | `BIGINT`, default 0 | `CK_AiSpendMonthly_NonNegative` |
| `UpdatedAt` | `DATETIME2(3)` | last roll-up |

Unique key `UQ_AiSpendMonthly_Month_Provider_Feature_Model`. Migration 016 can be re-run safely.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Tutoring:AiSpendFlushSeconds` | `60` (10–3600) | Flush interval. This is also the most spend a crash can lose. |
| `Tutoring:AiPrices:<model>:InputPerMillion` / `OutputPerMillion` / `CacheReadPerMillion` / `CacheWritePerMillion` | see below | USD per million tokens, per model id (case-insensitive). |
| `Tutoring:ZeroCostProviders` | `["UserKey"]` | Providers reported at $0 whatever the model. A configured list replaces the default. |
| `Tutoring:AiSpendDailyRetentionMonths` | `6` (0, or 4–120) | Whole months of daily rows kept before the roll-up. `0` keeps daily rows forever; any other value is clamped to 4–120. |
| `Tutoring:RetentionSweepIntervalMinutes` | `360` (15–1440) | How often the retention worker runs, the roll-up included. |

The price defaults are in code (`TutoringBL/TutoringSettings.cs`). `ElectroWorld/appsettings.json` has no `AiPrices` entry:

| Model | Input | Output | Cache read | Cache write |
|---|---|---|---|---|
| `FastApi` | 0 | 0 | 0 | 0 |
| `gemini-3.8-flash` | 0 | 0 | 0 | 0 |
| `gemini-3.5-flash` | 0 | 0 | 0 | 0 |
| `gemini-3.5-flash-lite` | 0 | 0 | 0 | 0 |
| `claude-opus-5-5` | 4 | 20 | 0.20 | 5 |
| `claude-opus-5` | 5 | 25 | 0.50 | 6.25 |
| `claude-sonnet-5-5` | 2 | 10 | 0.20 | 2.50 |
| `claude-haiku-4-5` | 1 | 5 | 0.10 | 1.25 |

**These prices must be verified against Anthropic's current price list before anyone relies on the dollar figures.** The code comment says so, and this document has not checked them. Override or add entries in configuration.

## Rules and edge cases

- Tokens are exact (they come from the provider's usage report). Dollars are an estimate.
- `FastApi` rows count calls only, at $0. They are still useful: `byProvider` shows the traffic split, and a failover moving children's traffic onto `Gemini` shows up there first.
- `UserKey` rows show what learners' own keys were used for, with real tokens, at $0 to the platform. They carry no learner id either.
- Failed calls are not recorded: transport errors, timeouts with no response, non-2xx answers. The report counts billed responses, not attempts.
- Recorder input is sanitised: an unknown provider is dropped (step 1), a blank feature or model becomes `unknown`, values are clipped to 40/80 characters, and negative token counts become 0.
- The last flush interval may be missing from a report.
- The monthly report and the daily report agree for any month still held as daily rows: the monthly one sums the same rows.

## Tests

- `Tests/Tutoring.Tests/PhaseBAndCTests.cs`:
  - `SpendIsAggregatedPerDayProviderFeatureAndModel`, `DrainStartsAFreshTotal_AndRestorePutsAFailedBatchBack`, `ADifferentDayIsADifferentRow`;
  - `TheRecorderNeverThrows_EvenOnGarbage`: a provider the table would refuse is dropped, and a known provider with garbage around it is clipped and clamped;
  - `CostIsComputedFromTheConfiguredPricePerMillionTokens`;
  - `AnUnpricedModelHasNoCost_RatherThanAGuessedOne`: `FastApi` costs exactly $0, and an unknown model is `null`.
- `Tests/Tutoring.Tests/DirectAssessmentProviderTests.cs`: `EveryReplyIsRecordedAsSpend_RefusalsIncluded`; `AGradeOffTheScaleIsSentBackForAFix_AndTheFixedGradeIsUsed` records both calls.
- `Tests/Tutoring.Tests/LlmConnectionTests.cs`: `OpenAiGetsABearerKey_AndAJsonSchemaResponseFormat` records a learner's key as `UserKey`.
- `Tests/Integration.Tests/SchemaAndAiPhaseTests.cs`: `SpendFlushesAddUpInPlace_OneRowPerKey`.
- `Tests/Integration.Tests/AiKeysAndSpendTests.cs`: `OldDailySpendRollsUpIntoMonths_AndTheMonthlyReportStillShowsIt`: two daily rows nine months old become one monthly row (7 calls, 150 input tokens) and are deleted, a second roll-up adds nothing, and the monthly report shows the row at $0 (a Gemini model).
- The integration tests need a real SQL Server (`VOLT_TEST_SQL`).

## Known limits and next steps

- **Fixed 2026-10-05: no double count after a partial flush.** `AiSpendStore.AddAsync` merges the whole batch in one transaction. A flush that fails part-way rolls back, and the batch the worker restores is counted once. The one remaining window is a commit whose acknowledgement is lost on the network.
- **Fixed 2026-10-06: an unknown provider no longer blocks every flush.** It used to become `unknown`, which `CK_AiSpend_Provider` refused, so every flush failed, `Restore` put the batch back, and the row (with the rest of its batch) stayed in memory forever. Now it is dropped at the door with a one-time warning, and the constraint accepts the routing's two new providers.
- **Fixed 2026-10-06: `Tutoring.AiSpend` no longer grows forever.** Daily rows older than `Tutoring:AiSpendDailyRetentionMonths` are rolled up into `Tutoring.AiSpendMonthly`, and the monthly report keeps the history.
- **Fixed 2026-10-06, mostly: mixed groups under-reported cost.** The free paths (`FastApi`, the Gemini models) are now priced at $0, learners' keys are $0 by provider, and every summary says how many calls are unpriced (`unpricedCalls`). A model with no price entry still adds tokens but no dollars.
- **Fixed 2026-10-06: Gemini safety stops count as refusals.** Only a blocked prompt used to; a reply stopped for safety while generating (`finishReason: SAFETY` …) was a call but not a refusal. No test pins the spend flag yet: `LlmConnectionTests.AGeminiSafetyBlockIsADecline_NeverAFailure` checks the decline only.
- **Fixed 2026-10-06: `Tutoring:ZeroCostProviders` can be changed.** The list was pre-filled, and the configuration binder appended a configured list to it, so `UserKey` could never be removed. It is now null until configured, and `EffectiveZeroCostProviders` supplies the default (`ConfigurationTests.NoSettingsListIsPreFilled`).
- Spend is held in memory per instance. A crash loses up to one flush interval.
- The FastAPI service reports no tokens and no refusals, so its share of the bill is not visible here.
- `Gemini` at $0 assumes the platform's Gemini key is on the free tier. Changing `Ai:Gemini:Model` to a model without a price entry makes its rows unpriced.
- The daily endpoint cannot show days that were rolled up; use the monthly one.
- Related: [AI routing and Pro mode](ai-routing-and-pro-mode.md), [AI verify-and-fix](ai-verify-and-fix.md), [AI assessment seam](ai-assessment-seam.md), [Tutoring history and retention](tutoring-history-and-retention.md), [Circuit lab errors](circuit-lab-errors.md), [Game sessions](game-sessions.md), [Content import](content-import.md).
# AI Verify-and-Fix

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Every model answer is checked before it is used, and an answer that fails is sent back to the model once with the list of problems. It came with the AI routing (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)).

## Why

Before this change, a model's reply had two fates. It parsed and was used, or it did not parse and the call failed. Everything else was caught only by the backend **after** the call, when the answer could only be dropped:

- a hint that gave the answer away was dropped, and the child got no hint;
- a grade of 5 on a 2-point essay was "unusable": the essay used an attempt and waited for a retry;
- a reply that forgot one question's hint left that question without one.

Most of these are near misses. One id forgotten, one grade off the scale, one hint that quotes the option. Telling the model exactly what was wrong fixes them in one cheap call, where a blind retry often repeats the same mistake. The loop is the same for every provider, so Claude, Gemini and a learner's own key all get it.

## Who can do what

| Actor | What they touch |
|---|---|
| Learner | Nothing directly. They get the corrected answer, or the next path's answer, and never see the fix turn. |
| Admin | Sees each fix turn as an extra call in [AI spend](ai-spend.md). |
| Operator | Sets the number of fix turns, `Ai:VerifyFix:MaxAttempts`. A change needs a restart. |

## How it works

### 1. The loop (`AIIntegration/Llm/LlmCompletion.cs`)

`LlmCompletion.CompleteAsync<T>(connection, call, verify, maxFixAttempts, …)` wraps every direct model call:

1. **Call** the provider through its `ILlmConnection`. A **refusal is returned as it is.** It is a decision, and asking again until a model agrees would be shopping for an answer it declined on safety grounds.
2. **Parse** the reply. A ```` ```json ```` fence around it is removed first (`StripFences`), because providers without strict structured output sometimes add one. Property names must match exactly. An empty reply, invalid JSON or a JSON `null` is itself a problem the model can fix, not an exception.
3. **Verify** the parsed value with the seam's own check (section 3). An empty list of problems means the answer is usable.
4. **Fix.** If parsing or verification failed, the model gets the **same request again**, with its previous reply and the problems appended as one extra text part of the user turn. This repeats up to `Ai:VerifyFix:MaxAttempts` times (default 1).
5. **Still wrong:** `AiTutorServiceException("The {Provider} path returned an unusable reply for {feature} ({n} verification problem(s)).")`. The routing treats that like an outage of this path: its breaker counts it and the next path of the route is tried. An answer that never passes verification never reaches a learner.

The fix turn is a single user turn, not a multi-turn conversation, so it means the same on every provider. It reads:

```text
Your previous reply to this request could not be used, for these reasons:
- <problem 1>
- <problem 2>

Your previous reply was:
<previous_reply>
<the previous reply, at most 12,000 characters>
</previous_reply>

Reply again with a complete, corrected JSON object that fixes every problem above and still follows every earlier instruction. Do not mention this correction in the reply.
```

At most 20 problems are listed. The rest of the request (system prompt, schema, images) is sent again unchanged.

### 2. Who uses it

| Caller | Feature (spend name) | Check |
|---|---|---|
| `AIIntegration/Assessment/DirectExternalAiProvider.cs` | `Hints` | `AiOutputVerifiers.HintBatch` |
| | `Hint` | `AiOutputVerifiers.SingleHint` |
| | `EssayEvaluation` | `AiOutputVerifiers.EssayGrades` |
| `AIIntegration/Tutoring/DirectAiTutorClient.cs` | `tutor`, `project-help` | `AiOutputVerifiers.Answer` |
| | `conversation` | `AiOutputVerifiers.Conversation` |
| | `circuit-hints` | `AiOutputVerifiers.CircuitHints` |
| | `game-recommendation` | `AiOutputVerifiers.Game` |
| | `home-recommendation` | none: no model call, the local `HomeRecommendationRules` answer |
| `AIIntegration/Routing/ImportAiServices.cs` | `ocr` | the page text is at most 60,000 characters |
| | `question-generation` | `GeneratedQuestionRules.Problems` |
| `AIIntegration/Routing/AiKeyVerifier.cs` | `key-check` | none, and 0 fix turns |

Each of these runs on whichever connection the route chose: the platform's Claude or Gemini, or a learner's own Claude, OpenAI or Gemini key.

### 3. The checks (`AIIntegration/Verification/AiOutputVerifiers.cs`)

Each check returns the problems in words a model can act on (`"Item_id '3' was given 5 points; the scale is 0 to 2."`). A problem never quotes the learner's text. A status the model wrote is echoed only after `Short()` strips it to at most 30 letters, digits, `_` and `-`.

**Hints, batch (`HintBatch`)**, per question that was asked:

- a result for an id nobody asked about, or a second result for the same id, is ignored here (the mapping drops it);
- `Skipped` is fine. A status other than `Ok` or `Skipped` is a problem (a blank status means `Ok`);
- the hint is empty; or longer than 400 characters (`AiOutputVerifiers.MaxHintLength`, the default of the backend's own `Assessment:MaxHintLength`); or gives the correct answer away (section 4);
- a question with no result at all.

**Hint button (`SingleHint`)**: the same rules for one hint.

**Essay grades (`EssayGrades`)**, per item that was asked:

- invented and duplicate results are ignored here, as for hints;
- `Skipped` is fine; any other status but `Ok` is a problem;
- `points` missing, or outside `0…maxPoints`;
- `feedback` blank;
- an item with no result at all.

`confidence` is not checked: the mapping clamps it to 0–1.

**Tutoring:**

- `Answer`: the answer is not empty.
- `Conversation`: `feedback` is not empty; `answer_evaluation` is one of `AiAnswerEvaluations.All`; `next_action` is one of `AiNextActions.All`; and a `next_action` other than `finish` comes with a `next_question`.
- `CircuitHints`: at least one non-blank hint.
- `Game`: `game_type` is one of `AiGameTypes.All`.

**Generated questions (`GeneratedQuestionRules`, in `ImportAiServices.cs`)**: at least one question, and no more than were asked for; text 1–1000 characters and not a repeat; `TrueFalse` has exactly 2 options and `MultipleChoice` 3–6; no empty or identical options; `correct_index` inside the options; and **`source_quote` copied from the chapter text** (at least 8 characters once spaces are removed). A question the model made up from general knowledge is sent back.

### 4. The hint leak check (`IHintLeakCheck`)

`Shared/Assessment/AI/IHintLeakCheck.cs` lets the AI integration ask the Assessment module "does this hint give the answer away?" while the model can still fix it. `AssessmentBL/Services/HintLeakCheck.cs` implements it by calling `HintSafety.RevealsAnswer`, the same rule the backend applies afterwards. It is registered as a singleton in `AssessmentBL/DependencyInjection.cs` and passed to `AiPaths` and `RoutedExternalAiProvider` as optional. Without the Assessment module there is no leak check, and the other checks still run.

The check gets the correct option's text, whether the question is binary (TrueFalse, or exactly two options), and the other option's text for a binary question.

### 5. Checks on the route (`RoutedExternalAiProvider`)

The FastAPI service's answers are not model calls the backend can send back. But when another path follows it on the route, `AIIntegration/Routing/RoutedExternalAiProvider.cs` checks the answer and, if the backend would only drop it, gives the **next path** the same request:

- **`Hints`:** an `Ok` hint for a question that was not asked; or, when the leak check is registered, an `Ok` hint that fails `SingleHint` (empty, over 400 characters, or leaking).
- **`Hint`:** when the leak check is registered, an `Ok` hint that fails `SingleHint`.
- **`EssayEvaluation`:** an `Ok` result whose item was not asked, or whose `points` is missing or outside `0…maxPoints`.

This applies to every path but the last, including a learner's own key and the model paths (which have already run their own loop). Moving on is **not** a failure: the path's breaker records a success, because the path is up and only this answer was unusable. On the last path the answer is returned as it is, and the backend's own checks deal with it. See [AI routing and Pro mode](ai-routing-and-pro-mode.md), section 4.

### 6. After the loop

The backend's own checks still run on every answer, whichever path produced it: the hint length and leak checks (`HintSafety`), and the essay range and shape checks (`EssayEvaluationService`). The loop exists so that most bad answers are **fixed** by the model instead of dropped by the backend. It does not replace those checks.

## API

No endpoints of its own. It runs behind every AI feature: the tutor, quiz hints and the Hint button, essay grading, the content import's OCR and suggested questions, and the Pro-mode key check.

## Data

No tables of its own. Every fix turn is a separate billed call, so it is recorded in `Tutoring.AiSpend` like the first one. See [AI spend](ai-spend.md).

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Ai:VerifyFix:MaxAttempts` | `1` (0–3) | Fix turns after a reply fails verification, before the call counts as failed and the route moves on. `0` keeps the checks but sends no fix turn: a failing reply is a failed call at once. |

Set in `AIIntegration/AiSettings.cs` (`VerifyFixSettings`) and in `ElectroWorld/appsettings.json`.

## Rules and edge cases

- A refusal is never sent back for a fix and never failed over. The seam turns it into its own answer: `fallback_required` for the tutor, `Skipped` for hints and essays. A declined `game-recommendation` is the exception: it throws, so the route moves on.
- Invented and duplicate ids are not problems. They are dropped by the mapping, which is cheaper than a fix turn.
- An essay whose unknown status is never fixed fails the call. It is never turned into a final `Skipped`, which would close the essay with no grade.
- Each fix turn has the connection's own deadline, but all turns together stay inside the caller's budget and, on the assessment seam, inside the path's own deadline when another path follows (platform paths 5 s for hints and 10 s for essays; a learner's own key 10 s and 20 s).
- A batch essay refusal is re-graded one essay at a time (`DirectExternalAiProvider`). Each of those single calls has its own loop.
- Nothing from a reply is logged. The log lines carry the provider, the feature, the number of problems and the turn: `"The {Provider} reply for {Feature} failed verification ({Problems} problem(s)); asking for a fix (turn {Turn})."`

## Tests

- `Tests/Tutoring.Tests/DirectAssessmentProviderTests.cs`:
  - `AGradeOffTheScaleIsSentBackForAFix_AndTheFixedGradeIsUsed`: the fix turn carries `previous_reply` and `"the scale is 0 to 2"`, the fixed grade is used, and both calls are recorded as spend;
  - `AHintThatGivesTheAnswerAwayIsRewrittenBeforeAnyoneSeesIt`: the leaking hint never comes back, and the fix turn says it "gives the correct answer away";
  - `AnUnknownStatusThatIsNeverFixedFailsTheCall_NeverTurnedIntoAFinalSkipped`: one fix turn (2 calls), then an exception.
- `Tests/Tutoring.Tests/LlmConnectionTests.cs`: `AFencedReplyIsUnwrapped`, `UnparseableJsonIsAProblemTheModelCanFix_NotAnException`, `AGeneratedQuestionMustQuoteTheChapterItCameFrom`, `GeneratedQuestionShapeIsChecked`.
- `Tests/Tutoring.Tests/AiRoutingTests.cs`: `AFastApiHintThatLeaksTheAnswerGoesToTheNextPath`.

## Known limits and next steps

- **Fixed 2026-10-06: one hint length limit.** The loop accepted hints up to 600 characters while the backend drops anything over 400, so a 401–600-character hint passed the loop and was then dropped. `AiOutputVerifiers.MaxHintLength` is now 400, and an over-long hint gets a fix turn.
- `AiOutputVerifiers.MaxHintLength` is a constant equal to the **default** of `Assessment:MaxHintLength`. An operator who changes that setting (50–2000) makes the two differ again.
- The loop checks `HintSafety.RevealsAnswer` only. `HintSafety.IsTooSimilar` (a near-copy of an earlier hint) is still caught only by the backend, after the call.
- The tutoring checks (`Answer`, `Conversation`, `CircuitHints`, `Game`) and `DirectAiTutorClient`'s use of the loop have no unit test of their own.
- On the tutoring seam the route does not check FastAPI's answers; only the assessment seam does (section 5).
- A fix turn re-sends the whole request, images included, so it costs about as much as the first call.
- Related: [AI routing and Pro mode](ai-routing-and-pro-mode.md), [AI assessment seam](ai-assessment-seam.md), [AI spend](ai-spend.md), [Content import](content-import.md).
# Architecture Fitness Tests

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** "Make Architecture Fitness Tests" and "database schemas from scratch, no ALTER" (2026-10-06 requests)

## Why

The backend is a modular monolith. That only holds while nobody takes the shortcut, for
example a controller reading a DbContext, Assessment joining a Content table, or a setting
that quietly routes university students to the children's AI service. Each shortcut compiles
and passes every feature test. It is only noticed months later, when changing one module
breaks another.

Fitness tests turn these design rules into tests that run on every build. They need no
database and no network: `Tests/Architecture.Tests` reads the compiled assemblies, the
project files, `db/` and the settings files. One extra check needs SQL Server and lives with
the integration tests: the from-scratch database scripts must build exactly what the
migrations build.

They already caught real problems the first time they ran:

- **The password-reset code was printed to the console** whenever the email failed, in
  every environment (`UsersBL/Services/AuthService.cs`). Found by "nothing writes to the
  console". It now goes through `ILogger`. The code itself is logged only when
  `Users:LogResetCodeWhenEmailFails` is on, and only `appsettings.Development.json` turns it
  on. The code is also generated with `RandomNumberGenerator` now, not `Random.Shared`.
- **`ImportFiles.Sha256` was mapped as `nchar(64)` over a `char(64)` column.** EF sent
  Unicode parameters, so SQL Server had to convert the column on every duplicate-file
  lookup. Found by "the model matches the database schema". It is now mapped
  `.IsUnicode(false)`.
- **Losing a concurrent import retry threw instead of returning the winner's quiz.** This
  was found while running the integration suite on a from-scratch database:
  `ImportedQuestionWriter.Forget` detached entities while looping over the same
  collection. It is fixed, and a deterministic regression test covers it.
- **A settings file could not remove an AI path.** The configuration binder *appends* to a
  list that already has items, so `"Ai:Routing:Child": ["Gemini"]` bound as
  `FastApi, Gemini, Gemini`, and the children's route could never drop the FastAPI service.
  The same was true for `Ai:Import:Providers` and `Tutoring:ZeroCostProviders`. These lists
  are now `null` until configured, with defaults in code. The rule "no settings list is
  pre-filled" keeps it that way.

## Who can do what

Nobody configures anything. The tests run with the other test projects. A rule changes
only by editing its test, in the same pull request as the design change and next to the
reason for it.

## How it works

### `Tests/Architecture.Tests` (no SQL Server)

| File | Rules |
|---|---|
| `ModuleBoundaryTests.cs` | **Project references follow an explicit allow-list** (`AllowedReferences`). Shared depends on nothing. A DA project depends only on Shared. A module's BL depends on its own DA plus Shared, and TutoringBL may also use AIIntegration. The API host references every BL and never a DA. A guard test makes sure the allow-list itself never lets one module reach another. **The compiled assemblies use only those references.** The compiler records an assembly reference only when the code uses its types, so this catches what a project file cannot, such as the host using a DbContext it only reaches transitively. **Third-party packages stay where they belong:** the Anthropic SDK in AIIntegration, Google Drive and PdfPig in ContentBL, EF Core in the DA projects, Swagger and JWT bearer in the host. |
| `ControllerConventionTests.cs` | **Every endpoint requires sign-in** unless it is one of the eight sign-in endpoints in `PublicEndpoints`, which carry `[AllowAnonymous]` explicitly. An endpoint with neither `[Authorize]` nor `[AllowAnonymous]` fails ("public by omission"). **Every route with an `admin` segment requires an admin role** (Admin or UniversityAdmin); a bare `[Authorize]` is not enough. **Role names are real roles**: `Roles = "Admn"` compiles, then locks everyone out. **Controllers take services, never a DbContext or a repository.** **No two actions share a verb and route.** |
| `DataModelTests.cs` | **Each DbContext maps only its own schema** (Users → `Users`, Content → `LearningContent`, and so on). **Every table has exactly one owning module.** **The EF models match `db/schema`**: every mapped table and column exists; a nullable column is never read into a non-nullable `int`/`bool`/`Guid`; column types agree (`nvarchar` vs `char` included); no model allows more characters than its column; and every NOT NULL column without a default is mapped, otherwise inserts would fail. **No foreign key crosses a schema**, which with one schema per module means no cross-module foreign key. |
| `DatabaseScriptTests.cs` | **`db/schema` never contains `ALTER`**, `DROP`, `UPDATE`, `DELETE`, `MERGE`, `TRUNCATE` or `sp_rename`. Comments, string literals and a foreign key's `ON DELETE` are ignored. **The scripts are complete** (00–05 plus the all-in-one). **They are regenerated with every migration**: each header names the newest migration. **Migrations are numbered `000…` without gaps or duplicates.** **Every migration says `USE VoltDB;` and starts with a header explaining why.** **From 006 on, every migration runs its parts in transactions** (`SET XACT_ABORT ON`, `BEGIN TRANSACTION`, `COMMIT`). **No migration drops the database or truncates a table.** |
| `ConfigurationTests.cs` | **No settings list is pre-filled.** Every `*Settings` class is reflected, and a collection property with default items fails, because the binder would append to it. **A configured route replaces the default.** **No settings file holds a secret.** Keys named `ApiKey`, `SecretKey`, `Password`, `ServiceAccountKeyJson`, and so on must be empty; connection strings carry no password; nothing looks like a real Anthropic, OpenAI or Google key, or a PEM private key. **The shipped AI routes keep the audience rules**: university students get Gemini only, and children get FastAPI first with Gemini behind it. **These rules are code, not configuration**: a settings file that lists FastAPI for university students is filtered back to Gemini. **Children cannot bring their own AI key by default.** **The age ranges leave no age out**, and reset codes are never logged outside Development. **The Data Protection key ring is persisted**, because Pro-mode keys are encrypted with it and an in-memory ring would lose every key on restart. |
| `CodeHygieneTests.cs` | **No response type carries a secret** (`PasswordHash`, `EncryptedKey`, `ApiKey`, `TokenHash`, …). **Responses are DTOs, not entities**: no response property's type comes from a DA assembly. **Time is always UTC** (no `DateTime.Now`). **Nothing writes to the console.** **No `async void`, `.Wait()` or `.GetAwaiter().GetResult()`.** |

**The compiler enforces one rule as well:** every failure response carries a
machine-readable `code` (`Shared/Common/Results/ResultCodes`). The one-argument
`ApiResponse.Fail(message)` is `[Obsolete(error: true)]`, so a failure without a code does
not compile. The same work made 401 and 403 answer in the envelope, through
`JwtBearerEvents.OnChallenge` and `OnForbidden` in `Program.cs`. Before, they had an empty
body, which contradicted the API reference.

Every rule over a list also asserts that the list is not empty, so a rule cannot pass just
because reflection found nothing. Examples are "more than 100 endpoints found" and
"more than 50 response types".

### `Tests/Integration.Tests/SchemaScriptsTests.cs` (needs `VOLT_TEST_SQL`)

- **`TheFromScratchScriptsBuildExactlyWhatTheMigrationsBuild`**:
  1. It builds `VoltDB_Check_Migrations` from the test baseline plus every migration, and
     `VoltDB_Check_Scratch` from `db/schema/VoltDB_FromScratch.sql`.
  2. It reads both through SQL Server's catalog (`db/tools/SchemaScripts/SchemaCatalog.cs`):
     every column with its type, nullability, identity, computed definition and default;
     every key, check, foreign key with its actions, and index with its filter and included
     columns, by name. The only exceptions are names SQL Server invented for unnamed
     defaults.
  3. It requires the two to be identical. It also compares the reference rows and checks
     the three content types.
  4. It runs migrations 001 onward on the from-scratch database and requires that nothing
     changed.
- **`TheScriptsRefuseADatabaseThatAlreadyHasTables`**: running the script a second time
  raises "already has tables" and changes nothing.

On a difference, the failure lists it. For example:

```
db/schema no longer matches db/migrations. Regenerate it: see db/schema/README.md.
Only in the migrated database:
  COLUMN Users.Users #2 Email nvarchar(255) NULL
Only in the from-scratch database:
  COLUMN Users.Users #2 Email nvarchar(256) NULL
```

Setting `VOLT_TEST_BUILD=scratch` makes the whole integration suite run on a database built
from the from-scratch script instead of the migrations. All 69 integration tests pass that
way too.

## API

None. These are tests.

## Data

- `db/schema/`: the database as plain `CREATE` statements. See its
  [README](../../db/schema/README.md).
- `db/tools/SchemaScripts/`: the generator (`dotnet run --project db/tools/SchemaScripts -- "<connection>"`)
  and its `describe` command, which prints a database's schema one fact per line for diffing.

## Configuration

| Setting / variable | Default | Effect |
|---|---|---|
| `VOLT_TEST_SQL` | unset | Server for the integration tests, including the schema comparison. Unset means those tests are skipped. |
| `VOLT_TEST_BUILD` | unset | `scratch` builds the integration database from `db/schema` instead of the migrations. |
| `Users:LogResetCodeWhenEmailFails` | `false` | Development only (set in `appsettings.Development.json`). A configuration test keeps it off everywhere else. |

## Rules and edge cases

- **Adding a project reference or a package** means adding it to `AllowedReferences` or to
  the package rule, which is a visible decision in review. Adding a reference from one
  module to another fails the guard test even if it is in the list.
- **Adding a public endpoint** means adding `[AllowAnonymous]` and its route to
  `PublicEndpoints`.
- **Adding a migration** fails `TheFromScratchScriptsAreRegeneratedWithEveryMigration`
  until `db/schema` is regenerated. If the scripts were regenerated from the wrong database,
  the integration comparison fails.
- The schema-script parser in `DataModelTests` reads the generator's own fixed format, not
  arbitrary SQL. Hand-editing `db/schema` is not supported; regenerate it.
- Text rules (time, console, blocking waits) ignore comments, so prose about
  `DateTime.Now` is fine.

## Tests

- `Tests/Architecture.Tests`: 130 tests in 6 files. Run:
  `dotnet test Tests/Architecture.Tests/Architecture.Tests.csproj`.
- `Tests/Integration.Tests/SchemaScriptsTests.cs`: 2 tests.
- `Tests/Integration.Tests/UniversityAdminQuizTests.cs`:
  `LosingTheImportKeyRaceReturnsTheWinnersQuiz`, the regression test for the race fix. It
  fails on the old code and passes on the new.

Each rule was also checked against a deliberate violation: a plain `[Authorize]` on an admin
controller, a `DateTime.Now`, a `Console.WriteLine`, the `Sha256` mapping, and a widened
column in the from-scratch script. Each one failed with the message shown above.

## Known limits and next steps

- **Type-level dependencies inside an assembly are not checked.** For example, nothing stops
  one ContentBL folder from using another's internals. The rules work at assembly and
  project level. A library such as NetArchTest could add namespace rules if they become
  necessary.
- **Background workers are not checked for creating a DI scope or setting the AI caller.**
  Both are conventions today, covered by the integration tests rather than a rule.
- **`docs/FRONTEND_API.md` coverage is not enforced.** A test that every controller route
  appears in the reference is a natural next rule. It needs the reference's route spelling
  to be consistent first.
# Circuit Lab Errors

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-05
> **Spec:** Phase B (circuit attempts) of the 2026-09-28 AI-seam proposal, and the circuit lab v2 review (migration 015)

## Why

`POST /api/tutoring/circuit-hints` used to accept any `code` and any `message` from the client and relay both verbatim into the prompt. That was unvalidated free text, on a path whose output is shown to a child. The endpoint also stored nothing, so "a recent lab error sends today's mission back to the lab" and "you've hit this one before" never ran.

The first version fixed that with a hard-coded catalogue and a log of attempts. Using it showed the next set of gaps: the catalogue needed a release to change, unknown codes vanished into a log line, any lab error at all hijacked the daily mission, the lab card's button started a challenge, nothing knew whether a fault was ever fixed, the FastAPI path was told less than the direct path, and admins could see none of it.

Now the server owns a **managed catalogue** of circuit faults (with a concept and a severity each). Only active catalogue codes, described in the catalogue's own words, reach a model. Each hints request is recorded as a circuit attempt with **one row per fault**, and each fault is tracked until it is **resolved** (reported by the app or inferred from a later attempt). A **relevance score** decides whether a recent fault earns the daily mission, and the mission names that fault. One context object feeds both AI paths.

## Who can do what

| Actor | Can |
|---|---|
| Signed-in learner | Read the active catalogue (with version/ETag). Ask for circuit hints, which records an attempt under their own id. Report which faults of **their own** attempt are fixed (another learner's attempt is a 404). |
| Platform admin (`AppRoles.Admin`) | Manage the catalogue (add, edit, retire/delete). List unknown codes, list and filter attempts, read the analytics. All platform-wide. |
| University admin | Nothing here (403). The catalogue is global prompt text, and attempts carry no university or track to scope them by, so a University admin would see other universities' learners. |
| Background worker | Purge attempts (and their faults) and stale unknown-code counters past their retention ([Tutoring history and retention](tutoring-history-and-retention.md)). |

## How it works

### 1. The catalogue (`Tutoring.CircuitErrorTypes`, `TutoringBL/Services/CircuitLab/CircuitCatalogueCache.cs`)

Each entry has a `Code`, a `ModelDescription` (English prompt text), child-readable `LabelAr` and `LabelEn`, a `Concept` (the idea it exercises, e.g. `polarity`), a `Severity` (`Low` | `Medium` | `High`) and `IsActive`. Migration 015 seeds the 14 original entries **word for word** from `Shared/Tutoring/CircuitErrorCatalogue.cs`, which is now only the **seed and fallback**:

| Code | Concept | Severity |
|---|---|---|
| `open_circuit` | closed loop | Medium |
| `short_circuit` | short circuit | High |
| `reversed_polarity` | polarity | Medium |
| `missing_resistor` | current limiting | High |
| `missing_power_source` | power source | Low |
| `unconnected_terminal` | connections | Low |
| `switch_open` | switches | Low |
| `overcurrent` | current | High |
| `overvoltage` | voltage | High |
| `wrong_component` | components | Medium |
| `wrong_resistor_value` | resistance | Medium |
| `series_parallel_mismatch` | series and parallel | Medium |
| `battery_empty` | power source | Low |
| `ground_missing` | ground | Medium |

`CircuitCatalogueCache` (singleton) reads the table once and keeps it. An admin edit invalidates it on that instance at once; other instances re-read after `Tutoring:CircuitCatalogueCacheSeconds`. If the table cannot be read, or has no rows (migration not run), the built-in seed is served (`IsFallback`) and the read is retried after 30 seconds. Every snapshot has a **version**: 16 hex characters of a SHA-256 over every returned field, ordered by code. It changes exactly when the content does, and the seed has the same version as an unedited table.

`Normalize` still lower-cases a code, turns every run of characters other than `a-z0-9_` into `_`, trims `_`, and cuts it to 40 characters.

### 2. Circuit hints (`TutoringBL/Services/PracticeHelpService.GetCircuitHintsAsync`)

1. `errors` is required and must not be empty (400). At most the first 100 entries are read.
2. **Partition.** Active catalogue entries are kept in reported order, each once, at most 20. Everything else (unknown or **deactivated**) is normalized and kept as `unknownCodes`, each once, at most 20.
3. **Unknown codes** are logged and counted in `Tutoring.UnknownCircuitCodes` per (code, `clientVersion`) **before** anything can refuse the request. With `Tutoring:RejectUnknownCircuitCodes = true` any unknown code is a 400. Without it, a request with no known code at all is a 400. Both 400s carry `data.unknownCodes`, and neither records an attempt.
4. **Concept** (`CircuitConceptResolver`). The request's `concept` is accepted only when the server knows it: a catalogue concept (matched loosely, e.g. `Closed_Loop`, and stored in the catalogue's spelling) or the title of the learner's current lesson. Anything else, or nothing, is **replaced** by the concept of the most severe reported fault (first reported on a tie). Replace, not reject: a child should not lose a hint because the app named the circuit differently. The response says which (`conceptSource`: `catalogue` | `lesson` | `derived`).
5. **Lab context**, read **before** this attempt is recorded (`CircuitLabContextBuilder`, see 3): `previouslySeenCodes` are the request's codes the learner also hit in an earlier attempt within `Tutoring:LabErrorWindowDays`; `unresolvedCodes` are those whose latest occurrence is still unresolved.
6. The AI request (`AiCircuitHintRequest`) carries a per-purpose pseudonym, the validated concept, `errors[]` as `{ code, message, severity, concept }` from the catalogue (the client's `message` is ignored), `previously_seen_codes` and `unresolved_codes` (omitted when empty). **Both paths receive all of it** (only `Audience` stays server-side). Quota, configuration check, failure handling and `TutorOutputGuard` are unchanged.
7. **The attempt is recorded whatever the AI did** (`CircuitAttemptLog.RecordAsync`): one `CircuitAttempts` row (validated concept, `HintsGiven`, `ClientVersion`) and one `CircuitAttemptErrors` row per fault. Then **inference** runs: this learner's unresolved faults from earlier attempts on the **same concept**, within `Tutoring:CircuitResolutionWindowHours`, whose code this attempt no longer reports, become resolved (`Inferred`). A failed write is logged and dropped; the hints are returned regardless (`attemptId: null`).
8. The response adds `attemptId`, `concept`, `conceptSource` and `unknownCodes`.

The direct prompt lists "Faults they have hit before and fixed since" (name the habit) separately from "Faults still unresolved from an earlier attempt" (the last hint did not land: explain differently, one smaller step, never "as I told you"). It leads with High-severity faults and never quotes a code.

### 3. Resolution and the lab context

- **Learner:** `POST /api/tutoring/circuit-attempts/{attemptId}/outcome` with `fixedCodes`. Owner only (404 otherwise). Codes not in the attempt, or none, are a 400. A fault already resolved keeps its first resolution.
- **Inferred:** step 2.7 above.
- `CircuitLabContext` aggregates the learner's fault rows within `Tutoring:LabErrorWindowDays` (at most 400 rows) per active code: occurrences, first/last seen, latest attempt, unresolved (= latest occurrence unresolved), closeness to current work, and a relevance score. It is the one object both endpoints fill the AI requests from.

### 4. Relevance scoring (`TutoringBL/Services/CircuitLab/LabErrorRelevance.cs`)

`score = 100 × severity × recency × status × frequency × closeness`, clamped to 0–100:

| Factor | Values |
|---|---|
| severity | High 1.0 · Medium 0.75 · Low 0.5 |
| recency | 0.5 ^ (age / `Tutoring:LabErrorHalfLifeHours`) |
| status | unresolved 1.0 · resolved 0.25 |
| frequency | 0.6 once · 0.8 twice · 1.0 from the third time in the window |
| closeness | 1.0 when its concept (or the concept it was hit under) matches the current lesson title or the weakest gap · 0.8 otherwise |

At the default threshold (30), for a fault seen today: one unresolved High fault scores 48 (lab); Medium 36 (lab); Low 24 (no lab), unless it is on the current lesson (30) or happened twice (32). A fixed fault scores at most 25. A single High fault stops winning after about two days.

### 5. Lab-aware recommendations

Only faults at or above `Tutoring:LabErrorRelevanceThreshold` go into `lab_errors`, most relevant first; `lab_error_details` carries every recent fault with what it was scored on. The documented home rule still reads `lab_errors` for presence, so filtering it makes "a **relevant** lab error beats a gap and a challenge" the rule on every path:

| Path | Where |
|---|---|
| FastAPI service | its documented home rule, reading `lab_errors` |
| Direct path | `Shared/Tutoring/HomeRecommendationRules.Apply` (no model call) |
| Local fallback | `RecommendationService.LocalHome` (`isFallback: true`) |

The lab card is written by the Tutoring module on every path (`RecommendationService.LabCard`): `targetConcept` is the target fault's concept, plus `targetErrorCode`, `targetErrorTitle` (localized label), `targetErrorSeverity` and `targetAttemptId` (the latest attempt with it). The target is the **highest-scoring** stored fault.

**Next action.** `AiHomeActivityTypes.NextActionFor` is the single pairing table: lesson → `continue`, practice → `practice`, challenge → `start_challenge`, game → `play_game`, lab → `start_lab`. The shared rules, the local fallback and the check on the FastAPI answer all use it. A FastAPI card with an unknown activity type, or a lab card with no relevant fault to target, is replaced by the local card for that slot; a mismatched next action is replaced by the right one.

On the direct path the game-recommendation prompt lists the recent faults with concept, severity, count, age and status.

## API

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/tutoring/circuit-errors?language=ar` | Signed-in user | Active catalogue: `[{ code, label, concept, severity }]`. Headers `ETag` (per language), `X-Circuit-Catalogue-Version`, `Cache-Control: private, no-cache`. `If-None-Match` → 304. |
| POST | `/api/tutoring/circuit-hints?language=ar` | Signed-in learner | `{ concept?, errors: [{ code, message? }], clientVersion? }` → hints plus `attemptId`, `concept`, `conceptSource`, `unknownCodes`. 400 (`data.unknownCodes`) when no code is known, or any is unknown in strict mode. |
| POST | `/api/tutoring/circuit-attempts/{attemptId}/outcome` | Signed-in learner (own) | `{ fixedCodes: [...] }` → envelope with `{ attemptId, concept, errors: [{ code, position, resolved, resolvedAt, resolvedBy, hintGiven }] }`. 404 not yours; 400 empty or foreign codes. |
| GET | `/api/tutoring/home` | Signed-in learner | Home cards. A relevant lab fault makes the mission `lab` / `start_lab` with the `target*` fields. |
| GET | `/api/tutoring/game` | Signed-in learner | Game recommendation. `lab_errors` / `lab_error_details` are in its context. |
| GET | `/api/admin/circuit-lab/catalogue` | Platform admin | All entries (active and retired) with `occurrences`, plus the live `version`. |
| GET | `/api/admin/circuit-lab/catalogue/{code}` | Platform admin | One entry. 404. |
| POST | `/api/admin/circuit-lab/catalogue` | Platform admin | Add `{ code, modelDescription, labelAr, labelEn, concept, severity, isActive? }`. 400 invalid, 409 exists. |
| PUT | `/api/admin/circuit-lab/catalogue/{code}` | Platform admin | Replace every field but `code`; `isActive` kept when omitted. 404. |
| DELETE | `/api/admin/circuit-lab/catalogue/{code}` | Platform admin | Deleted when nothing references it, otherwise deactivated: `{ code, deleted, deactivated }`. 404. |
| GET | `/api/admin/circuit-lab/unknown-codes?page&pageSize` | Platform admin | `{ code, clientVersion, firstSeenAt, lastSeenAt, seenCount, catalogueStatus }` (`Missing` \| `Inactive` \| `Active`), most recently seen first. |
| GET | `/api/admin/circuit-lab/attempts` | Platform admin | Filters `learnerId`, `code`, `concept`, `from`, `to` (UTC days, inclusive), `resolved`; `page`, `pageSize` (1–100). Each attempt with its faults. |
| GET | `/api/admin/circuit-lab/analytics?from&to&top` | Platform admin | `totals` (with resolution rate with/without hints), `mostCommonErrors`, `mostProblematicConcepts`, `mostRepeated`, `perLearner`, `daily`. Default last 30 days, at most 92; `top` 1–50 (10). |

Admin endpoints use the `{ success, message, data }` envelope. Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md) and the Swagger examples on `TutoringController` and `CircuitLabAdminController`.

## Data

Migration `db/migrations/015_circuit_lab_v2.sql` (on top of 008's `Tutoring.CircuitAttempts`). Entities in `TutoringDA/Entities/`.

`Tutoring.CircuitErrorTypes` (`CircuitErrorType.cs`)

| Column | Type | Notes |
|---|---|---|
| `Code` | `NVARCHAR(40)` | PK. `CK_CircuitErrorTypes_Code`: `[a-z0-9_]` (BIN2), no edge `_`. |
| `ModelDescription` | `NVARCHAR(500)` | English prompt text |
| `LabelAr` / `LabelEn` | `NVARCHAR(200)` | child-readable |
| `Concept` | `NVARCHAR(100)` | |
| `Severity` | `NVARCHAR(10)` | `CK_CircuitErrorTypes_Severity`: `Low` \| `Medium` \| `High` |
| `IsActive` | `BIT`, default 1 | |
| `CreatedAt` / `UpdatedAt` | `DATETIME2(3)` | |

`Tutoring.CircuitAttempts` (`CircuitAttempt.cs`): `Id`, `UserId` (no FK), `Concept` (`NVARCHAR(100)`, server-validated since 015), `HintsGiven`, **`ClientVersion`** (`NVARCHAR(50)` NULL, new), `CreatedAt`. **`ErrorCodes` and `CK_CircuitAttempts_ErrorCodes` were dropped** after conversion.

`Tutoring.CircuitAttemptErrors` (`CircuitAttemptError.cs`)

| Column | Type | Notes |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | PK |
| `CircuitAttemptId` | `BIGINT` | FK → `CircuitAttempts` ON DELETE CASCADE |
| `UserId` | `UNIQUEIDENTIFIER` | copied from the attempt (analytics) |
| `Code` | `NVARCHAR(40)` | FK → `CircuitErrorTypes` (no cascade: referenced codes are retired, not deleted) |
| `Position` | `SMALLINT` | 1-based reported order |
| `Resolved` / `ResolvedAt` / `ResolvedBy` | `BIT` / `DATETIME2(3)` / `NVARCHAR(10)` | `Learner` \| `Inferred`; `CK_CircuitAttemptErrors_Resolution` keeps the three consistent |
| `HintGiven` | `BIT` | the attempt got hints |
| `CreatedAt` | `DATETIME2(3)` | copied from the attempt |

Indexes: `UQ_CircuitAttemptErrors_Attempt_Code`, `IX_CircuitAttemptErrors_UserId_CreatedAt` (incl. Code, Resolved), `IX_CircuitAttemptErrors_Code_CreatedAt` (incl. UserId, Resolved), `IX_CircuitAttemptErrors_CreatedAt` (incl. Code, UserId, Resolved, HintGiven).

`Tutoring.UnknownCircuitCodes` (`UnknownCircuitCode.cs`): `Id`, `Code` (normalized), `ClientVersion` (`''` when none), `FirstSeenAt`, `LastSeenAt`, `SeenCount` (≥ 1). `UQ_UnknownCircuitCodes_Code_ClientVersion`, `IX_UnknownCircuitCodes_LastSeenAt`. Upserted with `MERGE … WITH (HOLDLOCK)`.

**Conversion.** Part 4 of 015 splits every legacy `ErrorCodes` list into fault rows in reported order (lower-cased, each code once), counts codes the catalogue does not know into `UnknownCircuitCodes`, applies the inference rule to the converted rows with the default 48-hour window, then drops the column. It is dynamic SQL guarded on the column existing, so a re-run skips it. **Deploy 015 with this code, not before it.**

No free text the child typed is stored. `Concept` is server-validated; `ClientVersion` is reduced to `[A-Za-z0-9._+-]`, 50 characters.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Tutoring:LabErrorWindowDays` | `7` (1–90) | How far back a fault counts as recent (lab context, `previouslySeenCodes`). |
| `Tutoring:LabErrorRelevanceThreshold` | `30` (1–100) | Score a recent fault needs to make the daily mission a lab mission. |
| `Tutoring:LabErrorHalfLifeHours` | `72` (1–720) | The recency weight halves every this many hours. |
| `Tutoring:CircuitResolutionWindowHours` | `48` (1–720) | How soon a later attempt on the same concept must come to mark a missing fault `Inferred`. |
| `Tutoring:RejectUnknownCircuitCodes` | `false` | `true`: any unknown code is a 400 listing them. |
| `Tutoring:CircuitCatalogueCacheSeconds` | `300` (10–3600) | How long other instances keep the cached catalogue after an admin edit. |
| `Tutoring:CircuitAttemptRetentionDays` | `180` | Purge age of attempts (faults go with them) and of unknown-code counters not seen since. 0 = never; otherwise 7–3650. |
| `Tutoring:CallsPerMinute` / `Tutoring:CallsPerDay` | `6` / `200` | The per-feature AI quota (`circuit-hints`). |

## Rules and edge cases

- Codes are identifiers, not sentences. The model only ever reads the catalogue's own words; the client's `message` and an unknown `concept` never reach it.
- A deactivated code is treated like an unknown one (reported, counted, never hinted about, never targeted by a mission).
- A request that is refused (no known code, or strict mode) is **not** recorded as an attempt, but its unknown codes **are** counted.
- A quota-exceeded or not-configured hints request is still recorded. A broken circuit is a fact about the learner's lab work.
- Inference needs the **same concept**. Apps that send a catalogue concept or the lesson title get it; apps that send nothing get the derived concept, which matches only when the most severe fault is the same.
- "Unresolved" means the latest occurrence of a code is unresolved. A fault fixed once and hit again is unresolved again.
- A lab card always names a fault. If the FastAPI service ever answers `lab` with nothing relevant to target, the local card is used instead.
- Circuit hints are always written in Arabic on the direct path: the endpoint's schema has no language field. The catalogue labels follow `language`.

## Tests

- `Tests/Tutoring.Tests/LabErrorRelevanceTests.cs`: every factor; the documented example scores; a fixed fault never reaches the threshold; a High fault stops winning after about two days; threshold and half-life clamps; closeness to the lesson/gap; aggregation per code, latest-decides-unresolved, target = most relevant (not most recent), retired codes left out, wire details.
- `Tests/Tutoring.Tests/CircuitCatalogueTests.cs`: migration 015 seeds the built-in catalogue word for word; version is content-only and changes on any edit; loose concept matching; the cache reads once, serves an edit at once after invalidation, expires, falls back (and retries soon) on a failed read or an empty table, and honours an all-retired catalogue; known/unknown partition (normalized, once each, caps, retired = unknown); client version sanitizing.
- `Tests/Tutoring.Tests/CircuitConceptTests.cs`: catalogue and current-lesson concepts accepted; prompt-injection text, free text and blanks replaced by the most severe fault's concept; tie-break; clipping.
- `Tests/Tutoring.Tests/HomeCardContractTests.cs`: every activity type has its own next action (one-to-one, lab → `start_lab`); shared rules and local fallback always pair correctly; the FastAPI check fixes a mismatched next action, gives a lab card its stored target, and refuses unknown activities and target-less lab cards.
- `Tests/Tutoring.Tests/PromptWireParityTests.cs`: for all five direct prompts, every request value the prompt uses is on the FastAPI wire (fails otherwise); the circuit prompt uses every new field and keeps recurring and unresolved apart; the detector demonstrably catches a server-only field (`Audience`, the one by-design exception).
- `Tests/Tutoring.Tests/PhaseBAndCTests.cs`, `HomeRecommendationRuleTests.cs`: updated for the relevant-only lab rule, `start_lab`, and the serialized repeat/unresolved hints.
- `Tests/Integration.Tests/CircuitLabTests.cs` (real SQL Server; needs `VOLT_TEST_SQL`): unknown codes reported, counted per client version and listed for the admin; strict mode 400 that still counts; outcome ownership (404), validation (400) and idempotency; inference within the window and on the same concept only; the next AI request carries seen-before and unresolved apart; the home mission targets the stored fault until it is fixed; admin catalogue CRUD, retire-instead-of-delete, ETag/304 and version change; admin attempts filters and analytics shape; schema and seed of 015; conversion of legacy CSV rows (order, dedupe, unknowns, inference) and re-run.
- `Tests/Integration.Tests/SchemaAndAiPhaseTests.cs`: `LabErrorsFromTheCircuitLogReachTheLearnerEvidence_WithinTheWindowOnly` and the retention purge, on the new fault rows.

## Known limits and next steps

- **Unknown-code rows are bounded by retention only.** An authenticated client can add up to 20 new (code, version) rows per request; they are purged after `Tutoring:CircuitAttemptRetentionDays` without a sighting. There is no global cap or rate limit beyond the circuit-hints quota.
- **Inference only sees failed attempts.** A circuit that works is never sent to the server, so a fixed fault is inferred only from a later *failed* attempt on the same concept, or reported through the outcome endpoint. Apps should call the outcome endpoint when the simulator reports success.
- **Other instances serve a catalogue edit up to `CircuitCatalogueCacheSeconds` late.** There is no cross-instance invalidation (no message bus).
- **The FastAPI service must tolerate the new optional fields** (`previously_seen_codes`, `unresolved_codes`, `errors[].severity`, `errors[].concept`, `lab_error_details`). Pydantic ignores extra fields by default; a model set to `extra="forbid"` would 422 (see the AI contract, section 11).
- The local fallback game choice still ignores lab errors.
- Fixed 2026-10-05: **the FastAPI path cannot say "you've hit this before"** — `previously_seen_codes` and the new `unresolved_codes` are sent to both paths, and a test fails if the direct prompt reads anything the FastAPI request lacks.
- Fixed 2026-10-05: **the lab mission card targets the knowledge gap and starts a challenge** — it targets the highest-scoring stored fault (`targetErrorCode`, `targetConcept` = its concept, `targetAttemptId`) and its next action is `start_lab` on every path.
- Fixed 2026-10-05: **one lab error makes every mission a lab mission for a week** — relevance scoring with a configurable threshold.
- Fixed 2026-10-05: **`concept` is client free text in the prompt** — validated against the catalogue and the current lesson, otherwise replaced.
- Fixed 2026-10-05: **adding a code needs a deploy; unknown codes are a log line; the simulator syncs blind** — admin-managed catalogue with cache, `unknownCodes` in the response, a counted table with client versions, a strict mode, and a versioned/ETag catalogue endpoint.
- Fixed 2026-10-05: **no admin view of attempts or unknown codes, no analytics, no feedback on hints, errors stored as a comma-separated string** — admin endpoints, resolution tracking (learner + inferred) with hint-effectiveness rates, and `CircuitAttemptErrors`.
- Related: [Game sessions](game-sessions.md), [AI assessment seam](ai-assessment-seam.md), [AI spend](ai-spend.md), [Tutoring history and retention](tutoring-history-and-retention.md), [Content import](content-import.md).
# Account types

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 1: the learner account type (Child or University Student), chosen once at first login, the admin override, and the migration of existing students. Follow-up (migration 013): the change history, what a change does to enrolments, the Platform admin's user list, and the closed age gap.

## Why

The app serves two separate products. Children get a gamified ladder with child-safety rules. University students get a syllabus per subject (see [University structure](university-structure.md)). Before migration 010, the learner type was stored on each enrolment (006), so one person could pick "child" on one screen and "university student" on the next.

The approved decision is that the type belongs to the account. The learner chooses it once. Every later login enters as the same type. A child cannot switch themselves into the university track, and a university student cannot switch into the kids track. Only Support can change it, through a Platform admin. Every change is kept in the account's history, and a change moves the learner off the old type's track without losing any progress.

## Who can do what

A learner of either kind has the role `Child` (`AppRoles.Child`). The account type says which kind.

| Action | Learner (role `Child`) | Parent | University admin | Platform admin (`Admin`) |
|---|---|---|---|---|
| Choose own account type, first time | yes | 400 (not a learner) | 400 | 400 |
| Send the same type again | 200, no change | — | — | — |
| Change own type after choosing | 409 | — | — | — |
| Switch back to an old track of the other type | 409 | — | — | — |
| Change any learner's type | 403 | 403 | 403 | yes, with a reason |
| Read any account's type history | 403 | 403 | 403 | yes |
| List and filter accounts | 403 | 403 | 403 | yes |

The admin endpoints span every account on the platform, not one university, so a University admin gets 403 for the whole endpoint (not a 404 per account).

## How it works

1. **The app learns that a choice is needed.** Every auth response (`AuthResponse`) and `GET /api/users/me` include `accountType` and `accountTypeRequired`. `accountTypeRequired` is `true` only when the role is `Child` and `AccountType` is NULL. When it is true, the app shows the "Child or University Student" screen before anything else.
2. **The learner chooses.** `PUT /api/users/me/account-type` with `{ "accountType": "UniversityStudent" }` calls `LearnerAccountService.ChooseAsync`, which checks in this order:
   - The value is normalised, case-insensitive, to `Child` or `UniversityStudent` (`LearnerTypeNames.Normalize`). Anything else is `Invalid`.
   - The user exists (`NotFound`) and has the role `Child` (`NotALearner`).
   - If the account already has the same type, the outcome is `AlreadyThis` (success). If it has the other type, the outcome is `AlreadyOther` (409).
   - The learner's age, when known, must fit the chosen type (`AgeNotAllowed`).
   - On success `AccountTypeWriter.TryWriteAsync` saves `AccountType`, `AccountTypeChosenAt` (now) and `AccountTypeSetByUserId` (the learner) with a conditional update (`WHERE AccountType IS NULL`), and writes the history row (`SelfChoice`) **in the same transaction**.
   - Then any current enrolment of the other learner type stops being current (see *What a type change does to enrolments*). This matters for learners from before 010: migration 006 put everyone with progress on the kids ladder, so one who now chooses University Student is asked for a track instead of being sent there.
3. **The start screen can also fix it.** `PUT /api/content/learner-type` (`TrackService.ChooseAsync`) calls the same `ILearnerAccount.ChooseAsync` before enrolling. A learner's first choice there also fixes the account type (and writes the same history row), and choosing the other type later is a 409. For parents and admins the outcome is `NotALearner`, which the start screen ignores, so they keep enrolling as before.
4. **The type decides what is offered.**
   - `GET /api/content/learner-type` lists both options while the type is NULL. Once a type is chosen, it lists only that type's option. The response also carries `accountType` and `trackSelectionRequired`.
   - The university catalogue (`/api/academics/*`, `AcademicCatalogService.GateAsync`) is open only to `UniversityStudent`. A `Child` account gets 403 with `"المسار الجامعي لحسابات الطلاب الجامعيين بس"`. An account with no type gets 409 with `"اختار نوع الحساب الأول (PUT /api/users/me/account-type)"`.
   - `GET /api/academics/me` has no gate and reports the type and `trackSelectionRequired` to everyone.
   - `PUT /api/content/learner-type/current/{trackId}` refuses (409) an enrolment whose learner type is not the account's: a learner cannot switch back into the other product.
5. **Support changes it through a Platform admin.** `PUT /api/admin/users/{userId}/account-type` with `{ accountType, reason }` (`UserService.AdminSetAccountTypeAsync`):
   - It validates the type and requires a reason (trimmed, 1–500 characters), finds the user (404 if missing), requires a learner account, and checks the age against the **new** type.
   - If the account already has that type, nothing changes and no history row is written. The enrolment step still runs, because it is idempotent and lets Support repair a learner whose enrolment step failed.
   - Otherwise `AccountTypeWriter.TryWriteAsync` overwrites `AccountType`, sets `AccountTypeChosenAt` to now and `AccountTypeSetByUserId` to the admin, and writes the history row (`AdminOverride`, previous type, new type, reason, admin) in **one transaction**. The update is conditional on the type still being what was read; if another request changed it meanwhile, nothing is written and the answer is 409.
   - It writes one Information log line: admin id, user id, previous type, new type, and the reason clipped to 200 characters.
   - **After** the commit, the learner's current enrolment of the old type stops being current. A failure there is logged as an error and never undoes the override.
6. **Support can see the history and find the learner.** `GET /api/admin/users/{userId}/account-type/history` returns every change, newest first (`AdminUserService.GetAccountTypeHistoryAsync`). `GET /api/admin/users` lists accounts with filters and paging (`AdminUserService.ListAsync`).

### What a type change does to enrolments

The account type lives in the Users module and enrolments in Content, so the Users side calls the Shared contract `ILearnerTypeTransition` (`Shared/Content/ILearnerTypeTransition.cs`), implemented by `ContentBL/Services/LearnerTypeTransitionService.cs`:

- `EndOtherTypesAsync(userId, accountType)` sets `IsCurrent = 0` on every current enrolment whose `LearnerType` is not the new type, in one `UPDATE`. That is the only change. No enrolment, chosen reference, placement, chapter completion or lesson progress is deleted.
- It runs after the type change has committed (`AccountTypeWriter.MoveEnrolmentsAsync`), never cancelled by the client, best effort and logged.
- **The read path heals itself.** Every endpoint that reports the current track applies the same rule, `LearnerTypeTransitionRules.CountsAsCurrent`: a current enrolment counts only if its learner type is the account's (an account with no type keeps whatever is current). So even if the enrolment step failed, the learner is asked to choose:
  - `GET /api/content/learner-type`: `current` is absent and `trackSelectionRequired` is `true`.
  - `GET /api/content/learner-type/enrollments`: every enrolment is listed, but none of the other type has `isCurrent: true`.
  - `GET /api/academics/me`: `trackSelectionRequired` is `true`, and the university enrolments are still listed with their progress.
  - `GET /api/content/chapters` without `trackId`: 400 "choose a track first", not the old track's map.
  - `ILearnerEnrollment.GetCurrentAsync` (placement, the tutor, the AI context): no current track.
- **Switching back loses nothing.** After a second override back to the original type, the learner chooses the old track again (it shows `isEnrolled: true`) and continues where they were: the enrolment row is reused, and completions and progress were never touched. The old track is not made current automatically; the learner confirms it on the chooser.

### How existing students were migrated

Migration 010 adds the three columns as nullable, and **every existing user gets NULL on purpose**. Nothing is inferred from past enrolments: a parent account that once tried the kids track is not a child. Because the value is NULL, `accountTypeRequired` is true at the first login after the update, and each existing learner chooses for themselves. The `LearnerType` column on each existing enrolment stays as a record of what that enrolment was.

Migration 013 then:

- gives every account that already has a type one history row, dated `AccountTypeChosenAt`. If the type was set by the learner (`AccountTypeSetByUserId` is their own id) the row is a `SelfChoice`. Otherwise it is an `AdminOverride` whose previous type was never stored, and its `reason` says so: `"اتغيّر قبل ما سجل التغييرات يتعمل (013)، فالنوع اللي قبله والسبب موجودين في لوج السيرفر بس."`;
- applies the enrolment transition once to accounts changed before 013: a current enrolment whose `LearnerType` differs from the account's type stops being current.

### Age rules per type

The age limit is set per account type, not as one global range (`UsersSettings`):

- **Child:** `ChildMinAge`–`ChildMaxAge`, 6–15 by default.
- **University student:** `UniversityMinAge`–`MaxAge`, 16–100 by default.
- **No type yet** (registration): the union of both ranges, 6–100 by default. The type's own range is checked when the type is chosen.
- `PUT /api/users/me` and the set-age call (`SetAgeAsync`) check a new age against the range of the account's current type.

Registration accepts the union, so the two ranges must leave no age out. Otherwise a learner of that age registers and then fits neither type. **The application refuses to start** when they do, or when a range is inverted (`UsersSettings.ConfigurationErrors`, checked by `UsersSettingsValidator` with `ValidateOnStart` in `UsersModule`). For example, `ChildMaxAge = 14` stops startup with "Age 15 fits no account type (Child 6–14, University Student 16–100), yet registration accepts it …".

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md).

| Method | Path | Who | Purpose |
|---|---|---|---|
| POST | `/api/auth/login`, `/register`, `/google`, `/guest` | anyone | Each returns an `AuthResponse` that includes `accountType` and `accountTypeRequired`. |
| GET | `/api/users/me` | any signed-in user | Profile, including `accountType` and `accountTypeRequired`. |
| PUT | `/api/users/me/account-type` | learner (role `Child`) | The first-login choice. 200, 400, 404 or 409. |
| PUT | `/api/admin/users/{userId}/account-type` | Platform admin | Support's change. `reason` is required (≤ 500). 200, 400, 403, 404 or 409 (changed by another request at the same moment). |
| GET | `/api/admin/users/{userId}/account-type/history` | Platform admin | The account's type changes, newest first. 200, 403 or 404. |
| GET | `/api/admin/users` | Platform admin | Accounts, filtered and paged, newest first. 200, 400 or 403. |
| GET | `/api/content/learner-type` | any signed-in user | Start-screen options, filtered by account type, with `trackSelectionRequired`. |
| PUT | `/api/content/learner-type` | any signed-in user | Enrol in a track. Also fixes the account type on a learner's first choice. |
| GET | `/api/content/learner-type/enrollments` | any signed-in user | Every enrolment; one of the other type is never `isCurrent`. |
| PUT | `/api/content/learner-type/current/{trackId}` | any signed-in user | Switch the current track. 409 for an enrolment of the other type. |
| GET | `/api/academics/me` | any signed-in user | The university home, with `trackSelectionRequired`. |

**History row** (`AccountTypeChangeResponse`): `id`, `previousType` (absent for a first choice), `newType`, `source` (`SelfChoice` | `AdminOverride`), `reason` (absent for a self choice), `changedByUserId`, `changedByName` (absent if that account no longer exists), `changedAt`.

**List query** (`AdminUserQuery`), every filter optional and combined:

- `accountType` is `Child`, `UniversityStudent` or `none`, in any letter case. `none` means no type: learners who have not chosen, plus every parent and admin.
- `role` is `Parent`, `Child`, `Admin` or `UniversityAdmin`, in any letter case.
- `search` matches part of the name or email, case-insensitive, up to 100 characters.
- `isActive` filters on the account state.
- `page` starts at 1. `pageSize` is 1–100 (default 20). Paging values out of range are clamped.

The answer is `{ items, page, pageSize, totalCount }`, newest first. Each item has `id`, `email`, `fullName`, `role`, `accountType`, `accountTypeChosenAt`, `age`, `isActive` and `createdAt`. An unknown `accountType` or `role` is a 400, not an empty page.

Refusal messages, quoted from the code:

- **409:** `"نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق. تواصل مع الدعم لو محتاج تغييره."`
- **409, switching to an old track of the other type:** `"المسار ده لنوع حساب تاني، فمينفعش يتفتح من حسابك. اختار مسار من شاشة البداية."`
- **409, two overrides at once:** `"نوع الحساب اتغيّر في نفس اللحظة من طلب تاني. حدّث البيانات وحاول تاني."`
- **400, not a learner:** `"نوع الحساب بيتحدد لحسابات المتعلمين بس"`
- **400, age:** `"سن حساب الطفل لازم يكون بين 6 و 15 سنة"` or `"سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر"`, with the numbers taken from settings.
- **400, admin override without a reason:** `"سبب التغيير مطلوب"`. **Reason too long:** `"سبب التغيير لازم ميزيدش عن 500 حرف"`.
- **400, list filters:** `"نوع الحساب غير صالح (Child | UniversityStudent | none)"`, `"الدور غير صالح (Parent | Child | Admin | UniversityAdmin)"`, `"كلمة البحث لازم متزيدش عن 100 حرف"`.

## Data

Created by [`db/migrations/010_account_type_and_university_admins.sql`](../../db/migrations/010_account_type_and_university_admins.sql), Part 1, and [`db/migrations/013_account_type_audit_and_transitions.sql`](../../db/migrations/013_account_type_audit_and_transitions.sql). Both can be re-run safely.

| Column (`Users.Users`) | Type | Meaning |
|---|---|---|
| `AccountType` | `NVARCHAR(20) NULL` | `Child` or `UniversityStudent`. NULL until chosen. `CK_Users_AccountType` enforces the two values. |
| `AccountTypeChosenAt` | `DATETIME2(3) NULL` | When it was last set, by the learner or by an admin. |
| `AccountTypeSetByUserId` | `UNIQUEIDENTIFIER NULL` | Who set it last. It equals the user's own id for a first choice and the admin's id for an override. |

`IX_Users_CreatedAt` (013) serves the admin list, newest first.

| Column (`Users.AccountTypeChanges`, 013) | Type | Meaning |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | `PK_AccountTypeChanges`. |
| `UserId` | `UNIQUEIDENTIFIER` | Whose type. `FK_AccountTypeChanges_Users` → `Users.Users`, `ON DELETE CASCADE`. |
| `PreviousType` | `NVARCHAR(20) NULL` | NULL for a first choice. |
| `NewType` | `NVARCHAR(20)` | `Child` or `UniversityStudent`. |
| `Source` | `NVARCHAR(20)` | `SelfChoice` or `AdminOverride`. |
| `Reason` | `NVARCHAR(500) NULL` | Required for `AdminOverride`, NULL for `SelfChoice`. |
| `ChangedByUserId` | `UNIQUEIDENTIFIER` | The learner or the admin. No foreign key, so the record outlives the admin's account. |
| `ChangedAt` | `DATETIME2(3)` | `DF_AccountTypeChanges_ChangedAt` = `SYSUTCDATETIME()`. |

Constraints: `CK_AccountTypeChanges_PreviousType`, `CK_AccountTypeChanges_NewType`, `CK_AccountTypeChanges_Source`, `CK_AccountTypeChanges_Reason` (an override has a non-blank reason), and `CK_AccountTypeChanges_SelfChoice` (a self choice has no previous type and was made by the learner). Index `IX_AccountTypeChanges_UserId_ChangedAt (UserId, ChangedAt DESC)`.

013 also contains the one-time enrolment transition (Part 3). It is the only statement that spans two schemas: it reads `Users.Users` and updates `LearningContent.LearnerEnrollments.IsCurrent`. It is DML only, and no foreign key crosses modules.

Parts 2 and 3 of migration 010 add the `UniversityAdmin` role and `Users.UniversityAdminAssignments` (see [University structure](university-structure.md)). EF mapping: `UsersDA/Context/UsersDbContext.Accounts.cs`, entity `UsersDA/Entities/AccountTypeChange.cs`.

## Configuration

| Setting key | Default | Meaning |
|---|---|---|
| `Users:ChildMinAge` | 6 | Lowest age for a Child account. |
| `Users:ChildMaxAge` | 15 | Highest age for a Child account. |
| `Users:UniversityMinAge` | 16 | Lowest age for a University Student account. |
| `Users:MaxAge` | 100 | Sanity ceiling for any age. This is not a policy. |

The settings are bound in `UsersBL/UsersModule.cs` and set in `ElectroWorld/appsettings.json`. They are validated at startup: a minimum below 1, an inverted range, or any age between the two ranges stops the application with an `OptionsValidationException` that names the settings.

## Rules and edge cases

- The type is read case-insensitively and stored in its canonical spelling.
- An unknown age (NULL) fits either type.
- Sending the type the account already has returns 200 and changes nothing (`AlreadyThis`). The same holds for the admin override: no new history row.
- Parents and admins never have an account type, and `accountTypeRequired` is always false for them. Their enrolments are never affected by the transition rule.
- The type on an enrolment and the type on the account are separate checks. `PUT /api/content/learner-type` requires the track's `LearnerType` to equal the requested type, **and** the requested type must match the account's type.
- The admin override also works on an account that never chose. It then acts as the first choice, but is recorded as an `AdminOverride` with its reason.
- The override changes the `Users` row, adds one history row, and turns off the current flag of the old type's enrolment. It deletes nothing: enrolments, completions and progress all stay.
- The history row and the change are one transaction. A change without a row, or a row without a change, cannot happen.
- Two simultaneous changes cannot both win. A first choice is conditional on `AccountType IS NULL`, and an override is conditional on the type it read. The loser writes nothing.

## Tests

- `Tests/Integration.Tests/Phase1AcceptanceTests.cs`, `TheAccountTypeIsChosenOnce_AndDecidesTheTrack`. It proves that:
  - a new learner gets `accountTypeRequired: true`;
  - the university catalogue answers 409 until a type is chosen and 200 after;
  - choosing the same type again is fine;
  - choosing the other type is 409, both through `/api/users/me/account-type` and through `/api/content/learner-type`;
  - a Child account gets 403 from the catalogue;
  - a 9-year-old cannot choose University Student (400);
  - a Platform admin can change the type with a reason.
- `Tests/Integration.Tests/AccountTypeTests.cs` proves that:
  - a 15-year-old can choose Child, a 15-year-old cannot choose University Student, and a 16-year-old cannot choose Child;
  - a host configured with an age gap does not start;
  - the self choice (through the start screen) and the override (with its trimmed reason) each write one history row, newest first. A blank or over-long reason and a same-type override write none;
  - an override turns off the old track's current flag in the database, sets `trackSelectionRequired` on both screens, refuses switching back (409) and the map without `trackId` (400), and leaves every progress, completion and enrolment row. Switching back and choosing the subject again finds the chapter still complete;
  - a stale current enrolment of the other type (the transition "never ran") reads as no track on every endpoint;
  - `GET /api/admin/users` filters by account type (including `none`), role, search and `isActive`, orders newest first, and pages without gaps or repeats. A bad filter value is 400;
  - a University admin, a parent and a learner get 403 from all three admin endpoints.
- `Tests/Tutoring.Tests` (unit, no database):
  - `PromptEngineeringTests.AFifteenYearOldChildIsTaughtAsFifteen_ThoughTheWireCarriesFourteen`: a 15-year-old Child account reaches the direct-path prompt as `Age: 15`, while `AiPayloadLimits.Age(15)` is 14 for the FastAPI wire.
  - `PromptEngineeringTests.TheChildProfileCoversTheWholeChildAccountRange`: the child profile names the 14–15 band, speaks to them as teenagers, and still forbids symbols and algebra.
  - `PseudonymAndPayloadTests.AgeIsClampedIntoTheRangeTheServiceAccepts` includes 15 → 14.
- `Tests/Users.Tests` (unit, no database):
  - `AgeRuleTests`: `AgeRange`, `AgeFits` and `AgeMessage` at 5, 6, 15, 16, 100, 101, a NULL age and no type, and that every age registration accepts fits a type.
  - `AgeSettingsValidationTests`: the gap check, inverted ranges, the validator, `ValidateOnStart` through `AddUsersModule`, and the shipped `appsettings.json`.
  - `AdminUserFilterTests`: the list query's parsing and clamping.
  - `LearnerTypeTransitionRuleTests`: `LearnerTypeTransitionRules.CountsAsCurrent`.
- The test helper `VoltApp.SignInAsync(role, accountType, …)` (`Tests/Integration.Tests/VoltApi.cs`) seeds `AccountType` directly in the database, so such an account has no history row.
- Integration tests are skipped unless `VOLT_TEST_SQL` points at a throwaway SQL Server.

## Known limits and next steps

- **Fixed 2026-10-05: age 15 now fits the Child type.** The product decision is Child 6–15 and University Student 16+ (`Users:ChildMaxAge` = 15). The application refuses to start with any configuration that leaves an age between the two ranges, or inverts one.
- **Fixed 2026-10-05: the audit trail is a table.** `Users.AccountTypeChanges` keeps every change with its previous type, source, reason, who and when. It is written in the same transaction as the change and read through `GET /api/admin/users/{userId}/account-type/history`.
- **Fixed 2026-10-05: "once" holds under concurrency.** `ChooseAsync` now writes with a conditional update (`WHERE AccountType IS NULL`). Of two simultaneous first choices, only one changes the row; the other reads back what was saved and reports it as `AlreadyThis` or `AlreadyOther`. The override is conditional the same way (409 for the loser).
- **Fixed 2026-10-05: the override moves the learner off the old track.** The old type's enrolment stops being current and the app is told `trackSelectionRequired: true`. Nothing is deleted, and the read path applies the same rule if the enrolment step failed.
- **Fixed 2026-10-05: Parents and admins get 403 from `/api/academics/*`,** with "المسار الجامعي لحسابات الطلاب الجامعيين بس". Only a learner who has not chosen yet gets the 409 that tells them to choose (`ILearnerAccount.IsLearnerAsync`).
- **Fixed 2026-10-05: there is an admin list of accounts** (`GET /api/admin/users`, filter by account type, role, text and state), and unit tests for `UsersSettings.AgeRange` / `AgeFits` / `AgeMessage` (`Tests/Users.Tests`).
- Overrides made before migration 013 have no previous type or reason in the history (only in that day's server log). The backfilled row says so.
- Switching back does not make the old track current again by itself. The learner picks it on the chooser, and it resumes with all its progress. This is deliberate: the app always confirms the track after a type change.
- **Fixed 2026-10-06: the child AI audience is 6–15, like the Child account.** The direct path's child profile (`AIIntegration/Prompts/AudiencePromptProfile.cs`, `Child`) now has an age band for 14–15: a relation may be said in words with whole numbers ("double the resistance, half the current"), a component may be named with what it does in a real device, and they are spoken to plainly as teenagers — still no symbols and no algebra. The direct path reads the real age from `AiAudienceHint.LearnerAge`, so a 15-year-old is taught as 15. The FastAPI path still receives at most 14 (`AiPayloadLimits.MaxAge`), because that is the cap its schema documents (AI integration contract, section 11); raising it there needs the service's schema to change first.
- The list's `search` is a contains-match on name and email without a full-text index. That is fine at the current number of accounts. Revisit it if the list becomes slow.
# AI Assessment Seam

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase A (assessment AI seam) of the 2026-09-28 AI-seam proposal, moved onto the per-audience AI routing on 2026-10-06 (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)).

## Why

Three assessment features use AI: hints after a submission (task `Hints`), the Hint button during an attempt (task `Hint`), and essay grading (task `EssayEvaluation`). Until 2026-10-05 they had one path, an HTTP call to the FastAPI service. In a FastAPI outage every hint and every essay grade stopped.

The 2026-10-05 version added a second path (Claude called directly) with failover between the two. The 2026-10-06 version replaces that with the same **routing** the tutor uses: the path depends on who the learner is.

- **Children:** the FastAPI service, then the free Gemini model when it fails.
- **University students:** the free Gemini model only. They never reach the FastAPI service, which is built for children.
- **A learner with their own key** mapped to `hints` or `essay_grading`: their key first, then the route above.

Failover is automatic, every path has its own circuit breaker per seam, and every model answer goes through the [verify-and-fix loop](ai-verify-and-fix.md).

## Who can do what

| Actor | What they touch |
|---|---|
| Learner | Uses the seam indirectly: submitting a quiz (hints and essay grading run on background workers) and pressing Hint. They never see which path answered. A university student may add their own key for `hints` and `essay_grading` (Pro mode). |
| Admin | Reads `GET /api/tutoring/admin/status` (`seams[]`) and `GET /api/tutoring/admin/ai-spend` to see which paths are serving and what they cost. |
| Operator | Configures the routes (`Ai:Routing`), the FastAPI endpoints, and the Gemini and Claude keys. A change needs a restart. |

## How it works

### 1. One interface, a routed implementation

AssessmentBL resolves `IAiHintGenerator`, `IAiHintButton` and `IAiEssayEvaluator`. All three wrap the internal `IExternalAiProvider` (`AIIntegration/IExternalAiProvider.cs`). `AIIntegration/DependencyInjection.cs` registers `AIIntegration/Routing/RoutedExternalAiProvider.cs` behind it (transient). For each call it builds the learner's route from these paths:

| Path | Implementation | Usable for a task when |
|---|---|---|
| `UserKey` | `Assessment/DirectExternalAiProvider` over the learner's own Claude, OpenAI or Gemini key | the learner mapped a key to `hints` (both hint tasks) or `essay_grading`, and Pro mode allows them |
| `FastApi` | `HttpExternalAiProvider`. `Hints` and `Hint` share `Ai:HintsEndpoint`; essays use `Ai:EssayEvaluationEndpoint`. | that endpoint is non-blank |
| `Gemini` | `Assessment/DirectExternalAiProvider` over `Llm/GeminiConnection` (platform key) | `Ai:Gemini:ApiKey` or `GEMINI_API_KEY` is set |
| `Direct` | `Assessment/DirectExternalAiProvider` over `Claude/ClaudeConnection` (platform key) | an operator lists it in the children's route, and `Ai:Direct:ApiKey` or `ANTHROPIC_API_KEY` is set |

`SupportsHints` and `SupportsEssayEvaluation` are true when **any** path of either audience's route supports the task. A deployment with no FastAPI essay endpoint but a Gemini key therefore still grades essays.

### 2. The route for one call

`RoutedExternalAiProvider.RouteAsync` asks `AiCallerResolver` who the call is for (the account type decides; see [AI routing and Pro mode](ai-routing-and-pro-mode.md), section 1), then:

1. puts the learner's own key for the task first, if there is one;
2. adds the audience's route from `AiRoutePlan` (`Ai:Routing:Child`, default `FastApi → Gemini`; `Ai:Routing:University`, default `Gemini`, and nothing else is allowed);
3. throws `AiTutorServiceException` when no path of the route is usable for the task.

Background work sets the caller itself: `AttemptFollowUpWorker` (hints and the first essay grading after a submit) and `EssayEvaluationService` (each attempt's essays) wrap their AI calls in `AiCaller.Begin(learnerId)`.

### 3. Down the route (`AiChainPolicy`)

`AIIntegration/Routing/AiChainPolicy.cs`, the same rules as the tutor:

1. Try the paths in order. A path whose breaker is open is skipped, unless it is the last usable one.
2. A thrown exception is that path's failure. Its breaker counts it, and the **same request** goes to the next path.
3. A result is never a failure. `Skipped` and a refusal are answers, so the route stops there.
4. **Except an answer the backend would only drop.** On every path but the last, `RoutedExternalAiProvider` checks the answer: a hint that leaks the answer (or is empty or over 400 characters), a hint for a question that was not asked, or an `Ok` grade that is missing or outside `0…maxPoints`. Such an answer moves on to the next path **without** counting against the breaker. On the last path the answer is returned, and the backend's checks deal with it.
5. Caller cancellation is rethrown. It is not counted and not retried.
6. **Every path but the last has its own deadline.** A learner's own key gets `Ai:Assessment:UserKeyHintTimeoutSeconds` (10 s) for both hint tasks and `Ai:Assessment:UserKeyEssayTimeoutSeconds` (20 s) for essays. The platform paths get `Ai:Assessment:PrimaryHintTimeoutSeconds` (5 s) and `Ai:Assessment:PrimaryEssayTimeoutSeconds` (10 s). The FastAPI client has no timeout of its own, so without this a hanging path would use the caller's whole budget. Running out of it is a counted failure, and the next path answers in what is left of the caller's budget.
7. With `Ai:EnableAutomaticFailover` off, only the first usable path is called.

### 4. One breaker per seam and path (`AiCircuitBreakerRegistry`, `AiSeams`)

| Seam | Covers | Breaker keys |
|---|---|---|
| `assessment-hints` | `Hints` and `Hint` (one FastAPI endpoint) | `assessment-hints:FastApi`, `assessment-hints:Gemini`, … and `assessment-hints:userkey:{keyId}` |
| `assessment-essays` | `EssayEvaluation` | `assessment-essays:FastApi`, `assessment-essays:Gemini`, … and `assessment-essays:userkey:{keyId}` |
| `tutoring` | the tutoring endpoints | `tutoring:{path}` |

All breakers share `Ai:CircuitBreakerFailureThreshold` and `Ai:CircuitBreakerOpenSeconds`. After that many consecutive failures, calls skip that path for the open window. After the window, exactly one call probes it (half-open). A hint outage does not divert tutoring or essays, Gemini being down says nothing about FastAPI, and one learner's broken key opens a breaker for that key only.

### 5. The model paths (`DirectExternalAiProvider`)

`DirectExternalAiProvider` returns the same wire contracts as FastAPI, so the backend's own checks (`HintSafety`, essay range and shape checks) run unchanged on its output. One instance runs per connection: Claude or Gemini with the platform key, or a learner's own key.

- **Connections** (`ILlmConnection`): `Claude/ClaudeConnection` (structured output against a JSON schema, adaptive thinking, SDK retries 0, a cache breakpoint on the stable preamble), `Llm/GeminiConnection` (REST, `responseSchema` in Gemini's dialect) and, for learners' keys only, `Llm/OpenAiConnection`. Each sets its own per-call deadline. See [AI routing and Pro mode](ai-routing-and-pro-mode.md), section 6.
- **Effort and size:** `Hints` and `Hint` ask for low effort. Essays use the connection's default (`Ai:Direct:Effort` for Claude; Gemini and OpenAI send no effort setting). The output ceiling asked for is `min(Ai:Assessment:MaxTokens, 1024 + 768 × items)`. Claude uses it as given; Gemini and OpenAI use the larger of it and their own ceiling (`Ai:Gemini:MaxTokens`, `Ai:UserKeys:MaxTokens`).
- **Verify-and-fix:** every reply is parsed and checked (`AiOutputVerifiers.HintBatch`, `SingleHint`, `EssayGrades`, with the Assessment module's own leak rule through `IHintLeakCheck`). A reply that fails gets `Ai:VerifyFix:MaxAttempts` (1) fix turns; one that still fails is a failed call. See [AI verify-and-fix](ai-verify-and-fix.md).
- **Prompts** (`AssessmentPromptBuilder`): pure functions with no I/O. Each prompt has the task rules (escalation by press for `Hint`, never repeat an `earlier_hint`, a target of about 300 characters), the audience voice, and a language rule. Only `en` gives English; anything else gives Arabic. Hints carry the learner's age when known. Essay grading carries no learner context.
- **Guardrails** (`AssessmentGuardrails`), most binding first: answer secrecy (hints only), untrusted input, privacy and safety, output format. Every piece of learner or content text is fenced in tags. Any copy of those tags inside the text is neutralised, so a learner cannot close the fence around their own answer.
- **Schemas** (`AssessmentJsonSchemas`): `HintBatch`, `SingleHint` and `EssayGrades`. Every object is closed (`additionalProperties: false`). No `minimum`/`maximum`/length/item-count keywords are used, because structured outputs reject them (`Claude/SchemaRules.Unsupported`). Ranges are stated in the prompt and enforced by the verify step and the backend. `GeminiSchema` converts the same schemas for Gemini.

### 6. Audience

Two different things use the learner's audience:

- **The route** uses the learner's **account type** (`AiCallerResolver`). A university student is routed as one whatever their enrolment says.
- **The prompt's voice** uses the request's `Audience`, which `AssessmentBL/Services/AiRequestBuilder.ResolveAudienceAsync` takes from the learner's current enrolment (`LearnerType` → `child` or `university_student`). With no enrolment, or on a read error, it is `null`, and the prompt treats `null` as a child. `HintService`, `QuizAttemptService` (batch hints) and `EssayEvaluationService` fill it. The property is `[JsonIgnore]` on `GenerateHintsRequest`, `HintRequest` and `EssayEvaluationRequest`, so the FastAPI wire is unchanged. When no caller is known, this request audience also decides the route.

### 7. Refusals and odd output

- A refusal (Claude `stop_reason: refusal`, a Gemini safety block, an OpenAI `refusal` or `content_filter`) becomes `Skipped` with the reason "Declined by the model's safety classifier.". It is not an exception, so the route stops there. The design does not shop for a second provider to answer what the first declined.
- When a **batch** of essays is refused, they are re-graded one at a time. Only the essay that caused the refusal ends `Skipped`.
- Results for ids that were not asked about, and duplicate results, are dropped.
- An unknown status, a missing result, an empty or leaking hint, or a grade off the scale is a verification problem: the model gets a fix turn. If it is still wrong, the call throws. For essays that means `Pending` and a retry, never a final `Skipped`; on the Hint button the press does not use up a level.
- Points pass through unclamped (the verify step and the backend reject out-of-range points). `confidence` is clamped to 0–1, because out of range it would make the whole result unusable.
- Transport errors, 5xx, 429, timeouts and truncation (`max_tokens`, `MAX_TOKENS`, `length`) throw `AiTutorServiceException` at once.

## API

No endpoints of its own. It serves these (payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md)):

| Method | Path | Who | Purpose |
|---|---|---|---|
| POST | `/api/quiz-attempts/{attemptId}/submit` | Learner (own attempt) | Commits the score. `Hints` and the first `EssayEvaluation` then run on the background worker. |
| POST | `/api/quiz-attempts/{attemptId}/questions/{questionId}/hint` | Learner (own attempt) | Hint button (`Hint` task). |
| GET | `/api/tutoring/admin/status` | Admin | `seams[]`: one row per (seam, audience, path), for example `seam: "assessment-hints:child"`, `provider: "FastApi"`, `failoverProvider: "Gemini"`, `circuitState`, `consecutiveFailures`. |
| GET | `/api/tutoring/admin/ai-spend` | Admin | Calls and tokens per provider and feature, including `Hints`, `Hint`, `EssayEvaluation`. See [AI spend](ai-spend.md). |
| GET, POST, PATCH, DELETE | `/api/users/me/ai-keys…` | University student | Pro mode: map their own key to `hints` or `essay_grading`. See [AI routing and Pro mode](ai-routing-and-pro-mode.md). |

## Data

No tables of its own. Hints and essay grades go to the existing Assessment tables. Each call's usage is added to `Tutoring.AiSpend` under `FastApi`, `Gemini`, `Direct` or `UserKey` (migrations `db/migrations/008_ai_spend_circuit_attempts_retention.sql` and `016_ai_routing_user_keys_spend_history.sql`).

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Ai:Routing:Child` | `["FastApi", "Gemini"]` | The children's route, for every seam. A configured list replaces the default (it may drop or reorder entries). |
| `Ai:Routing:University` | `["Gemini"]` | The university students' route. Anything but `Gemini` is dropped at startup. |
| `Ai:EnableAutomaticFailover` | `true` | Off: only the first usable path is called. |
| `Ai:CircuitBreakerFailureThreshold` | `3` (1–100) | Consecutive failures before a path's breaker opens. |
| `Ai:CircuitBreakerOpenSeconds` | `60` (5–3600) | How long it stays open before one probe. |
| `Ai:HintsEndpoint` / `Ai:EssayEvaluationEndpoint` | `""` | FastAPI URLs. Blank means that task is not configured on the FastAPI path. |
| `Ai:Assessment:MaxTokens` | `6000` (512–32000) | Output ceiling for one direct hint or grading call. |
| `Ai:Assessment:PrimaryHintTimeoutSeconds` | `5` (1–60) | Deadline of every platform hint path except the last. |
| `Ai:Assessment:PrimaryEssayTimeoutSeconds` | `10` (2–120) | Deadline of every platform essay path except the last. |
| `Ai:Assessment:UserKeyHintTimeoutSeconds` | `10` (1–60) | Deadline of a learner's own key on hints when a path follows it. Code default; not in `appsettings.json`. |
| `Ai:Assessment:UserKeyEssayTimeoutSeconds` | `20` (2–120) | The same for essays. Code default; not in `appsettings.json`. |
| `Ai:Gemini:ApiKey` / `Ai:Gemini:Model` | `""` / `gemini-3.8-flash` | The free path. The key comes from user-secrets, `Ai__Gemini__ApiKey` or `GEMINI_API_KEY`. |
| `Ai:Direct:ApiKey` | `""` | The platform's Claude key: user-secrets, `Ai__Direct__ApiKey`, else `ANTHROPIC_API_KEY`. On this seam it is used only if `Direct` is in the children's route. (The content import's route, `Ai:Import:Providers`, uses it after Gemini.) |
| `Ai:Direct:Model` | `claude-opus-5-5` | Blank also means this model. |
| `Ai:Direct:Effort` | `medium` | Used for Claude essay grading. Hints always ask for `low`. |
| `Ai:Direct:TimeoutSeconds` | `30` (5–180) | Per platform Claude call. |
| `Ai:Direct:BaseUrl` / `Ai:Direct:MaxRetries` | `""` / `0` | Gateway override. SDK retries (kept at 0 on purpose). |
| `Ai:VerifyFix:MaxAttempts` | `1` (0–3) | Fix turns per model call. |
| `Assessment:AiHintTimeoutSeconds` / `Assessment:EssayEvaluationTimeoutSeconds` | `15` / `30` | Caller deadlines. They bound the whole call, every path of the route included. |

`Ai:Provider`, `Ai:Assessment:Provider` and `Ai:Assessment:EnableAutomaticFailover` no longer exist; the routes replace them. Learners' keys are configured under `Ai:UserKeys` (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)).

## Rules and edge cases

- Route changes need a restart. The plan is resolved once, at startup.
- `Skipped` closes an essay for good. Every retry-worthy failure is therefore an exception, on every path.
- With failover off, the first usable path's failure reaches the caller, and the caller degrades as before: hints `Partial` or `Unavailable`, essays retried.
- A university student with no own key and no usable Gemini path has no route. The call throws: the Hint button answers `Partial`, batch hints are missing, and essays use attempts until the grading deadline's keyword fallback settles them.
- Image bytes go to the model path only when `Assessment:AiSendImageContent` is on. Each image is preceded by a caption saying what it belongs to. The Claude connection drops a media type its API does not accept and keeps the image's description.
- No prompt or answer text is ever logged. Logs carry only provider, feature, model, token counts, stop reason and sizes.

## Tests

- `Tests/Tutoring.Tests/AssessmentSeamFailoverTests.cs` (children's route, FastApi → Gemini): `AWorkingPrimaryMeansTheSecondaryIsNeverCalled`, `AThrowingPrimaryIsReplacedSilently_SoTheEssayIsGradedInsteadOfWaiting`, `ASkippedResultIsADecision_NotAFailure`, `TheCallerCancellingIsNotCountedAndNotRetried`, `AnUnconfiguredPrimaryGoesStraightToTheSecondary`, `NeitherPathConfiguredIsUnavailable_NotASilentEmptyAnswer`, `HintsAndEssaysHaveIndependentBreakers`, `AnOpenCircuitSkipsThePrimaryWhileThereIsASecondary`, `SupportFollowsEitherPath_PerTask`, `TheHintButtonFailsOverToo`, `AHungPrimaryRunsOutOfItsOwnDeadline_AndTheSecondaryStillAnswers`.
- `Tests/Tutoring.Tests/AiRoutingTests.cs`: `AKeyMappedToEssaysIsNotUsedForHints`, `AFastApiHintThatLeaksTheAnswerGoesToTheNextPath`, and the audience and own-key rules shared with tutoring.
- `Tests/Tutoring.Tests/AiChainDeadlineTests.cs`: `APathWithItsOwnDeadlineIsGivenItsFullTime` (a learner's key keeps its longer deadline), `APathWithoutOneIsCutAtTheSharedDeadline_AndTheNextPathAnswers`.
- `Tests/Tutoring.Tests/DirectAssessmentProviderTests.cs`: model and schema on the wire, no unsupported keyword; image blocks with a caption; invented ids dropped; confidence clamped; an unknown status that is never fixed fails the call; a grade off the scale is sent back for a fix; a leaking hint is rewritten; a batch refusal is retried one essay at a time; a refusal is `Skipped`, not thrown; 5xx and truncation throw; every reply is recorded as spend, refusals included; every schema passes `SchemaRules`.
- `Tests/Tutoring.Tests/AssessmentPromptTests.cs`: answer secrecy comes first; grading has no secrecy rule but keeps the injection rule; escalation by press; the fence cannot be closed by the learner; university vs child voice; stable preamble.
- `Tests/Assessment.Tests/AiProviderContractTests.cs`: the exact FastAPI wire (camelCase v2, no user id, auth header, failure modes), and `AudienceStaysOffTheWireTests`.

## Known limits and next steps

- **Fixed 2026-10-06: university students no longer reach the FastAPI service.** Their route is the free Gemini model only, enforced in code (`AiAudiencePolicy`); a settings file cannot add `FastApi` or `Direct` to it.
- **Fixed 2026-10-06: the fallback is free.** A FastAPI outage moves children onto Gemini, not onto the platform's paid Claude key. Claude is used only if an operator lists `Direct` in the children's route.
- **Fixed 2026-10-06: a FastAPI answer the backend would drop gets a second chance.** A leaking hint, or a grade off the scale, goes to the next path instead of costing the child the hint or the essay an attempt.
- **Fixed 2026-10-06: a near miss on a model path is fixed by the model.** Unparseable JSON, a missing result, a grade off the scale or a leaking hint gets one fix turn before it counts as a failure.
- **Fixed 2026-10-05: a hung primary fails over.** Every path but the last has its own deadline, so a hang is a counted failure with time left for the next path. Since 2026-10-06 the platform paths' deadlines are 5 s for hints and 10 s for essays (they were 7 s and 15 s).
- **Fixed 2026-10-06: a learner's own key gets its own deadline.** It was cut at the platform paths' 5 s / 10 s, which a large model writing a batch often missed. It now gets `Ai:Assessment:UserKeyHintTimeoutSeconds` (10 s) and `UserKeyEssayTimeoutSeconds` (20 s), which leave 5 s and 10 s of the caller's budget for the free path behind it (`AiCandidate.Timeout`; `AiChainDeadlineTests.APathWithItsOwnDeadlineIsGivenItsFullTime`).
- **Fixed 2026-10-05:** `AudienceStaysOffTheWireTests` pins that `audience` is never serialized on any of the three requests, under web, snake-case and default JSON settings.
- Breaker state is per process. Instances do not share it, and a platform path's breaker is shared by children and university students.
- After a batch refusal, essays are re-graded one by one, inside the same caller deadline. A large batch may run out of time and be handled as a timed-out call.
- The FastAPI path does not report refusals or tokens. See [AI spend](ai-spend.md).
- Related: [AI routing and Pro mode](ai-routing-and-pro-mode.md), [AI verify-and-fix](ai-verify-and-fix.md), [AI spend](ai-spend.md), [Circuit lab errors](circuit-lab-errors.md), [Game sessions](game-sessions.md), [Tutoring history and retention](tutoring-history-and-retention.md), [Content import](content-import.md).
# AI Routing and Pro Mode

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** The AI routing rules as they are stated in code (`AiAudiencePolicy`): children are served by the FastAPI service with a free Gemini fallback, university students get free platform models only, and a learner may bring their own API key ("Pro mode"). Migration 016, part 1.

## Why

Before this change one setting, `Ai:Provider` (`FastApi` or `Direct`), chose the AI path for every learner, and failover went to the other one. That had two problems:

- **University students reached the FastAPI service.** That service is built for children. Its prompts, limits and schema (for example `age` capped at 14) are a child's.
- **The fallback was the platform's paid Claude key.** A FastAPI outage moved every learner, of either kind, onto a path the platform pays for.

Now every AI call goes down a **route**: an ordered list of paths chosen by **who is asking**. Children get the FastAPI service first and the free Gemini model behind it. University students get the free Gemini model only. A learner who wants a stronger model can add their own Claude, OpenAI or Gemini key and map it to tasks; their key is then tried first, at their own expense.

TutoringBL, AssessmentBL and ContentBL still see one interface each (`IAiTutorClient`, `IExternalAiProvider`, `IImportAiServices`). Only `AIIntegration` knows there is more than one path.

## Who can do what

| Who | Platform route (defaults) | Own key (Pro mode) |
|---|---|---|
| Child account (`AccountType = Child`) | `FastApi` → `Gemini` | No, unless `Ai:UserKeys:AllowChildAccounts` is `true` (default `false`). |
| University student (`AccountType = UniversityStudent`) | `Gemini` only. Never the FastAPI service, never the platform's Claude key. | Yes. Up to 5 keys; each task uses at most one key. |
| A learner who has not chosen a type, a parent, an admin, or an unknown caller | The audience the request itself carries (from the current enrolment). Unknown means `child`. | No. `options` answers `allowed: false` and adding a key is a 403. |
| Platform admin (`Admin`) | — | Reads the routes and breakers in `GET /api/tutoring/admin/status`, and the spend per provider in [AI spend](ai-spend.md). |
| Operator | Sets `Ai:Routing`, `Ai:Gemini`, `Ai:UserKeys` and `Ai:Import`. A change needs a restart. | Can turn Pro mode off (`Ai:UserKeys:Enabled`) or open it to children. |

## How it works

### 1. Who is calling (`AiCaller`, `AiCallerResolver`)

The AI request contracts carry only a pseudonym, on purpose. So the learner's identity travels beside the request, never in it:

- `Shared/Common/Ai/AiCaller.cs` holds the current caller in an `AsyncLocal`. `AiCaller.Begin(userId)` sets it until the returned scope is disposed, then restores the previous one.
- `ElectroWorld/Middleware/AiCallerMiddleware.cs` sets it for every authenticated HTTP request, from the JWT `sub` claim. It runs right after `UseAuthentication()` in `ElectroWorld/Program.cs`. An anonymous request has no caller.
- Background work that calls the AI for a learner sets it itself:
  - `ElectroWorld/BackgroundJobs/AttemptFollowUpWorker.cs`, around the hints and the first essay grading after a submit;
  - `AssessmentBL/Services/EssayEvaluationService.cs`, around each attempt's essays.

`AIIntegration/Routing/AiCallerResolver.cs` (scoped, with a small per-request cache) turns the caller into an `AiCallerRoute`:

1. **Audience.** The learner's account type (`ILearnerAccount.GetAccountTypeAsync`) is authoritative: `UniversityStudent` becomes `university_student`, `Child` becomes `child`. A university student is routed as one whatever track or request they are in. When there is no caller, the account type is NULL, or the read fails (logged as a warning), the request's own audience decides. `AiAudiences.Normalize` reads anything unknown as `child`.
2. **Own key.** Looked up only when `Ai:UserKeys:Enabled` is on and the audience is `university_student`, or `Ai:UserKeys:AllowChildAccounts` is on. `IUserAiKeyStore.GetForTaskAsync(userId, task)` returns the active key mapped to that task, decrypted. A read failure is logged and treated as "no key".

### 2. The routes (`AiRoutePlan`, `AiAudiencePolicy`)

`AiRoutePlan.From` (`AIIntegration/Routing/AiRoutePlan.cs`) reads `Ai:Routing` **once, at startup**. A change takes a restart, so a dialogue never continues on a different route than it started on.

`AiAudiencePolicy.Allowed` is the product rule, in code:

| Audience | May use |
|---|---|
| `university_student` | `Gemini` only |
| `child` | `FastApi`, `Gemini`, `Direct` (the platform's Claude key, only if an operator lists it) |

Each configured entry is normalised without case. An unknown name, or a provider the audience may not use, is **dropped** and added to `Problems`. Repeated entries are ignored. A route left empty adds the problem `"… has no usable provider: AI features are unavailable for this audience."`

`AIIntegration/Routing/AiRoutingStartupValidator.cs` (a hosted service) logs, once at startup:

- every problem, as an error (`"AI routing: {Problem}"`);
- the routes, for example `AI routes — children: FastApi → Gemini; university students: Gemini. Automatic failover: on.`;
- a warning when the Gemini path has no key while the university route lists it ("university students have no platform AI, and children have no fallback when the FastAPI service is down");
- a warning when no tutoring path is configured, and when hints or essay grading are not configured.

It only logs. The app still starts, because lessons, quizzes and games need no AI.

### 3. One call's route (`RoutedAiTutorClient`, `RoutedExternalAiProvider`)

`IAiTutorClient` is `AIIntegration/Routing/RoutedAiTutorClient.cs` and `IExternalAiProvider` is `AIIntegration/Routing/RoutedExternalAiProvider.cs`. Both are registered as transient in `AIIntegration/DependencyInjection.cs`. For each call they:

1. resolve the caller (step 1);
2. put the learner's own key **first**, when they have one for this task and it can be used (`IAiPathCatalog.UserTutor` / `UserAssessment` return null for an OpenAI key with no model);
3. add the paths of the audience's route, in order;
4. mark each path usable or not for this task;
5. throw `AiTutorServiceException("No AI path is configured for {audience} …")` when no path is usable. Callers degrade exactly as for any failed call;
6. run the route with `AiChainPolicy` (section 4).

| Seam | Features | Own-key task | Breaker key | Per-path deadline |
|---|---|---|---|---|
| `tutoring` | `tutor`, `conversation`, `circuit-hints`, `project-help`, `home-recommendation`, `game-recommendation` | `tutor` | `tutoring:{path}` | none |
| `assessment-hints` | `Hints` (after a submit), `Hint` (the Hint button) | `hints` | `assessment-hints:{path}` | `Ai:Assessment:PrimaryHintTimeoutSeconds` (5 s) |
| `assessment-essays` | `EssayEvaluation` | `essay_grading` | `assessment-essays:{path}` | `Ai:Assessment:PrimaryEssayTimeoutSeconds` (10 s) |
| `import` | `ocr`, `question-generation` | none (admin work) | `import:{provider}` | none |

When a path is usable:

| Path | Usable when |
|---|---|
| `FastApi` | Tutoring: `Ai:TutorBaseUrl` resolves. Hints: `Ai:HintsEndpoint` is set. Essays: `Ai:EssayEvaluationEndpoint` is set. |
| `Gemini` | `Ai:Gemini:ApiKey` or `GEMINI_API_KEY` is set and `Ai:Gemini:BaseUrl` is valid. |
| `Direct` | `Ai:Direct:ApiKey` or `ANTHROPIC_API_KEY` is set. |
| `UserKey` | Claude and Gemini keys always; an OpenAI key only with a model. |

The routed client reports a task as configured (`IsConfigured`, `SupportsHints`, `SupportsEssayEvaluation`) when **any** path of **either** route can serve it.

Where the clients come from:

- `AIIntegration/Routing/AiPathCatalog.cs` maps a provider name to a client: `FastApi` to the typed HTTP clients `HttpAiTutorClient` / `HttpExternalAiProvider`, `Gemini` and `Direct` to the model clients built in `AiPaths`.
- `AIIntegration/Routing/AiPaths.cs` (singleton) builds the platform's `ClaudeConnection` and `GeminiConnection` once, and a `DirectAiTutorClient` and a `DirectExternalAiProvider` on each. For a learner's key, `ForUserKey` builds a new connection **per call**, because the key is looked up per call.
- `AIIntegration/Routing/AiHttp.cs` is the one `HttpClient` shared by Gemini, OpenAI and learners' Claude keys: a 5-minute pooled connection lifetime and no timeout of its own (every call sets its own deadline).

### 4. Down the route (`AiChainPolicy`)

`AIIntegration/Routing/AiChainPolicy.cs` runs one call down the usable paths:

1. **An open breaker skips the path**, unless it is the last usable one ("try anyway" beats "fail outright").
2. **A thrown exception is that path's failure.** Its breaker counts it, the failure is logged as a warning, and the next path gets the **same request**. On the last path the exception reaches the caller.
3. **A result is never a failure.** `fallback_required`, a refusal or `Skipped` is an answer, and it is returned. Asking another provider would mean shopping for one willing to answer what this one declined.
4. **Except a result that fails the caller's check.** On the assessment seam, an answer the backend would only reject (a hint that gives the answer away, a grade off the scale) moves on to the next path. This is **not** counted as a failure: the breaker records a success, because the path is up. On the last path the answer is returned as it is, and the backend's own checks deal with it. See [AI verify-and-fix](ai-verify-and-fix.md).
5. **The caller cancelling is nobody's failure.** Rethrown, not counted, not retried.
6. **Every path but the last can have its own deadline.** A path's own `AiCandidate.Timeout` wins; otherwise the call's shared per-path deadline applies. On the assessment seam a learner's own key gets `Ai:Assessment:UserKeyHintTimeoutSeconds` / `UserKeyEssayTimeoutSeconds` (10 s / 20 s), and the platform paths get `Ai:Assessment:PrimaryHintTimeoutSeconds` / `PrimaryEssayTimeoutSeconds` (5 s / 10 s). A path that hangs then ends as a counted failure with time left for the next one, instead of using up the caller's whole budget.
7. **Failover off** (`Ai:EnableAutomaticFailover: false`): only the first usable path is ever called.

A learner's key also reports each outcome to `IUserAiKeyStore.RecordOutcomeAsync` (section 6).

### 5. Circuit breakers

`AiCircuitBreakerRegistry` (`AIIntegration/Tutoring/AiCircuitBreakerRegistry.cs`) keeps one breaker per key, all with `Ai:CircuitBreakerFailureThreshold` and `Ai:CircuitBreakerOpenSeconds`:

- `{seam}:{path}` for a platform path: `tutoring:FastApi`, `assessment-hints:Gemini`, `assessment-essays:FastApi` …;
- `{seam}:userkey:{keyId}` for a learner's key, so one learner's broken key never opens a breaker for anyone else.

A hint outage does not divert tutoring or essays. A platform path's breaker is shared by both audiences: `assessment-hints:Gemini` is the same breaker for children and university students.

`GET /api/tutoring/admin/status` reads them through `AIIntegration/Tutoring/AiProviderDiagnostics.cs` (it reads the state; it never claims the half-open probe):

- `provider`, `failoverProvider`, `circuitState` and `consecutiveFailures` at the top level describe the **children's tutoring route**: its first path and the path after it;
- `seams[]` has one row per (seam, audience, path). `seam` is `{seam}:{audience}`, for example `assessment-hints:child` or `tutoring:university_student`. Learner-key breakers are not listed.

### 6. The model paths

All three model providers sit behind `ILlmConnection` (`AIIntegration/Llm/LlmContracts.cs`): send one structured call, enforce the deadline, map the outcome to an answer, a decline or an `AiTutorServiceException`, and record the spend. They never parse the reply; `LlmCompletion` does that for every provider (see [AI verify-and-fix](ai-verify-and-fix.md)). No prompt, reply or key is ever logged.

| Connection | Used for | Request | Decline | Spend provider |
|---|---|---|---|---|
| `AIIntegration/Llm/GeminiConnection.cs` | The platform's free path (`Ai:Gemini`), and learners' Gemini keys | `POST {BaseUrl}/v1beta/models/{model}:generateContent`, key in the `x-goog-api-key` header. The system prompt goes in `systemInstruction` as two parts (stable preamble, then context). `responseMimeType: application/json`, and `responseSchema` converted by `GeminiSchema`. `maxOutputTokens` is the larger of the call's ceiling and `Ai:Gemini:MaxTokens`, because Gemini's thinking counts against it. | `promptFeedback.blockReason`, or a finish reason of `SAFETY`, `PROHIBITED_CONTENT`, `BLOCKLIST`, `SPII`, `RECITATION` or `IMAGE_SAFETY`. Both count as refusals in the spend table. `MAX_TOKENS` is a failure. | `Gemini` (platform key), `UserKey` (learner's key) |
| `AIIntegration/Claude/ClaudeConnection.cs` | The platform's Claude key (`Ai:Direct`), and learners' Claude keys | Anthropic SDK, structured output, adaptive thinking, SDK retries 0. A learner's key uses the shared `HttpClient`, `Ai:UserKeys:TimeoutSeconds`, `Ai:UserKeys:MaxTokens` and `Ai:Direct:Effort`, and never a base-URL override. | `stop_reason: refusal`. `max_tokens` is a failure. | `Direct` (platform key), `UserKey` (learner's key) |
| `AIIntegration/Llm/OpenAiConnection.cs` | **Learners' keys only.** The platform has no OpenAI account. | `POST {Ai:UserKeys:OpenAiBaseUrl}/v1/chat/completions`, `Authorization: Bearer`, `response_format: json_schema` with `strict: false`, `max_completion_tokens`. | A `refusal`, or `finish_reason: content_filter`. `length` is a failure. | `UserKey` |

`GeminiSchema` (`AIIntegration/Llm/GeminiSchema.cs`) turns the shared JSON Schemas into Gemini's dialect: upper-case type names (`OBJECT`, `STRING`), `["string","null"]` becomes `nullable: true`, keywords Gemini rejects (`additionalProperties`, `$schema`, `title`) are dropped, and `propertyOrdering` keeps the declared order.

Every connection maps 429, 5xx and other failures to `AiTutorServiceException`. **A refused API key** is named as such, so a learner's screen can say "your key was refused":

- `ClaudeConnection` catches `AnthropicUnauthorizedException` / `AnthropicForbiddenException`: `"The {Provider} path refused the API key (401|403) for {feature}."`;
- `GeminiConnection` treats a 401, or a 400/403 whose body says `API_KEY_INVALID` or "API key not valid", as `"The Gemini path refused the API key ({status}) for {feature}."` (Gemini answers a wrong key with a 400);
- `OpenAiConnection` puts the status in the message: `"… rejected the {feature} request (401)."`.

`AiOutcomes.Describe` (in `RoutedAiTutorClient.cs`) reads "refused the API key", `(401)` or `(403)` as `rejected`.

### 7. Pro mode: a learner's own key

`ElectroWorld/Controllers/Users/UserAiKeysController.cs` serves the screen. `UsersBL/Services/UserAiKeyService.cs` stores the keys and is also the routing's `IUserAiKeyStore` (registered in `UsersBL/UsersModule.cs`).

- **Who may.** `UserAiKeyService.IsAllowedAsync`: a user with role `Child` whose account type is `UniversityStudent`, or `Child` when `Ai:UserKeys:AllowChildAccounts` is on. `options` and `POST` also require `Ai:UserKeys:Enabled`.
- **Every local check first.** `POST` runs `UserAiKeyService.CheckCanAddAsync` (who may, provider, key shape, model, tasks, the 5-key limit) and `PATCH` runs `CheckCanUpdateAsync` (the key exists and is the caller's, key shape, model, tasks) **before** anything else. A request refused there never reaches the provider, and a refused change saves nothing.
- **Then checked with the provider, before it is saved.** `AIIntegration/Routing/AiKeyVerifier.cs` makes one tiny structured call (feature `key-check`, a 64-token ceiling, no fix turn) with the key and the model. A key the provider rejects is not saved. Rotating a key (`PATCH` with `apiKey`) checks the new key the same way. The result, `AiKeyCheck`, carries `outcome`: `rejected`, `rate_limited`, `timeout`, `unusable_reply` or `failed` from `AiOutcomes`, or `invalid` (unknown provider, blank key, or an OpenAI key with no model).
- **Stored encrypted.** ASP.NET Core Data Protection, purpose `"Volt.UserAiKeys.v1"`, in `EncryptedKey`. Only `GetForTaskAsync` (the routing, at the moment of a call) and `RevealForTestAsync` (the rotate and test endpoints) ever decrypt it. No endpoint returns it: responses show `keyHint`, `"…"` plus the last four characters.
- **The key ring is persisted.** `ElectroWorld/Program.cs` calls `AddDataProtection().SetApplicationName("ElectroWorld").PersistKeysToFileSystem(…)` at `DataProtection:KeysPath` (default `App_Data/dp-keys`, relative to the content root). `.gitignore` excludes `**/App_Data/dp-keys/`. A host without it (a test, a tool) gets the in-memory `EphemeralDataProtectionProvider` from `UsersModule`.
- **A key that cannot be decrypted** (the key ring was lost) is logged as a warning and treated as no key: the platform route answers, and the learner must enter the key again.
- **One key per task.** `Users.UserAiTaskRoutes` has the primary key (UserId, Task). Mapping a task to a key takes it from whichever key had it. One key may serve several tasks.
- **Default models** when the learner names none: Claude `Ai:UserKeys:ClaudeModel`; OpenAI `Ai:UserKeys:OpenAiModel` (blank, so the learner must name one); Gemini `Ai:UserKeys:GeminiModel` (blank means the platform's Gemini model).
- **Outcomes.** After each call through the key, `RecordOutcomeAsync` sets `LastUsedAt` on success, or `LastErrorAt` and `LastError` on failure. `LastError` is one of `rejected`, `rate_limited`, `timeout`, `unusable_reply` or `failed` (`AiOutcomes.Describe` in `RoutedAiTutorClient.cs`), never the provider's own message. `POST …/{id}/test` records the check's own `outcome`, which can also be `invalid`. It never throws.
- **Spend.** Every call through a learner's key is recorded as `UserKey` and priced at $0 (`Tutoring:ZeroCostProviders`). See [AI spend](ai-spend.md).

### 8. The content import's route (`ImportAiServices`)

`AIIntegration/Routing/ImportAiServices.cs` reads scanned pages (`ocr`) and writes suggested questions (`question-generation`) for the [content import](content-import.md). It is admin-triggered, so no learner key and no audience policy apply. Its route is `Ai:Import:Providers` (default `Gemini`, `Direct`); `FastApi` has no such endpoints and is ignored if listed. Every reply goes through the verify-and-fix loop. A failure on every path returns null (OCR) or an empty list (questions), never an exception.

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). Every response uses the usual `ApiResponse` envelope.

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/users/me/ai-keys/options` | any signed-in user | `{ allowed, providers, tasks, defaultModels, maxKeys }`. `allowed` is false for anyone who may not use their own key. |
| GET | `/api/users/me/ai-keys` | any signed-in user | The caller's own keys, oldest first. Never the key itself. |
| POST | `/api/users/me/ai-keys` | allowed learner | `{ provider, apiKey, model?, tasks[] }`. Local checks, then the provider check, then saved. 200, 400, 403 or 409. |
| PATCH | `/api/users/me/ai-keys/{id}` | the key's owner | `{ apiKey?, model?, tasks?, isActive? }`. Rotate (checked first), change the model (`""` clears it), replace the task set, or pause. All or nothing: an invalid part saves nothing. 200, 400 or 404. |
| DELETE | `/api/users/me/ai-keys/{id}` | the key's owner | Delete. Its tasks go back to the platform route. 200 or 404. |
| POST | `/api/users/me/ai-keys/{id}/test` | the key's owner | One tiny call now. 200 with `{ ok, model, error, outcome }` (message `"المفتاح شغال"` or `"المفتاح مش شغال"`), or 404. The real outcome is recorded on the key. |
| GET | `/api/tutoring/admin/status` | Admin | Routes and breaker states (section 5). |

**A key** (`UserAiKeyResponse`): `id`, `provider` (`Claude` | `OpenAI` | `Gemini`), `keyHint`, `model`, `tasks` (`hints` | `essay_grading` | `tutor`), `isActive`, `createdAt`, `lastUsedAt`, `lastErrorAt`, `lastError`.

Refusal messages, quoted from the code:

- **403, Pro mode off:** `"مفاتيح الـ AI الخاصة مقفولة حالياً"`.
- **403, not allowed:** `"مفاتيح الـ AI الخاصة متاحة لحسابات الطلاب الجامعيين بس"`.
- **400, the provider check failed** (`AiKeyVerifier`):
  - `"المفتاح اترفض من المزوّد — اتأكد إنه صحيح وإن حسابك مفعّل"` (rejected);
  - `"المزوّد رفض الطلب بسبب الحدود — جرّب بعد شوية"` (rate limited);
  - `"المزوّد مردّش في الوقت المحدد — جرّب تاني"` (timeout);
  - `"مقدرناش نتواصل مع المزوّد بالمفتاح ده — اتأكد من المفتاح واسم الموديل"` (anything else);
  - `"نوع المزوّد أو المفتاح غير صحيح"` (unknown provider or blank key);
  - `"لازم تحدد اسم الموديل لمفتاح OpenAI"` (an OpenAI key with no model).
- **400, validation** (`UserAiKeyService`): `"المزوّد لازم يكون واحد من: Claude, OpenAI, Gemini"`, `"المفتاح لازم يكون من 20 لـ 400 حرف"`, `"المفتاح مينفعش يكون فيه مسافات"`, `"اسم الموديل فيه حروف غير مسموحة"` (allowed: `^[A-Za-z0-9._:/\-]{1,100}$`), `"اختار مهمة واحدة على الأقل من: hints, essay_grading, tutor"`.
- **409, too many keys:** `"أقصى عدد مفاتيح 5"` (`UserAiKeyService.MaxKeysPerUser`).
- **404:** `"المفتاح غير موجود"`. Someone else's key is a 404 too.

## Data

Created by [`db/migrations/016_ai_routing_user_keys_spend_history.sql`](../../db/migrations/016_ai_routing_user_keys_spend_history.sql), part 1. It can be re-run safely. Entities: `UsersDA/Entities/UserAiKey.cs` (`UserAiKey` and `UserAiTaskRoute`, mapped by attributes).

| Column (`Users.UserAiKeys`) | Type | Meaning |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | `PK_UserAiKeys`. |
| `UserId` | `UNIQUEIDENTIFIER` | `FK_UserAiKeys_Users` → `Users.Users`, `ON DELETE CASCADE`. Index `IX_UserAiKeys_UserId`. |
| `Provider` | `NVARCHAR(20)` | `CK_UserAiKeys_Provider`: `Claude`, `OpenAI` or `Gemini`. |
| `EncryptedKey` | `NVARCHAR(MAX)` | The Data Protection payload. Never the key in clear. |
| `KeyHint` | `NVARCHAR(12)` | `"…"` plus the last four characters. |
| `Model` | `NVARCHAR(100) NULL` | The learner's model, or NULL for the configured default. |
| `IsActive` | `BIT`, default 1 | False pauses the key. |
| `CreatedAt`, `UpdatedAt` | `DATETIME2(3)` | Default `SYSUTCDATETIME()`. |
| `LastUsedAt`, `LastErrorAt` | `DATETIME2(3) NULL` | Set by `RecordOutcomeAsync`. |
| `LastError` | `NVARCHAR(40) NULL` | `rejected` \| `rate_limited` \| `timeout` \| `unusable_reply` \| `failed`, or `invalid` from a test. |

| Column (`Users.UserAiTaskRoutes`) | Type | Meaning |
|---|---|---|
| `UserId`, `Task` | `UNIQUEIDENTIFIER`, `NVARCHAR(30)` | `PK_UserAiTaskRoutes` (one key per task). `CK_UserAiTaskRoutes_Task`: `hints`, `essay_grading`, `tutor`. |
| `KeyId` | `BIGINT` | `FK_UserAiTaskRoutes_UserAiKeys`, `ON DELETE CASCADE`. Index `IX_UserAiTaskRoutes_KeyId`. |

The task routes cascade from the key, and the key from the user. A second cascade path straight to `Users.Users` would be refused by SQL Server. Parts 2 and 3 of the same migration change the AI spend tables: see [AI spend](ai-spend.md).

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Ai:Routing:Child` | `["FastApi", "Gemini"]` | The children's route, in order. A configured list replaces the default; it may hold `FastApi`, `Gemini` and `Direct`. |
| `Ai:Routing:University` | `["Gemini"]` | The university students' route. Anything but `Gemini` is dropped. |
| `Ai:EnableAutomaticFailover` | `true` | Off: only the first usable path of each route is called. |
| `Ai:CircuitBreakerFailureThreshold` | `3` (1–100) | Consecutive failures before a path's breaker opens. |
| `Ai:CircuitBreakerOpenSeconds` | `60` (5–3600) | How long it stays open before one probe. |
| `Ai:Gemini:ApiKey` | `""` | The platform's Gemini key. User-secrets or `Ai__Gemini__ApiKey`, else `GEMINI_API_KEY`. With neither, the Gemini path is unconfigured and every route skips it. |
| `Ai:Gemini:Model` | `gemini-3.8-flash` | A free-tier model. Blank means this model. |
| `Ai:Gemini:BaseUrl` | `https://generativelanguage.googleapis.com` | https, or loopback over http. |
| `Ai:Gemini:TimeoutSeconds` | `30` (5–180) | Per call. |
| `Ai:Gemini:MaxTokens` | `8192` (512–65536) | Output ceiling; thinking counts against it. |
| `Ai:UserKeys:Enabled` | `true` | Off: keys may stay stored, but no call uses them and no key can be added. |
| `Ai:UserKeys:AllowChildAccounts` | `false` | Whether Child accounts may use their own keys. |
| `Ai:UserKeys:ClaudeModel` | `claude-opus-5-5` | Model for a Claude key with none named. |
| `Ai:UserKeys:OpenAiModel` | `""` | Model for an OpenAI key with none named. Blank: the learner must name one. |
| `Ai:UserKeys:GeminiModel` | `""` | Model for a Gemini key with none named. Blank: `Ai:Gemini:Model`. |
| `Ai:UserKeys:OpenAiBaseUrl` | `https://api.openai.com` | |
| `Ai:UserKeys:TimeoutSeconds` | `45` (5–180) | Per call through a learner's key. |
| `Ai:UserKeys:MaxTokens` | `6000` (512–32000) | Output ceiling for a learner's key. |
| `Ai:Import:Providers` | `["Gemini", "Direct"]` | The import's route, in order. A configured list replaces the default. |
| `Ai:Assessment:PrimaryHintTimeoutSeconds` | `5` (1–60) | Deadline of every platform hint path but the last. |
| `Ai:Assessment:PrimaryEssayTimeoutSeconds` | `10` (2–120) | Deadline of every platform essay path but the last. |
| `Ai:Assessment:UserKeyHintTimeoutSeconds` | `10` (1–60) | Deadline of a learner's own key on hints, when a path follows it. Leaves 5 s of the 15 s hint budget for the free path. |
| `Ai:Assessment:UserKeyEssayTimeoutSeconds` | `20` (2–120) | The same for essays: 20 s of the 30 s budget. |
| `DataProtection:KeysPath` | `App_Data/dp-keys` | Where the key ring that encrypts learners' keys is kept. On a server farm it must be shared storage. |

The platform's Claude key and the FastAPI endpoints are described in [AI assessment seam](ai-assessment-seam.md) and the [AI service contract](../AI_INTEGRATION_CONTRACT.md). The defaults are in `AIIntegration/AiSettings.cs`. `ElectroWorld/appsettings.json` repeats them, except the two `UserKey*TimeoutSeconds`, which only have their code defaults. No settings file holds a key.

**A configured list replaces the default.** `AiRoutingSettings.Child` / `University` and `ImportAiSettings.Providers` stay null until a settings file sets them. The defaults apply only then, through `ChildRoute`, `UniversityRoute` and `ProvidersInOrder`. So `Ai:Routing:Child: ["Gemini"]` routes children to Gemini only, and a list can drop or reorder entries (the audience policy still filters it). `Tests/Architecture.Tests/ConfigurationTests.NoSettingsListIsPreFilled` fails the build if any settings class pre-fills a list again: the .NET binder **appends** to a list that already holds items.

## Rules and edge cases

- A university student never reaches the FastAPI service, even when the request says `child`: the account type wins. With the Gemini path down or unconfigured, they get no platform answer rather than the FastAPI one.
- A child falls back to Gemini when the FastAPI service fails or times out, or while its breaker is open. They never see which path answered.
- A Support change of account type takes effect on the next request: the resolver caches only within one request or job scope.
- After an admin changes a university student to `Child`, their stored keys stay but are not used (unless `AllowChildAccounts` is on). The key endpoints still list, test and delete them.
- A paused key (`isActive: false`) is never returned for a task. Deleting a key returns its tasks to the platform route.
- **Failover off and an own key:** the own key is the first path, so it is the only one tried for that task.
- **An own key on the assessment seam** is never the last path while Gemini is configured. It gets its own deadline, 10 s for hints and 20 s for essays, and the free path answers in what is left of the budget. When it is the last usable path, only `Ai:UserKeys:TimeoutSeconds` and the caller's budget limit it.
- A university student with no own key and no usable Gemini path has no route. The call throws, and the caller degrades as for any failure: the tutor shows its fallback, the Hint button reports `Partial`, and essays use attempts until the grading deadline's keyword fallback settles them.
- The `key-check` call costs the learner one tiny call on their own account. It is recorded as `UserKey` at $0.
- No log line contains a key. Adding a key logs the learner id, the provider and the tasks; a key that cannot be decrypted logs its id.

## Tests

- `Tests/Tutoring.Tests/AiRoutingTests.cs`: `AUniversityRouteCannotListTheFastApiServiceOrAPaidPlatformModel`, `TheDefaultsAreFastApiThenGeminiForChildren_AndGeminiForUniversityStudents`, `AnEmptyRouteIsReportedAsAProblem`, `AUniversityStudentIsNeverRoutedToTheFastApiService_EvenWhenTheRequestSaysChild`, `AUniversityStudentWhoseFreeModelIsDownGetsNoAnswer_NotTheFastApiService`, `AChildFallsBackToTheFreeModelWhenTheFastApiServiceIsDown`, `WithoutAKnownCallerTheRequestsOwnAudienceDecides`, `AUniversityStudentsOwnKeyIsTriedFirst_ForTheTaskTheyMappedItTo`, `AFailingOwnKeyFallsBackToTheFreeRoute_AndTheKeyLearnsItFailed`, `AChildsOwnKeyIsNotUsed_UnlessThePlatformAllowsIt`, `AKeyMappedToEssaysIsNotUsedForHints`, `WithFailoverOffOnlyTheFirstPathIsEverCalled`, `AFastApiHintThatLeaksTheAnswerGoesToTheNextPath`.
- `Tests/Tutoring.Tests/FailoverClientTests.cs`: the tutoring seam down the children's route (FastApi → Gemini): no failover on `fallback_required` or on the learner walking away, an open breaker skips the first path unless it is the last, health checks.
- `Tests/Tutoring.Tests/AssessmentSeamFailoverTests.cs`: the same for hints and essays, including independent breakers and `AHungPrimaryRunsOutOfItsOwnDeadline_AndTheSecondaryStillAnswers`.
- `Tests/Tutoring.Tests/LlmConnectionTests.cs`: `GeminiGetsTheKeyInAHeader_TheSystemPromptSeparately_AndASchemaInItsOwnDialect`, `AGeminiSafetyBlockIsADecline_NeverAFailure`, `ATruncatedGeminiReplyIsAFailure_SoTheRouteMovesOn`, `WithoutAKeyGeminiIsUnconfigured`, `OpenAiGetsABearerKey_AndAJsonSchemaResponseFormat` (recorded as `UserKey`), `AnOpenAiRefusalIsADecline`, `AnOpenAiKeyWithoutAModelIsUnusable`.
- `Tests/Tutoring.Tests/AiRoutingTestKit.cs`: builds the routed clients over scripted paths, so the rules are tested with no network.
- `Tests/Tutoring.Tests/AiChainDeadlineTests.cs`: `APathWithItsOwnDeadlineIsGivenItsFullTime` (a learner's key keeps its longer deadline), `APathWithoutOneIsCutAtTheSharedDeadline_AndTheNextPathAnswers`, `ARefusedKeyIsReportedAsRejected` (the Claude, Gemini and OpenAI messages), `OtherFailuresKeepTheirOwnNames`.
- `Tests/Tutoring.Tests/CircuitBreakerTests.cs`: the breaker itself.
- `Tests/Integration.Tests/AiKeysAndSpendTests.cs` (they replace `IAiKeyVerifier` with a counting fake; need `VOLT_TEST_SQL`):
  - `AUniversityStudentAddsAKey_ItIsEncrypted_NeverReturned_AndRoutedForItsTaskOnly`: a child gets `allowed: false` and 403; a rejected key is not saved (400); the saved key shows `"…fXYZ"`, the column never holds it, and the routing finds it for its task only; re-mapping and pausing; someone else's key is a 404; delete.
  - `ARequestRefusedHereNeverReachesTheProvider_AndARefusedChangeSavesNothing`: a sixth key (409) and an unknown task (400) never reach the verifier; a `PATCH` with a bad task list is refused whole, its new key is not tested, and the stored key is unchanged.
- `Tests/Architecture.Tests/ConfigurationTests.cs`: `TheShippedAiRoutesKeepTheAudienceRules`, `TheAudienceRulesAreCodeNotConfiguration`, `NoSettingsListIsPreFilled`, `AConfiguredRouteReplacesTheDefault`, `ChildrenCannotBringTheirOwnAiKeyByDefault`, `TheDataProtectionKeyRingIsPersisted`, `NoSettingsFileHoldsASecret`.

## Known limits and next steps

- **Fixed 2026-10-06: a settings list replaces its default.** The list settings used to be pre-filled, and the binder appended to them, so `Ai:Routing:Child: ["Gemini"]` still routed `FastApi → Gemini` and no list could drop or reorder its defaults. They are now null until configured (`ChildRoute`, `UniversityRoute`, `ProvidersInOrder`, `EffectiveZeroCostProviders` supply the defaults). Pinned by `ConfigurationTests.NoSettingsListIsPreFilled` and `AConfiguredRouteReplacesTheDefault`.
- **Fixed 2026-10-06: a refused key is reported as `rejected`.** Claude's 401/403 and Gemini's `API_KEY_INVALID` now produce "refused the API key", which `AiOutcomes` reads as `rejected`. So the add screen says "المفتاح اترفض…" and `lastError` says `rejected` (`AiChainDeadlineTests.ARefusedKeyIsReportedAsRejected`).
- **Fixed 2026-10-06: `POST …/{id}/test` records the real outcome** (`AiKeyCheck.outcome`), not `rejected` for every failure.
- **Fixed 2026-10-06: every local check runs before the provider call, and a refused change saves nothing.** `CheckCanAddAsync` and `CheckCanUpdateAsync` run first; a `PATCH` with an invalid task list no longer saves its other changes (`AiKeysAndSpendTests.ARequestRefusedHereNeverReachesTheProvider_AndARefusedChangeSavesNothing`).
- **Fixed 2026-10-06: a learner's own key gets its own deadline** on the assessment seam (`Ai:Assessment:UserKeyHintTimeoutSeconds` 10, `UserKeyEssayTimeoutSeconds` 20) instead of the platform paths' 5 s / 10 s.
- **Fixed 2026-10-06: the status endpoint's Swagger remarks and example** on `TutoringAdminController.Status` now show the `{seam}:{audience}` rows and the Gemini fallback.
- An unreadable key (lost key ring) makes `test` and a rotation answer 404 `"المفتاح غير موجود"` although the row still exists. The learner has to delete it and add it again.
- Breaker state is per process, and a platform path's breaker is shared by both audiences.
- `Gemini` at $0 assumes a free-tier key. If the platform's Gemini key is billed, the spend report under-reports it.
- `AiKeyVerifier`, `AiCallerMiddleware` and `ImportAiServices`' route have no automated test of their own. The integration tests replace the verifier with a fake.
- Problems in `Ai:Import:Providers` (an unknown name, `FastApi`) are ignored silently. The startup validator checks only the two learner routes.
- Related: [AI verify-and-fix](ai-verify-and-fix.md), [AI assessment seam](ai-assessment-seam.md), [AI spend](ai-spend.md), [Account types](account-types.md), [AI service contract](../AI_INTEGRATION_CONTRACT.md).
# AI Spend

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase C (AI spend) of the 2026-09-28 AI-seam proposal. Extended on 2026-10-06 with the routing's providers (`Gemini`, `UserKey`) and the monthly history (migration 016, parts 2 and 3).

## Why

Until this change, token counts were logged once at Debug level and then discarded. "What did the tutor cost last week" meant grepping the logs. With several AI paths and automatic failover, the bill can also move without anyone noticing: an outage quietly shifts traffic from one path to another.

`Tutoring.AiSpend` keeps running totals for each (UTC day, provider, feature, model), and an admin report reads them. By design it has **no learner column**. A per-learner cost table would be a profile of how much help each child needed.

Since 2026-10-06 there are four providers: the FastAPI service, the platform's Claude key, the platform's free Gemini model, and learners' own keys (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)). Daily rows older than six months are rolled up into `Tutoring.AiSpendMonthly`, so the table stops growing while the history stays.

## Who can do what

| Actor | Can |
|---|---|
| Admin (`Admin` role) | Read the reports: `GET /api/tutoring/admin/ai-spend` (per day) and `GET /api/tutoring/admin/ai-spend/monthly` (per month). |
| Everyone else | Nothing. The endpoints answer 401/403. |

## How it works

1. **Record (hot path, in memory).** Every AI client reports each call to `IAiSpendRecorder` (`Shared/Common/Ai/IAiSpendRecorder.cs`) as an `AiSpendSample`: provider, feature, model, refused flag, input/output/cache-read/cache-write tokens. The contract is that the recorder never throws and never blocks.
   - The real implementation is `TutoringBL/Services/AiSpendRecorder.cs`, a singleton registered in `TutoringModule`. It adds the sample to a dictionary keyed by `(UTC day, provider, feature, model)` under a short lock.
   - **A provider outside `AiSpendProviders.All` (`FastApi`, `Direct`, `Gemini`, `UserKey`, compared without case) is dropped at the door**, with one warning per provider name per process: `"AI spend from provider '{Provider}' was dropped: it is not one of FastApi, Direct, Gemini, UserKey. Fix the caller that records it."` The table's CHECK constraint would refuse it anyway.
   - When the Tutoring module is absent, Shared registers `NullAiSpendRecorder`, which does nothing.
2. **Flush (background).** `ElectroWorld/BackgroundJobs/AiSpendFlushWorker.cs` runs every `Tutoring:AiSpendFlushSeconds`, and once more on graceful shutdown. It calls `Drain()` and hands the batch to `TutoringBL/Services/AiSpendStore.AddAsync`.
3. **Write (MERGE).** `AiSpendStore.AddAsync` merges the whole batch in one transaction. For each key it runs `MERGE Tutoring.AiSpend WITH (HOLDLOCK)`: a matching row gets the increments added; otherwise a new row is inserted. Two instances flushing the same key both land. Neither overwrites the other, and neither fails on the unique index.
4. **Failed write.** The worker calls `Restore(batch)`. The batch merges back into memory and is retried at the next tick.
5. **Report.** `AiSpendStore.GetReportAsync` reads the daily rows in the range. It returns them newest day first, plus per-feature and per-provider sums and a total. Each row gets `estimatedCostUsd` (see *Cost estimate*).
6. **Roll-up (retention).** On every sweep of `ElectroWorld/BackgroundJobs/TutoringRetentionWorker.cs` (every `Tutoring:RetentionSweepIntervalMinutes`), after the transcript purge, `AiSpendStore.RollUpOldDailyRowsAsync` moves old daily rows into `Tutoring.AiSpendMonthly`:
   - The cutoff is the first day of the current UTC month minus `Tutoring:AiSpendDailyRetentionMonths` months, so only whole months move.
   - In **one transaction**, it takes `sp_getapplock` on `Tutoring.AiSpendRollup` (exclusive, owned by the transaction, 30 s timeout), MERGEs the daily rows before the cutoff, grouped by (month, provider, feature, model), into `Tutoring.AiSpendMonthly` (adding to an existing month), and deletes those daily rows. A crash half-way leaves both or neither. The lock stops two instances from counting the same rows twice.
   - It returns the number of daily rows rolled up; the worker logs `"AI spend: rolled {Rows} daily row(s) up into monthly totals."` when it is more than 0. A failure is logged with the sweep's error and retried at the next sweep.
   - `AiSpendDailyRetentionMonths` = 0 turns the roll-up off.
7. **Monthly report.** `AiSpendStore.GetMonthlyReportAsync` combines the rolled-up months from `Tutoring.AiSpendMonthly` with the recent months summed from the daily rows on the fly, so the report is the same either way.

### What is recorded, by whom

| Source | Provider / Model | Tokens | When |
|---|---|---|---|
| `Claude/ClaudeConnection`, platform key | `Direct` / the model id (e.g. `claude-opus-5-5`) | yes, from the response's `usage` | As soon as a response exists, including refusals, `max_tokens` truncation and unparseable replies, which are all billed. |
| `Llm/GeminiConnection`, platform key | `Gemini` / the model id (e.g. `gemini-3.8-flash`) | yes, from `usageMetadata`: input = prompt − cached, output = candidates + thoughts, cache read = cached | After a 2xx body is read, before it is checked for a block or truncation. A blocked prompt (`promptFeedback.blockReason`) and a reply stopped for safety (`finishReason` `SAFETY`, `PROHIBITED_CONTENT`, `BLOCKLIST`, `SPII`, `RECITATION`, `IMAGE_SAFETY`) both count as refusals. |
| A learner's own key: `ClaudeConnection`, `GeminiConnection` or `Llm/OpenAiConnection` | `UserKey` / the model id | yes (OpenAI: input = prompt − cached, cache read = cached) | As above for each connection. |
| `Tutoring/HttpAiTutorClient` | `FastApi` / `FastApi` | no (0) | After a 2xx response only. |
| `HttpExternalAiProvider` (assessment) | `FastApi` / `FastApi` | no (0) | After a 2xx response only. |

Every fix turn of the [verify-and-fix loop](ai-verify-and-fix.md) is a separate call and is recorded as one.

Feature names as stored:

- Tutoring: `tutor`, `conversation`, `circuit-hints`, `project-help`, `home-recommendation` (FastAPI only; the model paths run no model for it) and `game-recommendation`.
- Assessment: `Hints`, `Hint` and `EssayEvaluation` (the `AiTasks` constants).
- Content import: `ocr` and `question-generation` (`Gemini` or `Direct`).
- Pro mode: `key-check`, the one tiny call that checks a learner's key (`UserKey`).

### Cost estimate

`AiSpendStore.EstimateCost`, for each row:

1. A provider listed in `Tutoring:ZeroCostProviders` (default `UserKey`, through `TutoringSettings.EffectiveZeroCostProviders`) costs **$0**, whatever the model: the learner pays their own provider.
2. Otherwise, a model with an entry in `Tutoring:AiPrices` costs `(input × InputPerMillion + output × OutputPerMillion + cacheRead × CacheReadPerMillion + cacheWrite × CacheWritePerMillion) / 1,000,000`, rounded to 4 decimals, half away from zero. `FastApi` and the Gemini models are priced at exactly $0, so they sum correctly.
3. Any other model gets `estimatedCostUsd: null`, never a guess.

A summary's cost is the sum of its priced rows, and it is `null` only when none of its rows is priced. Every summary also has **`unpricedCalls`**: the calls of its unpriced rows. When it is not 0, `estimatedCostUsd` covers only part of the group.

## API

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/tutoring/admin/ai-spend?from=yyyy-MM-dd&to=yyyy-MM-dd` | Admin | Spend per day, provider, feature and model, with `byFeature`, `byProvider`, `total`, and `currency: "USD"`. |
| GET | `/api/tutoring/admin/ai-spend/monthly?from=yyyy-MM-dd&to=yyyy-MM-dd` | Admin | Spend per month, provider, feature and model, with `byMonth` (key `yyyy-MM`), `byProvider`, `total`, `currency: "USD"` and `dailyRowsKeptFrom`. |

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). The Swagger example on `TutoringAdminController.AiSpend` shows the daily shape.

**Daily report:**

- `from`/`to` are UTC days, inclusive. With neither set, the report covers the last 7 days ending today. With only `to` set, it covers the 7 days ending on `to`.
- `from` after `to` is a 400 with `"تاريخ البداية لازم يكون قبل تاريخ النهاية"`. A range longer than 92 days (`AiSpendStore.MaxReportDays`) is a 400 with `"أقصى مدة للتقرير 92 يوم"`.
- It reads only `Tutoring.AiSpend`. Days that were rolled up into months are no longer in it.

**Monthly report:**

- `from`/`to` are any day in the first and last month; the response's `from` and `to` are the first days of those months. With neither set, it covers the last 12 months ending this month.
- `from` after `to` is a 400 with `"شهر البداية لازم يكون قبل شهر النهاية"`. More than 60 months (`AiSpendStore.MaxReportMonths`) is a 400 with `"أقصى مدة للتقرير الشهري 60 شهر"`.
- Each row has `month`, `provider`, `feature`, `model`, the counts and `estimatedCostUsd`.
- `dailyRowsKeptFrom` is the first day still held as daily rows (`null` when the roll-up is off). For older months, this report is the only place the spend still exists.

## Data

`Tutoring.AiSpend`, created by `db/migrations/008_ai_spend_circuit_attempts_retention.sql` (Part 1). Entity `TutoringDA/Entities/AiSpend`.

| Column | Type | Notes |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | PK |
| `SpendDate` | `DATE` | UTC day |
| `Provider` | `NVARCHAR(20)` | `CK_AiSpend_Provider`: `FastApi`, `Direct`, `Gemini` or `UserKey` (widened by migration 016, part 2; it was `FastApi` or `Direct`) |
| `Feature` | `NVARCHAR(40)` | see the feature names above |
| `Model` | `NVARCHAR(80)` | the model id, or `FastApi` |
| `Calls`, `Refusals`, `InputTokens`, `OutputTokens`, `CacheReadTokens`, `CacheWriteTokens` | `BIGINT`, default 0 | `CK_AiSpend_NonNegative` |
| `UpdatedAt` | `DATETIME2(3)` | last MERGE |

Unique key `UQ_AiSpend_Day_Provider_Feature_Model`. The table grows with the number of distinct features and models per day, not with traffic, and only up to the retention window.

`Tutoring.AiSpendMonthly`, created by [`db/migrations/016_ai_routing_user_keys_spend_history.sql`](../../db/migrations/016_ai_routing_user_keys_spend_history.sql) (part 3). Entity `TutoringDA/Entities/AiSpendMonthly.cs`, configured in `TutoringDA/Configurations/TutoringConfigurations.cs`.

| Column | Type | Notes |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | `PK_AiSpendMonthly` |
| `SpendMonth` | `DATE` | The first day of the month. `CK_AiSpendMonthly_FirstOfMonth`. |
| `Provider` | `NVARCHAR(20)` | `CK_AiSpendMonthly_Provider`: the same four values |
| `Feature`, `Model` | `NVARCHAR(40)`, `NVARCHAR(80)` | as in `AiSpend` |
| `Calls`, `Refusals`, `InputTokens`, `OutputTokens`, `CacheReadTokens`, `CacheWriteTokens` | `BIGINT`, default 0 | `CK_AiSpendMonthly_NonNegative` |
| `UpdatedAt` | `DATETIME2(3)` | last roll-up |

Unique key `UQ_AiSpendMonthly_Month_Provider_Feature_Model`. Migration 016 can be re-run safely.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Tutoring:AiSpendFlushSeconds` | `60` (10–3600) | Flush interval. This is also the most spend a crash can lose. |
| `Tutoring:AiPrices:<model>:InputPerMillion` / `OutputPerMillion` / `CacheReadPerMillion` / `CacheWritePerMillion` | see below | USD per million tokens, per model id (case-insensitive). |
| `Tutoring:ZeroCostProviders` | `["UserKey"]` | Providers reported at $0 whatever the model. A configured list replaces the default. |
| `Tutoring:AiSpendDailyRetentionMonths` | `6` (0, or 4–120) | Whole months of daily rows kept before the roll-up. `0` keeps daily rows forever; any other value is clamped to 4–120. |
| `Tutoring:RetentionSweepIntervalMinutes` | `360` (15–1440) | How often the retention worker runs, the roll-up included. |

The price defaults are in code (`TutoringBL/TutoringSettings.cs`). `ElectroWorld/appsettings.json` has no `AiPrices` entry:

| Model | Input | Output | Cache read | Cache write |
|---|---|---|---|---|
| `FastApi` | 0 | 0 | 0 | 0 |
| `gemini-3.8-flash` | 0 | 0 | 0 | 0 |
| `gemini-3.5-flash` | 0 | 0 | 0 | 0 |
| `gemini-3.5-flash-lite` | 0 | 0 | 0 | 0 |
| `claude-opus-5-5` | 4 | 20 | 0.20 | 5 |
| `claude-opus-5` | 5 | 25 | 0.50 | 6.25 |
| `claude-sonnet-5-5` | 2 | 10 | 0.20 | 2.50 |
| `claude-haiku-4-5` | 1 | 5 | 0.10 | 1.25 |

**These prices must be verified against Anthropic's current price list before anyone relies on the dollar figures.** The code comment says so, and this document has not checked them. Override or add entries in configuration.

## Rules and edge cases

- Tokens are exact (they come from the provider's usage report). Dollars are an estimate.
- `FastApi` rows count calls only, at $0. They are still useful: `byProvider` shows the traffic split, and a failover moving children's traffic onto `Gemini` shows up there first.
- `UserKey` rows show what learners' own keys were used for, with real tokens, at $0 to the platform. They carry no learner id either.
- Failed calls are not recorded: transport errors, timeouts with no response, non-2xx answers. The report counts billed responses, not attempts.
- Recorder input is sanitised: an unknown provider is dropped (step 1), a blank feature or model becomes `unknown`, values are clipped to 40/80 characters, and negative token counts become 0.
- The last flush interval may be missing from a report.
- The monthly report and the daily report agree for any month still held as daily rows: the monthly one sums the same rows.

## Tests

- `Tests/Tutoring.Tests/PhaseBAndCTests.cs`:
  - `SpendIsAggregatedPerDayProviderFeatureAndModel`, `DrainStartsAFreshTotal_AndRestorePutsAFailedBatchBack`, `ADifferentDayIsADifferentRow`;
  - `TheRecorderNeverThrows_EvenOnGarbage`: a provider the table would refuse is dropped, and a known provider with garbage around it is clipped and clamped;
  - `CostIsComputedFromTheConfiguredPricePerMillionTokens`;
  - `AnUnpricedModelHasNoCost_RatherThanAGuessedOne`: `FastApi` costs exactly $0, and an unknown model is `null`.
- `Tests/Tutoring.Tests/DirectAssessmentProviderTests.cs`: `EveryReplyIsRecordedAsSpend_RefusalsIncluded`; `AGradeOffTheScaleIsSentBackForAFix_AndTheFixedGradeIsUsed` records both calls.
- `Tests/Tutoring.Tests/LlmConnectionTests.cs`: `OpenAiGetsABearerKey_AndAJsonSchemaResponseFormat` records a learner's key as `UserKey`.
- `Tests/Integration.Tests/SchemaAndAiPhaseTests.cs`: `SpendFlushesAddUpInPlace_OneRowPerKey`.
- `Tests/Integration.Tests/AiKeysAndSpendTests.cs`: `OldDailySpendRollsUpIntoMonths_AndTheMonthlyReportStillShowsIt`: two daily rows nine months old become one monthly row (7 calls, 150 input tokens) and are deleted, a second roll-up adds nothing, and the monthly report shows the row at $0 (a Gemini model).
- The integration tests need a real SQL Server (`VOLT_TEST_SQL`).

## Known limits and next steps

- **Fixed 2026-10-05: no double count after a partial flush.** `AiSpendStore.AddAsync` merges the whole batch in one transaction. A flush that fails part-way rolls back, and the batch the worker restores is counted once. The one remaining window is a commit whose acknowledgement is lost on the network.
- **Fixed 2026-10-06: an unknown provider no longer blocks every flush.** It used to become `unknown`, which `CK_AiSpend_Provider` refused, so every flush failed, `Restore` put the batch back, and the row (with the rest of its batch) stayed in memory forever. Now it is dropped at the door with a one-time warning, and the constraint accepts the routing's two new providers.
- **Fixed 2026-10-06: `Tutoring.AiSpend` no longer grows forever.** Daily rows older than `Tutoring:AiSpendDailyRetentionMonths` are rolled up into `Tutoring.AiSpendMonthly`, and the monthly report keeps the history.
- **Fixed 2026-10-06, mostly: mixed groups under-reported cost.** The free paths (`FastApi`, the Gemini models) are now priced at $0, learners' keys are $0 by provider, and every summary says how many calls are unpriced (`unpricedCalls`). A model with no price entry still adds tokens but no dollars.
- **Fixed 2026-10-06: Gemini safety stops count as refusals.** Only a blocked prompt used to; a reply stopped for safety while generating (`finishReason: SAFETY` …) was a call but not a refusal. No test pins the spend flag yet: `LlmConnectionTests.AGeminiSafetyBlockIsADecline_NeverAFailure` checks the decline only.
- **Fixed 2026-10-06: `Tutoring:ZeroCostProviders` can be changed.** The list was pre-filled, and the configuration binder appended a configured list to it, so `UserKey` could never be removed. It is now null until configured, and `EffectiveZeroCostProviders` supplies the default (`ConfigurationTests.NoSettingsListIsPreFilled`).
- Spend is held in memory per instance. A crash loses up to one flush interval.
- The FastAPI service reports no tokens and no refusals, so its share of the bill is not visible here.
- `Gemini` at $0 assumes the platform's Gemini key is on the free tier. Changing `Ai:Gemini:Model` to a model without a price entry makes its rows unpriced.
- The daily endpoint cannot show days that were rolled up; use the monthly one.
- Related: [AI routing and Pro mode](ai-routing-and-pro-mode.md), [AI verify-and-fix](ai-verify-and-fix.md), [AI assessment seam](ai-assessment-seam.md), [Tutoring history and retention](tutoring-history-and-retention.md), [Circuit lab errors](circuit-lab-errors.md), [Game sessions](game-sessions.md), [Content import](content-import.md).
# AI Verify-and-Fix

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Every model answer is checked before it is used, and an answer that fails is sent back to the model once with the list of problems. It came with the AI routing (see [AI routing and Pro mode](ai-routing-and-pro-mode.md)).

## Why

Before this change, a model's reply had two fates. It parsed and was used, or it did not parse and the call failed. Everything else was caught only by the backend **after** the call, when the answer could only be dropped:

- a hint that gave the answer away was dropped, and the child got no hint;
- a grade of 5 on a 2-point essay was "unusable": the essay used an attempt and waited for a retry;
- a reply that forgot one question's hint left that question without one.

Most of these are near misses. One id forgotten, one grade off the scale, one hint that quotes the option. Telling the model exactly what was wrong fixes them in one cheap call, where a blind retry often repeats the same mistake. The loop is the same for every provider, so Claude, Gemini and a learner's own key all get it.

## Who can do what

| Actor | What they touch |
|---|---|
| Learner | Nothing directly. They get the corrected answer, or the next path's answer, and never see the fix turn. |
| Admin | Sees each fix turn as an extra call in [AI spend](ai-spend.md). |
| Operator | Sets the number of fix turns, `Ai:VerifyFix:MaxAttempts`. A change needs a restart. |

## How it works

### 1. The loop (`AIIntegration/Llm/LlmCompletion.cs`)

`LlmCompletion.CompleteAsync<T>(connection, call, verify, maxFixAttempts, …)` wraps every direct model call:

1. **Call** the provider through its `ILlmConnection`. A **refusal is returned as it is.** It is a decision, and asking again until a model agrees would be shopping for an answer it declined on safety grounds.
2. **Parse** the reply. A ```` ```json ```` fence around it is removed first (`StripFences`), because providers without strict structured output sometimes add one. Property names must match exactly. An empty reply, invalid JSON or a JSON `null` is itself a problem the model can fix, not an exception.
3. **Verify** the parsed value with the seam's own check (section 3). An empty list of problems means the answer is usable.
4. **Fix.** If parsing or verification failed, the model gets the **same request again**, with its previous reply and the problems appended as one extra text part of the user turn. This repeats up to `Ai:VerifyFix:MaxAttempts` times (default 1).
5. **Still wrong:** `AiTutorServiceException("The {Provider} path returned an unusable reply for {feature} ({n} verification problem(s)).")`. The routing treats that like an outage of this path: its breaker counts it and the next path of the route is tried. An answer that never passes verification never reaches a learner.

The fix turn is a single user turn, not a multi-turn conversation, so it means the same on every provider. It reads:

```text
Your previous reply to this request could not be used, for these reasons:
- <problem 1>
- <problem 2>

Your previous reply was:
<previous_reply>
<the previous reply, at most 12,000 characters>
</previous_reply>

Reply again with a complete, corrected JSON object that fixes every problem above and still follows every earlier instruction. Do not mention this correction in the reply.
```

At most 20 problems are listed. The rest of the request (system prompt, schema, images) is sent again unchanged.

### 2. Who uses it

| Caller | Feature (spend name) | Check |
|---|---|---|
| `AIIntegration/Assessment/DirectExternalAiProvider.cs` | `Hints` | `AiOutputVerifiers.HintBatch` |
| | `Hint` | `AiOutputVerifiers.SingleHint` |
| | `EssayEvaluation` | `AiOutputVerifiers.EssayGrades` |
| `AIIntegration/Tutoring/DirectAiTutorClient.cs` | `tutor`, `project-help` | `AiOutputVerifiers.Answer` |
| | `conversation` | `AiOutputVerifiers.Conversation` |
| | `circuit-hints` | `AiOutputVerifiers.CircuitHints` |
| | `game-recommendation` | `AiOutputVerifiers.Game` |
| | `home-recommendation` | none: no model call, the local `HomeRecommendationRules` answer |
| `AIIntegration/Routing/ImportAiServices.cs` | `ocr` | the page text is at most 60,000 characters |
| | `question-generation` | `GeneratedQuestionRules.Problems` |
| `AIIntegration/Routing/AiKeyVerifier.cs` | `key-check` | none, and 0 fix turns |

Each of these runs on whichever connection the route chose: the platform's Claude or Gemini, or a learner's own Claude, OpenAI or Gemini key.

### 3. The checks (`AIIntegration/Verification/AiOutputVerifiers.cs`)

Each check returns the problems in words a model can act on (`"Item_id '3' was given 5 points; the scale is 0 to 2."`). A problem never quotes the learner's text. A status the model wrote is echoed only after `Short()` strips it to at most 30 letters, digits, `_` and `-`.

**Hints, batch (`HintBatch`)**, per question that was asked:

- a result for an id nobody asked about, or a second result for the same id, is ignored here (the mapping drops it);
- `Skipped` is fine. A status other than `Ok` or `Skipped` is a problem (a blank status means `Ok`);
- the hint is empty; or longer than 400 characters (`AiOutputVerifiers.MaxHintLength`, the default of the backend's own `Assessment:MaxHintLength`); or gives the correct answer away (section 4);
- a question with no result at all.

**Hint button (`SingleHint`)**: the same rules for one hint.

**Essay grades (`EssayGrades`)**, per item that was asked:

- invented and duplicate results are ignored here, as for hints;
- `Skipped` is fine; any other status but `Ok` is a problem;
- `points` missing, or outside `0…maxPoints`;
- `feedback` blank;
- an item with no result at all.

`confidence` is not checked: the mapping clamps it to 0–1.

**Tutoring:**

- `Answer`: the answer is not empty.
- `Conversation`: `feedback` is not empty; `answer_evaluation` is one of `AiAnswerEvaluations.All`; `next_action` is one of `AiNextActions.All`; and a `next_action` other than `finish` comes with a `next_question`.
- `CircuitHints`: at least one non-blank hint.
- `Game`: `game_type` is one of `AiGameTypes.All`.

**Generated questions (`GeneratedQuestionRules`, in `ImportAiServices.cs`)**: at least one question, and no more than were asked for; text 1–1000 characters and not a repeat; `TrueFalse` has exactly 2 options and `MultipleChoice` 3–6; no empty or identical options; `correct_index` inside the options; and **`source_quote` copied from the chapter text** (at least 8 characters once spaces are removed). A question the model made up from general knowledge is sent back.

### 4. The hint leak check (`IHintLeakCheck`)

`Shared/Assessment/AI/IHintLeakCheck.cs` lets the AI integration ask the Assessment module "does this hint give the answer away?" while the model can still fix it. `AssessmentBL/Services/HintLeakCheck.cs` implements it by calling `HintSafety.RevealsAnswer`, the same rule the backend applies afterwards. It is registered as a singleton in `AssessmentBL/DependencyInjection.cs` and passed to `AiPaths` and `RoutedExternalAiProvider` as optional. Without the Assessment module there is no leak check, and the other checks still run.

The check gets the correct option's text, whether the question is binary (TrueFalse, or exactly two options), and the other option's text for a binary question.

### 5. Checks on the route (`RoutedExternalAiProvider`)

The FastAPI service's answers are not model calls the backend can send back. But when another path follows it on the route, `AIIntegration/Routing/RoutedExternalAiProvider.cs` checks the answer and, if the backend would only drop it, gives the **next path** the same request:

- **`Hints`:** an `Ok` hint for a question that was not asked; or, when the leak check is registered, an `Ok` hint that fails `SingleHint` (empty, over 400 characters, or leaking).
- **`Hint`:** when the leak check is registered, an `Ok` hint that fails `SingleHint`.
- **`EssayEvaluation`:** an `Ok` result whose item was not asked, or whose `points` is missing or outside `0…maxPoints`.

This applies to every path but the last, including a learner's own key and the model paths (which have already run their own loop). Moving on is **not** a failure: the path's breaker records a success, because the path is up and only this answer was unusable. On the last path the answer is returned as it is, and the backend's own checks deal with it. See [AI routing and Pro mode](ai-routing-and-pro-mode.md), section 4.

### 6. After the loop

The backend's own checks still run on every answer, whichever path produced it: the hint length and leak checks (`HintSafety`), and the essay range and shape checks (`EssayEvaluationService`). The loop exists so that most bad answers are **fixed** by the model instead of dropped by the backend. It does not replace those checks.

## API

No endpoints of its own. It runs behind every AI feature: the tutor, quiz hints and the Hint button, essay grading, the content import's OCR and suggested questions, and the Pro-mode key check.

## Data

No tables of its own. Every fix turn is a separate billed call, so it is recorded in `Tutoring.AiSpend` like the first one. See [AI spend](ai-spend.md).

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Ai:VerifyFix:MaxAttempts` | `1` (0–3) | Fix turns after a reply fails verification, before the call counts as failed and the route moves on. `0` keeps the checks but sends no fix turn: a failing reply is a failed call at once. |

Set in `AIIntegration/AiSettings.cs` (`VerifyFixSettings`) and in `ElectroWorld/appsettings.json`.

## Rules and edge cases

- A refusal is never sent back for a fix and never failed over. The seam turns it into its own answer: `fallback_required` for the tutor, `Skipped` for hints and essays. A declined `game-recommendation` is the exception: it throws, so the route moves on.
- Invented and duplicate ids are not problems. They are dropped by the mapping, which is cheaper than a fix turn.
- An essay whose unknown status is never fixed fails the call. It is never turned into a final `Skipped`, which would close the essay with no grade.
- Each fix turn has the connection's own deadline, but all turns together stay inside the caller's budget and, on the assessment seam, inside the path's own deadline when another path follows (platform paths 5 s for hints and 10 s for essays; a learner's own key 10 s and 20 s).
- A batch essay refusal is re-graded one essay at a time (`DirectExternalAiProvider`). Each of those single calls has its own loop.
- Nothing from a reply is logged. The log lines carry the provider, the feature, the number of problems and the turn: `"The {Provider} reply for {Feature} failed verification ({Problems} problem(s)); asking for a fix (turn {Turn})."`

## Tests

- `Tests/Tutoring.Tests/DirectAssessmentProviderTests.cs`:
  - `AGradeOffTheScaleIsSentBackForAFix_AndTheFixedGradeIsUsed`: the fix turn carries `previous_reply` and `"the scale is 0 to 2"`, the fixed grade is used, and both calls are recorded as spend;
  - `AHintThatGivesTheAnswerAwayIsRewrittenBeforeAnyoneSeesIt`: the leaking hint never comes back, and the fix turn says it "gives the correct answer away";
  - `AnUnknownStatusThatIsNeverFixedFailsTheCall_NeverTurnedIntoAFinalSkipped`: one fix turn (2 calls), then an exception.
- `Tests/Tutoring.Tests/LlmConnectionTests.cs`: `AFencedReplyIsUnwrapped`, `UnparseableJsonIsAProblemTheModelCanFix_NotAnException`, `AGeneratedQuestionMustQuoteTheChapterItCameFrom`, `GeneratedQuestionShapeIsChecked`.
- `Tests/Tutoring.Tests/AiRoutingTests.cs`: `AFastApiHintThatLeaksTheAnswerGoesToTheNextPath`.

## Known limits and next steps

- **Fixed 2026-10-06: one hint length limit.** The loop accepted hints up to 600 characters while the backend drops anything over 400, so a 401–600-character hint passed the loop and was then dropped. `AiOutputVerifiers.MaxHintLength` is now 400, and an over-long hint gets a fix turn.
- `AiOutputVerifiers.MaxHintLength` is a constant equal to the **default** of `Assessment:MaxHintLength`. An operator who changes that setting (50–2000) makes the two differ again.
- The loop checks `HintSafety.RevealsAnswer` only. `HintSafety.IsTooSimilar` (a near-copy of an earlier hint) is still caught only by the backend, after the call.
- The tutoring checks (`Answer`, `Conversation`, `CircuitHints`, `Game`) and `DirectAiTutorClient`'s use of the loop have no unit test of their own.
- On the tutoring seam the route does not check FastAPI's answers; only the assessment seam does (section 5).
- A fix turn re-sends the whole request, images included, so it costs about as much as the first call.
- Related: [AI routing and Pro mode](ai-routing-and-pro-mode.md), [AI assessment seam](ai-assessment-seam.md), [AI spend](ai-spend.md), [Content import](content-import.md).
# Architecture Fitness Tests

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** "Make Architecture Fitness Tests" and "database schemas from scratch, no ALTER" (2026-10-06 requests)

## Why

The backend is a modular monolith. That only holds while nobody takes the shortcut, for
example a controller reading a DbContext, Assessment joining a Content table, or a setting
that quietly routes university students to the children's AI service. Each shortcut compiles
and passes every feature test. It is only noticed months later, when changing one module
breaks another.

Fitness tests turn these design rules into tests that run on every build. They need no
database and no network: `Tests/Architecture.Tests` reads the compiled assemblies, the
project files, `db/` and the settings files. One extra check needs SQL Server and lives with
the integration tests: the from-scratch database scripts must build exactly what the
migrations build.

They already caught real problems the first time they ran:

- **The password-reset code was printed to the console** whenever the email failed, in
  every environment (`UsersBL/Services/AuthService.cs`). Found by "nothing writes to the
  console". It now goes through `ILogger`. The code itself is logged only when
  `Users:LogResetCodeWhenEmailFails` is on, and only `appsettings.Development.json` turns it
  on. The code is also generated with `RandomNumberGenerator` now, not `Random.Shared`.
- **`ImportFiles.Sha256` was mapped as `nchar(64)` over a `char(64)` column.** EF sent
  Unicode parameters, so SQL Server had to convert the column on every duplicate-file
  lookup. Found by "the model matches the database schema". It is now mapped
  `.IsUnicode(false)`.
- **Losing a concurrent import retry threw instead of returning the winner's quiz.** This
  was found while running the integration suite on a from-scratch database:
  `ImportedQuestionWriter.Forget` detached entities while looping over the same
  collection. It is fixed, and a deterministic regression test covers it.
- **A settings file could not remove an AI path.** The configuration binder *appends* to a
  list that already has items, so `"Ai:Routing:Child": ["Gemini"]` bound as
  `FastApi, Gemini, Gemini`, and the children's route could never drop the FastAPI service.
  The same was true for `Ai:Import:Providers` and `Tutoring:ZeroCostProviders`. These lists
  are now `null` until configured, with defaults in code. The rule "no settings list is
  pre-filled" keeps it that way.

## Who can do what

Nobody configures anything. The tests run with the other test projects. A rule changes
only by editing its test, in the same pull request as the design change and next to the
reason for it.

## How it works

### `Tests/Architecture.Tests` (no SQL Server)

| File | Rules |
|---|---|
| `ModuleBoundaryTests.cs` | **Project references follow an explicit allow-list** (`AllowedReferences`). Shared depends on nothing. A DA project depends only on Shared. A module's BL depends on its own DA plus Shared, and TutoringBL may also use AIIntegration. The API host references every BL and never a DA. A guard test makes sure the allow-list itself never lets one module reach another. **The compiled assemblies use only those references.** The compiler records an assembly reference only when the code uses its types, so this catches what a project file cannot, such as the host using a DbContext it only reaches transitively. **Third-party packages stay where they belong:** the Anthropic SDK in AIIntegration, Google Drive and PdfPig in ContentBL, EF Core in the DA projects, Swagger and JWT bearer in the host. |
| `ControllerConventionTests.cs` | **Every endpoint requires sign-in** unless it is one of the eight sign-in endpoints in `PublicEndpoints`, which carry `[AllowAnonymous]` explicitly. An endpoint with neither `[Authorize]` nor `[AllowAnonymous]` fails ("public by omission"). **Every route with an `admin` segment requires an admin role** (Admin or UniversityAdmin); a bare `[Authorize]` is not enough. **Role names are real roles**: `Roles = "Admn"` compiles, then locks everyone out. **Controllers take services, never a DbContext or a repository.** **No two actions share a verb and route.** |
| `DataModelTests.cs` | **Each DbContext maps only its own schema** (Users → `Users`, Content → `LearningContent`, and so on). **Every table has exactly one owning module.** **The EF models match `db/schema`**: every mapped table and column exists; a nullable column is never read into a non-nullable `int`/`bool`/`Guid`; column types agree (`nvarchar` vs `char` included); no model allows more characters than its column; and every NOT NULL column without a default is mapped, otherwise inserts would fail. **No foreign key crosses a schema**, which with one schema per module means no cross-module foreign key. |
| `DatabaseScriptTests.cs` | **`db/schema` never contains `ALTER`**, `DROP`, `UPDATE`, `DELETE`, `MERGE`, `TRUNCATE` or `sp_rename`. Comments, string literals and a foreign key's `ON DELETE` are ignored. **The scripts are complete** (00–05 plus the all-in-one). **They are regenerated with every migration**: each header names the newest migration. **Migrations are numbered `000…` without gaps or duplicates.** **Every migration says `USE VoltDB;` and starts with a header explaining why.** **From 006 on, every migration runs its parts in transactions** (`SET XACT_ABORT ON`, `BEGIN TRANSACTION`, `COMMIT`). **No migration drops the database or truncates a table.** |
| `ConfigurationTests.cs` | **No settings list is pre-filled.** Every `*Settings` class is reflected, and a collection property with default items fails, because the binder would append to it. **A configured route replaces the default.** **No settings file holds a secret.** Keys named `ApiKey`, `SecretKey`, `Password`, `ServiceAccountKeyJson`, and so on must be empty; connection strings carry no password; nothing looks like a real Anthropic, OpenAI or Google key, or a PEM private key. **The shipped AI routes keep the audience rules**: university students get Gemini only, and children get FastAPI first with Gemini behind it. **These rules are code, not configuration**: a settings file that lists FastAPI for university students is filtered back to Gemini. **Children cannot bring their own AI key by default.** **The age ranges leave no age out**, and reset codes are never logged outside Development. **The Data Protection key ring is persisted**, because Pro-mode keys are encrypted with it and an in-memory ring would lose every key on restart. |
| `CodeHygieneTests.cs` | **No response type carries a secret** (`PasswordHash`, `EncryptedKey`, `ApiKey`, `TokenHash`, …). **Responses are DTOs, not entities**: no response property's type comes from a DA assembly. **Time is always UTC** (no `DateTime.Now`). **Nothing writes to the console.** **No `async void`, `.Wait()` or `.GetAwaiter().GetResult()`.** |

**The compiler enforces one rule as well:** every failure response carries a
machine-readable `code` (`Shared/Common/Results/ResultCodes`). The one-argument
`ApiResponse.Fail(message)` is `[Obsolete(error: true)]`, so a failure without a code does
not compile. The same work made 401 and 403 answer in the envelope, through
`JwtBearerEvents.OnChallenge` and `OnForbidden` in `Program.cs`. Before, they had an empty
body, which contradicted the API reference.

Every rule over a list also asserts that the list is not empty, so a rule cannot pass just
because reflection found nothing. Examples are "more than 100 endpoints found" and
"more than 50 response types".

### `Tests/Integration.Tests/SchemaScriptsTests.cs` (needs `VOLT_TEST_SQL`)

- **`TheFromScratchScriptsBuildExactlyWhatTheMigrationsBuild`**:
  1. It builds `VoltDB_Check_Migrations` from the test baseline plus every migration, and
     `VoltDB_Check_Scratch` from `db/schema/VoltDB_FromScratch.sql`.
  2. It reads both through SQL Server's catalog (`db/tools/SchemaScripts/SchemaCatalog.cs`):
     every column with its type, nullability, identity, computed definition and default;
     every key, check, foreign key with its actions, and index with its filter and included
     columns, by name. The only exceptions are names SQL Server invented for unnamed
     defaults.
  3. It requires the two to be identical. It also compares the reference rows and checks
     the three content types.
  4. It runs migrations 001 onward on the from-scratch database and requires that nothing
     changed.
- **`TheScriptsRefuseADatabaseThatAlreadyHasTables`**: running the script a second time
  raises "already has tables" and changes nothing.

On a difference, the failure lists it. For example:

```
db/schema no longer matches db/migrations. Regenerate it: see db/schema/README.md.
Only in the migrated database:
  COLUMN Users.Users #2 Email nvarchar(255) NULL
Only in the from-scratch database:
  COLUMN Users.Users #2 Email nvarchar(256) NULL
```

Setting `VOLT_TEST_BUILD=scratch` makes the whole integration suite run on a database built
from the from-scratch script instead of the migrations. All 69 integration tests pass that
way too.

## API

None. These are tests.

## Data

- `db/schema/`: the database as plain `CREATE` statements. See its
  [README](../../db/schema/README.md).
- `db/tools/SchemaScripts/`: the generator (`dotnet run --project db/tools/SchemaScripts -- "<connection>"`)
  and its `describe` command, which prints a database's schema one fact per line for diffing.

## Configuration

| Setting / variable | Default | Effect |
|---|---|---|
| `VOLT_TEST_SQL` | unset | Server for the integration tests, including the schema comparison. Unset means those tests are skipped. |
| `VOLT_TEST_BUILD` | unset | `scratch` builds the integration database from `db/schema` instead of the migrations. |
| `Users:LogResetCodeWhenEmailFails` | `false` | Development only (set in `appsettings.Development.json`). A configuration test keeps it off everywhere else. |

## Rules and edge cases

- **Adding a project reference or a package** means adding it to `AllowedReferences` or to
  the package rule, which is a visible decision in review. Adding a reference from one
  module to another fails the guard test even if it is in the list.
- **Adding a public endpoint** means adding `[AllowAnonymous]` and its route to
  `PublicEndpoints`.
- **Adding a migration** fails `TheFromScratchScriptsAreRegeneratedWithEveryMigration`
  until `db/schema` is regenerated. If the scripts were regenerated from the wrong database,
  the integration comparison fails.
- The schema-script parser in `DataModelTests` reads the generator's own fixed format, not
  arbitrary SQL. Hand-editing `db/schema` is not supported; regenerate it.
- Text rules (time, console, blocking waits) ignore comments, so prose about
  `DateTime.Now` is fine.

## Tests

- `Tests/Architecture.Tests`: 130 tests in 6 files. Run:
  `dotnet test Tests/Architecture.Tests/Architecture.Tests.csproj`.
- `Tests/Integration.Tests/SchemaScriptsTests.cs`: 2 tests.
- `Tests/Integration.Tests/UniversityAdminQuizTests.cs`:
  `LosingTheImportKeyRaceReturnsTheWinnersQuiz`, the regression test for the race fix. It
  fails on the old code and passes on the new.

Each rule was also checked against a deliberate violation: a plain `[Authorize]` on an admin
controller, a `DateTime.Now`, a `Console.WriteLine`, the `Sha256` mapping, and a widened
column in the from-scratch script. Each one failed with the message shown above.

## Known limits and next steps

- **Type-level dependencies inside an assembly are not checked.** For example, nothing stops
  one ContentBL folder from using another's internals. The rules work at assembly and
  project level. A library such as NetArchTest could add namespace rules if they become
  necessary.
- **Background workers are not checked for creating a DI scope or setting the AI caller.**
  Both are conventions today, covered by the integration tests rather than a rule.
- **`docs/FRONTEND_API.md` coverage is not enforced.** A test that every controller route
  appears in the reference is a natural next rule. It needs the reference's route spelling
  to be consistent first.
# Circuit Lab Errors

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-05
> **Spec:** Phase B (circuit attempts) of the 2026-09-28 AI-seam proposal, and the circuit lab v2 review (migration 015)

## Why

`POST /api/tutoring/circuit-hints` used to accept any `code` and any `message` from the client and relay both verbatim into the prompt. That was unvalidated free text, on a path whose output is shown to a child. The endpoint also stored nothing, so "a recent lab error sends today's mission back to the lab" and "you've hit this one before" never ran.

The first version fixed that with a hard-coded catalogue and a log of attempts. Using it showed the next set of gaps: the catalogue needed a release to change, unknown codes vanished into a log line, any lab error at all hijacked the daily mission, the lab card's button started a challenge, nothing knew whether a fault was ever fixed, the FastAPI path was told less than the direct path, and admins could see none of it.

Now the server owns a **managed catalogue** of circuit faults (with a concept and a severity each). Only active catalogue codes, described in the catalogue's own words, reach a model. Each hints request is recorded as a circuit attempt with **one row per fault**, and each fault is tracked until it is **resolved** (reported by the app or inferred from a later attempt). A **relevance score** decides whether a recent fault earns the daily mission, and the mission names that fault. One context object feeds both AI paths.

## Who can do what

| Actor | Can |
|---|---|
| Signed-in learner | Read the active catalogue (with version/ETag). Ask for circuit hints, which records an attempt under their own id. Report which faults of **their own** attempt are fixed (another learner's attempt is a 404). |
| Platform admin (`AppRoles.Admin`) | Manage the catalogue (add, edit, retire/delete). List unknown codes, list and filter attempts, read the analytics. All platform-wide. |
| University admin | Nothing here (403). The catalogue is global prompt text, and attempts carry no university or track to scope them by, so a University admin would see other universities' learners. |
| Background worker | Purge attempts (and their faults) and stale unknown-code counters past their retention ([Tutoring history and retention](tutoring-history-and-retention.md)). |

## How it works

### 1. The catalogue (`Tutoring.CircuitErrorTypes`, `TutoringBL/Services/CircuitLab/CircuitCatalogueCache.cs`)

Each entry has a `Code`, a `ModelDescription` (English prompt text), child-readable `LabelAr` and `LabelEn`, a `Concept` (the idea it exercises, e.g. `polarity`), a `Severity` (`Low` | `Medium` | `High`) and `IsActive`. Migration 015 seeds the 14 original entries **word for word** from `Shared/Tutoring/CircuitErrorCatalogue.cs`, which is now only the **seed and fallback**:

| Code | Concept | Severity |
|---|---|---|
| `open_circuit` | closed loop | Medium |
| `short_circuit` | short circuit | High |
| `reversed_polarity` | polarity | Medium |
| `missing_resistor` | current limiting | High |
| `missing_power_source` | power source | Low |
| `unconnected_terminal` | connections | Low |
| `switch_open` | switches | Low |
| `overcurrent` | current | High |
| `overvoltage` | voltage | High |
| `wrong_component` | components | Medium |
| `wrong_resistor_value` | resistance | Medium |
| `series_parallel_mismatch` | series and parallel | Medium |
| `battery_empty` | power source | Low |
| `ground_missing` | ground | Medium |

`CircuitCatalogueCache` (singleton) reads the table once and keeps it. An admin edit invalidates it on that instance at once; other instances re-read after `Tutoring:CircuitCatalogueCacheSeconds`. If the table cannot be read, or has no rows (migration not run), the built-in seed is served (`IsFallback`) and the read is retried after 30 seconds. Every snapshot has a **version**: 16 hex characters of a SHA-256 over every returned field, ordered by code. It changes exactly when the content does, and the seed has the same version as an unedited table.

`Normalize` still lower-cases a code, turns every run of characters other than `a-z0-9_` into `_`, trims `_`, and cuts it to 40 characters.

### 2. Circuit hints (`TutoringBL/Services/PracticeHelpService.GetCircuitHintsAsync`)

1. `errors` is required and must not be empty (400). At most the first 100 entries are read.
2. **Partition.** Active catalogue entries are kept in reported order, each once, at most 20. Everything else (unknown or **deactivated**) is normalized and kept as `unknownCodes`, each once, at most 20.
3. **Unknown codes** are logged and counted in `Tutoring.UnknownCircuitCodes` per (code, `clientVersion`) **before** anything can refuse the request. With `Tutoring:RejectUnknownCircuitCodes = true` any unknown code is a 400. Without it, a request with no known code at all is a 400. Both 400s carry `data.unknownCodes`, and neither records an attempt.
4. **Concept** (`CircuitConceptResolver`). The request's `concept` is accepted only when the server knows it: a catalogue concept (matched loosely, e.g. `Closed_Loop`, and stored in the catalogue's spelling) or the title of the learner's current lesson. Anything else, or nothing, is **replaced** by the concept of the most severe reported fault (first reported on a tie). Replace, not reject: a child should not lose a hint because the app named the circuit differently. The response says which (`conceptSource`: `catalogue` | `lesson` | `derived`).
5. **Lab context**, read **before** this attempt is recorded (`CircuitLabContextBuilder`, see 3): `previouslySeenCodes` are the request's codes the learner also hit in an earlier attempt within `Tutoring:LabErrorWindowDays`; `unresolvedCodes` are those whose latest occurrence is still unresolved.
6. The AI request (`AiCircuitHintRequest`) carries a per-purpose pseudonym, the validated concept, `errors[]` as `{ code, message, severity, concept }` from the catalogue (the client's `message` is ignored), `previously_seen_codes` and `unresolved_codes` (omitted when empty). **Both paths receive all of it** (only `Audience` stays server-side). Quota, configuration check, failure handling and `TutorOutputGuard` are unchanged.
7. **The attempt is recorded whatever the AI did** (`CircuitAttemptLog.RecordAsync`): one `CircuitAttempts` row (validated concept, `HintsGiven`, `ClientVersion`) and one `CircuitAttemptErrors` row per fault. Then **inference** runs: this learner's unresolved faults from earlier attempts on the **same concept**, within `Tutoring:CircuitResolutionWindowHours`, whose code this attempt no longer reports, become resolved (`Inferred`). A failed write is logged and dropped; the hints are returned regardless (`attemptId: null`).
8. The response adds `attemptId`, `concept`, `conceptSource` and `unknownCodes`.

The direct prompt lists "Faults they have hit before and fixed since" (name the habit) separately from "Faults still unresolved from an earlier attempt" (the last hint did not land: explain differently, one smaller step, never "as I told you"). It leads with High-severity faults and never quotes a code.

### 3. Resolution and the lab context

- **Learner:** `POST /api/tutoring/circuit-attempts/{attemptId}/outcome` with `fixedCodes`. Owner only (404 otherwise). Codes not in the attempt, or none, are a 400. A fault already resolved keeps its first resolution.
- **Inferred:** step 2.7 above.
- `CircuitLabContext` aggregates the learner's fault rows within `Tutoring:LabErrorWindowDays` (at most 400 rows) per active code: occurrences, first/last seen, latest attempt, unresolved (= latest occurrence unresolved), closeness to current work, and a relevance score. It is the one object both endpoints fill the AI requests from.

### 4. Relevance scoring (`TutoringBL/Services/CircuitLab/LabErrorRelevance.cs`)

`score = 100 × severity × recency × status × frequency × closeness`, clamped to 0–100:

| Factor | Values |
|---|---|
| severity | High 1.0 · Medium 0.75 · Low 0.5 |
| recency | 0.5 ^ (age / `Tutoring:LabErrorHalfLifeHours`) |
| status | unresolved 1.0 · resolved 0.25 |
| frequency | 0.6 once · 0.8 twice · 1.0 from the third time in the window |
| closeness | 1.0 when its concept (or the concept it was hit under) matches the current lesson title or the weakest gap · 0.8 otherwise |

At the default threshold (30), for a fault seen today: one unresolved High fault scores 48 (lab); Medium 36 (lab); Low 24 (no lab), unless it is on the current lesson (30) or happened twice (32). A fixed fault scores at most 25. A single High fault stops winning after about two days.

### 5. Lab-aware recommendations

Only faults at or above `Tutoring:LabErrorRelevanceThreshold` go into `lab_errors`, most relevant first; `lab_error_details` carries every recent fault with what it was scored on. The documented home rule still reads `lab_errors` for presence, so filtering it makes "a **relevant** lab error beats a gap and a challenge" the rule on every path:

| Path | Where |
|---|---|
| FastAPI service | its documented home rule, reading `lab_errors` |
| Direct path | `Shared/Tutoring/HomeRecommendationRules.Apply` (no model call) |
| Local fallback | `RecommendationService.LocalHome` (`isFallback: true`) |

The lab card is written by the Tutoring module on every path (`RecommendationService.LabCard`): `targetConcept` is the target fault's concept, plus `targetErrorCode`, `targetErrorTitle` (localized label), `targetErrorSeverity` and `targetAttemptId` (the latest attempt with it). The target is the **highest-scoring** stored fault.

**Next action.** `AiHomeActivityTypes.NextActionFor` is the single pairing table: lesson → `continue`, practice → `practice`, challenge → `start_challenge`, game → `play_game`, lab → `start_lab`. The shared rules, the local fallback and the check on the FastAPI answer all use it. A FastAPI card with an unknown activity type, or a lab card with no relevant fault to target, is replaced by the local card for that slot; a mismatched next action is replaced by the right one.

On the direct path the game-recommendation prompt lists the recent faults with concept, severity, count, age and status.

## API

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/tutoring/circuit-errors?language=ar` | Signed-in user | Active catalogue: `[{ code, label, concept, severity }]`. Headers `ETag` (per language), `X-Circuit-Catalogue-Version`, `Cache-Control: private, no-cache`. `If-None-Match` → 304. |
| POST | `/api/tutoring/circuit-hints?language=ar` | Signed-in learner | `{ concept?, errors: [{ code, message? }], clientVersion? }` → hints plus `attemptId`, `concept`, `conceptSource`, `unknownCodes`. 400 (`data.unknownCodes`) when no code is known, or any is unknown in strict mode. |
| POST | `/api/tutoring/circuit-attempts/{attemptId}/outcome` | Signed-in learner (own) | `{ fixedCodes: [...] }` → envelope with `{ attemptId, concept, errors: [{ code, position, resolved, resolvedAt, resolvedBy, hintGiven }] }`. 404 not yours; 400 empty or foreign codes. |
| GET | `/api/tutoring/home` | Signed-in learner | Home cards. A relevant lab fault makes the mission `lab` / `start_lab` with the `target*` fields. |
| GET | `/api/tutoring/game` | Signed-in learner | Game recommendation. `lab_errors` / `lab_error_details` are in its context. |
| GET | `/api/admin/circuit-lab/catalogue` | Platform admin | All entries (active and retired) with `occurrences`, plus the live `version`. |
| GET | `/api/admin/circuit-lab/catalogue/{code}` | Platform admin | One entry. 404. |
| POST | `/api/admin/circuit-lab/catalogue` | Platform admin | Add `{ code, modelDescription, labelAr, labelEn, concept, severity, isActive? }`. 400 invalid, 409 exists. |
| PUT | `/api/admin/circuit-lab/catalogue/{code}` | Platform admin | Replace every field but `code`; `isActive` kept when omitted. 404. |
| DELETE | `/api/admin/circuit-lab/catalogue/{code}` | Platform admin | Deleted when nothing references it, otherwise deactivated: `{ code, deleted, deactivated }`. 404. |
| GET | `/api/admin/circuit-lab/unknown-codes?page&pageSize` | Platform admin | `{ code, clientVersion, firstSeenAt, lastSeenAt, seenCount, catalogueStatus }` (`Missing` \| `Inactive` \| `Active`), most recently seen first. |
| GET | `/api/admin/circuit-lab/attempts` | Platform admin | Filters `learnerId`, `code`, `concept`, `from`, `to` (UTC days, inclusive), `resolved`; `page`, `pageSize` (1–100). Each attempt with its faults. |
| GET | `/api/admin/circuit-lab/analytics?from&to&top` | Platform admin | `totals` (with resolution rate with/without hints), `mostCommonErrors`, `mostProblematicConcepts`, `mostRepeated`, `perLearner`, `daily`. Default last 30 days, at most 92; `top` 1–50 (10). |

Admin endpoints use the `{ success, message, data }` envelope. Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md) and the Swagger examples on `TutoringController` and `CircuitLabAdminController`.

## Data

Migration `db/migrations/015_circuit_lab_v2.sql` (on top of 008's `Tutoring.CircuitAttempts`). Entities in `TutoringDA/Entities/`.

`Tutoring.CircuitErrorTypes` (`CircuitErrorType.cs`)

| Column | Type | Notes |
|---|---|---|
| `Code` | `NVARCHAR(40)` | PK. `CK_CircuitErrorTypes_Code`: `[a-z0-9_]` (BIN2), no edge `_`. |
| `ModelDescription` | `NVARCHAR(500)` | English prompt text |
| `LabelAr` / `LabelEn` | `NVARCHAR(200)` | child-readable |
| `Concept` | `NVARCHAR(100)` | |
| `Severity` | `NVARCHAR(10)` | `CK_CircuitErrorTypes_Severity`: `Low` \| `Medium` \| `High` |
| `IsActive` | `BIT`, default 1 | |
| `CreatedAt` / `UpdatedAt` | `DATETIME2(3)` | |

`Tutoring.CircuitAttempts` (`CircuitAttempt.cs`): `Id`, `UserId` (no FK), `Concept` (`NVARCHAR(100)`, server-validated since 015), `HintsGiven`, **`ClientVersion`** (`NVARCHAR(50)` NULL, new), `CreatedAt`. **`ErrorCodes` and `CK_CircuitAttempts_ErrorCodes` were dropped** after conversion.

`Tutoring.CircuitAttemptErrors` (`CircuitAttemptError.cs`)

| Column | Type | Notes |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | PK |
| `CircuitAttemptId` | `BIGINT` | FK → `CircuitAttempts` ON DELETE CASCADE |
| `UserId` | `UNIQUEIDENTIFIER` | copied from the attempt (analytics) |
| `Code` | `NVARCHAR(40)` | FK → `CircuitErrorTypes` (no cascade: referenced codes are retired, not deleted) |
| `Position` | `SMALLINT` | 1-based reported order |
| `Resolved` / `ResolvedAt` / `ResolvedBy` | `BIT` / `DATETIME2(3)` / `NVARCHAR(10)` | `Learner` \| `Inferred`; `CK_CircuitAttemptErrors_Resolution` keeps the three consistent |
| `HintGiven` | `BIT` | the attempt got hints |
| `CreatedAt` | `DATETIME2(3)` | copied from the attempt |

Indexes: `UQ_CircuitAttemptErrors_Attempt_Code`, `IX_CircuitAttemptErrors_UserId_CreatedAt` (incl. Code, Resolved), `IX_CircuitAttemptErrors_Code_CreatedAt` (incl. UserId, Resolved), `IX_CircuitAttemptErrors_CreatedAt` (incl. Code, UserId, Resolved, HintGiven).

`Tutoring.UnknownCircuitCodes` (`UnknownCircuitCode.cs`): `Id`, `Code` (normalized), `ClientVersion` (`''` when none), `FirstSeenAt`, `LastSeenAt`, `SeenCount` (≥ 1). `UQ_UnknownCircuitCodes_Code_ClientVersion`, `IX_UnknownCircuitCodes_LastSeenAt`. Upserted with `MERGE … WITH (HOLDLOCK)`.

**Conversion.** Part 4 of 015 splits every legacy `ErrorCodes` list into fault rows in reported order (lower-cased, each code once), counts codes the catalogue does not know into `UnknownCircuitCodes`, applies the inference rule to the converted rows with the default 48-hour window, then drops the column. It is dynamic SQL guarded on the column existing, so a re-run skips it. **Deploy 015 with this code, not before it.**

No free text the child typed is stored. `Concept` is server-validated; `ClientVersion` is reduced to `[A-Za-z0-9._+-]`, 50 characters.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Tutoring:LabErrorWindowDays` | `7` (1–90) | How far back a fault counts as recent (lab context, `previouslySeenCodes`). |
| `Tutoring:LabErrorRelevanceThreshold` | `30` (1–100) | Score a recent fault needs to make the daily mission a lab mission. |
| `Tutoring:LabErrorHalfLifeHours` | `72` (1–720) | The recency weight halves every this many hours. |
| `Tutoring:CircuitResolutionWindowHours` | `48` (1–720) | How soon a later attempt on the same concept must come to mark a missing fault `Inferred`. |
| `Tutoring:RejectUnknownCircuitCodes` | `false` | `true`: any unknown code is a 400 listing them. |
| `Tutoring:CircuitCatalogueCacheSeconds` | `300` (10–3600) | How long other instances keep the cached catalogue after an admin edit. |
| `Tutoring:CircuitAttemptRetentionDays` | `180` | Purge age of attempts (faults go with them) and of unknown-code counters not seen since. 0 = never; otherwise 7–3650. |
| `Tutoring:CallsPerMinute` / `Tutoring:CallsPerDay` | `6` / `200` | The per-feature AI quota (`circuit-hints`). |

## Rules and edge cases

- Codes are identifiers, not sentences. The model only ever reads the catalogue's own words; the client's `message` and an unknown `concept` never reach it.
- A deactivated code is treated like an unknown one (reported, counted, never hinted about, never targeted by a mission).
- A request that is refused (no known code, or strict mode) is **not** recorded as an attempt, but its unknown codes **are** counted.
- A quota-exceeded or not-configured hints request is still recorded. A broken circuit is a fact about the learner's lab work.
- Inference needs the **same concept**. Apps that send a catalogue concept or the lesson title get it; apps that send nothing get the derived concept, which matches only when the most severe fault is the same.
- "Unresolved" means the latest occurrence of a code is unresolved. A fault fixed once and hit again is unresolved again.
- A lab card always names a fault. If the FastAPI service ever answers `lab` with nothing relevant to target, the local card is used instead.
- Circuit hints are always written in Arabic on the direct path: the endpoint's schema has no language field. The catalogue labels follow `language`.

## Tests

- `Tests/Tutoring.Tests/LabErrorRelevanceTests.cs`: every factor; the documented example scores; a fixed fault never reaches the threshold; a High fault stops winning after about two days; threshold and half-life clamps; closeness to the lesson/gap; aggregation per code, latest-decides-unresolved, target = most relevant (not most recent), retired codes left out, wire details.
- `Tests/Tutoring.Tests/CircuitCatalogueTests.cs`: migration 015 seeds the built-in catalogue word for word; version is content-only and changes on any edit; loose concept matching; the cache reads once, serves an edit at once after invalidation, expires, falls back (and retries soon) on a failed read or an empty table, and honours an all-retired catalogue; known/unknown partition (normalized, once each, caps, retired = unknown); client version sanitizing.
- `Tests/Tutoring.Tests/CircuitConceptTests.cs`: catalogue and current-lesson concepts accepted; prompt-injection text, free text and blanks replaced by the most severe fault's concept; tie-break; clipping.
- `Tests/Tutoring.Tests/HomeCardContractTests.cs`: every activity type has its own next action (one-to-one, lab → `start_lab`); shared rules and local fallback always pair correctly; the FastAPI check fixes a mismatched next action, gives a lab card its stored target, and refuses unknown activities and target-less lab cards.
- `Tests/Tutoring.Tests/PromptWireParityTests.cs`: for all five direct prompts, every request value the prompt uses is on the FastAPI wire (fails otherwise); the circuit prompt uses every new field and keeps recurring and unresolved apart; the detector demonstrably catches a server-only field (`Audience`, the one by-design exception).
- `Tests/Tutoring.Tests/PhaseBAndCTests.cs`, `HomeRecommendationRuleTests.cs`: updated for the relevant-only lab rule, `start_lab`, and the serialized repeat/unresolved hints.
- `Tests/Integration.Tests/CircuitLabTests.cs` (real SQL Server; needs `VOLT_TEST_SQL`): unknown codes reported, counted per client version and listed for the admin; strict mode 400 that still counts; outcome ownership (404), validation (400) and idempotency; inference within the window and on the same concept only; the next AI request carries seen-before and unresolved apart; the home mission targets the stored fault until it is fixed; admin catalogue CRUD, retire-instead-of-delete, ETag/304 and version change; admin attempts filters and analytics shape; schema and seed of 015; conversion of legacy CSV rows (order, dedupe, unknowns, inference) and re-run.
- `Tests/Integration.Tests/SchemaAndAiPhaseTests.cs`: `LabErrorsFromTheCircuitLogReachTheLearnerEvidence_WithinTheWindowOnly` and the retention purge, on the new fault rows.

## Known limits and next steps

- **Unknown-code rows are bounded by retention only.** An authenticated client can add up to 20 new (code, version) rows per request; they are purged after `Tutoring:CircuitAttemptRetentionDays` without a sighting. There is no global cap or rate limit beyond the circuit-hints quota.
- **Inference only sees failed attempts.** A circuit that works is never sent to the server, so a fixed fault is inferred only from a later *failed* attempt on the same concept, or reported through the outcome endpoint. Apps should call the outcome endpoint when the simulator reports success.
- **Other instances serve a catalogue edit up to `CircuitCatalogueCacheSeconds` late.** There is no cross-instance invalidation (no message bus).
- **The FastAPI service must tolerate the new optional fields** (`previously_seen_codes`, `unresolved_codes`, `errors[].severity`, `errors[].concept`, `lab_error_details`). Pydantic ignores extra fields by default; a model set to `extra="forbid"` would 422 (see the AI contract, section 11).
- The local fallback game choice still ignores lab errors.
- Fixed 2026-10-05: **the FastAPI path cannot say "you've hit this before"** — `previously_seen_codes` and the new `unresolved_codes` are sent to both paths, and a test fails if the direct prompt reads anything the FastAPI request lacks.
- Fixed 2026-10-05: **the lab mission card targets the knowledge gap and starts a challenge** — it targets the highest-scoring stored fault (`targetErrorCode`, `targetConcept` = its concept, `targetAttemptId`) and its next action is `start_lab` on every path.
- Fixed 2026-10-05: **one lab error makes every mission a lab mission for a week** — relevance scoring with a configurable threshold.
- Fixed 2026-10-05: **`concept` is client free text in the prompt** — validated against the catalogue and the current lesson, otherwise replaced.
- Fixed 2026-10-05: **adding a code needs a deploy; unknown codes are a log line; the simulator syncs blind** — admin-managed catalogue with cache, `unknownCodes` in the response, a counted table with client versions, a strict mode, and a versioned/ETag catalogue endpoint.
- Fixed 2026-10-05: **no admin view of attempts or unknown codes, no analytics, no feedback on hints, errors stored as a comma-separated string** — admin endpoints, resolution tracking (learner + inferred) with hint-effectiveness rates, and `CircuitAttemptErrors`.
- Related: [Game sessions](game-sessions.md), [AI assessment seam](ai-assessment-seam.md), [AI spend](ai-spend.md), [Tutoring history and retention](tutoring-history-and-retention.md), [Content import](content-import.md).
# Account types

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 1: the learner account type (Child or University Student), chosen once at first login, the admin override, and the migration of existing students. Follow-up (migration 013): the change history, what a change does to enrolments, the Platform admin's user list, # Content Import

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
# Game Sessions

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase B (game sessions) of the 2026-09-28 AI-seam proposal

## Why

The AI recommendation endpoints have always accepted `game_history` and `practice_history`. The game-recommendation prompt says "don't offer the game they just played". But nothing recorded a game, so both fields were always empty and that rule could never fire. A finished game also paid nothing.

`Gamification.GameSessions` is now the record. The app tells the server when a game starts and how it ended. The server measures the play time, pays Sparks within limits, and feeds the finished games into the learner context the AI reads.

## Who can do what

| Actor | Can |
|---|---|
| Signed-in learner | Start a game, finish their own session, and read their own history. Another learner's session is a 404. |
| Admin | No game-session endpoints. |
| Background worker | Close sessions left open past `GameSessionMaxMinutes`, and purge sessions past `GameSessionRetentionDays`. |

## How it works

The intended flow (`ElectroWorld/Controllers/Gamification/GamesController.cs`):

1. `GET /api/tutoring/game` recommends `gameType`, `targetConcept` and `nextAction`.
2. `POST /api/games/sessions` with that `gameType`, the concept, and `mode: "practice"` when `nextAction` was `practice` (otherwise omit it, and it becomes `game`).
3. The child plays on the device.
4. `POST /api/games/sessions/{id}/finish` with the result.

### Start (`GamificationBL/Services/GameSessionService.StartAsync`)

- `gameType` must be one of `AiGameTypes.All`: `matching`, `memory`, `sort`, `find_mistake`, `component_catch`, `circuit_builder`, `drag_drop`. The match ignores case.
- `mode` must be `game` (the default) or `practice`. `concept` is optional, trimmed, and at most 100 characters.
- **One game at a time.** Every `InProgress` session of this learner is first set to `Abandoned` with one bulk update. Any of them already tracked in memory are detached first, so a stale copy cannot be finished. The new session is saved as `InProgress` with `StartedAt` = server time. Response: `201`.

### Finish (`FinishAsync`)

1. Load the session by id **and** owner. If it is missing or not the learner's, return 404.
2. Already `Finished`: return it unchanged with `noRewardReason: "AlreadyFinished"`. This makes a double-tapped Finish safe.
3. `Abandoned`, or open longer than `GameSessionMaxMinutes`: mark it `Abandoned` and return **410**.
4. Validate the result (`ResolveResult`). Send `scorePercentage` 0–100, or `correctAnswers` and `totalQuestions` (1–500, correct ≤ total), from which the percentage is computed, rounded half away from zero. An impossible result is a 400. It is rejected, never clamped.
5. Set `Finished`, `FinishedAt` (server time), the score fields, and `DurationSeconds` (`FinishedAt − StartedAt`, measured by the server).
6. Decide the reward and save, atomically per learner (`FinishAndClaimSlotAsync`). In one transaction:
   - take an exclusive application lock on this learner's game rewards (`sp_getapplock` on `Gamification.GameRewards:{userId}`, released with the transaction; a lock timeout is an error, never a silent "no lock");
   - decide (`RewardBlockerAsync`): played less than `MinGameSecondsForReward` is `TooShort`; the learner already has `MaxRewardedGamesPerDay` sessions finished today (UTC) with `SparksEarned > 0` is `DailyCapReached`;
   - when it may pay, **claim the slot**: `SparksEarned` is saved as `GameCompletedSparks` together with `Finished`;
   - save and commit. A second game finished at the same moment waits for the lock and then counts this one as paid.
7. A concurrent finish of the **same** session hits the `RowVersion` check; the loser re-reads the saved session and gets `AlreadyFinished`.
8. If the game is rewardable, call `ILearningRewards.RecordActivityAsync(GameCompleted, "game:{id}")` **after** the session is committed. That is the same idempotent ledger lessons and quizzes use. The returned `SparksEarned` replaces the claimed amount (more with a streak milestone; 0 when the reward could not be granted, which hands the slot back), with a set-based update that a cancelled request cannot skip.

### Housekeeping (`GamificationBL/Services/GameSessionMaintenanceService.cs`, `ElectroWorld/BackgroundJobs/GameSessionSweepWorker.cs`)

The worker runs one sweep at start-up, then one every `Gamification:GameSessionSweepIntervalMinutes`. A failed sweep is logged and retried at the next tick. Each sweep:

1. **Closes stale sessions.** Every `InProgress` session started more than `GameSessionMaxMinutes` ago becomes `Abandoned` — the state a late finish (410) or the next start would have given it. It shows that way in `GET /api/games/history`.
2. **Purges old sessions.** Sessions started more than `GameSessionRetentionDays` ago are deleted, oldest first (0 = keep forever). Sparks already paid stay in the wallet ledger: `SparkTransactions` refers to a game by its key (`game:{id}`), with no foreign key.

Both steps run in batches of 1,000 rows, at most 50 batches per run, and only match rows that are still eligible, so several instances can sweep at once.

A game that earns nothing is still recorded as `Finished`. It still counts as history.

### How the history reaches the AI

- `Shared/Gamification/ILearnerGameHistory.cs` is the cross-module contract. Tutoring must not reference GamificationBL. `GamificationBL/Services/GameSessionService.cs` (`LearnerGameHistoryService`) implements it with the learner's **Finished** sessions, newest `FinishedAt` first. When Gamification is absent, `NullLearnerGameHistory` returns nothing.
- `TutoringBL/Services/LearnerContextBuilder.BuildEvidenceAsync` reads up to `Tutoring:RecentGameItems` of them. A read failure is logged and treated as "no games".
- When the AI cannot answer (unreachable, unconfigured or over quota), the **local fallback** (`TutoringBL/Services/LocalGameRules.cs`, used by `RecommendationService.LocalGame`) reads the same evidence:
  - a relevant lab error (one that earned a lab mission, `CircuitLabContext.Target`) asks for a circuit game: `circuit_builder`, then `find_mistake`, then `drag_drop`. The target concept is the fault's catalogue concept, and the reason names the fault (`TutoringMessages.LabGameReason`);
  - otherwise a knowledge gap asks for a drill: `find_mistake`, then `sort`, then `matching`;
  - otherwise a keep-it-sharp game: `matching`, then `memory`, then `component_catch`;
  - within the list, the first game that is **not the one just played** (the newest finished session) wins.
- `TutoringBL/Services/RecommendationService.BuildContext` fills the `AiLearningContext` that both recommendation calls send:
  - `game_history`: `mode = game` sessions as `"game_type: concept"` (or just `game_type`), newest first, at most 20 items of 100 characters;
  - `practice_history`: `mode = practice` sessions as their concept (or game type), with the same limits.
- On the direct Claude path, the game-recommendation prompt lists both. It tells the model not to repeat the most recent game unless the gap plainly calls for it, and to prefer a game over more practice for a concept practised very recently.

### Fields removed from the AI context

`AiLearningContext` no longer carries `current_world`, `current_activity` or `difficulty`. According to the comment in `Shared/Tutoring/Contracts/RecommendationContracts.cs`, nothing in this product produces them (there are no worlds and no per-activity difficulty). All three are optional on the FastAPI service, with the same defaults the backend used to send. The whole context is assembled server-side from Content, Assessment, Gamification and Tutoring; none of it comes from the client. `PhaseBAndCTests.TheLearningContextNoLongerPromisesFieldsNothingProduces` pins this.

## API

| Method | Path | Who | Purpose |
|---|---|---|---|
| POST | `/api/games/sessions` | Signed-in learner | Start a game. Returns `201` with the session. |
| POST | `/api/games/sessions/{sessionId}/finish` | Signed-in learner (own) | Report the result. Returns the `session`, `rewards` (same shape as lessons and quizzes) and `noRewardReason` when the game paid nothing. 404 if it is not yours; 410 if abandoned or too old. |
| GET | `/api/games/history?limit=20` | Signed-in learner (own) | Recent sessions, newest `StartedAt` first, including `InProgress` and `Abandoned`. `limit` 1–100. |

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). The Swagger examples on `GamesController` show the same shapes.

## Data

`Gamification.GameSessions`, created by `db/migrations/009_game_sessions.sql` (requires the Gamification schema from 004). Entity `GamificationDA/Entities/GameSession.cs`.

| Column | Type | Notes |
|---|---|---|
| `Id` | `BIGINT IDENTITY` | PK; also the reward key `game:{Id}` |
| `UserId` | `UNIQUEIDENTIFIER` | no FK (cross-module convention) |
| `GameType` | `NVARCHAR(30)` | validated in code against `AiGameTypes` |
| `Mode` | `NVARCHAR(10)` | `CK_GameSessions_Mode`: `game` \| `practice` |
| `Concept` | `NVARCHAR(100)` NULL | |
| `Status` | `NVARCHAR(12)` | `CK_GameSessions_Status`: `InProgress` \| `Finished` \| `Abandoned` |
| `StartedAt` / `FinishedAt` | `DATETIME2(3)` | server time |
| `ScorePercentage` | `TINYINT` NULL | ≤ 100. Required when `Finished` and null otherwise (`CK_GameSessions_FinishedIsComplete`). |
| `CorrectAnswers` / `TotalQuestions` | `SMALLINT` NULL | `CK_GameSessions_Answers` |
| `DurationSeconds` | `INT` NULL | server-measured |
| `SparksEarned` | `INT`, default 0 | ≥ 0 |
| `RowVersion` | `ROWVERSION` | one finish wins |

Index `IX_GameSessions_UserId_StartedAt`. Sparks are written to the existing ledger (`SparkTransactions`, reason `GameCompleted`).

[`db/migrations/018_known_limits.sql`](../../db/migrations/018_known_limits.sql), Part 2, adds two indexes for the housekeeping: `IX_GameSessions_InProgress_StartedAt ON (StartedAt) WHERE Status = N'InProgress'` (only the open sessions, for the stale-session sweep) and `IX_GameSessions_StartedAt ON (StartedAt)` (the retention purge, across learners). No column changes; the daily-cap lock is an application lock, not a table.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Gamification:GameCompletedSparks` | `3` (0–10000) | Sparks for a rewardable finished game. |
| `Gamification:MaxRewardedGamesPerDay` | `10` (0–200) | Paid games per learner per UTC day. 0 means games never pay. |
| `Gamification:MinGameSecondsForReward` | `20` (0–3600) | Shortest server-measured play time that pays. |
| `Gamification:GameSessionMaxMinutes` | `120` (5–1440) | A session older than this cannot be finished (410), and the sweep marks it `Abandoned`. |
| `Gamification:GameSessionRetentionDays` | `365` | Days a session is kept, from `StartedAt`. **0 = keep forever** (logged at start-up). Negative counts as 0; 1–6 is raised to 7; at most 3650. |
| `Gamification:GameSessionSweepIntervalMinutes` | `60` (5–1440) | How often the sweep runs. |
| `Tutoring:RecentGameItems` | `10` (0–20) | Finished games read into the AI learner context. 0 = none. |

## Rules and edge cases

- The score is the app's claim and is stored as-is. Nothing of value depends on it: Sparks are paid for finishing, never for the score.
- The daily cap counts **paid** sessions, so a run of too-short games does not use up the day's allowance.
- A paid game is a learning activity. It can extend the streak, and when it lands on a streak milestone, the milestone bonus is part of the returned `rewards`. It is also included in the session's `SparksEarned`.
- A blocked game (`TooShort`, `DailyCapReached`) never calls the reward service, so it does not extend the streak.
- An invalid finish body (400) leaves the session `InProgress`. The app can retry with a valid result.
- `Abandoned` and `InProgress` sessions never reach the AI context. Only `Finished` ones do, paid or not.
- **The cap's lock covers one learner only,** for the few milliseconds of the count and the save. Different learners never wait for each other.
- While a game's reward is being written, its `SparksEarned` briefly shows the claimed amount; it is corrected to what was actually paid before the finish returns.
- The purge never runs inside the window the cap and the AI context read: the shortest retention it accepts is 7 days.

## Tests

- `Tests/Gamification.Tests/GameSessionRuleTests.cs`: an explicit percentage is taken as-is; the percentage is computed from the counts (2/3 → 67); impossible results (101, −1, correct > total, zero questions, nothing sent) are rejected.
- `Tests/Tutoring.Tests/PhaseBAndCTests.cs`: `TheLearningContextNoLongerPromisesFieldsNothingProduces` (no `current_world`/`current_activity`/`difficulty`; `game_history`, `practice_history`, `lab_errors` present).
- `Tests/Integration.Tests/SchemaAndAiPhaseTests.cs` (real SQL Server; needs `VOLT_TEST_SQL`): `AFinishedGamePaysOnce_ATooShortGamePaysNothing_AndTheHistoryFeedsTheRecommendations`, `StartingAGameAbandonsTheOpenOne_WhichCanThenNeverPay`, `TheDailyCapStopsPaying_ButKeepsRecording`.
- `Tests/Integration.Tests/KnownLimitsActivityTests.cs` (real SQL Server):
  - `TheSweepClosesStaleSessions_AndPurgesOnlyThoseOlderThanTheRetentionPeriod`: a session open for 3 hours becomes `Abandoned` (and shows so in the history), one open for 10 minutes stays `InProgress`, a 400-day-old session is purged and a 300-day-old one kept.
  - `ARetentionOfZeroKeepsEverySession`.
  - `TwoGamesFinishedAtTheSameMomentCannotBothTakeTheLastPaidSlot`: with `MaxRewardedGamesPerDay = 1`, two open sessions of one learner finished concurrently (six rounds): exactly one pays, the other is `DailyCapReached`, both are `Finished`, and the paid one's `SparksEarned` is what the wallet got.
- `Tests/Gamification.Tests/GameSessionRuleTests.cs`: `TheRetentionPeriodIsClamped_AndZeroMeansKeep`, `TheDefaultsKeepAYear_AndSweepHourly`.
- `Tests/Tutoring.Tests/LocalGameRulesTests.cs`: a relevant lab error asks for a circuit game (another one right after `circuit_builder`); a gap gets a drill and never the one just played (case-insensitive); otherwise the game varies; every choice is a known game type.

## Known limits and next steps

- **Fixed 2026-10-06: stale sessions are swept.** `GameSessionSweepWorker` marks every session left `InProgress` past `GameSessionMaxMinutes` as `Abandoned`, so a learner who never came back no longer has a game "in progress" for ever.
- **Fixed 2026-10-06: the daily cap holds under concurrency.** Counting today's paid games and claiming the next slot happen under a per-learner application lock in the transaction that marks the session `Finished`, so two games finished at once cannot both take the last slot.
- **Fixed 2026-10-06: `Gamification.GameSessions` has a retention purge.** Sessions older than `Gamification:GameSessionRetentionDays` (default 365, 0 = keep) are deleted by the same sweep, in batches; paid Sparks are kept in the wallet.
- **Fixed 2026-10-06: the local fallback reads the game history and the lab.** `LocalGameRules` never offers the game just played when another fits, and prefers a circuit game when there is a relevant lab error.
- The home recommendation rules (`HomeRecommendationRules`) do not use game history. Only the game recommendation does.
- The local fallback looks only at the most recent game. It does not balance game types over a longer history, which is the AI's job when it is reachable.
- Related: [Circuit lab errors](circuit-lab-errors.md), [AI assessment seam](ai-assessment-seam.md), [AI spend](ai-spend.md), [Tutoring history and retention](tutoring-history-and-retention.md), [Content import](content-import.md).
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
# Level skip rule

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase 2: the Level Skip challenge draws only from published lessons of the chapter, and is offered only when they supply the full question count.

## Why

The level-skip challenge lets a learner who already knows a level (or a chapter, on a university subject) prove it once instead of sitting through every lesson. It owns no questions. It samples the level's own lesson quizzes, so it tests exactly what the level teaches.

Two gaps had to be closed:

- **Drafts.** With imports creating whole chapters as drafts (see [Content import](content-import.md)), the challenge must never ask about a lesson students cannot see.
- **Short papers.** A chapter whose published lessons hold only three answerable questions would have produced a three-question "skip". Passing three questions is not evidence that someone knows a chapter.

The approved rule: draw **only** from published lessons, and offer the challenge **only** when they can fill the whole paper (`LevelSkipQuestionCount`, 10 by default). Otherwise it is not available.

## Who can do what

| Action | Learner (role `Child`, either account type) | Parent | University admin | Platform admin |
|---|---|---|---|---|
| See status, start, submit (`/api/level-skip/*`) | yes | 403 | 403 | 403 |
| Create or activate the level's LevelSkip quiz and the lesson quizzes it samples | no | no | own university's chapters and lessons (see [University admin quizzes](university-admin-quizzes.md)) | yes |
| Publish the lessons the challenge samples | no | no | own university | yes |

## How it works

1. **Status.** `GET /api/level-skip/{levelId}` (`LevelSkipService.GetStatusAsync`) returns one of:
   - `Unavailable`, with `unavailableReason` (`LevelSkipUnavailableReasons`), checked in this order:
     - `NoQuiz`: there is no active `LevelSkip` quiz for the level;
     - `NoPublishedLessons`: no lesson of the level is visible to this learner;
     - `NotEnoughQuestions`: the engine cannot build a full paper. `availableQuestions` and `requiredQuestions` then say how far off it is ("7 of 10");
   - `Passed` when an earlier completed run kept its hearts **and** reached `LevelSkipPassPercentage`;
   - `InProgress` when an open, unexpired run exists;
   - `Available` otherwise, with `questionCount`.

   It always reports the terms: `timeLimitSeconds`, `hearts` and `passPercentage`. The three reason fields are absent for every status but `Unavailable`. The numbers come from the same sampling as the start (`LevelSkipEngine.BuildPaperAsync`, returning a `LevelSkipPaper`), so the status and the start never disagree.
2. **Start.** `POST /api/level-skip/{levelId}/start` finds the active quiz (404 if none) and calls `QuizAttemptService.StartAsync`. That resumes an open run, or calls `StartLevelSkipAttemptAsync`, which asks the engine for the questions.
3. **Selection** (`LevelSkipEngine.SelectQuestionIdsAsync`):
   1. **Lessons.** `ILessonAvailability.GetPublishedLessonsAsync(levelId, learnerId)` returns the lessons **visible to this learner**, in teaching order: published, subject not Draft, university Active, reference not Draft, and — when the chapter is archived — only if they started it (see [Draft publishing](draft-publishing-and-visibility.md)). Draft and hidden lessons never enter the pool.
   2. **Quizzes.** For each of those lessons, the newest active `LessonQuiz`.
   3. **Questions.** Only questions that are active, are not `Essay`, and have at least one correct option.
   4. **Rotation.** The number of finished earlier runs this learner has on this level.
   5. **Sampling.** `TakeRoundRobin(pools, required, rotation)` takes one question from each lesson in turn, so knowing only lesson one is not enough. A retake starts one question further into each lesson, so it is a different paper.
   6. **The rule.** If fewer than `EffectiveLevelSkipQuestionCount` questions were selected, the engine returns an **empty list**: "not available", exactly as if there were no questions at all.
4. **Refusal.** On an empty list, `StartLevelSkipAttemptAsync` throws a `BusinessRuleException`, which becomes a 400:

   `"اختبار تخطي المستوى رقم {level} غير متاح حاليًا: أسئلة الدروس المنشورة في المستوى أقل من {N} سؤال"`

   Here `N` is the effective question count. `GetStatusAsync` reports the same situation as `Unavailable`.
5. **Passing.** On submit, the verdict needs hearts left **and** the pass percentage.
   - A pass records a chapter completion with `CompletedVia = quiz`.
   - It then marks complete the level's lessons **visible to learners** (`CreditSkippedLevelLessonsAsync`) and reports the count as `lessonsCompleted`.
   - Draft lessons are not credited.

## API

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md).

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/level-skip/{levelId}` | role `Child` | Status and terms: `Available`, `InProgress`, `Passed` or `Unavailable`. When `Unavailable`: `unavailableReason` (`NoQuiz` \| `NoPublishedLessons` \| `NotEnoughQuestions`), and for `NotEnoughQuestions` also `availableQuestions` and `requiredQuestions`. |
| POST | `/api/level-skip/{levelId}/start` | role `Child` | Start or resume. 400 when the full paper cannot be built; 404 when the level has no active level-skip quiz. |
| POST | `/api/quiz-attempts/{attemptId}/submit` | any signed-in user (the attempt's owner) | Submit; the result carries `levelSkip`. |
| POST | `/api/quiz-attempts` (body with a LevelSkip `quizId`) | any signed-in user | Takes the same path and applies the same rule. The app should use `/api/level-skip/{levelId}/start`. |

## Data

This rule adds no migration. It reads:

- **`Assessment.Quizzes`:** `QuizType = 'LevelSkip'`, `LevelId`, `IsActive`, with at most one active per level (`UQ_Quizzes_OneActiveLevelSkipPerLevel`, from [`003_draft_quizzes_level_skip_essay_fallback.sql`](../../db/migrations/003_draft_quizzes_level_skip_essay_fallback.sql)). Also the `LessonQuiz` rows.
- **`Assessment.Questions` and `QuestionOptions`.**
- **`Assessment.QuizAttempts`,** for the rotation and the status.
- **`LearningContent.Lessons.Status` / `IsPublished`** and the subject, reference and university statuses, from [`011_university_structure.sql`](../../db/migrations/011_university_structure.sql), through `LearnerVisibility`.

## Configuration

| Setting key | Default | Meaning |
|---|---|---|
| `Assessment:LevelSkipQuestionCount` | 10 | Questions in one challenge, and the minimum the published lessons must supply. Clamped to 3–50 (`EffectiveLevelSkipQuestionCount`). |
| `Assessment:LevelSkipTimeLimitSeconds` | 180 | Clock for the whole run. Clamped to 30–3600. |
| `Assessment:LevelSkipHearts` | 3 | Wrong answers allowed before the run is lost. Clamped to 1–10. |
| `Assessment:LevelSkipPassPercentage` | 80 | Points needed to pass. Clamped to 1–100. |
| `Gamification:LevelSkipPassedSparks` | 25 | Reward for a pass (Gamification module). |

## Rules and edge cases

- **The threshold is all or nothing.** Nine available questions with a count of 10 means no challenge, not a nine-question challenge.
- **Hiding a lesson can make the challenge unavailable** if its questions were needed to reach the count. A run that is already open (`InProgress`) keeps the questions it was started with.
- **An archived chapter is offered only to the learners who started it.** For anyone else its lessons are not visible, so the status is `NoPublishedLessons` and nothing is sampled or credited. A learner who started it can still skip the rest of it.
- **Essays are never sampled,** because they cannot be graded against the clock. Neither is a question without a correct option.
- **A failed challenge can be taken again at once.** `previousAttemptId` is refused (`"اختبار تخطي المستوى لا تتم إعادته"`), so each try is a new run with a rotated sample.
- **The status endpoint finds the level** through `ILevelCatalog.GetLevelsInOrderAsync`, which lists every level, not only visible ones. A draft-only chapter therefore answers 200 `Unavailable`, not 404.

## Tests

- `Tests/Assessment.Tests/LevelSkipTests.cs`:
  - the round-robin sampling: `Questions_AreSpreadAcrossLessons_NotTakenLessonByLesson`, `ARetake_DrawsADifferentPaper`, `ARotation_LargerThanAPool_Wraps`, `AskingForMoreThanExists_ReturnsEverythingOnce`, `UnevenLessons_DoNotStallOnTheShortOne`, `NoPools_YieldNothing`;
  - the timed and hearts rules;
  - `MisconfiguredValues_AreClamped`;
  - `Defaults_AreTenQuestionsThreeMinutesThreeHearts`.
- `Tests/Assessment.Tests/LevelSkipTests.cs`, `LevelSkipStatusShapeTests`: `NotEnoughQuestions` serializes with `availableQuestions` and `requiredQuestions`; an available challenge carries none of the reason fields; an empty paper remembers what it needed.
- `Tests/Assessment.Tests/ApiDesignTests.cs` covers the `levelSkip` quiz-type spelling.
- `Tests/Integration.Tests/KnownLimitsContentTests.cs`, `TheLevelSkipChallengeNeedsAFullPaperFromPublishedLessons_AndSaysWhyNot` (real HTTP and SQL Server, `LevelSkipQuestionCount = 5`): `NoQuiz`, then `NoPublishedLessons`, then — with 3 questions in a published lesson and 3 in a draft — `NotEnoughQuestions` with 3 of 5 and a 400 on start; publishing the draft makes it `Available` with 5, the run draws from both lessons in turn, and the status becomes `InProgress`.
- `KnownLimitsContentTests.AnArchivedChapterIsGoneForNewcomers_AndStaysWholeForTheLearnersWhoStartedIt` checks `NoPublishedLessons` for a newcomer on an archived chapter, and `NotEnoughQuestions` for the learner who started it.

## Known limits and next steps

- **Fixed 2026-10-06: the rule is tested end to end.** `KnownLimitsContentTests.TheLevelSkipChallengeNeedsAFullPaperFromPublishedLessons_AndSaysWhyNot` builds a chapter with a draft lesson and too few published questions, asserts `Unavailable` and the 400, then publishes enough and asserts `Available` and a full, round-robin paper.
- **Fixed 2026-10-05:** the Swagger example on `POST /api/level-skip/{levelId}/start` now shows the current "fewer than N questions" message.
- **Fixed 2026-10-05: University admins create level-skip quizzes** for their own university's chapters, and the lesson quizzes it samples, since the University-admin quiz work (see [University admin quizzes](university-admin-quizzes.md)).
- **Fixed 2026-10-06: the status says why it is `Unavailable`.** `unavailableReason` is `NoQuiz`, `NoPublishedLessons` or `NotEnoughQuestions`, and the last comes with `availableQuestions` and `requiredQuestions` ("7 of 10").
- The status endpoint is for learners (role `Child`). An author who wants to know why a chapter has no challenge has to ask as a learner account; there is no admin view of the reason yet.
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
# Feature Documentation

One document per feature. Each one answers the same questions in the same order, so you can jump straight to the part you need: **Why**, **Who can do what**, **How it works**, **API**, **Data**, **Configuration**, **Rules and edge cases**, **Tests**, and **Known limits and next steps**.

**Owner of every feature:** Eng. Basmala Adel Mohamed.

## University track (University/Child spec, phases 1–2)

| Feature | In one line |
|---|---|
| [Account types](account-types.md) | A learner is a Child or a University Student, chosen once at first sign-in. Only an admin can change it. |
| [University structure](university-structure.md) | University → Faculty → Year → Department → Subject → Reference → Chapter → Lesson, with Platform and University admins. |
| [Draft publishing and visibility](draft-publishing-and-visibility.md) | Draft → Published → Hidden. One definition of "visible to learners", used everywhere. Progress is never lost. |
| [Protected media](protected-media.md) | Uploaded files are served behind login, never from `wwwroot`. File types come from the bytes. |
| [Content import](content-import.md) | PDF, ZIP or folder → checked → read (Arabic order rebuilt, scanned pages OCR'd) → matched → editable preview and split-screen → approved as Drafts. Resumable uploads, AI-suggested questions, quiz retry. |
| [Google Drive import](google-drive-import.md) | An admin shares a Drive folder with the platform's service account. Changes are checked on demand (or daily, or fully automatically) and arrive as new Drafts or as updates. |
| [University admin quizzes](university-admin-quizzes.md) | University admins review, edit and activate their own university's lesson and chapter quizzes, imported ones included. |
| [Level skip rule](level-skip-rule.md) | The skip challenge uses only published lessons, and needs the full question count. |

## AI and learning signals (proposal phases A, B, C)

| Feature | In one line |
|---|---|
| [AI routing and Pro mode](ai-routing-and-pro-mode.md) | Each audience has its own AI route: children get FastAPI with Gemini behind it; university students get Gemini only, or their own Claude/OpenAI/Gemini key. |
| [AI verify-and-fix](ai-verify-and-fix.md) | Every model answer is checked; a broken one gets one corrective turn before the next path is tried. |
| [AI assessment seam](ai-assessment-seam.md) | Hints and essay grading through the routed AI paths, each with its own circuit breaker and timeout. |
| [AI spend](ai-spend.md) | AI usage per day, provider, feature and model, rolled up into months after six months. No learner ids. Free models cost exactly $0. |
| [Tutoring history and retention](tutoring-history-and-retention.md) | Learners reopen their conversations. Transcripts are purged after a retention period. |
| [Game sessions](game-sessions.md) | Games started and finished on the server. The history feeds the tutor and the recommendations. |
| [Circuit lab errors](circuit-lab-errors.md) | A server-side catalogue of circuit error codes. Recent lab mistakes feed hints and recommendations. |

## Keeping the design honest

| Feature | In one line |
|---|---|
| [Architecture fitness tests](architecture-fitness-tests.md) | Module boundaries, endpoint security, EF-model-vs-schema, migrations, settings and code hygiene, checked on every build. |
| [Database from scratch](../../db/schema/README.md) | The whole VoltDB as plain `CREATE` statements (no `ALTER`), proven identical to what the migrations build. |

## Where else to look

- [Frontend API reference](../FRONTEND_API.md): request and response payloads for every endpoint.
- [AI service integration contract](../AI_INTEGRATION_CONTRACT.md): what the FastAPI AI service receives and returns.
- [Backend architecture](../BACKEND_ARCHITECTURE.md): modules, flows, migrations, workers and configuration.
- [README](../../README.md): the overview, design decisions, and how to run the tests.

## Writing a new feature doc

Copy this skeleton. Keep it concrete: real endpoints, real setting names, real test files. If something is not decided yet, say so under *Known limits*; never guess.

```markdown
# <Feature name>

> **Status:** Implemented | In progress | Planned · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** YYYY-MM-DD
> **Spec:** <the part of the spec it implements>

## Why
## Who can do what
## How it works
## API
## Data
## Configuration
## Rules and edge cases
## Tests
## Known limits and next steps
```
# Tutoring History and Retention

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** Phase C (transcript retention, conversation history) of the 2026-09-28 AI-seam proposal

## Why

Two gaps existed:

- **Learners could not look back.** A tutoring dialogue could be started, answered and ended, but a finished one could not be reopened. The only read was `GET /api/tutoring/conversations/active`.
- **The promised purge did not exist.** Migration 005 documented a 90-day transcript purge, but nothing ran it. `Tutoring.TutorConversationTurns.ChildAnswer` is the only place this database stores a child's own free text, so keeping it forever by accident was a privacy problem.

Learners can now list and reread their own dialogues. A background worker deletes finished transcripts after a configurable retention period, and deletes old circuit attempts too.

## Who can do what

| Actor | Can |
|---|---|
| Signed-in learner | List their own dialogues and read any one of them, turn by turn. Delete one of their dialogues, or all their tutoring history (dialogues and circuit attempts), at once. Another learner's dialogue is a 404, the same as a missing one. |
| Admin | No read access to transcripts. No admin endpoint exposes them. |
| Background worker | Retire idle dialogues and purge expired transcripts and circuit attempts. |

## How it works

### Reading history (`TutoringBL/Services/TutorService.cs`)

- `ListConversationsAsync` first retires this learner's idle dialogues. An `Active` dialogue untouched for `Tutoring:ConversationIdleTimeoutMinutes` becomes `Abandoned`, its `PendingQuestion` is cleared, and `CompletedAt` is set to now. That way a thread the learner walked away from shows as `Abandoned`, not `Active`. The method then pages the learner's dialogues, newest `StartedAt` first (then by id).
- Each item carries `deletesAt = CompletedAt + retention days`. It is absent while the dialogue is `Active`, and absent when retention is 0. The page carries `retentionDays`.
- `GetConversationAsync` also retires idle dialogues first. It then loads one dialogue **filtered by owner** (`Id` and `UserId`) with its turns, oldest first. `pendingQuestion` is returned only while the dialogue is `Active`.
- Neither read calls the AI or spends quota.

### Deleting your own history (`TutoringBL/Services/TutoringHistoryService.cs`)

The learner does not have to wait for the purge:

- `DeleteConversationAsync` deletes one dialogue, **filtered by owner in the statement itself** (`Id` and `UserId`), Active or not. Its turns go with it (`ON DELETE CASCADE`, migration 005). Someone else's dialogue, a missing one or one already purged is a 404 with the same message (`"الحوار رقم {id} غير موجود"`), so an id never confirms that it exists. After deleting the Active dialogue, the next `POST /conversations` simply starts a new one.
- `DeleteAllAsync` deletes every dialogue of the learner (with their turns) and every circuit attempt (with its faults, `ON DELETE CASCADE` from migration 015) **in one transaction**, so the learner never sees half a deletion. With nothing to delete it answers 200 with zero counts.
- Both answer `{ conversationsDeleted, circuitAttemptsDeleted }` and write one Information log line with the learner id and the counts — never the deleted text.
- Not deleted, on purpose: the learner's AI quota counters (`AiUsageCounters`: deleting them would hand back today's allowance), the spend totals (`AiSpend`, which hold no learner id), and game sessions (Gamification's, not tutoring history).

### Purging (`TutoringBL/Services/TutoringRetentionService.cs`, `ElectroWorld/BackgroundJobs/TutoringRetentionWorker.cs`)

The worker runs one sweep at startup, then one every `Tutoring:RetentionSweepIntervalMinutes`. A failed sweep is logged and retried at the next tick. Each sweep runs three steps in order:

1. **Retire idle dialogues for everyone**, not only for learners who open the app again. Without this, a dialogue whose learner never came back would stay `Active` forever, and an `Active` dialogue is never purged.
2. **Purge transcripts.** This deletes dialogues that are not `Active`, have `CompletedAt` set, and have `CompletedAt` older than `Tutoring:TranscriptRetentionDays`. Their turns go with them (`ON DELETE CASCADE` from migration 005).
3. **Purge circuit attempts** older than `Tutoring:CircuitAttemptRetentionDays` (`Tutoring.CircuitAttempts`, see [Circuit lab errors](circuit-lab-errors.md)).

Each delete runs in batches of `Tutoring:RetentionBatchSize` rows, oldest id first. A step does at most 50 batches per run; whatever is left goes in the next run. Small batches keep locks short, so a sweep does not block a live dialogue. Several instances can sweep at once: each statement matches only rows that are still eligible.

If `TranscriptRetentionDays` is 0, the worker logs a warning at startup that transcripts are kept indefinitely.

## API

| Method | Path | Who | Purpose |
|---|---|---|---|
| GET | `/api/tutoring/conversations?page=1&pageSize=20` | Signed-in learner (own only) | Past dialogues, newest first. `pageSize` 1–50, default 20. Each item has `deletesAt`, and the page has `retentionDays`. |
| GET | `/api/tutoring/conversations/{conversationId}` | Signed-in learner (own only) | One dialogue: the summary, `pendingQuestion` (when Active), and `turns[]` (`turnNumber`, `question`, `answer`, `feedback`, `answerEvaluation`, `nextQuestion`, `conceptUnderstood`, `isFallback`, `createdAt`). 404 when it is not yours or has been purged. |
| DELETE | `/api/tutoring/conversations/{conversationId}` | Signed-in learner (own only) | Delete one dialogue and its turns now. 200 `{ conversationsDeleted: 1, circuitAttemptsDeleted: 0 }`; 404 when it is not yours, missing or already deleted. |
| DELETE | `/api/tutoring/history` | Signed-in learner (own only) | Delete all your dialogues (with turns) and circuit attempts (with faults) now. Always 200 `{ conversationsDeleted, circuitAttemptsDeleted }`. |

Payloads: see [docs/FRONTEND_API.md](../FRONTEND_API.md). The Swagger examples on `TutoringController.ListConversations` / `GetConversation` show the same shapes.

The existing dialogue endpoints (`POST /conversations`, `.../answer`, `.../end`, `GET /conversations/active`) are unchanged.

## Data

- `Tutoring.TutorConversations` and `Tutoring.TutorConversationTurns` (migration `005_TutoringSchema.sql`). The history list uses `IX_TutorConversations_UserId_StartedAt`. `TutorConversationTurns.TutorConversationId` cascades on delete.
- `db/migrations/008_ai_spend_circuit_attempts_retention.sql`, Part 3, adds `IX_TutorConversations_CompletedAt ON (CompletedAt) INCLUDE (Status) WHERE CompletedAt IS NOT NULL` for the purge. `CompletedAt IS NOT NULL` means exactly "not Active" (`CK_TutorConversations_CompletedMatchesStatus`), so active dialogues stay out of the index.
- Part 2 of the same migration creates `Tutoring.CircuitAttempts` with `IX_CircuitAttempts_CreatedAt` for the circuit-attempt purge.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Tutoring:TranscriptRetentionDays` | `90` | Days after `CompletedAt` before a finished or abandoned dialogue is deleted. **0 = never** (warning logged). Negative values count as 0. 1–6 is raised to 7, and the maximum is 3650. |
| `Tutoring:CircuitAttemptRetentionDays` | `180` | Days a circuit attempt is kept. Same rules: 0 = never, minimum 7, maximum 3650. |
| `Tutoring:RetentionSweepIntervalMinutes` | `360` (15–1440) | How often the sweep runs. |
| `Tutoring:RetentionBatchSize` | `1000` (100–5000) | Rows per delete statement. |
| `Tutoring:ConversationIdleTimeoutMinutes` | `120` (5–1440) | When an untouched `Active` dialogue counts as abandoned. |

## Rules and edge cases

- An `Active` dialogue is never purged, however old. Idle ones are retired first and then age out from their new `CompletedAt`, so the clock starts when the dialogue was retired, not when it started.
- `deletesAt` is the earliest deletion time. The row actually goes at the first sweep after it, up to one sweep interval later (6 h by default).
- A purged dialogue reads as 404, exactly like someone else's. The learner gets no "deleted" state.
- Changing `TranscriptRetentionDays` changes `deletesAt` on every item at once, because the value is computed when the history is read, not stored.
- Opening the history retires the learner's idle dialogue. A learner returning after the idle timeout therefore finds the old thread `Abandoned`, which is the same rule `POST /conversations` already applies.
- A learner's own deletion is immediate and cannot be undone. Deleting all history also clears what the tutor and the home cards knew of their lab mistakes (the circuit attempts), so recommendations start again from their quizzes and lessons only.

## Tests

- `Tests/Tutoring.Tests/PhaseBAndCTests.cs`: `RetentionDaysAreClampedButZeroMeansNever` (0 → 0, −5 → 0, 1 → 7, 90 → 90).
- `Tests/Integration.Tests/SchemaAndAiPhaseTests.cs` (real SQL Server; needs `VOLT_TEST_SQL`):
  - `RetentionPurgesOldTranscriptsWithTheirTurns_RetiresIdleOnes_AndNeverTouchesActive`: old finished dialogues and their turns are deleted, recent ones are kept, a forgotten Active one is retired, and old circuit attempts are purged.
  - `HistoryListsOnlyTheLearnersOwnDialogues_AndATranscriptIsOwnerOnly`: own items only; `deletesAt` = `CompletedAt` + 90 days; turns in order; someone else's id throws `KeyNotFoundException` (404).
- `Tests/Integration.Tests/KnownLimitsActivityTests.cs`, `ALearnerDeletesTheirOwnDialogue_OrAllTheirTutoringHistory_AndNobodyElses` (real HTTP): deleting another learner's dialogue is 404 and it survives; deleting one's own removes it and its turns (then 404 to read or delete again); deleting all history removes the remaining dialogues (the Active one too) and the circuit attempts with their faults, leaves the other learner's untouched, and answers zero counts when repeated.

## Known limits and next steps

- **Fixed 2026-10-06: a learner can delete their own transcripts.** `DELETE /api/tutoring/conversations/{id}` deletes one dialogue, `DELETE /api/tutoring/history` deletes all their dialogues and circuit attempts; owner only, 404 otherwise.
- **Not fixed: deletion on account deletion or at a parent's request.** There is still no account-deletion feature to hook into, and a parent acting for a child needs a verified parent–child link and a decision on who may ask; neither exists in this codebase. `TutoringHistoryService.DeleteAllAsync` is the call such a feature would make.
- **Not fixed, by design: there is no admin or support view of transcripts.** Support cannot inspect a reported dialogue. Opening children's words to staff is a privacy decision, not a code change.
- **Not fixed: the retention period is global.** It cannot differ per audience (child vs university student). Nobody has decided a different period for either audience; the setting can be split when someone does.
- **Not fixed: purges and self-service deletions are not audited beyond a log line** (ids and counts only). An audit table of deletions would itself be a record of the learner's activity, which is what the deletion is for.
- **Fixed 2026-10-06: `Gamification.GameSessions` has its own retention** (`Gamification:GameSessionRetentionDays`, see [Game sessions](game-sessions.md)). `Tutoring.AiSpend` holds no learner ids; the retention worker rolls its old daily rows up into monthly totals (`AiSpendStore.RollUpOldDailyRowsAsync`, migration 016).
- Related: [AI assessment seam](ai-assessment-seam.md), [Circuit lab errors](circuit-lab-errors.md), [Content import](content-import.md).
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
