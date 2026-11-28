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
