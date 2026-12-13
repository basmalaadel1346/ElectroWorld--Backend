# ElectroWorld backend — business flows

**Purpose.** This document describes, process by process, what the ElectroWorld backend actually does: who can trigger each flow, what must be true first, the steps the code takes, the rules it enforces, and every outcome a client can observe. It is written from the code (the source of truth). Code is referenced as file path plus class/method, never by line number.

**Audience.** Product owner, backend and Flutter developers, QA, and whoever operates the AI provider.

**Companion documents.**

- [docs/FRONTEND_API.md](FRONTEND_API.md) — exact request/response shapes, headers and status codes per endpoint.
- [docs/AI_INTEGRATION_CONTRACT.md](AI_INTEGRATION_CONTRACT.md) — the AI contract (version `"2"`): hint, hints and essay-evaluation requests and responses.
- [docs/features/](features/README.md) — one document per recent feature, with its API, data, configuration, tests and known limits. This document describes each flow and links to the feature document for the detail.

When this document and the code disagree, the code wins.

## Changelog — 2026-10-06

What changed in the backend since the 2026-10-05 revision, and where it is described:

| Area | Change | Where |
|---|---|---|
| Users | **Account types, round two** (migration 013): every change is kept in `Users.AccountTypeChanges`, in the same transaction as the change; a type change ends the current enrolment of the other type (nothing deleted, and the read path heals itself); the override needs a reason of at most 500 characters and loses a simultaneous change with a 409; the Platform admin gets the type history and a filtered user list; Child ages are 6–15, and an age gap between the types stops the application at start-up. | [Choosing the account type (once)](#choosing-the-account-type-once), [Account type override by a Platform admin](#account-type-override-by-a-platform-admin), [Account type history and the user list](#account-type-history-and-the-user-list-platform-admin) |
| Users | **Security fix**: the password-reset code comes from `RandomNumberGenerator` and is never written to the console; it is logged only with `Users:LogResetCodeWhenEmailFails` (Development only). | [Password reset](#password-reset-forgot-password--verify-otp--reset) |
| Users | **Pro mode** (migration 016): a learner adds their own Claude, OpenAI or Gemini key for some AI tasks; checked locally and then with one call before it is saved, stored encrypted (Data Protection, persisted key ring), never returned, tried first. | [Pro mode: a learner's own AI keys](#pro-mode-a-learners-own-ai-keys) |
| Content | **Content import, second round** (migration 017): Arabic pages rebuilt in reading order, scanned pages read by OCR, questions generated from the text and grounded in it, the quiz step retried safely (import key, migration 014), unanswered questions listed, resumable chunked uploads, `Import:StuckProcessingMinutes`. | [Content import](#content-import-pdf-zip-or-folder--drafts) |
| Content | **Google Drive folders** (migration 017): connect a folder (ownership proved with a Google ID token), check for changes, import them, update modes `AddDrafts` / `Overwrite`, manual or automatic sync with a daily notification; scheduled sync re-checks the connecting admin's rights. | [Google Drive folders](#google-drive-folders-connect-check-import-sync) |
| Content | **Learner-aware archived chapters**: an archived chapter stays, with its lessons, quiz and images, for the learners who started it and disappears for everyone else; `ILessonAvailability.IsPublishedAsync` is content-only, `IsVisibleToAsync` is new, and the lesson lists and lesson material need the learner. | [Learner visibility](#learner-visibility-one-definition), [Lesson lifecycle](#lesson-lifecycle-draft-published-hidden-and-quiz-gating) |
| Content | **Bulk publish** of a chapter's (or one reference's) Draft lessons, Hidden lessons left alone. | [Lesson lifecycle](#lesson-lifecycle-draft-published-hidden-and-quiz-gating) |
| Content | **Protected lesson images**: a lesson's image is served only to someone who may open that lesson (migration 018 index). The admin subject list is one query. | [Protected media](#protected-media-serving-uploads-behind-login), [University structure administration](#university-structure-administration) |
| Assessment | **University admins author their own university's quizzes**: quizzes, questions and options open to both kinds of admin, scoped through `IContentScope`, 404 outside; categories and topics readable by both, writable by the Platform admin. | [Quiz authoring scope for University admins](#quiz-authoring-scope-for-university-admins), [Assessment category and topic authoring](#assessment-category-and-topic-authoring) |
| Assessment | Hints and essays follow the **AI route of the learner's audience** (replacing the FastAPI-or-Claude switch), with a learner's own key first and its own deadline, and a leaking hint or off-scale grade passed to the next path. | [AI hints and essays: the routed assessment seam](#ai-hints-and-essays-the-routed-assessment-seam) |
| Assessment | Level skip says **why** it is unavailable (`unavailableReason`, `availableQuestions`, `requiredQuestions`). | [Level-skip challenge](#level-skip-challenge) |
| Tutoring | **AI routing per audience**: children FastAPI → Gemini, university students Gemini only (rules in code), a learner's own key first; any number of paths through one chain policy; one breaker per seam and path (and per learner key); the caller travels in `AiCaller`; the admin status lists every seam × audience × path. | [6.1](#61-routes-per-audience-behind-one-interface) to [6.3](#63-the-circuit-breakers) |
| Tutoring | **Gemini, learner keys and verify-and-fix**: model connections for Claude, Gemini and OpenAI behind one interface; every direct reply is verified and sent back once with its problems before the route moves on. | [6.4](#64-the-direct-paths-and-verify-and-fix) |
| Tutoring | **AI spend**: providers `FastApi`, `Direct`, `Gemini`, `UserKey` (anything else dropped), learner keys at $0, free models priced at 0, daily rows rolled up into `Tutoring.AiSpendMonthly`, a monthly report (migration 016). | [6.8](#68-ai-spend-recording-flushing-and-the-report) |
| Tutoring | **Circuit lab v2** (migration 015): an admin-managed catalogue, one row per fault with its resolution, unknown codes counted, a validated concept, relevance-scored lab missions that name the fault, and admin views under `/api/admin/circuit-lab`. | [6.9](#69-circuit-hints-the-error-catalogue-and-circuit-attempts) to [6.11](#611-circuit-lab-administration) |
| Tutoring | A learner can **delete their tutoring history** (one dialogue, or everything); the local game choice avoids the game just played and prefers a circuit game after a relevant lab error; the child prompt covers 6–15. | [6.6](#66-conversation-history-list-and-transcript), [Recommendations always answer](#recommendations-always-answer), [6.5](#65-prompts-and-rules-engineering) |
| Gamification | **Game sessions**: stale sessions are closed and old ones purged by a sweep; the daily cap on paid games is atomic per learner (migration 018 indexes). | [Game sessions](#game-sessions-start-finish-history) |
| Cross-cutting | Every failure envelope carries a machine-readable **`code`** (with `HasLearners`, `Published`, `InUse` on refusals the client can act on); model-binding 400s and the 401/403 of the JWT handler use the envelope too. | [Response shapes](#response-shapes), [Result codes and HTTP status](#result-codes-and-http-status) |
| Cross-cutting | `AiCallerMiddleware`; new workers `GameSessionSweepWorker` and `DriveSyncWorker`, `AiRoutingStartupValidator`; the `driveChangesDetected` real-time event; who receives learner data now that Gemini and learners' keys are in the routes. | [Request pipeline](#request-pipeline-and-authentication), [Background work and real-time updates](#background-work-and-real-time-updates), [Sending data to a third party](#sending-data-to-a-third-party) |
| Cross-cutting | Migrations 013–018; `db/schema`, the whole database as plain CREATE statements proven identical to the migrations; the architecture fitness tests. | [Database migrations 013–018](#database-migrations-013018), [db/schema](#the-whole-database-as-plain-create-statements-dbschema), [Architecture fitness tests](#architecture-fitness-tests) |
| Configuration | New `Ai:Routing`, `Ai:Gemini`, `Ai:UserKeys`, `Ai:VerifyFix`, `Ai:Import`, `GoogleDrive`, `DataProtection`; new `Import`, `Tutoring`, `Gamification` and `Ai:Assessment` keys; `Ai:Provider`, `Ai:Assessment:Provider` and `Ai:Assessment:EnableAutomaticFailover` removed; `Users:ChildMaxAge` is 15. | [9. Configuration reference](#9-configuration-reference) |

## Changelog — 2026-10-05

What changed in the backend since the previous revision of this document, and where it is described:

| Area | Change | Where |
|---|---|---|
| Users | A learner chooses an **account type** (Child or University Student) once; only a Platform admin can change it. Age limits now depend on the account type (`Users:*`). | [Choosing the account type (once)](#choosing-the-account-type-once), [Account type override by a Platform admin](#account-type-override-by-a-platform-admin) |
| Users | New role **UniversityAdmin**, assigned to one university by a Platform admin (migration 010). | [University admins: assignment and removal](#university-admins-assignment-and-removal), [Roles](#roles) |
| Content | **University structure**: University → Faculty → Year → Department → Subject (a Track) → Reference → Chapter (a Level) → Lesson (migration 011). Nothing with students under it is deleted; an Archived university is closed to new content. | [University structure administration](#university-structure-administration), [The student's university catalogue and academic profile](#the-students-university-catalogue-and-academic-profile) |
| Content | **Admin scope**: a University admin sees only their university; anything outside it is a 404, never a 403. | [Admin scope (ContentAccess)](#admin-scope-contentaccess), [Admin scope: 404, never 403](#admin-scope-404-never-403) |
| Content | **Lesson states** Draft → Published → Hidden, one definition of what a learner may see, chapter **archive** instead of delete. Drafts no longer reach learners through any read. | [Learner visibility (one definition)](#learner-visibility-one-definition), [Lesson lifecycle (Draft, Published, Hidden) and quiz gating](#lesson-lifecycle-draft-published-hidden-and-quiz-gating), [Level management (create, update, archive, delete)](#level-management-create-update-archive-delete) |
| Content | A university chapter is completed by finishing **any one reference**. | [University chapters: one level, several references](#university-chapters-one-level-several-references) |
| Content | **Protected media**: uploads live outside `wwwroot` and are served only with a token; image types are read from the bytes. | [Media (image) upload and file lifecycle](#media-image-upload-and-file-lifecycle), [Protected media (serving uploads behind login)](#protected-media-serving-uploads-behind-login) |
| Content | **Content import** from PDF, ZIP or folder into an editable preview, approved as Drafts (migration 012). | [Content import (PDF, ZIP or folder → Drafts)](#content-import-pdf-zip-or-folder--drafts) |
| Assessment | Level Skip samples **published lessons only** and needs the full question count. | [Level-skip challenge](#level-skip-challenge) |
| Assessment | Hints and essay grading run over **two AI paths** (FastAPI or direct Claude) with failover, their own circuit breakers and a separate deadline for the primary path; the audience comes from the enrolment. (Replaced on 2026-10-06 by routes per audience.) | [AI hints and essays: the routed assessment seam](#ai-hints-and-essays-the-routed-assessment-seam) |
| Tutoring | Conversation **history and transcripts**, transcript and circuit-attempt **retention**, **AI spend** recording and report, the **circuit error catalogue** and lab errors, game history in the learner context (migration 008). | [6.6](#66-conversation-history-list-and-transcript) to [6.10](#610-what-the-recommendations-are-told) |
| Gamification | **Game sessions**: start, finish, history, Sparks within a daily cap and a minimum play time (migration 009). | [Game sessions (start, finish, history)](#game-sessions-start-finish-history) |
| Cross-cutting | `Result` codes map to HTTP statuses in one place; the `importStatusChanged` real-time event; four new background workers; migrations 008–012. | [Result codes and HTTP status](#result-codes-and-http-status), [Background work and real-time updates](#background-work-and-real-time-updates), [Database migrations 008–012](#database-migrations-008012) |
| Configuration | New sections `Users`, `Media`, `Import`, `Ai:Assessment`; new `Tutoring` and `Gamification` keys; `Ai:Direct:Model` now defaults to `claude-opus-5-5`. | [9. Configuration reference](#9-configuration-reference) |

## Table of contents

- [Changelog — 2026-10-06](#changelog--2026-10-06)
- [Changelog — 2026-10-05](#changelog--2026-10-05)
- [1. System at a glance](#1-system-at-a-glance)
  - [Modules and responsibilities](#modules-and-responsibilities)
  - [Roles](#roles)
  - [Learner journey](#learner-journey)
- [2. Glossary](#2-glossary)
- [3. Users module](#3-users-module)
  - [Guest access](#guest-access)
  - [Email registration (new account)](#email-registration-new-account)
  - [Guest → account upgrade (email or Google)](#guest--account-upgrade-email-or-google)
  - [Email login](#email-login)
  - [Google sign-in](#google-sign-in)
  - [Token issuance and session lifecycle (refresh rotation, logout)](#token-issuance-and-session-lifecycle-refresh-rotation-logout)
  - [Password reset (forgot password → verify OTP → reset)](#password-reset-forgot-password--verify-otp--reset)
  - [Age capture after sign-in](#age-capture-after-sign-in)
  - [Profile read and update](#profile-read-and-update)
  - [Choosing the account type (once)](#choosing-the-account-type-once)
  - [Account type override by a Platform admin](#account-type-override-by-a-platform-admin)
  - [Account type history and the user list (Platform admin)](#account-type-history-and-the-user-list-platform-admin)
  - [University admins: assignment and removal](#university-admins-assignment-and-removal)
  - [Pro mode: a learner's own AI keys](#pro-mode-a-learners-own-ai-keys)
  - [Roles, account status and parent–child links](#roles-account-status-and-parentchild-links)
- [4. Content module](#4-content-module)
  - [Admin scope (ContentAccess)](#admin-scope-contentaccess)
  - [Learner visibility (one definition)](#learner-visibility-one-definition)
  - [Browsing the learning catalogue (levels, lessons, lesson contents, content types)](#browsing-the-learning-catalogue-levels-lessons-lesson-contents-content-types)
  - [University structure administration](#university-structure-administration)
  - [The student's university catalogue and academic profile](#the-students-university-catalogue-and-academic-profile)
  - [Level management (create, update, archive, delete)](#level-management-create-update-archive-delete)
  - [Lesson management (create, update / move, delete)](#lesson-management-create-update--move-delete)
  - [Lesson lifecycle (Draft, Published, Hidden) and quiz gating](#lesson-lifecycle-draft-published-hidden-and-quiz-gating)
  - [Lesson content management (create, update, delete)](#lesson-content-management-create-update-delete)
  - [Lesson unlocking (the previous lesson's quiz)](#lesson-unlocking-the-previous-lessons-quiz)
  - [University chapters: one level, several references](#university-chapters-one-level-several-references)
  - [Skipping a chapter on the student's own word](#skipping-a-chapter-on-the-students-own-word)
  - [Reordering by swap (levels, lessons, lesson contents)](#reordering-by-swap-levels-lessons-lesson-contents)
  - [Reordering by absolute order](#reordering-by-absolute-order)
  - [Media (image) upload and file lifecycle](#media-image-upload-and-file-lifecycle)
  - [Protected media (serving uploads behind login)](#protected-media-serving-uploads-behind-login)
  - [Content import (PDF, ZIP or folder → Drafts)](#content-import-pdf-zip-or-folder--drafts)
  - [Google Drive folders (connect, check, import, sync)](#google-drive-folders-connect-check-import-sync)
- [5. Assessment module](#5-assessment-module)
  - [Quiz authoring (create, update, activate)](#quiz-authoring-create-update-activate)
  - [Quiz authoring scope for University admins](#quiz-authoring-scope-for-university-admins)
  - [Assessment category and topic authoring](#assessment-category-and-topic-authoring)
  - [Question authoring and activation (types, points, mandatory image descriptions)](#question-authoring-and-activation-types-points-mandatory-image-descriptions)
  - [Option authoring (choices, correct answer, images)](#option-authoring-choices-correct-answer-images)
  - [Lesson quiz preview](#lesson-quiz-preview)
  - [First-run placement test](#first-run-placement-test)
  - [Level-skip challenge](#level-skip-challenge)
  - [Quiz attempt start and resume (question snapshot)](#quiz-attempt-start-and-resume-question-snapshot)
  - [Quiz attempt submission (validation, grading with points, storage, statistics, concurrency)](#quiz-attempt-submission-validation-grading-with-points-storage-statistics-concurrency)
  - [Result recovery](#result-recovery)
  - [Abandoned-attempt expiry and sweeper](#abandoned-attempt-expiry-and-sweeper)
  - [Retry of wrong answers](#retry-of-wrong-answers)
  - [Hint button (escalating hints during an attempt)](#hint-button-escalating-hints-during-an-attempt)
  - [Post-submit hints for retry questions](#post-submit-hints-for-retry-questions)
  - [AI essay grading lifecycle](#ai-essay-grading-lifecycle)
  - [AI hints and essays: the routed assessment seam](#ai-hints-and-essays-the-routed-assessment-seam)
  - [User topic statistics](#user-topic-statistics)
- [6. Tutoring module](#6-tutoring-module)
  - [Why there is a module at all](#why-there-is-a-module-at-all)
  - [The failure contract](#the-failure-contract)
  - [The security boundary](#the-security-boundary)
  - [Output guarding](#output-guarding)
  - [Recommendations always answer](#recommendations-always-answer)
  - [6.1 Routes per audience behind one interface](#61-routes-per-audience-behind-one-interface)
  - [6.2 What moves to the next path, and what deliberately does not](#62-what-moves-to-the-next-path-and-what-deliberately-does-not)
  - [6.3 The circuit breakers](#63-the-circuit-breakers)
  - [6.4 The direct paths and verify-and-fix](#64-the-direct-paths-and-verify-and-fix)
  - [6.5 Prompts and rules engineering](#65-prompts-and-rules-engineering)
  - [6.6 Conversation history (list and transcript)](#66-conversation-history-list-and-transcript)
  - [6.7 Transcript and circuit-attempt retention](#67-transcript-and-circuit-attempt-retention)
  - [6.8 AI spend: recording, flushing and the report](#68-ai-spend-recording-flushing-and-the-report)
  - [6.9 Circuit hints: the error catalogue and circuit attempts](#69-circuit-hints-the-error-catalogue-and-circuit-attempts)
  - [6.10 What the recommendations are told](#610-what-the-recommendations-are-told)
  - [6.11 Circuit lab administration](#611-circuit-lab-administration)
- [7. Gamification module](#7-gamification-module)
  - [Sparks and how they are earned](#sparks-and-how-they-are-earned)
  - [Streaks and streak freezes](#streaks-and-streak-freezes)
  - [The shop](#the-shop)
  - [Game sessions (start, finish, history)](#game-sessions-start-finish-history)
- [8. Cross-cutting rules](#8-cross-cutting-rules)
  - [Request pipeline and authentication](#request-pipeline-and-authentication)
  - [Response shapes](#response-shapes)
  - [Error model](#error-model)
  - [Result codes and HTTP status](#result-codes-and-http-status)
  - [Ownership and privacy](#ownership-and-privacy)
  - [Admin scope: 404, never 403](#admin-scope-404-never-403)
  - [What a child never sees](#what-a-child-never-sees)
  - [Localization](#localization)
  - [Concurrency and idempotency](#concurrency-and-idempotency)
  - [AI call budgets](#ai-call-budgets)
  - [Sending data to a third party](#sending-data-to-a-third-party)
  - [Background work and real-time updates](#background-work-and-real-time-updates)
  - [Response caching](#response-caching)
  - [Database migrations 008–012](#database-migrations-008012)
  - [Database migrations 013–018](#database-migrations-013018)
  - [The whole database as plain CREATE statements (db/schema)](#the-whole-database-as-plain-create-statements-dbschema)
  - [Architecture fitness tests](#architecture-fitness-tests)
- [9. Configuration reference](#9-configuration-reference)
  - [Users:*](#users)
  - [DataProtection:*](#dataprotection)
  - [Media:*](#media)
  - [Import:*](#import)
  - [GoogleDrive:*](#googledrive)
  - [Assessment:*](#assessment)
  - [Gamification:*](#gamification)
  - [Tutoring:*](#tutoring)
  - [Ai:*](#ai)
  - [Ai:Routing:*](#airouting)
  - [Ai:Gemini:*](#aigemini)
  - [Ai:UserKeys:*](#aiuserkeys)
  - [Ai:VerifyFix:*](#aiverifyfix)
  - [Ai:Import:*](#aiimport)
  - [Ai:Direct:*](#aidirect)
  - [Ai:Assessment:*](#aiassessment)

---

## 1. System at a glance

### Modules and responsibilities

ElectroWorld is an ASP.NET Core 8 modular monolith. One host process runs every module against SQL Server.

| Module | Projects | Responsibility |
|---|---|---|
| Host | `ElectroWorld` | Controllers, `ExceptionMiddleware`, JWT authentication, `AiCallerMiddleware` (who an AI call is for), the persisted Data Protection key ring (`DataProtection:KeysPath`), Swagger (`ElectroWorld/Swagger/*`), static files (never under `/uploads`), the authenticated media endpoint `/uploads/...` (`ProtectedMediaController`), output caching, the `Result` → HTTP mapping (`ElectroWorld/Api/ResultResponses.cs`), the SignalR hub `/hubs/learner`, hosted background services (see [Background work and real-time updates](#background-work-and-real-time-updates)) |
| Users | `UsersBL`, `UsersDA`, `Shared/Users` | Guest accounts, email/Google sign-in, refresh-token rotation, password reset by OTP, profile and age, roles; the account type (Child or University Student, chosen once), its change history and the Platform admin's user list; University admin assignments; learners' own AI keys (Pro mode), encrypted |
| Content | `ContentBL`, `ContentDA` | Learning tracks and learner enrolments; ordered levels (chapters), lessons (Draft / Published / Hidden) and lesson content blocks; the university structure (universities, faculties, years, departments, subjects, references) and the student's academic profile; admin scope per university; one definition of what a learner may see; chapter archive; protected media; content import from PDF/ZIP/folder (with OCR, generated questions and resumable uploads) and from Google Drive folders |
| Assessment | `AssessmentBL`, `AssessmentDA` | Category, topic, quiz, question and option authoring (lesson and chapter quizzes also by a University admin, in their own university); placement test; level-skip challenge; attempts with a frozen question snapshot; points scoring; retry; hints; AI essay grading; per-topic statistics and the child's progress map (XP, mastery, stars); writing an import's questions as an inactive quiz, once per import key |
| Gamification | `GamificationBL`, `GamificationDA` | Sparks (the currency), streaks and streak freezes, the shop, inventory and timed XP boosts; game sessions and their rewards |
| Tutoring | `TutoringBL`, `TutoringDA`, `Shared/Tutoring` | The AI tutor, turn-by-turn dialogues and their history, circuit hints against an admin-managed error catalogue with one row per fault and its resolution, the circuit-lab admin views, project help, home and game recommendations; per-learner AI call budgets; transcript and circuit-attempt retention; the AI spend reports (daily, and monthly after the roll-up) |
| AI integration | `AIIntegration`, `Shared/Assessment/AI`, `Shared/Common/Ai` | One AI route per audience for both seams — tutoring, and assessment hints and essays: children the external FastAPI service then the free Gemini model, university students Gemini only, a learner's own Claude, OpenAI or Gemini key first (Pro mode); the platform's Claude key only where an operator lists it. The routing (`AIIntegration/Routing`), one circuit breaker per seam and path, the model connections (`AIIntegration/Claude`, `AIIntegration/Llm`), prompts and guardrails for the direct paths, the verify-and-fix loop (`AIIntegration/Verification`), the content import's OCR and generated questions, the key check for Pro mode, and spend recording; the shared AI contract types |
| Shared | `Shared` | `ApiResponse` envelope, exceptions (`Shared/Common/Exceptions`), `Result` and `ResultCodes`, JWT generation, the role names (`Shared/Users/AppRoles`), cross-module contracts |
| Tests | `Tests/Assessment.Tests`, `Tests/Content.Tests`, `Tests/Gamification.Tests`, `Tests/Tutoring.Tests`, `Tests/Users.Tests`, `Tests/Architecture.Tests`, `Tests/Integration.Tests` (with `Tests/TestSupport`) | Pin module behaviour and exact JSON shapes; the architecture fitness tests pin the design rules (see [Architecture fitness tests](#architecture-fitness-tests)); the integration tests run the real pipeline against SQL Server |

Modules talk to each other only through contracts in `Shared`, with no cross-module foreign keys:

- `Shared/Content/ILevelCatalog` (implemented by `ContentBL.Services.LevelCatalogService`) — level order, used by quiz authoring and placement.
- `Shared/Content/ILessonAvailability` (implemented by `ContentBL.Services.LessonAvailabilityService`) — whether a lesson exists and is published, and the published lessons of a level in order.
- `Shared/Content/ILessonProgressWriter` (same implementation) — the one thing another module may CHANGE in Content: marking lessons a learner has already proven they know as completed. Separate from the read contract on purpose, so a module holding only the read side cannot touch a learner's progress.
- `Shared/Assessment/ILessonQuizGate` (implemented by `AssessmentBL.Services.LessonQuizGateService`) — the reverse direction: has this learner passed a lesson's quiz? Content owns lesson order, Assessment owns attempts, so lesson unlocking is assembled over this contract rather than by either module reaching into the other.
- `Shared/Content/IMediaContentReader` (implemented by `ContentBL.Services.LocalMediaContentReader`) — reads an uploaded image's bytes for the AI, only when `Assessment:AiSendImageContent` is on.
- `Shared/Users/ILearnerProfile` (implemented by `UsersBL.Services.LearnerProfileService`) — the learner's age only, used in AI hint requests.
- `Shared/Gamification/ILearningRewards` (implemented by `GamificationBL.Services.LearningRewardsService`) — "this child just did something that counts". Assessment and Content report activities without referencing Gamification, and a `NullLearningRewards` fallback in `SharedModule` means they run unchanged when it is not registered.
- `Shared/Common/BackgroundWork/IAttemptFollowUpQueue` (implemented by `ElectroWorld.BackgroundJobs.AttemptFollowUpQueue`) — where a submitted attempt's optional AI work goes, so the submission can return.
- `Shared/Common/Realtime/ILearnerNotifier` (implemented by `ElectroWorld.Realtime.SignalRLearnerNotifier`) — pushes to one learner's open app. A `NullLearnerNotifier` fallback keeps the modules runnable outside the API host.
- `Shared/Content/ILearnerEnrollment` (implemented by `ContentBL.Services.TrackService`) — which curriculum a learner is following. Assessment needs it because placement is per track.
- `Shared/Content/ILearnerProgressReader` and `ILessonMaterial` (same implementation as `ILessonAvailability`) — where a learner has got to, and a lesson's teaching text. The second is what makes a tutoring answer good; it is the one place admin-authored lesson content leaves the Content module.
- `Shared/Assessment/ILearnerAssessmentInsight` (implemented by `AssessmentBL.Services.LearnerAssessmentInsightService`) — the topics a learner keeps missing and has not mastered, in the vocabulary a tutoring prompt needs. Topic-level and localized on purpose: the less attempt history leaves the module, the less of it can end up in an outbound payload.
- `Shared/Gamification/ILearnerRewardsReader` (implemented by `GamificationBL.Services.LearnerRewardsReaderService`) — a learner's standing, for modules that DESCRIBE it rather than change it.
- `Shared/Tutoring/IAiTutorClient` (implemented by `AIIntegration.Routing.RoutedAiTutorClient`, over `HttpAiTutorClient` and `DirectAiTutorClient`) — the AI service's seven endpoints as one contract, so TutoringBL never sees an HttpClient or which path answered.
- `Shared/Assessment/AI/IAiHintGenerator`, `IAiHintButton`, `IAiEssayEvaluator` (implemented in AIIntegration over its internal `IExternalAiProvider`, which is `AIIntegration.Routing.RoutedExternalAiProvider` over `HttpExternalAiProvider` and `DirectExternalAiProvider`) — hints, the Hint button and essay grading.
- `Shared/Assessment/AI/IHintLeakCheck` (implemented by `AssessmentBL.Services.HintLeakCheck`, over `HintSafety`) — the assessment module's "does this hint give the answer away?" rule, offered to AIIntegration so the verify-and-fix loop can send a leaking hint back to the model.
- `Shared/Common/Ai/AiCaller` — who an AI call is for, carried in an `AsyncLocal` beside the request (set by `AiCallerMiddleware` and by `AiCaller.Begin` in background work), never sent to a model. `Shared/Common/Ai/IAiKeyVerifier` (implemented by `AIIntegration.Routing.AiKeyVerifier`) — one tiny call that proves a learner's key works before it is saved.
- `Shared/Users/IUserAiKeyStore` (implemented by `UsersBL.Services.UserAiKeyService`) — a learner's own key for a task, decrypted at the moment of the call, and how it did. A `NullUserAiKeyStore` fallback (registered by AIIntegration only when nothing else is) keeps the routing runnable without the Users module.
- `Shared/Content/IImportAiServices` (implemented by `AIIntegration.Routing.ImportAiServices`) — OCR of a scanned page and questions generated from a chapter, for the content import. A `NullImportAiServices` fallback in `ContentModule` means "no OCR, no generated questions".
- `Shared/Content/IContentScope` (implemented by `ContentBL.Services.ContentScopeService`, over `ContentAccess`) — whether an admin manages a lesson or a level, and all the ids they manage; what Assessment scopes a University admin's quizzes by.
- `Shared/Content/ILearnerTypeTransition` (implemented by `ContentBL.Services.LearnerTypeTransitionService`) — what an account-type change does to enrolments: the other type's current enrolment stops being current, nothing is deleted.
- `Shared/Tutoring/ILearnerPseudonym` (implemented by `Shared.Tutoring.HmacLearnerPseudonym`) — turns a user id into a per-purpose, unlinkable, revocable pseudonym. It is what stops a real user id reaching a third party.
- `Shared/Users/ILearnerAccount` (implemented by `UsersBL.Services.LearnerAccountService`) — a learner's account type, and the one-time choice of it. Content decides what to offer from it (the kids ladder or the university catalogue) without referencing the Users module.
- `Shared/Users/IAdminDirectory` (implemented by `UsersBL.Services.AdminDirectoryService`) — which universities a University admin manages, and appointing or removing one. The assignments live with the accounts (Users owns roles); the universities live in Content.
- `Shared/Assessment/IImportedQuestionWriter` (implemented by `AssessmentBL.Services.ImportedQuestionWriter`) — how a content import hands the questions it found in a PDF to Assessment, as an inactive lesson quiz of inactive questions.
- `Shared/Common/Ai/IAiSpendRecorder` (implemented by `TutoringBL.Services.AiSpendRecorder`) — where an AI call in AIIntegration reports its tokens, so Tutoring can keep the totals. A `NullAiSpendRecorder` fallback in `SharedModule` keeps the AI integration runnable without it.
- `Shared/Gamification/ILearnerGameHistory` (implemented by `GamificationBL.Services.LearnerGameHistoryService`) — a learner's recent finished games, for the Tutoring recommendations. A `NullLearnerGameHistory` fallback in `SharedModule` returns nothing.

### Roles

The role names are `Shared/Users/AppRoles` (mirrored by `CK_Users_Role`, migration 010). `AppRoles.AnyAdmin` is `"Admin,UniversityAdmin"`, used as `[Authorize(Roles = AppRoles.AnyAdmin)]` on endpoints both kinds of admin may call; the university scope is then checked inside the service (see [Admin scope (ContentAccess)](#admin-scope-contentaccess)).

| Role | How obtained | What it can do |
|---|---|---|
| **Child** | Default role at guest creation, registration and Google sign-up (`AuthService.NormalizeRole`) | The learner role, for children **and** university students: the account type (Child or UniversityStudent) says which. Browse content, take placement and the level-skip challenge (the only role allowed on `/api/placement` and `/api/level-skip`), start and submit attempts, retry, request hints, read own statistics and profile; a University Student account may add its own AI keys (Pro mode) |
| **Parent** | Send `role: "parent"` (any case) at guest creation, registration or Google sign-up; also what a removed University admin becomes | Same as any authenticated user except the Child-only endpoints; there are no Parent-only features and parent–child links are not implemented. No account type |
| **UniversityAdmin** (University admin) | Granted to an existing, active Parent (staff) account by a Platform admin through `POST /api/admin/academics/universities/{id}/admins` (one university per admin; learner accounts are refused) | The university structure, subjects, references, chapters, lessons, lesson contents, image upload, content import, Google Drive folders, and the lesson and chapter quizzes with their questions and options of **their own university only**; anything outside it reads as missing (404). Not categories and topics, not Standalone or Placement quizzes, not tutoring or circuit-lab admin, not the account-type override or the user list (403) |
| **Admin** (Platform admin) | Not obtainable through the API; must be set directly in the database | Every University admin permission for **every** university, plus creating universities, appointing their admins and changing their status; the kids track and content that belongs to no university; all Assessment authoring, categories and topics included; the tutoring and circuit-lab admin endpoints; the account-type override, history and user list. Not the Child-only endpoints |
| **Guest** (not a role) | `POST /api/auth/guest`; `authProvider = "Guest"` with role Child or Parent | Same permissions as its role; can later be upgraded to an email or Google account on the same user id |

### Learner journey

The journey now starts with the **account type**. Every learner account (role Child) whose type is not chosen yet carries `accountTypeRequired: true` in the sign-in response and in `GET /api/users/me`; the app shows the chooser, and the choice is final (see [Choosing the account type (once)](#choosing-the-account-type-once)). A Child account then follows the kids ladder below; a University Student account goes through the university catalogue and studies chapter by chapter (see [The student's university catalogue and academic profile](#the-students-university-catalogue-and-academic-profile)).

```mermaid
flowchart TD
    A["Open the app"] --> B{"Has an account?"}
    B -- "no" --> G["POST /api/auth/guest"]
    B -- "yes / sign up" --> R["POST /api/auth/register, /login or /google"]
    G -. "upgrade later, same userId" .-> R
    G --> AT{"accountTypeRequired?"}
    R --> AT
    AT -- "yes" --> CH["PUT /api/users/me/account-type (once; a different type later is 409)"]
    AT -- "no" --> TYPE{"accountType"}
    CH --> TYPE
    TYPE -- "UniversityStudent" --> UNI["GET /api/academics/universities → faculties → years → departments → subjects → references"]
    UNI --> UPROF["PUT /api/academics/me/profile, then PUT /api/academics/me/subjects/{id} {referenceId}"]
    UPROF --> UMAP["GET /api/content/chapters?trackId={subjectId}: chapter by chapter, any one reference completes a chapter"]
    TYPE -- "Child" --> AGE["PATCH /api/auth/age (optional, used by AI hints)"]
    AGE --> PS{"GET /api/placement"}
    PS -- "Required, Optional or InProgress (resume)" --> PST["POST /api/placement/start"]
    PST --> PSUB["POST /api/quiz-attempts/{attemptId}/submit"]
    PSUB --> PLACED["UserPlacements row: placed level"]
    PS -- "Completed or Unavailable" --> LV
    PLACED --> LV["GET /api/content/levels, then level lessons, then lesson detail"]
    LV --> LQ["GET /api/quizzes/for-lesson/{lessonId} (published lessons only)"]
    LQ --> ST["POST /api/quiz-attempts?quizId= (snapshot frozen)"]
    ST --> HB["Hint button during the attempt (up to MaxHintLevels per question)"]
    HB --> SUB
    ST --> SUB["POST /api/quiz-attempts/{attemptId}/submit (every question answered)"]
    SUB --> RES["Result: scorePercentage, points, retryQuestions with hints, essayResults"]
    SUB --> STATS["UserTopicStats updated in the same transaction"]
    RES --> RETQ{"Wrong MultipleChoice or TrueFalse answers?"}
    RETQ -- "yes" --> RT["POST /api/quiz-attempts?quizId=&previousAttemptId= (once per attempt)"]
    RT --> SUB
    RES --> ESS["Essays Pending: AI grades inline, then EssayEvaluationWorker"]
    ESS --> ESR["Graded or NotGraded, visible via GET /api/quiz-attempts/{attemptId}/result"]
    STATS --> GS["GET /api/user-topic-stats (progress map: XP, mastery, stars)"]
```

---

## 2. Glossary

| Term | Meaning in this system |
|---|---|
| **Attempt** | One run of a quiz by one user (`Assessment.QuizAttempts`). Status `InProgress`, `Completed` (submitted and graded, exactly once) or `Abandoned` (expired before submit, final). |
| **Snapshot** | The per-question values frozen in `QuizAttemptQuestions` when an attempt starts: `TopicId` (null when the question has no topic), `Difficulty`, `QuestionType`, `CorrectOptionId` (answer key; null for Essay) and `Points`. Grading, points, placement and statistics use the snapshot, never the live question. |
| **Auto-graded question** | A `MultipleChoice` or `TrueFalse` question, graded against the snapshot answer key at submit. |
| **Essay** | A free-text question. Never in `scorePercentage` or in topic statistics counts (a Graded essay does earn XP), graded only by the AI after submit. |
| **Mistake** | A stored wrong answer (`QuizAttemptMistakes`). Only wrong auto-graded answers are stored; a snapshot question with no mistake row was answered correctly. The submit body field `mistakes` nevertheless carries **all** auto-graded answers (historical name). |
| **Points** | A question's weight (`Questions.Points`, TINYINT > 0, default 1). Frozen per attempt. `scorePercentage` = points of correct auto-graded answers ÷ points of all auto-graded questions × 100 (2 decimals). `totalPoints` includes essays; `earnedPoints` = correct auto-graded points + awarded points of Graded essays; `pendingPoints` = max points of Pending essays. `correctAnswers`/`wrongAnswers` stay counts. |
| **Retry** | A new attempt started with `previousAttemptId`, containing only the previous attempt's wrong, still-active auto-graded questions. Each attempt can be retried at most once. |
| **Hint (post-submit)** | One AI hint per wrong answer generated right after submit (task `Hints`), shown in `retryQuestions` and carried into the retry. |
| **Hint level** | One accepted press of the Hint button (task `Hint`) on a question of a running attempt. Levels escalate (1 = soft nudge, 2 = more direct) up to `MaxHintLevels`. Each level is saved at most once per attempt and question, in any language. A press that yields no accepted hint uses no level and is not counted anywhere. |
| **hintsStatus** | `NotRequired` (no wrong answers), `Generated`, `Partial`, `Unavailable` — whether hints were produced. Never affects the score. |
| **Placement** | The first-run test (`Placement` quiz) that samples each level's `LevelAssessment` quiz and stores one `UserPlacements` row with the placed level. A level is **mastered** when earned ÷ total frozen points of its placement questions ≥ `PlacementPassPercentage`. |
| **Category / topic** | How questions are classified (`Assessment.Categories` → `Assessment.Topics`), managed by admins under `/api/assessment/categories` and `/api/assessment/topics`. A topic has a learning level (`Beginner`, `Intermediate`, `Advanced`). A question's topic is optional. |
| **XP** | Experience points on the child's progress map: the frozen `Points` of every correct MultipleChoice/TrueFalse answer plus the awarded points of every Graded essay, over all Completed attempts (retries and placement included). Read live, never stored; equal to the sum of `earnedPoints` of the child's results. |
| **Mastery** | A topic's state on the progress map, derived on every read from its counts: `NotStarted`, `Learning` (under 50% correct), `Practicing`, `Mastered` (at least `TopicMasteryPercentage`% correct over at least `TopicMasteryMinQuestions` answers). Shown as 0–3 stars. |
| **Essay status** | `Pending` → `Graded` (points and feedback) or `NotGraded` (final, no points). |
| **Essay outcome (`AiOutcome`)** | Internal only: `Accepted` (AI grade used), `Declined` (AI answered `Skipped`), `Failed` (no usable grade after the maximum attempts). Null while Pending. |
| **Claim** | A marker (`AiClaimId`) set atomically on essay rows by one evaluation run, so two runs never grade the same essay and a decision is saved only while the claim is held. |
| **Draft / Published / Hidden (lesson)** | A lesson's state (`Lessons.Status`, `ContentDA.Entities.LessonStates`). **Draft**: never published, visible only to the admins responsible for it, deletable. **Published**: visible to learners (subject to [learner visibility](#learner-visibility-one-definition)); `Lessons.IsPublished` is 1 exactly in this state (`CK_Lessons_StatusMatchesIsPublished`) and `PublishedAt` is set the first time. **Hidden**: was published, now withdrawn; hidden like a draft, progress in it kept, never deletable. Only a lesson a learner may see has a quiz that can be looked up or started. |
| **Draft / Published / Archived (subject, reference)** | `Tracks.Status` and `References.Status` (`ContentDA.Entities.ContentStatuses`). A Draft is visible only to its admins; Published is open to students once it has published content; Archived is hidden from **new** students while students who started continue. |
| **Archive** | Retiring something students have used instead of deleting it. A chapter (`Levels.IsArchived`, `PATCH /api/content/levels/{id}/archive`) disappears for learners who had not started it and stays, with its lessons and their progress, for those who had — in every read that knows the learner (the publicly cached level list leaves it out for everyone). Faculties, years and departments are archived through `Status = Archived`; a university is `Suspended` or `Archived`. Everything with students under it is archived, never deleted. |
| **Account type** | `Users.AccountType`: `Child` or `UniversityStudent`, the learner type the account is fixed to (`Shared.Content.LearnerTypeNames`). Chosen once by the learner at first sign-in, changed afterwards only by a Platform admin. Null for an account that has not chosen yet, and for Parent and admin accounts. It decides the age range allowed and whether the app offers the kids ladder or the university catalogue. |
| **University, faculty, study year, department** | The university structure (migration 011, schema `LearningContent`): a `University` has `Faculties`; a faculty has `StudyYears` (kind `Preparatory`, `First` … `Seventh`, once each); a year has `Departments` only when `HasDepartments` is true. A university is `Active`, `Suspended` or `Archived`; the others are `Active` or `Archived`. |
| **Subject** | A university course. Stored as a **Track** (`LearningContent.Tracks`) placed in a university, year and optionally a department, with `UsesChapters` and `AllowsSelfDeclaredSkip` on and a `Status`. Its levels are its chapters. Subjects are what the import matches by title within a year and department. |
| **Reference** | One presentation of a subject's material: a book, slides or a section (`SourceType`), with a title, academic year and instructor (Doctor or TA) (`LearningContent.References`). Linked to subjects through `SubjectReferences`, so a book shared by two universities is stored once. A lesson points at the reference it was taken from; finishing every visible lesson of **any one** reference in a chapter completes the chapter. |
| **Platform admin / University admin** | The roles `Admin` and `UniversityAdmin` (`Shared/Users/AppRoles`). The Platform admin has every permission in every university, plus the kids track. A University admin manages their own university only; something outside it reads as missing (404). |
| **Import job** | One upload of PDFs (a PDF, a ZIP or a folder), or one pull of a Google Drive folder's changes, to be turned into curriculum (`LearningContent.ImportJobs`, migrations 012 and 017): (`Fetching` for Drive →) `Queued` → `Processing` → `ReadyForReview` → `Approved`, or `Failed` / `Cancelled`. Approval creates everything as Drafts. |
| **Drive source** | A Google Drive folder connected to a university or the kids track (`LearningContent.DriveSources`, migration 017), read with the platform's service account. Its update mode (`AddDrafts` \| `Overwrite`) says what a changed file does at approval; its sync mode (`Manual` \| `Automatic`) whether changes are imported on a schedule. |
| **AI route** | The ordered list of AI paths that may answer one audience (`Ai:Routing`, filtered by `AiAudiencePolicy`): children FastAPI then Gemini, university students Gemini only. A learner's own key, if any, goes first. A failing path hands the call to the next one. |
| **Pro mode** | A learner's own Claude, OpenAI or Gemini key mapped to some AI tasks (`hints`, `essay_grading`, `tutor`), tried first at the learner's expense (`Users.UserAiKeys`, migration 016). Stored encrypted, never returned. |
| **Verify-and-fix** | The loop around every direct model call (`LlmCompletion`): parse and check the reply; if it is wrong, send it back once with the list of problems; if it is still wrong, the call counts as failed and the route moves on. |
| **Circuit fault** | One catalogue error code reported in one circuit attempt (`Tutoring.CircuitAttemptErrors`, migration 015), tracked until it is resolved — by the app's report (`Learner`) or by a later attempt on the same concept without it (`Inferred`). |
| **Protected media** | Uploaded files stored under a private root (`Media:RootPath`, default `App_Data/media`) instead of `wwwroot`, served only to a request with a valid token (`GET /uploads/...`). Import originals are stored there too but are never reachable through `/uploads`. |
| **Envelope** | `{ success, message, data }` (`Shared.Common.Api.ApiResponse<T>`). Used by all Users/Content responses and by every error response. |
| **Business rule error** | `BusinessRuleException` (`Shared/Common/Exceptions`): a well-formed request that breaks a rule. Becomes 400 with its message. |
| **Image description** | Admin-written text (`ImageDescription`, ≤ 1000 chars) required whenever a question or option has an image, because the AI does not read images. Never returned to a child. |

---

## 3. Users module

Identity and sessions: `UsersBL`, `UsersDA`, `Shared/Users`, exposed by `ElectroWorld/Controllers/Users/AuthController`, `UsersController`, `AdminUsersController` and `UserAiKeysController`. Success and failure bodies use the `ApiResponse` envelope; each controller maps a service `Result` failure to a fixed status per endpoint, or by the `Result` code where the process says so (see section 8). Request/response shapes: [docs/FRONTEND_API.md](FRONTEND_API.md). Account types and University admins in detail: [docs/features/account-types.md](features/account-types.md).

**Age rules depend on the account type** (`UsersBL/UsersSettings`, section `Users`). A child account's age must be 6–15, a university account's 16 or over (up to the sanity ceiling 100); an account with no type yet may hold any age either type allows, 6–100 with the defaults (`UsersSettings.AgeRange`, `AgeFits`). The message names the range that applied (`UsersSettings.AgeMessage`): `"سن حساب الطفل لازم يكون بين 6 و 15 سنة"` (a child account's age must be 6–15), `"سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر"` (a university account's age must be 16 or more), or, with no type, `"السن لازم يكون بين 6 و 100 سنة"` (age must be between 6 and 100). The numbers in these messages follow the configuration. The type's own range is checked again when the type is chosen.

**The two ranges must leave no age out.** Registration accepts the union of both, so an age between them would register and then fit neither type, and that learner could never get past the chooser (with the old `ChildMaxAge` of 14, age 15 was exactly that). `UsersSettings.ConfigurationErrors` lists a minimum below 1, an inverted range, or a gap; `UsersSettingsValidator` is registered with `ValidateOnStart` (`UsersBL/UsersModule.cs`), so such a configuration **stops the application at start-up** with an `OptionsValidationException` naming the settings.

### Guest access

- **Purpose:** let a child (or parent) use the app right away without an email or Google account. The guest gets a real user row and real tokens, so progress is kept.
- **Actors:** anonymous app user.
- **Trigger / entry endpoint(s):** `POST /api/auth/guest` with body `{ fullName, role? }`.
- **Preconditions:** none. The endpoint is anonymous.
- **Flow:**
  1. `AuthController.RegisterGuest` calls `AuthService.RegisterGuestAsync`.
  2. It builds a new `User`:
     - `Id = Guid.NewGuid()`
     - `FullName` from the request
     - `Role = NormalizeRole(role)`
     - `AuthProvider = "Guest"`, `IsActive = true`, `CreatedAt = UtcNow`
     - no email, password hash, provider id or age
  3. It inserts into `Users.Users` and commits (`SaveChangesAsync`, commit 1).
  4. It issues tokens (see *Token issuance and session lifecycle*): inserts a row into `Users.RefreshTokens` and commits (commit 2).
  5. It returns `AuthResponse { userId, fullName, role, authProvider: "Guest", age: null, accessToken, refreshToken, accessTokenExpiresAt, accountType: null, accountTypeRequired }`. `accountTypeRequired` is true for a learner (role Child) that has not chosen an account type, which a new guest never has; every `AuthResponse` carries these two fields (`AuthService.IssueTokensAsync`).
- **Business rules:**
  - Role is `"Parent"` only when the request sends `parent` in any letter case. Any other value, including `"Admin"` or none, becomes `"Child"` (`AuthService.NormalizeRole`).
  - No validation on `fullName` beyond model binding: an empty string is accepted (`AuthService.RegisterGuestAsync`).
  - Guests get exactly the same permissions as registered users of the same role. The `authProvider` claim is written into the JWT (`JwtTokenGenerator.GenerateAccessToken`), but no code reads it for authorization.
  - Guests have no password, so the refresh token is the only way back into a guest session (see *Email login*).
- **Outcomes & failures:**
  - 200 `"تم إنشاء حساب Guest بنجاح"` (guest account created) with `AuthResponse`. The service has no failure path.
  - Model-binding 400 when `fullName` is missing.
  - 500 if the database rejects the row (e.g. name longer than 150).

---

### Email registration (new account)

- **Purpose:** create a full account identified by email and password.
- **Actors:** anonymous app user: a child, or a parent.
- **Trigger / entry endpoint(s):** `POST /api/auth/register` with body `{ email, password, fullName, role?, age?, existingGuestUserId? }`. The guest-upgrade variant, when `existingGuestUserId` is sent, is its own process below.
- **Preconditions:** the email isn't already used by any user.
- **Flow (`AuthService.RegisterWithEmailAsync`, no `existingGuestUserId`):**
  1. Validate the email format (`IsValidEmail`).
  2. Validate the age: null, or within the range allowed before an account type is chosen, 6–100 by default (`IsValidAge` → `UsersSettings.AgeFits(age, accountType: null)`).
  3. Check `UserRepository.EmailExistsAsync(email)` (exact match against `Users.Users.Email`).
  4. Build a new `User`:
     - `Email` from the request
     - `PasswordHash = BCrypt(password)` (`Shared.Common.Implementations.PasswordHasher`)
     - `FullName`, `Age` from the request
     - `Role = NormalizeRole(role)`
     - `AuthProvider = "Email"`, `IsActive = true`, `CreatedAt = UtcNow`
  5. Insert into `Users.Users` and commit (commit 1).
  6. Issue tokens: insert into `Users.RefreshTokens` and commit (commit 2).
- **Business rules:**
  - The email must parse as `System.Net.Mail.MailAddress`, and the parsed address must equal the input exactly. Display-name forms and surrounding spaces are rejected (`AuthService.IsValidEmail`).
  - Age, when given, must fit the no-type range (6–100 by default), **for Parents too** (`AuthService.IsValidAge`, `UsersSettings`). No account type is chosen at registration, so the narrower range of a type is checked only when the type is chosen.
  - A new account has no account type; a Child account answers `accountTypeRequired: true` until it chooses one (`AuthService`, `AuthResponse`).
  - Email must be unique (`AuthService.RegisterWithEmailAsync` via `UserRepository.EmailExistsAsync`). The EF model also declares the unique filtered index `UQ_Users_Email` (`UsersDbContext`).
  - Role follows `NormalizeRole`: Parent only if requested, otherwise Child. Admin can't be self-assigned.
  - No password strength or length rule exists anywhere.
  - The user row and the refresh token are two separate commits, with no wrapping transaction (`RegisterWithEmailAsync` then `IssueTokensAsync`). If the second fails, the account exists and the client gets a 500. The user can simply log in.
- **Outcomes & failures:**

  | Status | Message | Meaning |
  |---|---|---|
  | 200 | `"تم التسجيل بنجاح"` | registered successfully, with `AuthResponse` |
  | 400 | `"صيغة الإيميل غير صحيحة"` | invalid email format |
  | 400 | `"السن لازم يكون بين 6 و 100 سنة"` | age outside the no-type range (numbers from `Users:*`) |
  | 400 | `"البريد الإلكتروني مستخدم بالفعل"` | email already in use |
  | 500 | generic | database constraint violated, e.g. a concurrent registration with the same email passing the check |

---

### Guest → account upgrade (email or Google)

- **Purpose:** turn an existing guest into a real account **on the same user row and the same `Id`**. All progress keyed by user id (quiz attempts, stats, placement) stays attached, with no data migration.
- **Actors:** anonymous caller (intended: the guest themself); Google, for the Google variant.
- **Trigger / entry endpoint(s):**
  - `POST /api/auth/register` with `existingGuestUserId`
  - `POST /api/auth/google` with `existingGuestUserId`
- **Preconditions:** a `Users.Users` row with that id and `AuthProvider = "Guest"`. Both endpoints are anonymous. No access token is required or checked.
- **Flow (email variant, `AuthService.RegisterWithEmailAsync`):**
  1. Run the same email-format, age and email-uniqueness checks as a new registration, **before** looking at the guest id.
  2. Load the user by `existingGuestUserId`. If it is missing or not a Guest, fail.
  3. Overwrite on the same row:
     - `Email`, `PasswordHash = BCrypt(password)`, `FullName`, `Age = request.age`
     - `AuthProvider = "Email"`
     - `ConvertedFromGuestAt = UtcNow`
  4. Commit (commit 1), then issue a new refresh token (commit 2).
- **Flow (Google variant, `AuthService.LoginOrRegisterWithGoogleAsync`):**
  1. Validate the Google ID token (see *Google sign-in*).
  2. If a user with `AuthProvider = "Google"` and this Google subject already exists, it is a normal login. **The guest id is ignored.**
  3. Otherwise load the guest by `existingGuestUserId`. If it is missing or not a Guest, fail.
  4. Overwrite on the same row:
     - `ProviderUserId = google sub`, `Email = google email`
     - `FullName`: kept, unless the guest's name is blank, in which case Google's name is used
     - `AuthProvider = "Google"`
     - `ConvertedFromGuestAt = UtcNow`
  5. Commit, then issue a new refresh token.
- **Business rules:**
  - Only a row whose `AuthProvider` is still `"Guest"` can be upgraded, so each guest can be upgraded once (both methods).
  - `role` in the request is **ignored** on upgrade; the guest's role is kept (both methods).
  - Email variant: `Age` is replaced by the request value, so omitting `age` clears an age the guest set earlier with `PATCH /api/auth/age` (`RegisterWithEmailAsync`).
  - Google variant: there is **no email-uniqueness check**. If the Google email already belongs to another user, the unique index fails the commit and the client gets a 500 (`LoginOrRegisterWithGoogleAsync`).
  - The guest's existing refresh tokens are **not revoked**. Sessions opened as a guest keep working after the upgrade (`IssueTokensAsync` only adds a token).
- **Outcomes & failures:**
  - 200: `"تم التسجيل بنجاح"` (email) or `"تم الدخول عن طريق Google بنجاح"` (Google), with `AuthResponse` carrying the **same `userId`** as the guest.
  - Email variant 400: the validation messages from *Email registration*, or `"حساب الـ Guest غير موجود أو اتحول قبل كده"` (guest account not found or already converted).
  - Google variant 400: `"Google Token غير صالح"` (invalid Google token), or the same guest message.
  - 500: email collision in the Google variant.

```mermaid
sequenceDiagram
    autonumber
    actor App as App (guest session)
    participant API as AuthController
    participant Auth as AuthService
    participant DB as Users.Users / Users.RefreshTokens
    App->>API: POST /api/auth/register {email, password, fullName, age, existingGuestUserId}
    API->>Auth: RegisterWithEmailAsync
    Auth->>Auth: IsValidEmail, IsValidAge
    Auth->>DB: EmailExistsAsync(email)
    alt email taken or invalid input
        Auth-->>API: Failure
        API-->>App: 400 envelope
    else ok
        Auth->>DB: GetByIdAsync(existingGuestUserId)
        alt missing or AuthProvider is not Guest
            API-->>App: 400 guest not found or already converted
        else guest row found
            Auth->>DB: update same row (Email, PasswordHash, FullName, Age, AuthProvider=Email, ConvertedFromGuestAt)
            Auth->>DB: SaveChanges
            Auth->>DB: insert RefreshToken (hash) and SaveChanges
            API-->>App: 200 AuthResponse (same userId)
        end
    end
```

---

### Email login

- **Purpose:** sign in an existing email/password account and start a session.
- **Actors:** registered user with `AuthProvider = "Email"` (including a guest upgraded by email).
- **Trigger / entry endpoint(s):** `POST /api/auth/login` with body `{ email, password }`.
- **Preconditions:** the account exists and has a password hash.
- **Flow (`AuthService.LoginWithEmailAsync`):**
  1. Validate the email format.
  2. Load the user by exact email (`UserRepository.GetByEmailAsync`).
  3. Fail with one generic message if the user is missing, has no `PasswordHash` (a Google or guest account), or the BCrypt check fails.
  4. Fail if `IsActive = false`.
  5. Issue tokens: insert into `Users.RefreshTokens` and commit.
- **Business rules:**
  - Unknown email, wrong password and password-less accounts all give the same message, so the response doesn't reveal which one it was (`LoginWithEmailAsync`).
  - The inactive-account message is returned only after the password has been verified (`LoginWithEmailAsync`).
  - Each login adds a new refresh token. Earlier tokens stay valid, so sessions on several devices coexist (`IssueTokensAsync`).
  - No lockout, attempt counter or rate limit (none registered in `Program.cs`).
  - Email matching is an exact equality in LINQ; case sensitivity follows the database collation.
- **Outcomes & failures:** every failure is **401**.

  | Status | Message | Meaning |
  |---|---|---|
  | 200 | `"تم تسجيل الدخول بنجاح"` | logged in, with `AuthResponse` |
  | 401 | `"صيغة الإيميل غير صحيحة"` | invalid email format |
  | 401 | `"بيانات الدخول غير صحيحة"` | invalid credentials |
  | 401 | `"الحساب غير مفعّل"` | account not active |

---

### Google sign-in

- **Purpose:** one endpoint that logs in an existing Google user, upgrades a guest, or creates a new Google account.
- **Actors:** app user; Google, which issues the ID token.
- **Trigger / entry endpoint(s):** `POST /api/auth/google` with body `{ idToken, role?, existingGuestUserId? }`.
- **Preconditions:** the app got a Google ID token for the OAuth client configured as `Google:ClientId`.
- **Flow (`AuthService.LoginOrRegisterWithGoogleAsync`):**
  1. `Shared.Users.GoogleAuthValidator.ValidateAsync` calls `GoogleJsonWebSignature.ValidateAsync` with `Audience = Google:ClientId`.
     - An `InvalidJwtException` returns `null`, which fails the request.
     - On success it yields `(ProviderUserId = sub, Email, FullName = name)`.
  2. Look up `Users.Users` by `(AuthProvider = "Google", ProviderUserId = sub)`.
     - If found and inactive, fail.
     - If found and active, issue tokens and return. This is a login.
  3. If not found and `existingGuestUserId` is present, run the guest upgrade (previous process).
  4. Otherwise create a new user:
     - `Email = google email`, `FullName = google name ?? google email`
     - `Role = NormalizeRole(role)`
     - `AuthProvider = "Google"`, `ProviderUserId = sub`
     - `IsActive = true`, `Age = null`
  5. Insert and commit, then issue tokens (a second commit).
  6. The app is expected to show an age screen next and call `PATCH /api/auth/age`, as the `AuthController.SetAge` XML comment says.
- **Business rules:**
  - A Google account is matched **only by Google subject id**, never by email. A Google login whose email matches an existing *Email* account does not link to it (`LoginOrRegisterWithGoogleAsync`).
  - Creating a Google user doesn't check email uniqueness. An email already used by another row breaks `UQ_Users_Email` and returns 500 (`LoginOrRegisterWithGoogleAsync`).
  - `role` is used only when a brand-new account is created; login and upgrade ignore it.
  - Google's `email_verified` isn't checked (`GoogleAuthValidator.ValidateAsync` returns `payload.Email` as is).
  - Only `InvalidJwtException` becomes a clean 400. Other validator exceptions, such as failing to fetch Google's signing keys, return 500.
- **Outcomes & failures:**
  - 200 `"تم الدخول عن طريق Google بنجاح"` (signed in with Google) with `AuthResponse` (`age` is `null` for new accounts).
  - 400 `"Google Token غير صالح"` (invalid Google token), `"الحساب غير مفعّل"` (account not active), or `"حساب الـ Guest غير موجود أو اتحول قبل كده"` (guest not found or already converted).
  - 500 on email collision.

```mermaid
flowchart TD
    A[POST /api/auth/google] --> B{Google ID token valid for ClientId?}
    B -- no --> E1[400 Google Token invalid]
    B -- yes --> C{User with AuthProvider=Google and this sub exists?}
    C -- yes --> D{IsActive?}
    D -- no --> E2[400 account not active]
    D -- yes --> T[Issue tokens: 200]
    C -- no --> G{existingGuestUserId sent?}
    G -- yes --> H{Row exists and AuthProvider=Guest?}
    H -- no --> E3[400 guest not found or already converted]
    H -- yes --> U[Convert same row to Google, set ConvertedFromGuestAt] --> T
    G -- no --> N[Create new Google user, Role from request, Age null] --> T
```

---

### Token issuance and session lifecycle (refresh rotation, logout)

- **Purpose:** keep a user signed in with short-lived access tokens and long-lived, rotating refresh tokens, and let them end a session.
- **Actors:** any signed-in client.
- **Trigger / entry endpoint(s):**
  - Issuance happens inside guest creation, registration, login and Google sign-in.
  - `POST /api/auth/refresh` with body `{ refreshToken }` (anonymous).
  - `POST /api/auth/logout` with body `{ refreshToken }` (requires a valid access token).
- **Preconditions:** refresh needs a refresh token the server issued. Logout also needs a valid, unexpired access token in `Authorization: Bearer`.
- **Flow — issuance (`AuthService.IssueTokensAsync`):**
  1. `JwtTokenGenerator.GenerateAccessToken` signs an HS256 JWT.
     - Claims: `sub` = user id, role (`ClaimTypes.Role`), `authProvider`, `jti`.
     - Lifetime: `Jwt:AccessTokenExpirationMinutes`, default 15.
  2. `GenerateRefreshTokenValue` creates 64 random bytes (`RandomNumberGenerator`) as Base64.
  3. Only the **SHA-256 hex hash** is stored (`Sha256HashGenerator`): a `Users.RefreshTokens` row with `ExpiresAt = UtcNow + 30 days` and a new `FamilyId` (`Guid.NewGuid()`, so a sign-in starts a token family), then commit.
  4. The plaintext refresh token is returned once in `AuthResponse`.
- **Flow — refresh (`AuthService.RefreshTokenAsync`):**
  1. Hash the incoming token and load the row by hash. No row, fail.
  2. If the row is **already revoked**, the token was rotated away from and this request is a second holder of it: revoke every still-live token of its `FamilyId` (`RefreshTokenRepository.RevokeFamilyAsync`) and answer with the same 401 as any other bad token. The response never says that reuse was detected.
  3. The row is usable only if `ExpiresAt > now`. Otherwise fail.
  4. Load the user. If missing or inactive, fail. This happens before anything is written, so the token stays unrevoked in that case.
  5. Rotate atomically (`RefreshTokenRepository.TryRotateAsync`): one transaction sets `RevokedAt = now` on the old row **only while it is still unrevoked**, and inserts the successor carrying the same `FamilyId`. The rows-affected count decides, so of two concurrent refreshes exactly one stores a pair and answers 200; the other answers 401 and leaves the family alone.
  6. The new tokens reflect the user's **current** role and provider from the database.
- **Flow — logout (`AuthService.LogoutAsync`):**
  1. `[Authorize]` requires a valid access token.
  2. Hash the body token and load the row. If missing, fail.
  3. Set `RevokedAt = now`, even if it was already revoked or expired, and commit.
- **Business rules:**
  - Refresh tokens are single-use: every successful refresh revokes the one presented (`RefreshTokenAsync`).
  - Refresh token lifetime is **hard-coded to 30 days** in `NewRefreshToken`. `JwtSettings.RefreshTokenExpirationDays` exists but nothing reads it.
  - Access tokens are stateless. Logout and deactivation don't invalidate an access token already issued; it works until it expires. The JWT bearer handler's default clock skew applies, since `Program.cs` doesn't override it.
  - Logout doesn't check that the refresh token belongs to the caller identified by the access token (`LogoutAsync`).
  - Every rotation keeps the family it came from, so a chain of tokens from one sign-in shares one `FamilyId`. A reused (already revoked) token revokes the whole family, which signs that chain out everywhere. A client that retries a refresh with the token it already rotated, for example after losing the response, therefore loses the session instead of getting a second pair.
  - Rotation is one conditional `UPDATE ... WHERE RevokedAt IS NULL` plus the successor insert, in one transaction (`TryRotateAsync`), so two simultaneous refreshes with the same token cannot both succeed. It uses the same `ExecuteUpdateAsync` and rows-affected pattern as `AccountTypeWriter.TryWriteAsync`; `RefreshToken` still has no `RowVersion`.
  - Logout revokes only the token it is given, not its family, so signing out on one device leaves the others signed in.
  - Expired or revoked rows are never deleted.
  - `RefreshTokens` rows cascade-delete with the user (`FK_RefreshTokens_Users ON DELETE CASCADE` in the database script).
- **Outcomes & failures:**

  | Endpoint | Status | Message | Meaning |
  |---|---|---|---|
  | refresh | 200 | `"تم تجديد التوكن بنجاح"` | token refreshed, with a new `AuthResponse`; the client must replace **both** tokens |
  | refresh | 401 | `"Refresh Token غير صالح أو منتهي"` | refresh token invalid or expired |
  | refresh | 401 | `"المستخدم غير موجود أو غير مفعّل"` | user not found or inactive |
  | logout | 200 | `"تم تسجيل الخروج بنجاح"` | logged out |
  | logout | 400 | `"Token غير موجود"` | token not found |
  | logout | 401 | `"غير مصرح لك بالوصول"` | missing or expired access token |

```mermaid
stateDiagram-v2
    [*] --> Active: IssueTokensAsync (login, register, guest, google)
    Active --> Revoked: POST /api/auth/refresh (rotated atomically, new pair issued)
    Active --> Revoked: POST /api/auth/logout
    Active --> Expired: 30 days pass
    Revoked --> Revoked: logout again returns 200
    Expired --> Revoked: logout still sets RevokedAt
    Revoked --> [*]
    Expired --> [*]
    note right of Active
        Stored as SHA-256 hash only.
        Refresh on Revoked or Expired gives 401.
        Presenting a revoked token revokes its whole family.
    end note
```

---

### Password reset (forgot password → verify OTP → reset)

- **Purpose:** let an email/password user set a new password using a 6-digit code sent by email, without being signed in.
- **Actors:** anonymous user; the SMTP server.
- **Trigger / entry endpoint(s):**
  1. `POST /api/auth/forgot-password` `{ email }`
  2. `POST /api/auth/verify-reset-otp` `{ email, otp }`
  3. `POST /api/auth/reset-password` `{ email, resetToken, newPassword }`
- **Preconditions:** the account exists with `AuthProvider = "Email"`. SMTP is configured under `EmailSettings`.
- **Flow — step 1 (`AuthService.ForgotPasswordAsync`):**
  1. Load the user by email. If there is none, or the provider isn't `"Email"`, return success without doing anything.
  2. Generate the code with a cryptographic generator: `RandomNumberGenerator.GetInt32(100000, 1000000)`, six digits, 100000–999999.
  3. Delete this user's existing **usable** OTPs from `Users.PasswordResetOTPs`, meaning not verified and not expired (`PasswordResetOtpRepository.DeleteAllUsableForUserAsync`).
  4. Insert a new row: `OTPHash = SHA-256(code)`, `ExpiresAt = now + 15 min`, `Attempts = 0`. Commit.
  5. Send an HTML email with subject `"كود إعادة تعيين كلمة المرور - ElectroWorld"` (password reset code) through `SmtpEmailSender`.
     - If sending throws, the exception is caught and the request still succeeds. The failure is logged through `ILogger` as an Error with the **user id only**. The code itself is logged (a Warning carrying the email and the code) **only** when `Users:LogResetCodeWhenEmailFails` is on, which only `appsettings.Development.json` does, for a developer machine without SMTP. Nothing is written to the console.
- **Flow — step 2 (`AuthService.VerifyResetOtpAsync`):**
  1. Load the user by email, any provider. If missing, fail.
  2. Load the newest usable OTP: `VerifiedAt` null and `ExpiresAt > now` (`GetLatestUsableForUserAsync`). If there is none, or `Attempts >= 5`, fail.
  3. Compare hashes. On mismatch, `Attempts += 1`, commit, and fail.
  4. On match:
     - generate a reset token (64 random bytes, Base64)
     - set `VerifiedAt = now`, `ResetTokenHash = SHA-256(token)`, `ResetTokenExpiresAt = now + 10 min`
     - commit and return `{ resetToken, resetTokenExpiresAt }`
- **Flow — step 3 (`AuthService.ResetPasswordAsync`):**
  1. Load the user by email. If missing, fail.
  2. Find the OTP row for this user whose `ResetTokenHash` matches and whose `ResetTokenExpiresAt > now` (`GetByResetTokenHashAsync`). If there is none, fail.
  3. Set `PasswordHash = BCrypt(newPassword)` on `Users.Users`.
  4. Clear `ResetTokenHash` and `ResetTokenExpiresAt` (single use). Commit once: user and OTP row in the same `SaveChanges`.
- **Business rules:**
  - Step 1 always returns 200 with the same message, so it can't be used to find out which emails are registered. That includes Google and guest accounts, which never get a code (`ForgotPasswordAsync`, `AuthController.ForgotPassword`).
  - A new request invalidates every earlier **unverified** code by deleting it. A code already verified, with its reset token still live, is not deleted (`DeleteAllUsableForUserAsync`).
  - A code lives 15 minutes and a reset token 10 minutes (`ForgotPasswordAsync`, `VerifyResetOtpAsync`).
  - Five wrong guesses lock a code: from then on even the correct code is refused until a new one is requested. Requesting a new code starts a fresh counter (`VerifyResetOtpAsync`, `Attempts >= 5`).
  - A code can be verified once. After verification it is no longer "usable", so verifying again returns the expired message (`GetLatestUsableForUserAsync` filters `VerifiedAt == null`).
  - The reset token is single-use and tied to the email's user (`ResetPasswordAsync`, `GetByResetTokenHashAsync`).
  - The code comes from a cryptographic RNG (`RandomNumberGenerator`): whoever could predict the next code could reset the account. The upper bound is exclusive, so codes range over 100000–999999.
  - The plaintext code never reaches a log in production: `Users:LogResetCodeWhenEmailFails` is off by default, set only in `appsettings.Development.json`, and a configuration test (`Tests/Architecture.Tests/ConfigurationTests.cs`) keeps it off in every other settings file. A test that nothing writes to the console (`CodeHygieneTests`) is what found the old `Console.WriteLine` fallback.
  - Resetting the password **doesn't revoke** existing refresh tokens (`ResetPasswordAsync`), and there are no password rules.
  - The expiry checks in `PasswordResetOtpRepository` use `DateTime.UtcNow` directly, not `IDateTimeProvider`.
  - No rate limit on any of the three endpoints.
- **Outcomes & failures:**

  | Step | Status | Message | Meaning |
  |---|---|---|---|
  | 1 | 200 | `"لو الإيميل مسجل، هيوصلك كود إعادة التعيين"` | if the email is registered, a reset code will arrive (always) |
  | 2 | 200 | `"الكود صحيح"` | code correct, with `{ resetToken, resetTokenExpiresAt }` |
  | 2 | 400 | `"بيانات غير صحيحة"` | invalid data: unknown email |
  | 2 | 400 | `"الكود منتهي أو غير صالح، اطلب كود جديد"` | code expired or invalid, request a new one: none usable, or locked after 5 attempts |
  | 2 | 400 | `"الكود غير صحيح"` | wrong code; the attempt is counted |
  | 3 | 200 | `"تم تغيير كلمة المرور بنجاح"` | password changed |
  | 3 | 400 | `"بيانات غير صحيحة"` | invalid data: unknown email |
  | 3 | 400 | `"جلسة إعادة التعيين منتهية أو غير صالحة، ابدأ من كود جديد"` | reset session expired or invalid, start again with a new code |

```mermaid
sequenceDiagram
    autonumber
    actor U as User (app)
    participant API as AuthController
    participant Auth as AuthService
    participant DB as Users.PasswordResetOTPs / Users.Users
    participant Mail as SmtpEmailSender
    U->>API: POST /api/auth/forgot-password {email}
    API->>Auth: ForgotPasswordAsync
    alt no user or provider is not Email
        Auth-->>API: Success (nothing done)
    else Email account
        Auth->>DB: delete usable OTPs, insert OTP hash (15 min)
        Auth->>Mail: send 6-digit code
        Note over Auth,Mail: send failure logged (user id only), request still succeeds
    end
    API-->>U: 200 generic message
    U->>API: POST /api/auth/verify-reset-otp {email, otp}
    API->>Auth: VerifyResetOtpAsync
    Auth->>DB: latest usable OTP
    alt no usable code, or Attempts already 5
        API-->>U: 400 code expired or invalid
    else wrong code
        Auth->>DB: Attempts + 1
        API-->>U: 400 wrong code
    else correct and Attempts below 5
        Auth->>DB: VerifiedAt, ResetTokenHash, ResetTokenExpiresAt (10 min)
        API-->>U: 200 {resetToken, resetTokenExpiresAt}
    end
    U->>API: POST /api/auth/reset-password {email, resetToken, newPassword}
    API->>Auth: ResetPasswordAsync
    Auth->>DB: find OTP by user and token hash, not expired
    Auth->>DB: PasswordHash = BCrypt(new), clear reset token (one SaveChanges)
    API-->>U: 200 password changed
```

```mermaid
stateDiagram-v2
    [*] --> Issued: forgot-password (Email account)
    Issued --> Issued: wrong code (Attempts + 1)
    Issued --> Locked: Attempts reaches 5
    Issued --> Deleted: new forgot-password request
    Locked --> Deleted: new forgot-password request
    Issued --> Expired: 15 minutes pass
    Locked --> Expired: 15 minutes pass
    Issued --> Verified: correct code (reset token issued, 10 min)
    Verified --> Consumed: reset-password succeeds (token cleared)
    Verified --> TokenExpired: 10 minutes pass
    Deleted --> [*]
    Consumed --> [*]
    Expired --> [*]
    TokenExpired --> [*]
```

---

### Age capture after sign-in

- **Purpose:** record the learner's age after a flow that didn't collect it (typically Google sign-in, or a guest). The age is used to pitch AI hints at the child's level.
- **Actors:** any signed-in user: guests, children, parents, admins.
- **Trigger / entry endpoint(s):** `PATCH /api/auth/age` with body `{ age }` (requires an access token).
- **Preconditions:** a valid access token whose `sub` matches an existing user.
- **Flow (`UserService.SetAgeAsync`):**
  1. The user id is taken from the token (`User.GetUserId()`), never from the body.
  2. Load the user. If missing, fail.
  3. Check the age fits the user's account type (`UsersSettings.AgeFits(age, user.AccountType)`): 6–15 for a child account, 16 or over for a university account, 6–100 before a type is chosen (defaults). `age` is a non-nullable `int`, so a missing value binds as 0 and fails this check.
  4. Set `Users.Users.Age` and commit.
  5. Return `UserProfileResponse`.
- **Business rules:**
  - The range is the account type's, for every role; a Parent or admin has no type and gets the no-type range (`UserService.SetAgeAsync`, `UsersSettings`).
  - The age can be changed any number of times.
  - Side effect: Assessment reads the age only through the Shared contract `ILearnerProfile`, implemented by `UsersBL.Services.LearnerProfileService.GetAgeAsync`. It is used in AI hint requests (`AssessmentBL.Services.HintService`, `QuizAttemptService`). Only the age is exposed, never name, email or provider.
- **Outcomes & failures:**
  - 200 `"تم تحديث السن بنجاح"` (age updated) with `UserProfileResponse`.
  - 400 with the age message of the user's account type (see the start of this section) or `"المستخدم غير موجود"` (user not found).
  - 401 without a valid token.

---

### Profile read and update

- **Purpose:** show the signed-in user's own profile and let them change their display name and age.
- **Actors:** any signed-in user.
- **Trigger / entry endpoint(s):**
  - `GET /api/users/me`
  - `PUT /api/users/me` with body `{ fullName, age? }`
- **Preconditions:** a valid access token.
- **Flow:**
  1. `UsersController` takes the user id from the token.
  2. Read: `UserService.GetProfileAsync` loads `Users.Users` by id and maps it to `UserProfileResponse { id, email, fullName, role, authProvider, age, isActive, convertedFromGuestAt, createdAt, accountType, accountTypeRequired }`. `accountTypeRequired` is true for a Child account with no account type yet (`UserService.ToResponse`).
  3. Update: `UserService.UpdateProfileAsync` loads the user and validates the age against the user's account type (null is always allowed). It sets `FullName` and `Age`; a null `age` **clears** the stored age. Then it commits and returns the updated profile.
- **Business rules:**
  - A user can only read or change their own row; the id always comes from the token (`UsersController`).
  - Only `FullName` and `Age` are editable here. Email, role, provider and active flag can't be changed through the API; the account type has its own endpoint (next process) (`UserService.UpdateProfileAsync`).
  - `IsActive` isn't checked here. A deactivated user with an unexpired access token can still read and update the profile (`UserService`).
  - No validation on `fullName` beyond model binding: an empty string is accepted, and over 150 characters gives a 500.
- **Outcomes & failures:**
  - `GET /api/users/me`:
    - 200 `"تمت العملية بنجاح"` (operation succeeded) with the profile
    - **404** `"المستخدم غير موجود"` (user not found: token valid, row gone)
  - `PUT /api/users/me`:
    - 200 `"تم تحديث البيانات بنجاح"` (profile updated)
    - **400** for both `"المستخدم غير موجود"` (user not found) and the age message of the user's account type
  - Both return 401 without a valid token.

---

### Choosing the account type (once)

- **Purpose:** fix whether a learner account is a **Child** or a **University Student**. The two are different products with different safety rules, so a learner chooses once and cannot switch themselves into the other.
- **Actors:** a signed-in learner (role Child), including guests. Parents and admins have no account type.
- **Trigger / entry endpoint(s):**
  - `PUT /api/users/me/account-type` with body `{ accountType }` (`UsersController.ChooseAccountType` → `UserService.ChooseAccountTypeAsync` → `ILearnerAccount.ChooseAsync`).
  - Also implicitly through the kids/learner-type enrolment `PUT /api/content/learner-type` (`TrackService.ChooseAsync` calls `ILearnerAccount.ChooseAsync` with the learner type before enrolling).
- **Preconditions:** a valid token. The app shows the chooser whenever the sign-in response or `GET /api/users/me` says `accountTypeRequired: true`.
- **Flow (`UsersBL.Services.LearnerAccountService.ChooseAsync`):**
  1. Normalize the requested type (`LearnerTypeNames.Normalize`, any letter case). Unknown → `Invalid`.
  2. Load the user. Missing → `NotFound`.
  3. Role is not `Child` → `NotALearner`.
  4. Same type already saved → `AlreadyThis` (a success; nothing is written).
  5. A different type already saved → `AlreadyOther` (refused).
  6. The user's known age does not fit the requested type (`UsersSettings.AgeFits`) → `AgeNotAllowed`.
  7. Write the choice through `UsersBL.Services.AccountTypeWriter.TryWriteAsync`, the one place an account type is written. In **one transaction** it runs a **conditional update** — `UPDATE … SET AccountType, AccountTypeChosenAt = now, AccountTypeSetByUserId = userId WHERE Id = userId AND AccountType IS NULL` (EF `ExecuteUpdate`) — and, only if a row changed, inserts the history row in `Users.AccountTypeChanges` (`Source = SelfChoice`, no previous type, `ChangedByUserId` = the learner; migration 013). The row has no concurrency token, so the condition is what stops two first-login requests (two taps, two devices) from both winning, and the shared transaction is what stops the history from missing a change or recording one that did not happen.
  8. If no row changed, another request chose first: re-read the saved type — `AlreadyThis` when it equals the request, `AlreadyOther` otherwise. Nothing was written.
  9. After the commit, end the current flag of any enrolment of the **other** learner type (`AccountTypeWriter.MoveEnrolmentsAsync` → `Shared.Content.ILearnerTypeTransition.EndOtherTypesAsync`, implemented by `ContentBL/Services/LearnerTypeTransitionService.cs`). Every pre-010 learner with progress was put on the kids ladder by migration 006, so one who now chooses University Student must be asked for a track, not sent there.
  10. On success the endpoint returns the profile (`UserService.GetProfileAsync`).
- **Business rules:**
  - The choice is **once**. Whoever asks and however, a second, different choice is refused; only a Platform admin changes it ([next process](#account-type-override-by-a-platform-admin)).
  - **Existing accounts choose too.** Migration 010 adds `Users.AccountType` as NULL for every existing user on purpose, so existing learners see the chooser at their first sign-in after the update. Nothing is inferred from earlier enrolments.
  - The age, when known, must fit the type: 6–15 for Child, 16 or over for UniversityStudent (defaults; `Users:*`).
  - **A type change never deletes anything.** `EndOtherTypesAsync` only sets `IsCurrent = 0` on enrolments of the other type, in one `UPDATE`; enrolments, chosen references, placements, chapter completions and lesson progress all stay. It runs after the commit, never cancelled by the client, best effort and logged: a failure there never undoes the type.
  - **The read path heals itself.** Every endpoint that reports the current track applies `Shared.Content.LearnerTypeTransitionRules.CountsAsCurrent`: a current enrolment counts only if its learner type is the account's. So even if step 9 failed, `GET /api/content/learner-type` and `GET /api/academics/me` say `trackSelectionRequired: true`, `GET /api/content/chapters` without `trackId` is a 400 "choose a track first", and `ILearnerEnrollment.GetCurrentAsync` (placement, the tutor, the AI context) finds no current track.
  - `PUT /api/content/learner-type/current/{trackId}` refuses (409 `"المسار ده لنوع حساب تاني، فمينفعش يتفتح من حسابك. اختار مسار من شاشة البداية."`) an enrolment whose learner type is not the account's: a learner cannot switch back into the other product.
  - `CK_Users_AccountType` allows only NULL, `Child` or `UniversityStudent`.
  - What the type unlocks: the university catalogue `/api/academics/*` answers only UniversityStudent accounts — 409 for a learner who has not chosen yet, 403 for a Child account and for Parent and admin accounts; `GET /api/content/learner-type` offers only the account's own type once it has one (`TrackService.GetOptionsAsync`).
- **Outcomes & failures:**

  | Status | Message | Meaning |
  |---|---|---|
  | 200 | `"تم حفظ نوع الحساب"` | saved (or it already was this type), with the profile |
  | 400 | `"نوع الحساب غير صالح (Child \| UniversityStudent)"` | unknown type |
  | 400 | `"نوع الحساب بيتحدد لحسابات المتعلمين بس"` | not a learner account (Parent or admin) |
  | 400 | the age message of the requested type | the known age does not fit the type |
  | 404 | `"المستخدم غير موجود"` | user not found |
  | 409 | `"نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق. تواصل مع الدعم لو محتاج تغييره."` | a different type was already chosen; contact support (a request that lost a simultaneous first choice gets the shorter `"نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق."`) |
  | 401 | | no token |

---

### Account type override by a Platform admin

- **Purpose:** change a learner's account type after the first choice, on Support's request. It is the only way the type changes.
- **Actors:** Platform admin (`[Authorize(Roles = AppRoles.Admin)]` on `AdminUsersController`; a University admin gets 403).
- **Trigger / entry endpoint(s):** `PUT /api/admin/users/{userId}/account-type` with body `{ accountType, reason }` (`AdminUsersController.SetAccountType` → `UserService.AdminSetAccountTypeAsync`).
- **Preconditions:** the target user exists and is a learner (role Child).
- **Flow (`UserService.AdminSetAccountTypeAsync`):**
  1. Normalize the type; unknown → 400.
  2. Trim `reason`; blank → 400; longer than 500 characters (`AccountTypeWriter.ReasonMaxLength`, the column size) → 400.
  3. Load the user; missing → 404. Role not Child → 400.
  4. The user's known age must fit the **new** type → otherwise 400 with that type's age message.
  5. The account already has that type → nothing changes and **no history row** is written (the history is of changes). The enrolment step (7) still runs: it is idempotent, and re-sending the override is how Support repairs a learner whose enrolment step failed. 200.
  6. Otherwise `AccountTypeWriter.TryWriteAsync` writes, in **one transaction**: `AccountType`, `AccountTypeChosenAt = now`, `AccountTypeSetByUserId = adminId`, conditional on the type **still being the one read in step 3**, and the `Users.AccountTypeChanges` row (`Source = AdminOverride`, previous type, new type, reason, admin). If another request changed the type in between, nothing is written and the answer is 409. Then one Information log line: admin id, user id, previous and new type, and the reason clipped to 200 characters.
  7. After the commit, the learner's current enrolment of the old type stops being current (`AccountTypeWriter.MoveEnrolmentsAsync`, as in the [first choice](#choosing-the-account-type-once)), so the app shows the track chooser. A failure there is logged as an error and never undoes the override.
- **Business rules:**
  - `AccountTypeSetByUserId` tells a Support change apart from the learner's own first choice (migration 010); the history row's `Source` says the same for every change since migration 013.
  - Progress is untouched: enrolments, completions and lesson progress made under the old type stay where they are. **Switching back loses nothing**: after a second override back, the learner picks the old track on the chooser (it shows `isEnrolled: true`) and continues where they were. The old track is not made current automatically.
  - The audit trail is the table `Users.AccountTypeChanges` (next process), written in the same transaction as the change; the log line remains for operations.
  - The override also works on an account that never chose: it then acts as the first choice, recorded as an `AdminOverride` with its reason.
- **Outcomes & failures:** 200 `"تم تغيير نوع الحساب"` (account type changed) with the profile; 400 `"نوع الحساب غير صالح (…)"`, `"سبب التغيير مطلوب"` (a reason is required), `"سبب التغيير لازم ميزيدش عن 500 حرف"` (the reason must not exceed 500 characters), `"نوع الحساب بيتحدد لحسابات المتعلمين بس"` or the age message; 404 `"المستخدم غير موجود"`; 409 `"نوع الحساب اتغيّر في نفس اللحظة من طلب تاني. حدّث البيانات وحاول تاني."` (changed by another request at the same moment; refresh and try again); 403 for a non-Platform admin; 401 without a token.

---

### Account type history and the user list (Platform admin)

- **Purpose:** let Support see who changed a learner's account type, from what and why, and find the learner in the first place. Detail: [docs/features/account-types.md](features/account-types.md).
- **Actors:** Platform admin (`AdminUsersController`, `[Authorize(Roles = AppRoles.Admin)]`). The endpoints span every account on the platform, not one university, so a University admin gets 403 for the whole endpoint, not a 404 per account.
- **Trigger / entry endpoint(s):**
  - `GET /api/admin/users/{userId}/account-type/history` (`AdminUserService.GetAccountTypeHistoryAsync`).
  - `GET /api/admin/users?accountType=&role=&search=&isActive=&page=&pageSize=` (`AdminUserService.ListAsync`, query parsed by `AdminUserFilter`).
- **Preconditions:** a valid Platform admin token.
- **Flow — history:** the user must exist (404 otherwise). Every `Users.AccountTypeChanges` row of the account, newest first: `id`, `previousType` (absent for a first choice), `newType`, `source` (`SelfChoice` \| `AdminOverride`), `reason` (absent for a self choice), `changedByUserId`, `changedByName` (absent once that account no longer exists) and `changedAt`.
- **Flow — list:** every filter is optional and they combine. `accountType` is `Child`, `UniversityStudent` or `none` (no type: learners who have not chosen, plus every parent and admin), any letter case; `role` is `Parent`, `Child`, `Admin` or `UniversityAdmin`; `search` is a case-insensitive contains-match on name or email, at most 100 characters; `isActive` filters on the account state. `page` starts at 1, `pageSize` is clamped to 1–100 (default 20). The answer is `{ items, page, pageSize, totalCount }`, newest first (`IX_Users_CreatedAt`, migration 013), each item `{ id, email, fullName, role, accountType, accountTypeChosenAt, age, isActive, createdAt }`.
- **Business rules:**
  - Each change writes exactly one row, in the same transaction as the change (`AccountTypeWriter`). `CK_AccountTypeChanges_Reason` requires a non-blank reason on an override, and `CK_AccountTypeChanges_SelfChoice` requires a self choice to have no previous type and to be made by the learner. `ChangedByUserId` has no foreign key, so the record outlives the admin's account; the rows themselves go with the learner's account (`ON DELETE CASCADE`).
  - **Backfill (migration 013).** Every account that already had a type got one row dated `AccountTypeChosenAt`: a `SelfChoice` when it was set by the learner, otherwise an `AdminOverride` whose previous type was never stored and whose reason says so. 013 also applied the enrolment transition once to accounts changed before it.
  - An unknown `accountType` or `role`, or a search over 100 characters, is a 400, never an empty page.
- **Outcomes & failures:** 200 with the envelope; 400 `"نوع الحساب غير صالح (Child | UniversityStudent | none)"`, `"الدور غير صالح (Parent | Child | Admin | UniversityAdmin)"` or `"كلمة البحث لازم متزيدش عن 100 حرف"`; 404 `"المستخدم غير موجود"` (history); 403 for anyone but a Platform admin; 401 without a token.

---

### University admins: assignment and removal

- **Purpose:** let a Platform admin appoint the person who manages one university's content, and remove them.
- **Actors:** Platform admin. The endpoints live on `AcademicsAdminController` (class-level `AppRoles.AnyAdmin`), and each action refuses a University admin with 403 (`AcademicAdminService`, `actor.IsPlatformAdmin`).
- **Trigger / entry endpoint(s):**
  - `GET /api/admin/academics/universities/{id}/admins` — the university's admins.
  - `POST /api/admin/academics/universities/{id}/admins` with body `{ email }` — appoint.
  - `DELETE /api/admin/academics/universities/{id}/admins/{userId}` — remove.
- **Preconditions:** the university exists. The person already has an active Parent (staff) account, or is already this university's admin (by email).
- **Flow — appoint (`AcademicAdminService.AssignUniversityAdminAsync` → `UsersBL.Services.AdminDirectoryService.GrantUniversityAdminAsync`):**
  1. Not a Platform admin → 403. University missing → 404.
  2. Trim the email; blank → 400.
  3. Load the account by exact email with its assignments; none → 400.
  4. The account is a Platform admin (`Admin`) → 400: a Platform admin is never demoted by accident.
  5. The account is not a `Parent` or an existing `UniversityAdmin` → 400. A learner account is refused: one mistyped email must not hand a child's account admin rights or end a student's learning account, and removal returns the account to Parent, which is right only for an account that was one.
  6. The account is inactive → 400.
  7. The account already administers **another** university → 400: one university per admin.
  8. Add a `Users.UniversityAdminAssignments` row `(UserId, UniversityId, AssignedAt, AssignedByUserId)` unless it already exists for this university, set `Role = UniversityAdmin`, and commit.
- **Flow — remove (`AdminDirectoryService.RevokeUniversityAdminAsync`):**
  1. Not a Platform admin → 403.
  2. Load the user and the assignment for this university; either missing → 404.
  3. Remove the assignment. If the account has no assignment left and is still a `UniversityAdmin`, its role becomes **Parent** — the one non-learner, non-admin role. Commit.
- **Business rules:**
  - The role travels in the access token, so the change applies when the next token is issued (sign-in or refresh); a token already issued keeps its role until it expires (`AdminDirectoryService` remarks).
  - The scope is read from the database on every request, not from the token: `GetManagedUniversityIdsAsync` returns a user's universities only while the account's role is still `UniversityAdmin` and it is active. A removed admin whose old token still says `UniversityAdmin` therefore manages **nothing** — every id reads as missing.
  - Appointing the same account to the same university again is a success with the existing assignment.
  - `UniversityAdminAssignments.UniversityId` has no foreign key to `LearningContent.Universities` (the cross-module convention); the user side cascades on delete (`FK_UniversityAdminAssignments_Users`, migration 010).
- **Outcomes & failures:**

  | Endpoint | Status | Message | Meaning |
  |---|---|---|---|
  | appoint | 200 | `"تم تعيين أدمن الجامعة"` | appointed, with `{ userId, fullName, email, assignedAt }` |
  | appoint | 400 | `"الإيميل مطلوب"` | email required |
  | appoint | 400 | `"مفيش حساب بالإيميل ده. الشخص لازم يسجّل الأول."` | no account with this email; the person must register first |
  | appoint | 400 | `"الحساب ده أدمن المنصة بالفعل وعنده كل الصلاحيات."` | already a Platform admin |
  | appoint | 400 | `"الحساب ده حساب متعلم. أدمن الجامعة لازم يكون حساب منفصل لولي أمر أو موظف، مش حساب طالب."` | a learner account; a University admin must be a separate Parent/staff account |
  | appoint | 400 | `"الحساب ده موقوف."` | the account is deactivated |
  | appoint | 400 | `"الحساب ده أدمن لجامعة تانية بالفعل. كل أدمن لجامعة واحدة."` | already admin of another university |
  | remove | 200 | `"تم إلغاء تعيين الأدمن"` | removed |
  | remove | 404 | `"الأدمن ده مش مربوط بالجامعة دي"` | not an admin of this university |
  | all | 404 | `"الجامعة غير موجودة"` | university not found |
  | all | 403 | `"ليس لديك صلاحية"` | caller is a University admin |

---

### Pro mode: a learner's own AI keys

- **Purpose:** let a technical learner use a paid model of their own choice for some AI tasks, at their own expense. The platform serves university students only through the free Gemini path (see [6.1](#61-routes-per-audience-behind-one-interface)); their own key is how they get a paid model.
- **Actors:** a signed-in learner — a University Student account, or a Child account only when `Ai:UserKeys:AllowChildAccounts` is on (off by default); the AI routing, which reads the key at the moment of a call.
- **Trigger / entry endpoint(s)** (`ElectroWorld/Controllers/Users/UserAiKeysController.cs`, `[Authorize]`, route `api/users/me/ai-keys` → `UsersBL/Services/UserAiKeyService.cs`):
  - `GET …/options` — whether this account may use its own keys, the providers (`Claude`, `OpenAI`, `Gemini`), the tasks (`hints`, `essay_grading`, `tutor`), the default model per provider, and the limit of 5 keys.
  - `GET …` — the learner's keys, never the keys themselves.
  - `POST …` `{ provider, apiKey, model?, tasks }` — add a key.
  - `PATCH …/{id}` `{ apiKey?, model?, tasks?, isActive? }` — rotate, change model or tasks, pause.
  - `DELETE …/{id}` — delete; its tasks go back to the platform route.
  - `POST …/{id}/test` — test a saved key now.
- **Preconditions:** `Ai:UserKeys:Enabled` (on by default); an allowed account (`UserAiKeyService.IsAllowedAsync`: role Child with account type UniversityStudent, or Child when children are allowed).
- **Flow — add (`UserAiKeysController.Add` → `UserAiKeyService.CheckCanAddAsync`, then `AddAsync`):**
  1. Pro mode off → 403.
  2. **Everything that can be checked locally, first** (`CheckCanAddAsync`), so a request that would be refused anyway costs no outside call: an allowed account (403); provider one of the three; key 20–400 characters with no whitespace; model, when given, `[A-Za-z0-9._:/-]`, at most 100 characters; at least one known task; at most 5 keys per learner (409).
  3. **Verify the key before anything is saved**: `Shared.Common.Ai.IAiKeyVerifier.VerifyAsync` (`AIIntegration/Routing/AiKeyVerifier.cs`) makes one tiny structured call (feature `key-check`, 64 output tokens, effort low, no fix turn) with the learner's key and model through the same connection the routing would use. A key the provider rejects is not saved: 400 with a message the learner can act on (rejected, rate limited, timed out, or could not reach the provider; an OpenAI key without a model is refused before any call).
  4. **Encrypt** the key with ASP.NET Data Protection, purpose `"Volt.UserAiKeys.v1"`, and store it in `Users.UserAiKeys.EncryptedKey` with `KeyHint` = `"…"` + its last four characters (migration 016).
  5. **One key per task**: the chosen tasks are taken from whichever key had them (`Users.UserAiTaskRoutes`, primary key `(UserId, Task)`), then mapped to this key.
- **Flow — change (`PATCH`, `UserAiKeyService.CheckCanUpdateAsync`, then `UpdateAsync`):** all or nothing — the key must be the learner's (404), and a new key, model and task list are validated **before** anything is sent or saved, so a refused change leaves the key as it was. A **rotation** (`apiKey`) is then verified with the stored provider and the new or stored model; a key that fails is not saved (400), and a saved rotation clears the key's last error. `tasks`, `model` and `isActive` change without a call.
- **Flow — use:** when a learner's AI call is routed (`AIIntegration/Routing/AiCallerResolver.ResolveAsync`), Pro mode is on, and the account may use its own key, `IUserAiKeyStore.GetForTaskAsync` (implemented by `UserAiKeyService`) returns the active key mapped to the task, decrypted, and it is put **first** on the route — before the platform paths. Every call reports its outcome back (`RecordOutcomeAsync`): `LastUsedAt` on success, `LastErrorAt` and a short code (`AiOutcomes.Describe`: `rejected` when the provider refused the key — Claude 401/403, Gemini or OpenAI 401/403 —, `rate_limited`, `timeout`, `unusable_reply`, `failed`) on failure, so the screen can show that a key stopped working. On the assessment seam a learner's key gets its own deadline before the platform route takes over (`Ai:Assessment:UserKeyHintTimeoutSeconds` 10, `UserKeyEssayTimeoutSeconds` 20). Its spend is recorded as provider `UserKey`, at no cost to the platform (see [6.8](#68-ai-spend-recording-flushing-and-the-report)).
- **Business rules:**
  - **A key is never returned.** Responses carry `keyHint` only; nothing but `GetForTaskAsync` (at the moment of a call) and `RevealForTestAsync` (for the test and rotate endpoints, server-side) ever decrypts it. `CodeHygieneTests` fails the build if a response type carries `EncryptedKey` or `ApiKey`.
  - **The key ring must persist.** `ElectroWorld/Program.cs` persists the Data Protection key ring to `DataProtection:KeysPath` (default `App_Data/dp-keys`, relative to the content root) under the application name `ElectroWorld`. Losing the ring makes every stored key unreadable: that is reported as "no key" (the platform route answers) and logged, and the learner enters the key again. On several servers, point the path at shared storage. A host without a persisted ring (a test, a tool) gets an in-memory one from `UsersModule`.
  - **A failing key never costs the learner an answer.** It is a path like any other: its failure is counted on its **own** breaker (`{seam}:userkey:{keyId}`), so one learner's broken key never opens a breaker for anyone else, and the platform route answers.
  - A key or route belongs to its learner: every read and write filters by the token's user id, and another learner's key id is a 404 like a missing one. Keys and routes go with the account (`ON DELETE CASCADE`).
  - Pro mode sends the learner's data to the provider they chose, under their own account — see [Sending data to a third party](#sending-data-to-a-third-party).
- **Outcomes & failures:** 200 with the envelope (`"تم حفظ المفتاح"`, `"تم التعديل"`, `"تم حذف المفتاح"`, test `"المفتاح شغال"` / `"المفتاح مش شغال"` with `{ ok, model, error }`); 400 for a key the provider refused or an invalid provider, key, model or task list; 403 `"مفاتيح الـ AI الخاصة متاحة لحسابات الطلاب الجامعيين بس"` (own AI keys are for university student accounts only) or `"مفاتيح الـ AI الخاصة مقفولة حالياً"` (Pro mode is off); 404 `"المفتاح غير موجود"` (key not found); 409 `"أقصى عدد مفاتيح 5"` (5 keys at most); 401 without a token.

---

### Roles, account status and parent–child links

- **Purpose:** explain who may do what, and which account-level states exist.
- **Actors:** Child, Parent, UniversityAdmin, Admin; database operators.
- **Trigger / entry endpoint(s):** role checks run on every `[Authorize(Roles = ...)]` endpoint. The only endpoints that change a role are the University admin assignment and removal (previous process); none manages activation or links.
- **Preconditions:** none.
- **Flow:**
  1. The role is stored in `Users.Users.Role` and copied into the access token at issue time (`AuthService.IssueTokensAsync` → `JwtTokenGenerator`).
  2. ASP.NET Core authorization compares the token's role claim with the `Roles` of the endpoint. A mismatch returns 403 with the envelope, written by the JWT bearer `OnForbidden` event in `Program.cs` (see [Response shapes](#response-shapes)).
  3. On endpoints open to both kinds of admin (`AppRoles.AnyAdmin`), the service then decides the university scope from the database (`ContentBL.Services.ContentAccess`, see section 4).
- **Business rules:**
  - Roles a user can choose through the API: `Child` (default) and `Parent` (`AuthService.NormalizeRole`). `UsersBL.UserRoles` and `Shared/Users/AppRoles` also define `Admin` and `UniversityAdmin`, which are never chosen at registration.
  - **Admin (Platform admin) can't be obtained through any endpoint**; it must be set directly in the database. **UniversityAdmin** is granted and removed only by a Platform admin (previous process). Migration 010 recreates the role CHECK as `CK_Users_Role`: `Parent`, `Child`, `Admin`, `UniversityAdmin`.
  - Where roles are enforced: see the role table in section 8 (*Request pipeline and authentication*). In short: content and university-structure writes, image upload, content import, Google Drive folders, and lesson and chapter quizzes with their questions and options are open to both kinds of admin, scoped by university; categories and topics, platform quizzes (Standalone, Placement), the tutoring and circuit-lab admin endpoints, the account-type override and the user list are Platform admin only; placement and level skip are Child only; everything else behind `[Authorize]` accepts any authenticated user.
    No endpoint is restricted to `Parent`, and there are no Parent-specific features.
  - A role changed in the database takes effect when the next token is issued (login or refresh), because the claim is copied at issue time.
  - `IsActive` is only checked at email login, Google login and refresh (`AuthService`). No endpoint changes it. Access tokens already issued keep working until they expire.
  - **Parent–child links aren't implemented as a flow.** `Users.ParentChildLinks` is mapped in `UsersDbContext`: unique `(ParentUserId, ChildUserId)`, and the script also has a no-self-link CHECK. No repository, service or endpoint reads or writes it.
  - No endpoint deletes a user.
- **Outcomes & failures:**
  - 403 `"ليس لديك صلاحية"` (you do not have permission) when the role doesn't match.
  - 401 `"غير مصرح لك بالوصول"` (you are not authorized) when the token is missing, invalid or expired.

---

## 4. Content module

The learning catalogue: `ContentBL`, `ContentDA`, exposed by `ElectroWorld/Controllers/Content/*` under `/api/content`, `/api/academics`, `/api/admin/academics`, `/api/admin/imports`, `/api/admin/drive-sources` and `/uploads`. All endpoints require a token. Every write is open to **both kinds of admin** (`AppRoles.AnyAdmin`) and scoped by university inside the service ([Admin scope](#admin-scope-contentaccess)); a learner never reaches a write. Levels, lessons, lesson contents, the university structure and imports live in schema `LearningContent`. Assessment reaches this module only through `ILevelCatalog` and `ILessonAvailability`. Feature detail: [docs/features/university-structure.md](features/university-structure.md), [docs/features/draft-publishing-and-visibility.md](features/draft-publishing-and-visibility.md), [docs/features/protected-media.md](features/protected-media.md), [docs/features/content-import.md](features/content-import.md).

### Admin scope (ContentAccess)

**Rule.** The Platform admin has every University admin permission and can enter any university. A University admin "cannot see or edit anything outside their university, even if they know the link". Content that belongs to **no** university — the kids track and the original courses — is the Platform admin's alone. `ContentBL/Services/ContentAccess.cs` is the one place this is decided.

**How a request is scoped.**

1. The controller builds a `ContentActor` from the token (`ContentActor.From`: `IsPlatformAdmin` = role `Admin`, `IsUniversityAdmin` = role `UniversityAdmin`), never from a request body.
2. `ContentAccess.ScopeAsync` turns it into an `AdminScope`: every university for the Platform admin; for a University admin, the universities `IAdminDirectory.GetManagedUniversityIdsAsync` returns (read from the database on every request, and empty once the account is no longer an active `UniversityAdmin`); nothing for anyone else.
3. `AdminScope.Covers(universityId)` is true for the Platform admin, and for a University admin only when the id is one of theirs — so `null` (no university) is never covered for them.
4. Every admin read or write that names an id resolves the university behind it and asks `Covers`: `CanManageTrackAsync`, `CanManageLevelAsync` and `CanManageLessonAsync` through the track, `CanManageLessonContentAsync` through the lesson, `CanManageFacultyAsync`, `CanManageStudyYearAsync`, `CanManageDepartmentAsync` through the faculty. A missing row is simply "not covered".
5. **References** are stricter (`CanManageReferenceAsync`): the Platform admin always; a University admin only when the reference's `OwnerUniversityId` is theirs **and** every subject it is linked to is in their university. A reference linked across universities has no owner (see *University structure administration*) and is therefore the Platform admin's.

**A refusal is reported exactly like a missing row**, with the same message and status — 404 on the scoped endpoints (`ResultCodes.NotFound` through `ElectroWorld/Api/ResultResponses.cs`). Confirming that an id exists in someone else's university would itself be seeing outside one's own (see also [Admin scope: 404, never 403](#admin-scope-404-never-403)). The only 403s are the role check of the endpoint and the Platform-admin-only actions (creating, editing, changing the status of or deleting a university, and listing, appointing or removing its admins).

**Secure by default.** Endpoints that predate `ContentAccess` kept `[Authorize(Roles = "Admin")]` until each was deliberately opened to University admins with a check from here. Opened since: the quiz, question and option endpoints (through `Shared/Content/IContentScope`, implemented by `ContentBL/Services/ContentScopeService.cs` on top of this class — [Quiz authoring scope](#quiz-authoring-scope-for-university-admins)), the reads of categories and topics, and Google Drive folders. Still Platform-admin-only today: category and topic writes, Standalone and Placement quizzes, the tutoring and circuit-lab admin endpoints, and the account-type override, history and user list.

**Scheduled work re-reads authority.** `ContentAccess.StillAdministersAsync(userId, universityId)` answers whether an account is still an active Platform admin (`IAdminDirectory.IsActivePlatformAdminAsync`) or still manages that university — what a Drive folder's scheduled sync asks before acting on its connecting admin's behalf.

**Learner reads by an admin outside their scope** get the learner view, not the admin view: `LessonService.GetByLevelIdAsync` and `GetDetailAsync` show drafts only when `CanManageLevelAsync` / `CanManageLessonAsync` is true.

---

### Learner visibility (one definition)

**Rule.** A draft is visible only to the admins responsible for it and, to a learner, behaves as if it does not exist — in lists, when opened, in counters, in lesson locking and in progress. `ContentDA/Queries/LearnerVisibility.cs` is the one definition, and every student-facing read applies it.

| Query | Visible when |
|---|---|
| `IQueryable<Lesson>.PublishedContent()` | the lesson's **content** is published: the lesson is published (`IsPublished`, kept equal to `Status = 'Published'`); its subject, if any, is not a Draft (an Archived subject stays visible: those who started continue); its university, if any, is `Active`; its reference, if any, is not a Draft. It ignores the chapter's archive state, so it is only for existence checks and reads shared by every learner — never the final gate on a learner's own action |
| `IQueryable<Lesson>.VisibleToLearners()` | what **any** learner sees: published content in a chapter that is **not archived**. For shared, publicly cached reads and for a caller with no history |
| `IQueryable<Lesson>.VisibleToLearner(learnerId)` | what **this** learner sees: the same, **plus the archived chapters they started** — any `LearningProgress` on a lesson of the chapter, or a `ChapterCompletion` (the same "students started it" test the admin's archive uses, `LevelRepository.CountLearnersAsync`) |
| `VisibleTo(learnerId?)` | `VisibleToLearner` when the learner is known, `VisibleToLearners` when not |
| `IQueryable<Level>.VisibleToLearners()` / `VisibleToLearner(learnerId)` / `VisibleTo(learnerId?)` | the level has at least one published lesson whose reference (if any) is not a Draft, its subject and university pass the same checks, and the same archive rule holds |
| `IQueryable<Track>.OpenToNewLearners()` | a subject a **new** student may choose: `Published`, active, its university `Active`, and (for a university subject) at least one `Published` reference with a published lesson in a non-archived chapter of this subject |

**An archived chapter disappears for anyone who has not started it and stays, with its lessons, for everyone who has** — in every read that knows who is asking, so a learner who has a chapter on their map can also open its lessons, and nobody else can.

**Who applies it.** Every read that knows the learner passes their id: `LessonRepository.GetPublishedAsync` (home feed), `GetVisibleByLevelIdAsync` (lesson list, lesson gate, chapter completion), `GetVisibleWithContentsAsync` (lesson detail), `IsVisibleAsync` (lesson completion and progress, lesson access); `LevelRepository.GetVisibleAsync` / `GetVisibleByIdAsync` (the chapter map, `ChapterService`, `TrackService`); the academic catalogue's counts. Across modules, `Shared/Content/ILessonAvailability`:
- `IsPublishedAsync(lessonId)` is **content-only** (`PublishedContent`; null when the lesson does not exist) — for existence checks and the publicly cached lesson-quiz header;
- `IsVisibleToAsync(lessonId, learnerId)` is the gate on a learner's own action — starting a lesson's quiz (`QuizAttemptService`);
- `GetPublishedLessonsAsync(levelId, learnerId)` and `GetPublishedLessonsAsync(learnerId)` **require the learner**, so level-skip sampling and crediting and placement crediting see that learner's chapters.

`Shared/Content/ILessonMaterial.GetAsync(lessonId, learnerId)` gives the tutor a lesson's teaching text only when this learner may see it. The two publicly cached level reads use the shared view and so leave archived chapters out for everyone ([Response caching](#response-caching)). `TrackRepository.IsReadableByLearnersAsync` is the track-level version used by the chapter map: not a Draft and its university, if any, `Active`.

**Why one definition.** "Lesson reading does not filter drafts" was a leak with many doors — the lesson list, opening a lesson by id, the progress write, the access check, the chapter map's counts, the home feed, the AI's lesson material — and each had its own idea of "published". Progress on a draft was the most expensive one: it recorded a completion, paid Sparks and could complete a chapter (`LearningProgressService.MarkLessonCompleteAsync` now answers 404 instead).

**Suspension keeps progress.** A suspended or archived university hides all its content at once; nothing is deleted, so progress is there again when it is `Active` (`AcademicAdminService.SetUniversityStatusAsync`).

---

### Browsing the learning catalogue (levels, lessons, lesson contents, content types)

- **Purpose:** give the app the ordered list of levels, each level's lessons, and a lesson's content blocks for display — only what a learner may see.
- **Actors:** any signed-in user (Child, Parent, admins, including guests). Admins responsible for a level or lesson additionally see its drafts.
- **Trigger / entry endpoint(s):**
  - `GET /api/content/levels`
  - `GET /api/content/levels/{id}`
  - `GET /api/content/levels/{levelId}/lessons`
  - `GET /api/content/lessons/{id}`
  - `GET /api/content/lessons/published` (home feed)
  - `GET /api/content/content-types`
  - Admin view of a subject's levels: `GET /api/content/levels/admin?trackId=` (see *Level management*).
- **Preconditions:** a valid access token. All Content controllers carry `[Authorize]`.
- **Flow:**
  1. Levels: `LevelService.GetAllAsync` returns the levels visible to **any** learner (`LevelRepository.GetVisibleAsync(learnerId: null)` — archived chapters left out for everyone), sorted by `Order`, then `Id`. `GetByIdAsync` returns one such level or 404. Both are publicly cached (`PublicContent`), so they never depend on who asks.
  2. Lessons of a level (`LessonService.GetByLevelIdAsync`): if the caller may manage the level (`ContentAccess.CanManageLevelAsync`), every lesson with its `status`, sorted by `SortOrder`. Otherwise, an empty list when the level is not visible **to this caller**, else the lessons visible to them (`GetVisibleByLevelIdAsync` with their id: an archived chapter they started is still theirs).
  3. Lesson detail (`LessonsController.GetDetail`): for role Child the lesson gate runs first (`LearningProgressService.GetLessonAccessAsync`; a locked lesson is 403, see *Lesson unlocking*). Then `LessonService.GetDetailAsync` loads the lesson with its `LessonContents` sorted by `SortOrder` and each content's `ContentType` name — any lesson for an admin who may manage it, one visible to the caller for everyone else.
  4. Home feed (`LessonService.GetPublishedAsync`): every lesson visible to the caller in level order, each marked `completed`, `inProgress` (the first not completed) or `locked`.
  5. Content types: `ContentTypeService.GetAllAsync` reads `LearningContent.ContentTypes` sorted by `Id`.
  6. Image URLs in `mediaUrl` are server-relative (e.g. `/uploads/lessons/<guid>.png`) and are fetched **with the access token** (see *Protected media*).
- **Business rules:**
  - Draft and Hidden lessons, archived or empty levels, Draft subjects and Draft references, and everything in a suspended university are invisible to learners, parents and admins of other universities (`LearnerVisibility`). A level with no visible lesson is not listed.
  - An unknown or invisible level id on the lessons list returns an empty list, not an error, so the response does not confirm the level exists (`LessonService.GetByLevelIdAsync`).
  - A draft or hidden lesson opened by id is a 404, exactly like a lesson that was never created (`LessonService.GetDetailAsync`).
  - Content types are a lookup table the API never modifies; no endpoint creates them.
- **Outcomes & failures:**
  - 200 `"تمت العملية بنجاح"` (operation succeeded) with data.
  - `GET /api/content/levels/{id}`: 404 `"المستوى غير موجود"` (level not found).
  - `GET /api/content/lessons/{id}`: 404 `"الدرس غير موجود"` (lesson not found); 403 with the gate's message for a Child on a locked lesson.
  - 401 without a token.

---

### University structure administration

- **Purpose:** let admins build a university's catalogue: University → Faculty → Year → Department → Subject → Reference. Chapters and lessons of a subject are then managed through the level and lesson endpoints.
- **Actors:** Platform admin (everything); University admin (their own university below the university itself). Detail: [docs/features/university-structure.md](features/university-structure.md).
- **Trigger / entry endpoint(s)** (`ElectroWorld/Controllers/Content/AcademicsAdminController.cs`, `[Authorize(Roles = AppRoles.AnyAdmin)]`, → `ContentBL/Services/AcademicAdminService.cs`):

  | Level | Endpoints |
  |---|---|
  | Universities | `GET /api/admin/academics/universities`; Platform admin only: `POST .../universities`, `PUT .../universities/{id}`, `PATCH .../universities/{id}/status`, `DELETE .../universities/{id}`, and the admin assignment endpoints (see section 3) |
  | Faculties | `GET` / `POST .../universities/{id}/faculties`, `PUT .../faculties/{id}`, `PATCH .../faculties/{id}/status`, `DELETE .../faculties/{id}` |
  | Years | `GET` / `POST .../faculties/{id}/years`, `PUT .../years/{id}`, `PATCH .../years/{id}/status`, `DELETE .../years/{id}` |
  | Departments | `GET` / `POST .../years/{id}/departments`, `PUT .../departments/{id}`, `PATCH .../departments/{id}/status`, `DELETE .../departments/{id}` |
  | Subjects | `GET .../years/{id}/subjects?departmentId=`, `POST .../years/{id}/subjects`, `PUT .../subjects/{id}`, `PATCH .../subjects/{id}/status`, `DELETE .../subjects/{id}` |
  | References | `GET` / `POST .../subjects/{id}/references`, link `POST .../subjects/{id}/references/{referenceId}`, unlink `DELETE .../subjects/{id}/references/{referenceId}`, `PUT .../references/{id}`, `PATCH .../references/{id}/status`, `DELETE .../references/{id}` |

- **Preconditions:** an admin token; every id inside the caller's scope.
- **Flow (common to every action):**
  1. Resolve the scope (`ContentAccess.ScopeAsync`) and check the id (`Covers`, `CanManage…Async`); outside it → 404 with the "not found" message of that level.
  2. Validate the input: names required and at most 200 characters (a reference title 300, an instructor name 150); codes `^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$` (3–40 lower-case letters, digits or `-`); statuses from the fixed lists, any letter case.
  3. Check uniqueness in the parent (409 on a clash), then save.
- **Business rules:**
  - **Universities** (Platform admin only, 403 otherwise): `code` is unique and fixed at creation; a new university is `Active`. Status `Active` | `Suspended` | `Archived`: anything but Active hides every subject of the university from its students at once (`LearnerVisibility`), with progress kept. **An Archived university is also closed to new content**: creating a faculty, year, department, subject or reference under it, linking a reference to one of its subjects, uploading an import into it or approving one answers 409 until it is made Active or Suspended again (`AcademicAdminService.IsArchivedUniversityAsync`, `ImportService.CreateAsync`, `ImportApprover.ApproveAsync`). A Suspended university stays open, so content can be prepared while it is hidden. Delete only a university with no faculties, no subjects and no student profile (409 otherwise: suspend or archive it). A University admin's university list contains only their own.
  - **Faculties**: name unique within the university. **Years**: `kind` is `Preparatory`, `First` … `Seventh`, once per faculty; `sortOrder` defaults to the kind's rank; `hasDepartments` says whether its students choose a department, and cannot be turned off while the year has departments (409). **Departments** can be added only to a year that has departments (400); name unique within the year. Faculties, years and departments are `Active` | `Archived`.
  - **Subjects** are Tracks: created as a **Draft**, `LearnerType = UniversityStudent`, `UsesChapters` and `AllowsSelfDeclaredSkip` on, placed in the year's university, the year and optionally a department of that year. Title unique within the year and department (it is the import's matching key); `code` unique, generated when not sent. Status `Draft` | `Published` | `Archived`: Archived hides the subject from new students while those who started continue; a subject with enrolments cannot go back to Draft (409). `isVisibleToStudents` in the admin response is `OpenToNewLearners` — Published, in an active university, with a published reference that has a published lesson. Only subjects with a university are handled here; anything else is 404.
  - **References** are created as a **Draft**, owned by the subject's university (`OwnerUniversityId`) and linked to the subject. `sourceType` is `book`, `slides` or `section` (`ReferenceSourceTypes.Normalize` also accepts plural, Arabic and 007's `lecture`, read as slides); `academicYear` 2000–2100; `instructorRole` `Doctor` or `TA`. Unique within a subject by source type + title + academic year + instructor: a duplicate is a 409 naming the existing reference.
  - **Linking a reference to another subject** stores one book once for several subjects. Linking it into a second university makes it **shared**: `OwnerUniversityId` becomes null and from then on only the Platform admin may edit it. Linking an already-linked reference is a success.
  - Editing a reference updates `ChapterSource` of all its lessons to its source type, so the tutor's "working from the slides" stays right.
  - **Nothing with students under it is deleted.** Every delete answers 409 and says to archive instead when there are children or students: a faculty with years or student profiles; a year with departments, subjects or profiles; a department with subjects or profiles; a subject with chapters, references or enrolments; a reference that any student enrolled from, has lesson progress or a chapter completion through, or that still has lessons. A reference with lessons in the subject cannot be unlinked (409: archive it). These 409s carry a machine-readable `code` (`InUse` when other structure still belongs to it, `HasLearners` when students started it) so the dashboard can offer "archive" without reading the message ([Result codes](#result-codes-and-http-status)).
  - The admin's subject list (`AcademicAdminService.GetSubjectsAsync`) is **one query** whatever its length: the counts and the "visible to students" flag are correlated subqueries of the same statement (it used to be five queries per subject).
  - A reference with learners cannot go back to Draft (409).
- **Outcomes & failures:** 200 with the envelope and the saved item (`"تم إنشاء الجامعة"`, `"تم إضافة الكلية"`, `"تم إضافة السنة"`, `"تم إضافة القسم"`, `"تم إضافة المادة"`, `"تم إضافة المرجع"`, `"تم ربط المرجع بالمادة"`, … per action); 400 for invalid input; 404 `"الجامعة غير موجودة"`, `"الكلية غير موجودة"`, `"السنة غير موجودة"`, `"القسم غير موجود"`, `"المادة غير موجودة"`, `"المرجع غير موجود"` for missing **or out-of-scope** ids; 409 for name, code or kind clashes, for deletes or status changes that would strand students, and `"الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول"` (this university is archived and closed to new content; make it Active first); 403 for a University admin on a Platform-admin-only action; 401 without a token.

---

### The student's university catalogue and academic profile

- **Purpose:** let a University Student find their subject — University → Faculty → Year → Department → Subject → source type → academic year → instructor/reference — and study it chapter by chapter, changing any choice at any time without losing progress.
- **Actors:** a learner whose account type is `UniversityStudent`.
- **Trigger / entry endpoint(s)** (`ElectroWorld/Controllers/Content/AcademicsController.cs` → `ContentBL/Services/AcademicCatalogService.cs`):
  - Browse: `GET /api/academics/universities`, `GET /api/academics/universities/{id}/faculties`, `GET /api/academics/faculties/{id}/years`, `GET /api/academics/years/{id}/departments`, `GET /api/academics/years/{id}/subjects?departmentId=`, `GET /api/academics/subjects/{id}/references`.
  - Choices: `GET /api/academics/me`, `PUT /api/academics/me/profile` `{ universityId, facultyId, studyYearId, departmentId? }`, `PUT /api/academics/me/subjects/{id}` `{ referenceId? }`.
  - Study: `GET /api/content/chapters?trackId={subjectId}` (the chapter map).
- **Preconditions:** a valid token and the account type `UniversityStudent`.
- **Flow:**
  1. **Gate** (`AcademicCatalogService.GateAsync`, every endpoint except `GET me`): account type `UniversityStudent` → continue; no type yet **and** a learner account (`ILearnerAccount.IsLearnerAsync`: role Child) → 409 "choose the account type first", since they can fix it; a Child account, or a Parent or admin account (no type, nothing to choose) → 403.
  2. **Browse.** Each list shows only what is open: `Active` universities, faculties, years and departments; subjects `OpenToNewLearners` in active structure. Each item carries the number of open subjects under it. A year without departments answers an empty department list (the app skips the step); a year with departments requires `departmentId` for its subjects. Subjects are the department's own plus those the whole year shares (no department), plus any the student already studies even if archived since (but never a Draft).
  3. **References** of a subject: the Published references — and the archived one the student already studies from — that have at least one visible lesson in a non-archived chapter of this subject. The response also lists the distinct `sourceTypes`, `academicYears` and instructors, so the app asks only the questions with more than one answer.
  4. **Profile** (`SaveProfileAsync`): the university, faculty and year must be active and belong to each other; `departmentId` is required exactly when the year has departments, and refused otherwise. One `LearnerAcademicProfiles` row per student, overwritten in place.
  5. **Choose a subject** (`ChooseSubjectAsync`): the subject must be open to new students or already studied by this student; the `referenceId`, when sent, must be a Published reference linked to the subject (or the archived one the student already uses). Every other enrolment loses `IsCurrent`; the subject's enrolment is created (`LearnerType = UniversityStudent`) or re-opened, made current, and its `ReferenceId` set (null keeps the previous reference).
  6. `GET /api/academics/me` returns the account type, the profile, the current enrolment and all university enrolments, each with `isAvailable` (false once its subject is a Draft again or its university is no longer Active), completed chapters and visible chapters.
- **Business rules:**
  - **Every choice can change at any time, and progress never moves.** Progress lives on lessons and chapters of a subject (`LearningProgress`, `ChapterCompletions`), never on the profile or the reference, so it stays where it was — under the old university too — and is there again if the student comes back.
  - Finishing a chapter from **any** reference completes it, so switching reference mid-subject costs nothing (see *University chapters*).
  - University subjects are chosen here only; `PUT /api/content/learner-type` refuses them (`"مواد الجامعات بتتختار من PUT /api/academics/me/subjects/{id}"`) (`TrackService.ResolveTrackAsync`).
  - Two taps at once: a `DbUpdateException` on save is a 409 with nothing saved; a retry succeeds.
- **Outcomes & failures:** 200 with the envelope (`"تم حفظ اختيارك"` on the two writes); 400 `"الجامعة والكلية والسنة لازم يكونوا متاحين وتابعين لبعض"` (university, faculty and year must be available and belong together), `"السنة دي فيها أقسام، فلازم تختار قسم تابع لها"` / `"السنة دي من غير أقسام، فمتبعتش قسم"` (department required / not allowed), `"السنة دي فيها أقسام، اختار القسم الأول"` (choose the department first), `"المرجع ده مش متاح للمادة دي"` (reference not available for this subject); 403 `"المسار الجامعي لحسابات الطلاب الجامعيين بس"` (university track is for university student accounts only); 404 for a university, faculty, year or subject that is not open; 409 `"اختار نوع الحساب الأول (PUT /api/users/me/account-type)"` (choose the account type first) or a lost race; 401 without a token.

---

### Level management (create, update, archive, delete)

- **Purpose:** let admins maintain the ordered levels of a track: the kids ladder's worlds, or a university subject's chapters. A chapter students have used is archived, never deleted.
- **Actors:** Platform admin; University admin for their own university's subjects (`AppRoles.AnyAdmin`, scope checked in `LevelService`).
- **Trigger / entry endpoint(s):**
  - `POST /api/content/levels` `{ title, description?, trackId? }`
  - `PUT /api/content/levels/{id}` `{ title, description? }`
  - `PATCH /api/content/levels/{id}/archive` `{ isArchived }`
  - `DELETE /api/content/levels/{id}`
  - `GET /api/content/levels/admin?trackId=` — every level of one subject (empty and archived ones included) with `isArchived` and `learnerCount`; not cached.
  - Reordering: see *Reordering by absolute order* and *Reordering by swap*.
- **Preconditions:** an admin token, and the track or level inside the caller's scope.
- **Flow:**
  1. **Create** (`LevelService.CreateAsync`):
     - the track is `trackId`, or the kids track (code `kids`) when it is omitted — what every level used to belong to;
     - missing or out-of-scope track → 404 (so a University admin must send one of their subjects; the kids track is the Platform admin's);
     - `Order = (max Order within that track, or 0) + 1`; insert into `LearningContent.Levels` with `TrackId` and commit.
  2. **Update** (`LevelService.UpdateAsync`): load the level (missing or out of scope → 404), set `Title` and `Description`, commit. `Order` isn't touched.
  3. **Archive** (`LevelService.SetArchivedAsync`): set `IsArchived`; `ArchivedAt` is stamped the first time and cleared when the level is brought back.
  4. **Delete** (`LevelService.DeleteAsync`):
     - missing or out of scope → 404;
     - count the level's learners (`LevelRepository.CountLearnersAsync`: distinct users with lesson progress in it or a chapter completion of it); any → 409, archive it instead;
     - otherwise remove it and commit; `FK_Lessons_Levels` (`DeleteBehavior.Restrict`) still refuses a level that has lessons, and that `DbUpdateException` becomes a 400.
- **Business rules:**
  - Every level now belongs to a track. New levels go to the end **of their track**, and the client can't set `Order` (`LevelService.CreateAsync`, `CreateLevelRequest` has no order).
  - Update never changes order (`LevelService.UpdateAsync`).
  - **Completed progress never regresses**, so a level with any learner is archived, not deleted (`LevelService.DeleteAsync`).
  - **What archiving does.** An archived level is excluded from the publicly cached `GET /api/content/levels` for everyone, and from every per-learner read — the chapter map, its lesson list, lesson detail, the lesson's quiz, its images, level-skip sampling — of every learner who had not started it; a learner who had (a chapter completion, or any lesson progress in it) still sees it, opens its lessons and keeps their progress (`LearnerVisibility.VisibleToLearner`, `ChapterService.GetMapAsync`). A subject whose only published lessons sit in archived chapters is not open to new students (`OpenToNewLearners`), and the import does not join an archived chapter (it creates a new one and warns, `ImportApprover`).
  - Deleting a level doesn't renumber the others, so gaps in `Order` remain.
  - Next-order values are computed as max + 1 without a lock or unique constraint, so concurrent creates can get the same `Order`.
  - Admin responses carry `isArchived` and `learnerCount`, so the admin sees the reach of a change before making it.
  - Cross-module effects:
    - `Assessment.Quizzes.LevelId` and `Assessment.UserPlacements.PlacedLevelId` point at levels **without a foreign key** (`db/migrations/000_AssessmentSchema.sql` header). Deleting a level doesn't check or clean them up.
    - The placement test reads levels only through `ILevelCatalog` (`ContentBL.Services.LevelCatalogService.GetLevelsInOrderAsync`). `PlacementEngine.SelectQuestionIdsAsync` keeps only quizzes of levels that still exist, so a deleted level's LevelAssessment quiz drops out of placement.
    - Creating a quiz with a `levelId` that doesn't exist is refused (a quiz's level cannot be changed after creation) by `QuizService.EnsureReferenceExistsAsync` (404 `"المستوى رقم {id} غير موجود"`, level {id} not found).
- **Outcomes & failures:**

  | Endpoint | Status | Message | Meaning |
  |---|---|---|---|
  | create | 200 | `"تم إنشاء المستوى بنجاح"` | level created, with `isArchived: false`, `learnerCount: 0` |
  | create | 404 | `"المادة المحددة غير موجودة"` | the track is missing or outside the caller's scope |
  | update | 200 | `"تم تعديل المستوى بنجاح"` | level updated |
  | update, archive, delete | 404 | `"المستوى غير موجود"` | level not found or outside the caller's scope |
  | archive | 200 | `"تم أرشفة المستوى"` / `"تم إرجاع المستوى من الأرشيف"` | archived / brought back |
  | delete | 200 | `"تم مسح المستوى بنجاح"` | level deleted |
  | delete | 409 | `"فيه {n} طالب بدأوا الشابتر ده، فمينفعش يتمسح. اعمله أرشيف بدل كده (PATCH .../archive)."` | {n} students started this chapter; archive it instead |
  | delete | 400 | `"مينفعش تمسح المستوى ده لأن فيه دروس مرتبطة بيه، امسح الدروس الأول"` | can't delete this level because lessons are linked to it; delete the lessons first |
  | admin list | 404 | `"المادة غير موجودة"` | subject not found or outside the caller's scope |
  | all | 403 | | not an admin |
  | all | 401 | | no token |

---

### Lesson management (create, update / move, delete)

- **Purpose:** let admins author lessons inside a level, tie a university lesson to the reference it was taken from, move lessons between levels, and remove a draft nobody has started.
- **Actors:** Platform admin; University admin for their own university's lessons (`AppRoles.AnyAdmin`, scope checked in `LessonService`).
- **Trigger / entry endpoint(s):**
  - `POST /api/content/lessons` `{ levelId, title, description?, lessonType?, referenceId? }`
  - `PUT /api/content/lessons/{id}` `{ levelId, title, description?, lessonType?, referenceId? }`
  - `DELETE /api/content/lessons/{id}`
- **Preconditions:** an admin token. The target level exists and is inside the caller's scope; for update and delete, so is the lesson.
- **Flow:**
  1. **Create** (`LessonService.CreateAsync`):
     - the level must exist and be manageable by the caller (`ContentAccess.CanManageLevelAsync`), otherwise 404;
     - `lessonType` must be `lesson` (default) or `finalLevelQuiz` (`LessonTypes`);
     - `referenceId`, when sent, must be linked to the level's subject (`ResolveReferenceAsync` → `IReferenceRepository.GetLinkedAsync`); a level with no track cannot take one;
     - `SortOrder = (max SortOrder in that level, or 0) + 1`;
     - `ReferenceId` and `ChapterSource = reference.SourceType` are set together, so code that still reads `ChapterSource` sees the same thing;
     - the lesson starts as a **Draft** (`LessonPublishing.MakeDraft`: `Status = Draft`, `IsPublished = false`), `CreatedAt = UtcNow`; commit.
  2. **Update** (`LessonService.UpdateAsync`):
     - load the lesson and the target level, both manageable by the caller (404 otherwise); check `lessonType`;
     - `referenceId` omitted (null) **keeps** the lesson's reference: an old client that does not know the field must not detach a university lesson from its source; a sent one must be linked to the target level's subject;
     - set `Title`, `Description`, `LessonType`, `ReferenceId`, and `ChapterSource` from the reference;
     - if `levelId` differs from the current one, set `SortOrder = (max SortOrder in the new level) + 1` and change `LevelId`;
     - commit. When the level or the reference changed, the response's `affectedLearners` says how many learners have progress in the lesson.
  3. **Delete** (`LessonService.DeleteAsync`):
     - missing or out of scope → 404;
     - a lesson that was **ever published** (`PublishedAt` set) or that **any learner has progress in** → 409: hide it instead (`PATCH .../publish` with `false`);
     - otherwise load its `LessonContents`, delete each content's image file (`LocalImageStorageService.DeleteImage`; only URLs under `/uploads/lessons/`), remove the content rows and the lesson row, and commit them **together in one `SaveChanges`**.
- **Business rules:**
  - A new lesson is always a Draft and goes to the end of its level (`LessonService.CreateAsync`). Nothing is ever published automatically (see the next process).
  - A lesson cannot cite a book its course does not use: its reference must be linked to its chapter's subject (`LessonService.ResolveReferenceAsync`).
  - Editing never changes order, except that moving to another level puts the lesson at the end of the new level. The old level keeps a gap. The state is unchanged by a move (`LessonService.UpdateAsync`).
  - **Progress is never lost**: deleting is for a draft nobody has started; a lesson students may have seen is hidden, never deleted (`LessonService.DeleteAsync`).
  - Image files are deleted **before** the database commit. If the commit fails, the files are already gone (`LessonService.DeleteAsync`).
  - Cross-module effects:
    - `Assessment.Quizzes.LessonId` has no foreign key. Deleting a lesson leaves its quizzes in place.
    - Afterwards `ILessonAvailability.IsPublishedAsync` returns `null` for that id. `GET /api/quizzes/for-lesson/{lessonId}` and starting an attempt on the quiz then return 404 (see next process).
    - Creating a quiz for a lesson id that doesn't exist is refused (a quiz's lesson cannot be changed after creation) by `QuizService.EnsureReferenceExistsAsync` (404 `"الدرس رقم {id} غير موجود"`, lesson {id} not found). A draft lesson is allowed there, so a quiz can be authored before release.
- **Outcomes & failures:**

  | Endpoint | Status | Message | Meaning |
  |---|---|---|---|
  | create | 200 | `"تم إنشاء الدرس بنجاح"` | lesson created (Draft) |
  | create, update | 404 | `"المستوى المحدد غير موجود"` | selected level not found or outside the caller's scope |
  | create, update | 400 | `"نوع الدرس غير صالح"` | invalid lesson type |
  | create, update | 400 | `"المرجع المحدد مش مربوط بمادة الشابتر ده"` / `"المستوى ده مش تابع لمادة، فمينفعش يتربط بمرجع"` | the reference is not linked to this chapter's subject / the level has no subject |
  | update | 200 | `"تم تعديل الدرس بنجاح"` | lesson updated |
  | update, delete | 404 | `"الدرس غير موجود"` | lesson not found or outside the caller's scope |
  | delete | 200 | `"تم مسح الدرس بنجاح"` | lesson deleted |
  | delete | 409 | `"مينفعش تمسح درس اتنشر قبل كده أو فيه طلاب بدأوه. اخفيه بدل ما تمسحه (PATCH .../publish بـ false)."` | can't delete a lesson that was published or that students started; hide it instead. The envelope's `code` says which: `Published` or `HasLearners` |
  | all | 403 / 401 | | as usual |

---

### Lesson lifecycle (Draft, Published, Hidden) and quiz gating

- **Purpose:** control when a lesson is released to learners, and withdraw it later without losing anyone's progress. Visibility is also what decides whether the lesson's quiz can be looked up or started.
- **Actors:** Platform admin or the lesson's University admin (publishes or withdraws); learners (affected); Assessment module (asks). Detail: [docs/features/draft-publishing-and-visibility.md](features/draft-publishing-and-visibility.md).
- **Trigger / entry endpoint(s):**
  - `PATCH /api/content/lessons/{id}/publish` with body `{ isPublished }` — one lesson.
  - `PATCH /api/content/levels/{levelId}/lessons/publish` with body `{ referenceId? }` — **bulk publish**: every Draft lesson of a chapter at once, or of one reference of it (`LessonService.PublishLevelAsync`).
  - These are the **only** ways a lesson is published; nothing is published automatically, imports included (an auto-approved Drive sync creates Drafts too).
  - Gate consumers: `GET /api/quizzes/for-lesson/{lessonId}` and `POST /api/quiz-attempts?quizId=…` (first attempt and retry).
- **Preconditions:** an admin token for the toggle, and the lesson or chapter inside the caller's scope.
- **Flow:**
  1. `LessonService.SetPublishedAsync` loads the lesson (missing or out of scope → 404) and changes its state only through `LessonPublishing`, so `Status` and `IsPublished` can never disagree (`CK_Lessons_StatusMatchesIsPublished` would refuse the save anyway):
     - `isPublished: true` → `LessonPublishing.Publish`: `Status = Published`, `IsPublished = true`, `PublishedAt` set the first time only;
     - `isPublished: false` → `LessonPublishing.Withdraw`: `Status = Draft` if it was never published, otherwise **`Hidden`**; `IsPublished = false`.
  2. It commits and returns the lesson summary with `status` and `publishedAt`. After a withdrawal, `affectedLearners` says how many learners have progress in the lesson.
  3. **Bulk publish** (`PublishLevelAsync`): the chapter must be in scope (404 `"المستوى غير موجود"` otherwise, exactly like the single publish); a `referenceId` must be one the chapter's subject uses (400 otherwise, rather than "0 published"). Every **Draft** lesson of the chapter (or of that reference), in `SortOrder`, goes through `LessonPublishing.Publish`, in **one save** — the chapter goes live as a whole or not at all. **Hidden lessons stay hidden**: they were withdrawn on purpose, and a bulk publish must not quietly undo that. The answer is `{ levelId, referenceId, publishedCount, publishedLessonIds, hiddenLessonsLeft }`; calling it again publishes nothing new (`publishedCount: 0`).
  4. When a learner asks for a lesson's quiz, `QuizService.GetForLessonAsync` calls the Shared contract `ILessonAvailability.IsPublishedAsync(lessonId)`, implemented by `ContentBL.Services.LessonAvailabilityService`. It returns `null` if the lesson doesn't exist, otherwise whether the lesson's **content is published** (`LearnerVisibility.PublishedContent`: the lesson, its subject, university and reference — not the chapter's archive state, because this header is cached per learner). Anything other than `true` throws `KeyNotFoundException`, which gives 404.
  5. When an attempt is started, `QuizAttemptService.StartAsync` loads the quiz. If it has a `LessonId`, the lesson must be **visible to this learner** (`ILessonAvailability.IsVisibleToAsync(lessonId, userId)`: published content, and in an archived chapter only for a learner who started it); otherwise it throws `KeyNotFoundException`, which gives 404. This runs before the placement, first-attempt and retry branches, so retries are gated too. Then the lesson's **padlock**: `Shared.Content.ILessonUnlockGate` (implemented in ContentBL over `LearningProgressService.GetLessonAccessAsync`, so it is the same rule `GET /api/content/levels/{levelId}/access` reports) refuses a lesson that is still locked with `403` and the message the reading screen shows. `GET /api/quizzes/for-lesson/{lessonId}` asks the same gate — which is why that header is cached per learner — and `POST /api/content/lessons/{id}/progress` applies it before it records anything.
  6. Quiz selection and attempt rules after the gate are described in the Assessment flows.
- **Business rules:**
  - **Three states.** Draft (never published, deletable), Published (visible), Hidden (was published, withdrawn, hidden like a draft, never deletable). Hiding a lesson hides its quiz too, and every learner's progress in it is kept.
  - Publishing has no preconditions of its own: an empty lesson, or one without a quiz, can be published. Setting the same value again succeeds (`LessonService.SetPublishedAsync`). A published lesson still reaches learners only if its subject, reference and university allow it (`LearnerVisibility`).
  - To a learner, a draft or hidden lesson looks exactly like a missing one: the same 404 path in the lesson reads, the progress endpoints and the quiz gate (`LessonService.GetDetailAsync`, `LearningProgressService`, `QuizService.GetForLessonAsync`, `QuizAttemptService.StartAsync`).
  - Only **starting** an attempt and the **for-lesson lookup** check visibility. Hiding a lesson doesn't affect attempts already started: in the Assessment services, the only calls to `ILessonAvailability` lesson checks are `IsVisibleToAsync` in `StartAsync`, and `IsPublishedAsync` in `GetForLessonAsync` and quiz authoring.
  - Quiz authoring (`QuizService.EnsureReferenceExistsAsync`) only requires the lesson to exist, not to be visible.
- **Outcomes & failures:**
  - Toggle:
    - 200 `"تم نشر الدرس"` (lesson published) or `"تم إخفاء الدرس"` (lesson hidden), with the summary
    - 404 `"الدرس غير موجود"` (lesson not found, or outside the caller's scope)
    - 403 for non-admin, 401 without a token
  - Bulk publish: 200 `"تم نشر {n} دروس"` ({n} lessons published) with the result; 400 for a reference the chapter's subject does not use; 404 `"المستوى غير موجود"` (chapter not found, or outside the caller's scope); 403 for non-admin; 401 without a token.
  - For-lesson lookup on an invisible or missing lesson: 404 `"الدرس رقم {lessonId} غير موجود"` (lesson {id} not found).
  - Start on such a lesson's quiz: 404 `"الاختبار رقم {quizId} غير متاح"` (quiz {id} not available).

```mermaid
stateDiagram-v2
    [*] --> Draft: POST /api/content/lessons or import approval (IsPublished=false)
    Draft --> Published: PATCH publish true, or bulk publish of its chapter (PublishedAt set once)
    Published --> Hidden: PATCH publish false
    Hidden --> Published: PATCH publish true
    Draft --> [*]: DELETE (no progress; contents and images removed)
    note right of Draft
        Visible only to its admins.
        Learner reads, progress and the quiz gate answer 404.
    end note
    note right of Hidden
        Hidden like a draft; progress kept.
        Never deletable (409).
    end note
    note right of Published
        Visible when its subject, reference and university allow;
        for-lesson lookup and attempt start allowed (Assessment rules).
    end note
```

```mermaid
sequenceDiagram
    autonumber
    actor Child
    participant QC as LessonQuizController
    participant QS as QuizService (Assessment)
    participant LA as LessonAvailabilityService (Content)
    participant DB as LearningContent.Lessons
    Child->>QC: GET /api/quizzes/for-lesson/{lessonId}
    QC->>QS: GetForLessonAsync(lessonId)
    QS->>LA: IsPublishedAsync(lessonId)
    LA->>DB: GetByIdAsync(lessonId), then IsPublishedContentAsync(lessonId)
    DB-->>LA: lesson or null, content published or not
    LA-->>QS: null, false or true
    alt not true
        QS-->>Child: 404 lesson not found (KeyNotFoundException via ExceptionMiddleware)
    else true
        QS-->>Child: 200 active lesson quiz (Assessment rules)
    end
```

---

### Lesson content management (create, update, delete)

- **Purpose:** let admins build a lesson from ordered blocks of text and/or image.
- **Actors:** Platform admin; University admin for their own university's lessons (`AppRoles.AnyAdmin`; `LessonContentService` checks `ContentAccess.CanManageLessonAsync` / `CanManageLessonContentAsync`).
- **Trigger / entry endpoint(s):**
  - `POST /api/content/lessons/{lessonId}/contents` `{ contentTypeId, content?, mediaUrl? }`
  - `PUT /api/content/contents/{contentId}` `{ contentTypeId, content?, mediaUrl? }`
  - `DELETE /api/content/contents/{contentId}`
- **Preconditions:** an admin token, and the lesson or block inside the caller's scope. For an image block, upload the image first with `POST /api/content/media/images` and send the returned `url` as `mediaUrl`.
- **Flow:**
  1. **Create** (`LessonContentService.CreateAsync`):
     - check the lesson exists and is manageable by the caller (404 otherwise), and the content type exists
     - require non-blank `content` or non-blank `mediaUrl`
     - `SortOrder = (max SortOrder in the lesson, or 0) + 1`
     - insert into `LearningContent.LessonContents` and commit
     - return the block with its content type name, looked up from `ContentTypes`
  2. **Update** (`LessonContentService.UpdateAsync`):
     - load the block (missing or out of scope → 404), check the content type exists, require text or media
     - if `mediaUrl` differs from the stored one, delete the **old** image file from disk
     - set `ContentTypeId`, `Content` and `MediaUrl`, and commit
  3. **Delete** (`LessonContentService.DeleteAsync`): load the block (missing or out of scope → 404), delete its image file, remove the row, commit.
- **Business rules:**
  - Every block needs text or an image (whitespace-only counts as empty) (`LessonContentService.HasBody`).
  - `contentTypeId` must exist in `ContentTypes`. The type's meaning isn't enforced: a `Text`-named type with only an image is accepted (`CreateAsync`, `UpdateAsync`).
  - New blocks go last in their lesson. Update never changes order or lesson; `LessonId` isn't in the update request (`CreateAsync`, `UpdateAsync`).
  - `mediaUrl` isn't validated as an upload. Any string up to 500 characters is stored. Only URLs starting with `/uploads/lessons/` are ever deleted from disk; external URLs are left alone (`LocalImageStorageService.DeleteImage`).
  - The old file is deleted **before** the commit, on update and on delete. If the commit fails, the file is already gone (`UpdateAsync`, `DeleteAsync`).
  - Assessment question images are uploaded through the same endpoint into the same folder (doc comment of `CreateQuestionDto.ImageUrl` in `AssessmentBL/DTOs/Question/AdminCreateQuestionRequestDto.cs`). If the same URL is reused in a lesson block and a question, changing or deleting the block deletes the file the question still points to.
  - Deleting a block doesn't renumber the rest.
- **Outcomes & failures:**

  | Endpoint | Status | Message | Meaning |
  |---|---|---|---|
  | create | 200 | `"تم إضافة المحتوى بنجاح"` | content added |
  | create | 404 | `"الدرس غير موجود"` | lesson not found, or outside the caller's scope |
  | create | 400 | `"نوع المحتوى غير موجود"` | content type not found |
  | create | 400 | `"لازم يكون في نص أو صورة على الأقل"` | there must be at least text or an image |
  | update | 200 | `"تم تعديل المحتوى بنجاح"` | content updated |
  | update | 404 | `"عنصر المحتوى غير موجود"` | content item not found, or outside the caller's scope |
  | update | 400 | `"نوع المحتوى غير موجود"` | content type not found |
  | update | 400 | `"لازم يكون في نص أو صورة على الأقل"` | there must be at least text or an image |
  | delete | 200 | `"تم مسح المحتوى بنجاح"` | content deleted |
  | delete | 404 | `"عنصر المحتوى غير موجود"` | content item not found, or outside the caller's scope |
  | all | 403 / 401 | | as usual |

---

### Lesson unlocking (the previous lesson's quiz)

**Rule.** A `Child` cannot open a lesson until they have **passed the quiz of the lesson before it** in the same level. "Passed" is any completed attempt of that lesson's active quiz scoring at least `Assessment:LessonQuizPassPercentage` (default 60); retries count, because a child who got it right on the second try has learned it.

**Where it lives.** The knowledge is split: Content owns lesson order (`SortOrder` within a level), Assessment owns quiz attempts. Neither references the other's project, so the rule is assembled in `ContentBL.Services.LearningProgressService` over the Shared contract `ILessonQuizGate`.

**Two deliberate escapes:**

- The **first lesson of a level** is always open.
- A lesson whose predecessor has **no active quiz with active questions** counts as passed. Locking a whole course because an admin has not written a quiz yet would be a worse failure than not gating at all.

**Enforcement and query are separate.** `GET /api/content/lessons/{id}` returns **403** with the gate's own message when a `Child` opens a locked lesson — that is the real protection. `GET /api/content/lessons/{lessonId}/access` and `GET /api/content/levels/{levelId}/access` answer the same question without side effects, so the app can draw padlocks instead of offering a door it knows is shut; the level-wide form costs two queries whatever the lesson count.

Admins and parents are never gated: they review and supervise content they have no progress in.

**Only visible lessons take part.** The gate orders the level's [visible](#learner-visibility-one-definition) lessons only (`LearningProgressService.BuildLevelAccessAsync`): a draft or hidden lesson in the middle of a level neither locks the lesson after it nor is named as the one to pass first, and asking about it answers 404 like a missing lesson.

**Two things bypass the gate legitimately**, and both do it by completing the lessons rather than by ignoring the rule: the [placement test](#first-run-placement-test) credits the lessons of every level it proved, and the [level-skip challenge](#level-skip-challenge) credits one level's lessons. Both write through `ILessonProgressWriter`, idempotently.

---

### University chapters: one level, several references

**Rule.** On a track with `Tracks.UsesChapters`, a level **is a chapter**, and the chapter is taught several times over — from the book, from the tutorial section, from the slides, and since migration 011 from as many **references** as the subject has (the 2026 book and the 2027 book, the Doctor's slides and the TA's slides). They are the same material said several ways, so **finishing any one complete reference finishes the chapter**, and the others become optional. The student may switch reference at any time without losing progress, because progress is kept per lesson and per chapter — never per reference.

**Why the existing tables could not say that.** Progress was per lesson and the gate was "the next lesson in level order". Put three presentations of one chapter into one level and that rule builds the wrong course: a student reading the lecture notes has to work through the book's lessons and the section's lessons first, because they sort earlier. Three parallel paths collapse into one long queue through the same material three times — and it looks like the course was simply designed that way, which is what makes the bug expensive.

Two things were missing, and both were added:

| | What it says |
|---|---|
| `Lessons.ChapterSource` | `book` \| `section` \| `slides` (007's `lecture` is read as slides), or `NULL` for a lesson not tied to one — which is every lesson on a child's track, and any university lesson covering the whole chapter. Set from the reference's source type when the lesson has one. |
| `Lessons.ReferenceId` (migration 011) | The reference the lesson was taken from; it generalises `ChapterSource`. Null on the kids track. |
| `LearningContent.ChapterCompletions` | "This chapter is satisfied", as a fact separate from which lessons happen to be ticked. Unique on `(UserId, LevelId)`. Since 011 it also records the `ReferenceId` that completed it, with `CompletedVia = 'reference'`. |

**The gate becomes per path.** `ChapterOrdering.Predecessors` groups the level's visible lessons by **path** — the lesson's reference when it has one, otherwise its 007 source — and gates each within its own group, so lesson 3 of a book is gated by lesson 2 of that book and the first lesson of *each* path is open. It is a pure function over a small record, which is how the case that matters can be asserted directly: **no lesson is ever gated by a lesson from another path.** Lessons with neither a reference nor a source form their own group; an unrecognised source string is treated as no source rather than as a silent extra path nothing could ever complete.

A chapter with a completion row unlocks **every** lesson in it, with the access reason `ChapterAlreadyComplete` — open for revision, none required.

**Writing the completion — any one reference.** `ChapterOrdering.PathsOf` lists the chapter's paths in a stable order: its references first (in the order their first lesson appears), then the 007 sources of lessons without a reference. `ChapterOrdering.FirstCompletedPath` returns the first path whose visible lessons are all completed; an empty path never counts, because "all of nothing is done" would complete a chapter nobody had opened. `LearningProgressService.TryCompleteChapterAsync` runs it after every lesson completion on a chapter-shaped track, when the chapter has no completion yet, and writes `CompletedVia = path.CompletedVia` (`reference` for a reference, else the source) and `ReferenceId`. It never fails the request — the lesson was completed, which is what the learner actually did — and the unique index makes a concurrent duplicate harmless.

**What the chapter map shows** (`ChapterService.GetMapAsync`, `GET /api/content/chapters?trackId=`): for each visible chapter, `isCompleted`, `completedVia`, `completedReferenceId`, `isUnlocked` (the previous chapter is complete; the first is always open), per-source progress (`sources`) and per-reference progress (`references`: title, source type, academic year, instructor, lessons done of total, and whether it is the student's chosen reference). A Draft subject, or one in a suspended university, is a 404. An archived chapter appears only for a learner who had started it.

Assessment writes here too, over `Shared.Content.IChapterProgress`: passing the level-skip quiet records `quiz`, placement records `placement`. Both *must* complete the chapter rather than a source, or the student would still be locked out of the next one by two presentations of material they had just been tested on. Both also still credit the lessons, so the journey, the gate and XP stay coherent — which is why the per-source counts read as complete after a skip, and why `completedVia` is the field that tells the two apart.

**`ChapterCompletionSources` is duplicated in ContentDA and Shared** (as `ChapterCompletionReasons`) — the same deliberate duplication as `LearnerTypes` / `LearnerTypeNames`, because ContentDA does not reference Shared and a reference in that direction would put EF entities in everybody's dependency graph. A test asserts the two lists agree; `CK_ChapterCompletions_CompletedVia` is the last line of defence.

**Both behaviours are per track, not per learner type.** "Who is this for" and "are its levels chapters" are not the same question: a professional or adult track added later would be non-child without being chapter-shaped, and should have to opt in rather than inherit the semantics silently.

---

### Skipping a chapter on the student's own word

**Rule.** On a track with `Tracks.AllowsSelfDeclaredSkip`, a learner may mark a chapter complete themselves: `POST /api/content/chapters/{levelId}/complete`. No quiz, no lessons, no verification.

**Why that is a feature and not a hole.** The learner it is for has already covered the chapter in their own lectures and may hold a grade in it. Making them re-sit it — or pass a skip quiz on material they were examined on last term — is a reason to close the app, not a reason to study. So they may say so, it is recorded as **unverified**, and they can undo it the moment the next chapter turns out to depend on something they missed.

**Off for children**, equally deliberately: an eight-year-old tapping "I already know this" is not a statement about what they know, and the gamified ladder only works if its order is real.

**What keeps it honest:**

- `CompletedVia = 'self'` and `IsSelfDeclared = 1`, so any report on unverified progress is an index-friendly boolean rather than a string comparison against a set that will grow.
- `CK_ChapterCompletions_SelfDeclaredMatchesSource` — only `'self'` may be self-declared, and `'self'` must be. Without it a row could claim both that a quiz was passed and that the learner asserted it.
- **Only a self-declaration can be revoked.** `DELETE` on a completion earned by finishing a source, by the skip quiz, or by placement returns 400: that is an achievement rather than a decision, and erasing real progress on one request would be worse than refusing.
- Enrolment is required. Skipping a chapter of a course the learner is not taking is a progress row with nowhere to appear.
- Both verbs are idempotent, and the unique index — not a transaction — is what makes them so.

---

### Reordering by swap (levels, lessons, lesson contents)

- **Purpose:** change display order without sending order numbers. Two items exchange positions.
- **Actors:** Platform admin; University admin for items of their own university (both items must be manageable by the caller).
- **Trigger / entry endpoint(s):**
  - `POST /api/content/levels/swap-order` `{ firstLevelId, secondLevelId }`
  - `POST /api/content/lessons/swap-order` `{ firstLessonId, secondLessonId }`
  - `POST /api/content/contents/swap-order` `{ firstContentId, secondContentId }`
- **Preconditions:** an admin token. Both items exist and are inside the caller's scope. Levels must share a track; lessons must share a level; contents must share a lesson.
- **Flow (`LevelService.SwapOrderAsync`, `LessonService.SwapOrderAsync`, `LessonContentService.SwapOrderAsync`):**
  1. Reject if both ids are the same.
  2. Load both items. Reject (404) if either is missing or outside the caller's scope.
  3. Levels: reject if `TrackId` differs. Lessons: reject if `LevelId` differs. Contents: reject if `LessonId` differs.
  4. Exchange the two `Order` / `SortOrder` values and commit both rows in one `SaveChanges`.
- **Business rules:**
  - Swapping is the **only** way to change order after creation. Create appends at the end; update leaves order alone, except when a lesson moves level (all three services).
  - Values are swapped as they are. Gaps or duplicate numbers are never normalized.
  - Two levels of different tracks cannot be swapped (`LevelService.SwapOrderAsync`).
  - Side effect of reordering levels: the placement test serves questions by level order and grades a finished placement against the **current** level order (`AssessmentBL.Services.PlacementEngine`, via `ILevelCatalog`). Reordering changes placement for later gradings and re-descriptions.
- **Outcomes & failures:** success is always 200 `"تم تبديل الترتيب بنجاح"` (order swapped).

  | Endpoint | Status | Message | Meaning |
  |---|---|---|---|
  | levels | 400 | `"مينفعش تبدل ترتيب المستوى بنفسه"` | can't swap a level with itself |
  | levels | 404 | `"واحد من المستويين غير موجود"` | one of the two levels doesn't exist (or is outside the caller's scope) |
  | levels | 400 | `"مينفعش تبدل ترتيب مستويين من مسارين مختلفين"` | can't swap levels of different tracks |
  | lessons | 400 | `"مينفعش تبدل ترتيب الدرس بنفسه"` | can't swap a lesson with itself |
  | lessons | 404 | `"واحد من الدرسين غير موجود"` | one of the two lessons doesn't exist (or is outside the caller's scope) |
  | lessons | 400 | `"مينفعش تبدل ترتيب درسين من مستويين مختلفين"` | can't swap lessons from different levels |
  | contents | 400 | `"مينفعش تبدل ترتيب العنصر بنفسه"` | can't swap an item with itself |
  | contents | 404 | `"واحد من العنصرين غير موجود"` | one of the two items doesn't exist (or is outside the caller's scope) |
  | contents | 400 | `"مينفعش تبدل ترتيب عنصرين من درسين مختلفين"` | can't swap items from different lessons |
  | all | 403 / 401 | | as usual |

---

### Reordering by absolute order

**The replacement for swap.** `PUT /api/content/levels/order`, `PUT /api/content/levels/{levelId}/lessons/order` and `PUT /api/content/lessons/{lessonId}/contents/order` take the whole set as an ordered list of ids and renumber it `1..n`.

**Why.** A swap is not idempotent: applying it twice puts the two items back where they started. A client that retried after a timeout, or an admin who tapped twice, silently reverted their own change and left the dashboard and the database disagreeing with nothing to indicate it. An absolute order describes a **state**, so sending it ten times leaves exactly what sending it once leaves.

**A partial list is rejected, not half-applied.** A list that misses an id, repeats one, or names one from another level is a 400 (`ContentBL.Services.SortOrdering.Validate`). Quietly writing half an order and leaving the rest wherever it happened to be would reproduce the same silent divergence; telling a stale screen to reload is the only safe answer.

**Levels are ordered per track.** A level list whose ids all belong to one track reorders that track only, for any admin responsible for it: the ids must cover all of the track's levels, and they are given back the track's own `Order` values, redistributed, so the track's place among other tracks' levels does not move. A list that mixes tracks is the original global reorder of every level, and only the Platform admin may send it (`LevelService.ReorderAsync`; otherwise 400 `"الترتيب لازم يكون لمستويات مسار واحد"`). Lessons and contents are checked against the caller's scope the same way.

The Assessment module has the same pair for questions and options (`PUT /api/questions/order`, `PUT /api/questions/{id}/options/order`), which additionally renumber through a negative staging pass — `UQ_Questions_QuizId_DisplayOrder` would otherwise be violated mid-update by any order that is a rotation of the current one.

The `swap-order` endpoints still work and are marked `[Obsolete]`.

---

### Media (image) upload and file lifecycle

- **Purpose:** store an image and give back a URL that lesson contents and Assessment questions can reference. The file is kept outside `wwwroot` and served only with a token (next process).
- **Actors:** Platform admin or University admin; later any signed-in client that loads the image; the Assessment AI request builder.
- **Trigger / entry endpoint(s):** `POST /api/content/media/images`, `multipart/form-data` with a form field named `file`.
- **Preconditions:** an admin token (class-level `[Authorize(Roles = AppRoles.AnyAdmin)]` on `MediaController`). The body is at most 6 MB (`[RequestSizeLimit(6 * 1024 * 1024)]`).
- **Flow (`MediaController.UploadImage` → `LocalImageStorageService.SaveImageAsync`):**
  1. Reject an empty file.
  2. Reject files over 5 MB.
  3. Read the first 12 bytes and decide the type **from the content** (`MediaStorage.SniffImageType`): PNG, JPEG or WebP signatures only. The file name's extension and the client's `Content-Type` are ignored.
  4. Create `{Media:RootPath}/uploads/lessons/` if needed (`MediaStorage.EnsureFolder`) and write the file as `<new GUID><ext>`, the extension taken from the sniffed type (`.png`, `.jpg`, `.webp`), with `FileMode.CreateNew`.
  5. Return `{ url: "/uploads/lessons/<guid><ext>" }`. No database row is written.
  6. The controller turns the service's `InvalidOperationException` into 400. Anything else goes to `ExceptionMiddleware`, which gives 500.
- **Business rules:**
  - The type comes from the bytes: a script renamed to `.png` is refused (`LocalImageStorageService.SaveImageAsync`, `MediaStorage.SniffImageType`).
  - Size: 5 MB in the service, 6 MB request limit on the endpoint (`SaveImageAsync`, `MediaController`).
  - Random GUID file names, so an upload can't guess or overwrite another file (`SaveImageAsync`).
  - The stored URL format did not change when the files moved behind login (`/uploads/lessons/{guid}.ext`), so no database row had to.
  - Uploads aren't linked to any record. A file never referenced, or one whose last reference was replaced outside the delete paths above, is never cleaned up.
  - Files are removed only when a lesson content that points to them is updated to another URL, deleted, or deleted together with its lesson (`LocalImageStorageService.DeleteImage`, only for URLs under `/uploads/lessons/`, resolved through `MediaStorage.PathForUrl`).
  - Assessment reuses the same folder. `LocalMediaContentReader.ReadImageAsync` reads files only under `/uploads/lessons/`, refuses paths that resolve outside it, and accepts only the four image types under a byte limit. It is used to send image bytes to the AI when `Assessment:AiSendImageContent` is true (false in `appsettings.json`).
- **Outcomes & failures:**
  - 200 `"تم رفع الصورة بنجاح"` (image uploaded) with `{ url }`.
  - 400 with one of:
    - `"الملف فاضي"` (the file is empty)
    - `"حجم الصورة أكبر من 5 ميجا"` (image larger than 5 MB)
    - `"الملف مش صورة - المسموح بس jpg, jpeg, png, webp"` (the file is not an image; only jpg, jpeg, png, webp)
  - 500 `"حدث خطأ داخلي في الخادم"` (internal server error) when the disk write fails.
  - A missing `file` field, or a body over 6 MB, is rejected by the framework before the service runs.
  - 403 for a non-admin, 401 without a token.

```mermaid
sequenceDiagram
    autonumber
    actor Admin
    participant MC as MediaController
    participant IS as LocalImageStorageService
    participant FS as Media root: uploads/lessons
    participant LC as LessonContentsController
    participant DB as LearningContent.LessonContents
    Admin->>MC: POST /api/content/media/images (multipart file)
    MC->>IS: SaveImageAsync(file)
    IS->>IS: non-empty, 5 MB max, type sniffed from the bytes
    IS->>FS: write GUID.ext
    MC-->>Admin: 200 {url: /uploads/lessons/GUID.ext}
    Admin->>LC: POST /api/content/lessons/{lessonId}/contents {contentTypeId, mediaUrl}
    LC->>DB: insert block (SortOrder = max + 1)
    Note over FS: served only with a token by ProtectedMediaController
    Admin->>LC: PUT or DELETE /api/content/contents/{id}
    LC->>FS: delete old file (before SaveChanges)
    LC->>DB: update or remove row
```

---

### Protected media (serving uploads behind login)

- **Purpose:** serve uploaded images only to signed-in users — a lesson's image only to someone who may open that lesson — and never serve the original books an import was made from. Detail: [docs/features/protected-media.md](features/protected-media.md).
- **Actors:** any signed-in client; `ProtectedMediaMigrator` at start-up.
- **Trigger / entry endpoint(s):** `GET /uploads/{**path}` (`ElectroWorld/Controllers/Content/ProtectedMediaController.cs`, `[Authorize]`), the same URLs lessons and questions have always stored. In Flutter: `Image.network(url, headers: {'Authorization': 'Bearer …'})`.
- **Preconditions:** a valid access token.
- **Flow — serve (`ProtectedMediaController.Get`):**
  1. Map the URL to a file with `MediaStorage.PathForUrl("/uploads/{path}")`: the URL must start with `/uploads/`, the resolved path must stay under the private root (`MediaStorage.Resolve`), **and** under its `uploads/` folder. A `../` in a stored URL is data and can never reach another file — in particular not the import originals under the same root.
  2. No such file → 404 with an empty body.
  3. **May this caller see it?** (`ContentBL/Services/LessonMediaAccess.CanReadAsync`, decided on the file's **canonical** URL, `MediaStorage.UrlForPath`, never on the request's own spelling of it, so `./` or `//` cannot slip a draft's image past the check). One indexed query (`IX_LessonContents_MediaUrl`, migration 018) answers which lessons' content blocks show the file and whether each is visible to the caller (`LessonRepository.GetLessonsShowingMediaAsync`, the learner view of [Learner visibility](#learner-visibility-one-definition)):
     - no lesson shows it (a question or option image, an orphan) → any signed-in user, as before; question images are gated by the quiz that serves them;
     - one of the lessons is visible to the caller → served;
     - otherwise an admin responsible for one of those lessons (`ContentAccess.CanManageLessonAsync`, drafts included — they are authoring it) → served;
     - anyone else → **404 with an empty body**, exactly like a missing file.
  4. Return the file with `Cache-Control: private, max-age=3600` (a shared cache must never hand one user's authorised response to the next caller) and range processing on; the content type comes from the extension the server wrote (`MediaStorage.ContentTypeFor`).
- **Flow — one-time move (`ElectroWorld/BackgroundJobs/ProtectedMediaMigrator.cs`, an `IHostedService` registered first among the hosted services in `Program.cs`):**
  1. If `wwwroot/uploads` exists, move every file under it to the same relative path under the private root, so `/uploads/lessons/x.png` keeps working, now behind a token.
  2. A file already present on the private side is left where it is and logged as a warning — never overwritten. Already-moved files are not there any more, so the step is idempotent.
- **Business rules:**
  - The private root is `Media:RootPath` (default `App_Data/media`, relative to the content root), outside `wwwroot`, so the static-file middleware can never serve it whatever its configuration (`MediaStorageSettings`).
  - The static-file middleware is also skipped for any path under `/uploads` (`Program.cs`: `UseWhen(... !StartsWithSegments("/uploads"), UseStaticFiles)`), so a file an old deploy left in `wwwroot/uploads` cannot be fetched without a token either.
  - **Import originals** are stored under `{root}/originals/…` and are never reachable through `/uploads`; an admin downloads them only through the import endpoints (`GET /api/admin/imports/{id}/files/{fileId}/original`, `Cache-Control: private, no-store`). A student sees the extracted lessons, never the book.
- **Outcomes & failures:** 200 with the image; 401 without a token; 404 (empty body) for anything that is not one of our files, and for a lesson image the caller may not see (a draft's or hidden lesson's image, an archived chapter they never started, another university's draft for its admin). Before, any signed-in user who knew a draft lesson's image URL could fetch it: the one door the draft rule did not cover.

---

### Content import (PDF, ZIP or folder → Drafts)

The full feature — path conventions, splitting heuristics, matching rules, every endpoint and test — is in [docs/features/content-import.md](features/content-import.md). This is the flow at a glance.

- **Purpose:** turn the PDFs an admin already has (books, slides, section sheets) into subjects, references, chapters, lessons and inactive questions, reviewed next to the original pages before anything is created — and then only as Drafts. Since migration 017 scanned pages are read by OCR, questions can be generated from the text, a large folder can be uploaded in resumable chunks, a failed quiz step is retried, and a Google Drive folder can be the source ([next process](#google-drive-folders-connect-check-import-sync)).
- **Actors:** Platform admin (any university and the kids track); University admin (own university only); `ImportProcessingWorker`; the AI integration (OCR, generated questions, over `Shared/Content/IImportAiServices`); the Assessment module (questions).
- **Trigger / entry endpoint(s):** `ElectroWorld/Controllers/Content/ImportsAdminController.cs`, `[Authorize(Roles = AppRoles.AnyAdmin)]`, under `/api/admin/imports` → `ContentBL/Import/ImportService.cs`:
  - upload: `POST /api/admin/imports` (multipart, `generateQuestions` optional), or the resumable upload `POST …/uploads` `{ fileName, totalBytes }` → `PUT …/uploads/{uploadId}?offset=N` (raw `application/octet-stream` chunks) → `POST …/uploads/{uploadId}/complete` (the same fields as the multipart form, as JSON); `GET …/uploads/{uploadId}` (where to resume) and `DELETE …/uploads/{uploadId}` (abort) (`ContentBL/Import/ImportUploadService.cs`);
  - list (`?status`), preview, questions (`?fileId&unanswered&origin`), page text and word boxes (with `textSource` and `ocrProvider`), original PDF, edits (file placement, chapter rename/pages/split/merge/order/delete, question edit or answer), `POST …/{id}/approve`, `POST …/{id}/retry-quizzes`, `POST …/{id}/cancel`;
  - and `GET /api/content/lessons/{lessonId}/source` (split-screen for an approved lesson).
- **Preconditions:** `acknowledgeRights = true`; a target inside the caller's scope (a university, optionally narrowed to faculty, year and department, or a `trackId`); the target university not Archived.
- **Flow:**
  1. **Upload, on the request thread** (`ImportService.CreateAsync`): rights acknowledgement; target and scope (out of scope → 404; an Archived university → 409); limits on file count and bytes (`Import:*`; the multipart endpoint refuses an oversized `Content-Length` first); file type **from the content** — `%PDF-` or a ZIP signature (`UploadInspector`); a ZIP is checked before extraction for zip-slip paths, entry count, expanded size and compression ratio, any of which rejects the whole upload; non-PDF files are kept as `Skipped`. Originals are written to `{Media:RootPath}/originals/{import guid}/{file guid}.pdf` with a SHA-256 each (the path the admin sees is kept separately). Each file's placement is read from its folder path (`ImportPathParser`), with form fields filling the gaps. The job is saved `Queued` (with its `generateQuestions` choice) and returned at once.
  2. **Or a resumable upload** (`ImportUploadService`), for a course folder too large for one request body: open it with its name and total size (at most `Import:MaxUploadMegabytes`); send chunks of at most `Import:UploadChunkMegabytes` (8), each written straight into `{Media:RootPath}/originals/uploads/{id}.part` at its offset. A chunk must start at the bytes already received — after a dropped connection the client reads `receivedBytes` and continues from there; the counter moves only through a conditional update (`WHERE ReceivedBytes = offset AND Status = Open`), so a duplicate or racing chunk is a 409 and nothing is counted twice. **Complete** first **claims** the upload atomically — a conditional update `Open` → `Complete` that succeeds only while every byte is received and nobody else has claimed it (a second, simultaneous complete gets 409 `"الرفع ده اتقفل"`, so one upload never becomes two imports) — then hands the finished file to `ImportService.CreateAsync`, so **every** check of step 1 runs; on success the upload records its import and its `.part` is deleted, on failure (a refused check or an exception) it is **reopened** to be completed again with corrected fields. Only the admin who opened an upload can use it (anyone else: 404). An upload not completed within `Import:UploadSessionHours` (24, from opening) is expired by the worker and its bytes deleted (`ImportUploads`: `Open` → `Complete` \| `Expired`, migration 017).
  3. **Processing, in the background** (`ImportProcessingWorker` → `ImportProcessor.ProcessNextAsync`, every `Import:ProcessingIntervalSeconds`): requeue jobs left `Processing` longer than `Import:StuckProcessingMinutes` (30); claim the oldest `Queued` job with a conditional update so two instances never take the same one; reset any partial rows from an earlier run; then for each PDF:
     - read the text page by page (`PdfReader`, PdfPig). A page containing Arabic is **rebuilt from glyph positions** (`ContentBL/Import/BidiText.Assemble`): some PDFs store Arabic in visual order and presentation forms, so the extractor's text reads backwards; the page is folded (NFKC), grouped into lines, each line's direction taken from its majority script, Arabic words read right to left and numbers and Latin left to right. A page with fewer than `Import:ScannedPageCharThreshold` characters and an image is flagged scanned;
     - **OCR** the scanned pages (`ImportProcessor.ReadScannedPagesAsync`), before chapters are split so everything downstream sees the text: the page's largest embedded image (a scanner's JPEG as is, otherwise PNG — nothing is rendered) goes to `IImportAiServices.ReadPageAsync`, i.e. the import route `Ai:Import:Providers` (Gemini, then the platform's Claude key) through verify-and-fix. A page read this way is stored with `TextSource = Ocr` and the `OcrProvider`; one no provider could read stays empty with `TextSource = None`, as before. Budget: `Import:MaxOcrPagesPerImport` (300) pages per import across its files, 0 when `Import:OcrEnabled` is off; a page tried costs one whether or not it was read;
     - split into chapters (`ChapterSplitter`: admin count, bookmarks, headings, then size), cut chapters into lessons for the preview (`LessonSplitter`), and extract printed questions and the answer key by fixed rules (`QuestionExtractor`, no AI; `Origin = Printed`, `AnswerSource = Key` or `None`);
     - **generate questions** when the admin asked for them (`ImportProcessor.GenerateQuestionsAsync`): per chapter with at least 400 characters of text (cut to 16,000), up to `Import:GeneratedQuestionsPerChapter` (5) and `Import:MaxGeneratedQuestionsPerImport` (150) in all, in the text's language (Arabic when the text has any) and pitched at children or university students by the target. The model must quote, character for character, the sentence of the chapter that answers each question (`GeneratedQuestionRules`: grounded, 3–6 options or True/False, distinct options, the answer index in range), so a question made up from general knowledge is sent back. They are stored as Draft questions with `Origin = Generated`, `AnswerSource = Ai`, on the page the quote comes from;
     - match subject, reference and chapters against what exists (`ImportMatcher`).

     The job becomes `ReadyForReview` if at least one file was read, `Failed` otherwise.
  4. **Notify**: `ILearnerNotifier.ImportStatusChangedAsync` sends `importStatusChanged` `{ importId, status, error, endpoint }` to the uploader on `/hubs/learner`.
  5. **Review and edit** (only while `ReadyForReview`; otherwise 409): the preview (now with `unansweredQuestions`, fetch `progress`, `quizCreationError`), the split-screen page text with word boxes and the original PDF; fixes to placement (matching re-runs), chapters and questions. Setting a question's answer records `AnswerSource = Admin`.
  6. **Approve** (`ImportApprover.ApproveAsync`): refuse an Archived university (409); validate every file first (a known subject, or a known year plus a subject title, inside the scope) and create nothing if any is incomplete (400 naming the files); claim the job through its `RowVersion` (a concurrent second approval is 409); in **one transaction** create or join subject (Draft), reference (Draft; none on the kids track), chapters (two files proposing the same new chapter make one; an archived match is not joined), Draft lessons keeping their source file and page range, a Text block per page and optionally image blocks; commit. The response carries counts and warnings: scanned pages still without text, OCR-read pages to check against the original, questions outside every chapter, unanswered questions, unknown source type.
  7. **The quiz step, after the commit** (`ImportApprover.CreateQuizzesAsync`): each Draft question — printed or generated — is placed in the lesson whose page range holds its page, and that lesson is saved on the question (`ImportQuestions.TargetLessonId`) **before** any quiz is written. Then each lesson's questions become an inactive `LessonQuiz` of inactive questions through `Shared.Assessment.IImportedQuestionWriter.CreateDraftLessonQuizAsync`, with the import key `import:{jobId}:lesson:{lessonId}`. The quizzes live in another module's tables and cannot share the content transaction, so a failure here is a warning, never a lost approval: the job records `QuizCreationError` and `QuizCreationFailedAt`, and the response says `quizCreationFailed`.
  8. **Quiz retry**: manually with `POST …/{id}/retry-quizzes` (Approved jobs only; 409 otherwise, and 409 `"فيه محاولة تانية شغالة على نفس الاستيراد — جرّب كمان شوية"` when a retry running at the same moment saved the job first — `ImportService.RetryQuizzesAsync` catches the `DbUpdateConcurrencyException`), and automatically by the worker for Approved jobs whose quiz step failed more than 5 minutes ago, while `QuizRetryCount` is under `Import:MaxAutomaticQuizRetries` (5; manual retries count too). `ImportApprover.RetryQuizzesAsync` writes the questions that have a target lesson and no created question yet, grouped by lesson (a lesson deleted since is skipped), and answers `{ questionsCreated, questionsStillPending, completed }`. **The import key makes the retry safe**: `ImportedQuestionWriter` returns the existing quiz (its id and question ids in display order) when a quiz with that key exists; two retries racing are settled by the filtered unique index `UQ_Quizzes_ImportKey` (migration 014) — the loser detaches its unsaved rows and **returns the winner's quiz**; the same key for another lesson throws, because that is a caller bug.
  9. **Cancel**: any state except Approved and Cancelled (`Fetching` included); the originals are deleted with the import.
- **Business rules:**
  - **Nothing reaches a student.** Subjects, references and lessons are Draft; quizzes and questions are inactive, generated ones included. Publishing is a separate admin act.
  - **Unanswered questions** (no correct option: printed with no key, or generated and then cleared) are listed in the preview (`unansweredQuestions`, up to 200; `withoutAnswer` per file; `?unanswered=true`). Approval does not block on them: they are created with no correct option, counted in `questionsWithoutAnswer` with a warning, and stay inactive until an admin sets the correct option, because the Assessment activation rules require exactly one.
  - **All or nothing.** Approval validates everything before writing, and writes the content in one transaction; images saved during a rolled-back approval are deleted.
  - **Cancel wins.** A job cancelled between its claim and the processing start is skipped; one cancelled while it is being read changes its `RowVersion`, so the processor's save fails with a concurrency conflict and its result is discarded (`ImportProcessor.ProcessAsync`).
  - Matching makes a second upload **add to** what exists: the same subject (title compared loosely, Arabic letter variants included), the same reference (source type, title, academic year and instructor — a new edition or another instructor is a new reference), the same chapter by title or number. Finishing a chapter from either reference completes the same chapter.
  - The kids track is the Platform admin's only and has no references.
  - The admin who imported a book can review and activate its questions: the quiz, question and option endpoints are open to University admins for their own university's lessons ([Quiz authoring scope](#quiz-authoring-scope-for-university-admins)).
  - **AI is never required.** Without the AI integration, a configured provider or OCR budget, scanned pages stay empty and flagged, and no questions are generated; the import carries on as before.
- **Outcomes & failures:** 200 with the envelope for every action; 400 for missing rights, no PDF, limits, an unsafe ZIP, incomplete files at approval, or an empty, oversized or misplaced chunk; 404 for an import, upload, file, page, question or target outside the caller's scope; 409 for edits outside `ReadyForReview`, a second approval, a quiz retry before approval or racing another retry, cancelling an Approved or Cancelled import, an Archived university, a chunk at the wrong offset or already counted, or completing an upload that is not finished or that another request is already completing; 413 for an oversized multipart body; 403 for a non-admin; 401 without a token.

---

### Google Drive folders (connect, check, import, sync)

- **Purpose:** let an admin keep a course in a Google Drive folder and pull new or changed files into the import pipeline — by hand, with a daily notification, or automatically — without uploading anything. Detail: [docs/features/content-import.md](features/content-import.md).
- **Actors:** Platform admin (any university and the kids track); University admin (own university only); Google, through the platform's **service account**; `ImportProcessingWorker` (fetching); `DriveSyncWorker` (scheduled checks).
- **Trigger / entry endpoint(s):** `ElectroWorld/Controllers/Content/DriveSourcesAdminController.cs`, `[Authorize(Roles = AppRoles.AnyAdmin)]`, under `/api/admin/drive-sources` → `ContentBL/Drive/DriveSourceService.cs`:
  - `GET setup` — whether Drive is configured, and the service account's email to share folders with;
  - `POST` `{ folder, googleIdToken, universityId? | facultyId? | studyYearId? | departmentId? | trackId?, updateMode?, syncMode?, dailyNotification?, acknowledgeStandingRights? }` — connect a folder;
  - `GET`, `GET {id}` — folders in scope (a disconnected one only by id);
  - `PATCH {id}` `{ updateMode?, syncMode?, dailyNotification?, acknowledgeStandingRights? }` — settings;
  - `POST {id}/check` — what is new, changed, unchanged, removed or unsupported; nothing is downloaded;
  - `POST {id}/import` `{ acknowledgeRights, onlyChanges = true, chapterCount?, lessonPages?, extractImages = true, generateQuestions = false, subjectTitle?, sourceType? }` — start an import of the changes;
  - `DELETE {id}` — disconnect.
- **Preconditions:** `GoogleDrive:Enabled` and a service-account key (`GoogleDrive:ServiceAccountKeyJson` or `ServiceAccountKeyPath`; only a service-account key is accepted, `CredentialFactory.FromJson<ServiceAccountCredential>`, read-only Drive scope). Without them connect, check and import answer 409 `"الاستيراد من Google Drive مش متظبط على السيرفر (GoogleDrive:ServiceAccountKeyJson)"`. The admin shares the folder (Viewer) with the service account; no user token is ever stored.
- **Flow — connect (`DriveSourceService.ConnectAsync`):**
  1. Validate the target inside the caller's scope (`ImportService.ValidateTargetAsync`; outside → 404). An **Archived** university is closed to new content: 409 `"الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول"`.
  2. `updateMode` and `syncMode` are optional; an unknown value is refused (400), as on `PATCH`. Automatic sync requires `acknowledgeStandingRights` (400 otherwise): a standing declaration that the admin may use what the folder will hold. It is stored with who and when (`StandingRightsAt`, `StandingRightsByUserId`; `CK_DriveSources_AutomaticNeedsRights`).
  3. Read the folder id from a link or a bare id (400 if neither).
  4. **Ownership.** Validate the admin's Google ID token (`GoogleIdentityVerifier`: audience `GoogleDrive:SignInClientId`, else `Google:ClientId`; the email must be verified). The folder must be **visible to the service account** (`files.get`; not shared and not found look the same: 400 naming the service account's email). Then `permissions.list` must give the token's email the role `owner`, `organizer`, `fileOrganizer` or `writer` as a **user** — a reader, a commenter, or a group or domain grant does not count (403 `"حساب جوجل اللي سجلت بيه مش مالك أو محرر للفولدر ده — سجّل بالحساب اللي عنده الفولدر"`). Any other refusal by the Google API during these checks (access, quota) is the admin's to act on, not a server error: 400 `"Google Drive رفض قراءة الفولدر ({status}). اتأكد إنه متشارك مع {service account} وجرّب تاني"`. The verified email is stored as `OwnerEmail`; the token is never stored or sent on.
  5. A folder can be connected **once** while active (pre-check and the filtered unique index `UQ_DriveSources_FolderId_Active`: 409 `"الفولدر ده متوصّل بالفعل"`). Save it `Active` with `UpdateMode` (`AddDrafts` default \| `Overwrite`), `SyncMode` (`Manual` default \| `Automatic`) and `DailyNotification`.
- **Flow — check (`CheckAsync`):** scan the folder (`ContentBL/Drive/DriveScanner.ScanAsync`: breadth-first through real sub-folders up to `GoogleDrive:MaxDepth`, at most `GoogleDrive:MaxFilesPerFolder` files, shortcuts listed but never followed; PDFs, Google Docs and Google Slides are importable, everything else unsupported; each file's path relative to the folder, which `ImportPathParser` reads exactly like an uploaded folder). Compare with `DriveSourceFiles` by Drive file id: never imported → `New`; a different revision (`md5Checksum`, else the version, else the modified time) → `Changed`; otherwise `Unchanged`. Known files not seen are `Removed` — nothing on our side is deleted — **except when the scan was truncated at the file cap**, which marks nothing removed. Structure problems (no Books / Slides / Sections folder, no subject folder) are listed per file. `PendingChanges` = new + changed. A successful check clears `lastError` — except on a folder in status `Error` (its connecting admin lost their rights), which keeps saying why until another admin takes it over: a check by hand does not restore those rights.
- **Flow — settings (`UpdateAsync`):** change the update mode, sync mode (automatic needs standing rights, as at connect) or daily notification; on a folder in status `Error`, saving takes it over (see scheduled sync). A save that loses to another admin's change or the scheduled sync (`DbUpdateConcurrencyException` on `DriveSources.RowVersion`) is 409 `"إعدادات الفولدر اتغيرت في نفس الوقت — حدّث الصفحة وجرّب تاني"`.
- **Flow — import (`ImportAsync`):** `acknowledgeRights` required (400). **One import of a folder at a time**: while one of its imports is still `Fetching`, `Queued`, `Processing` or `ReadyForReview` (`DriveSourceService.ImportInProgressAsync`, the same test the scheduled sync uses), a new one is 409 `"فيه استيراد من الفولدر ده لسه شغال — كمّله (وافق عليه) أو الغيه الأول"` — a second would fetch and draft the same changes again. An **Archived** university refuses every import, manual or automatic (409, as for uploads). Re-check, take the new and changed files (all files with `onlyChanges = false`; none → 409 `"مفيش ملفات جديدة أو متغيرة في الفولدر"`), **at most `Import:MaxFiles` files and `Import:MaxUploadMegabytes` in one import** — the rest wait for the next. Create an import job in the new status **`Fetching`**, source kind `drive`, with the folder's target and `UpdateMode`, one pending file per Drive file carrying its Drive id, the **revision this check saw**, and for a changed file `ChangeKind = Changed` and the previous import's file (`PreviousImportFileId`). The response is the usual import preview with fetch `progress`.
- **Flow — fetch (`ContentBL/Drive/DriveFetcher.FetchNextAsync`, run by `ImportProcessingWorker` before reading):** claim the oldest `Fetching` job by stamping `ProcessingStartedAt` (a claim older than `Import:StuckProcessingMinutes` may be taken again). For each file not yet stored: export Google Docs and Slides as PDF, download the rest (`alt=media`), at most `Import:MaxUploadMegabytes` each; the type is decided **from the bytes** like an upload; store it under `{Media:RootPath}/originals/drive-{jobId}/`, with a SHA-256, saving progress after every file. A file that cannot be used fails **alone** with its reason, and the fetch goes on with the next: too large, not a PDF, export over Google's 10 MB limit, an incomplete download, or a non-transient Google error on that file — removed from Drive or no longer shared (404), access withdrawn (401/403), any other refusal (`GoogleDriveClient.TransferAsync` turns these into `DriveFileException`). A Drive **outage** beyond the client's retries leaves the job `Fetching` with its claim **still stamped**, so it is picked up again only once the claim goes stale (`Import:StuckProcessingMinutes`) — not on the next tick, where it would keep the worker from its other work — and resumes with the files not yet fetched; an import still failing this way a day after it was created (`DriveFetcher.GiveUpAfter`, 24 hours) is closed `Failed` (`"Drive ما ردّش على المنصة لمدة يوم — جرّب تستورد تاني"`) and announced. A cancelled job stops. Then `Queued` (at least one file fetched) — the normal reading of step 3 above — or `Failed`, announced with `importStatusChanged`.
- **Flow — approval of a Drive import (`ImportApprover`):** as any import, with the folder's update mode for **changed** files: `AddDrafts` creates their lessons as new Drafts beside the old ones; `Overwrite` updates, chapter by chapter, the n-th lesson of the previous version in place — same lesson id, so progress and published state are kept, the old imported blocks replaced and blocks an admin added by hand kept after the new ones (`lessonsUpdated`) — and withdraws a leftover **published** lesson of the previous version (`LessonPublishing.Withdraw`, `lessonsHidden`); drafts are left alone and nothing is deleted. After approval each file's `DriveSourceFiles` row records the imported revision, so it reads `Unchanged` at the next check.
- **Flow — scheduled sync (`DriveSyncWorker` → `RunDueSyncsAsync`, hourly):** up to 20 `Active` folders with automatic sync or a daily notification whose last check is older than `GoogleDrive:SyncIntervalHours` (24):
  1. **Re-check the connecting admin's authority** (`ContentAccess.StillAdministersAsync`, over `IAdminDirectory.IsActivePlatformAdminAsync` and their managed universities): an admin who was removed or moved must not keep importing into a university. If it is gone, the folder goes to status **`Error`** with a `lastError` saying so, and scheduled sync stops until another admin **saves its settings and takes it over** (`PATCH`): they become the connecting admin, and automatic sync then needs **their own** standing-rights acknowledgement (it is switched back to Manual until given).
  2. Check the folder; skip it when nothing is pending or one of its imports is still `Fetching`, `Queued`, `Processing` or `ReadyForReview`.
  3. **Automatic** (with standing rights): start an import of the changes on the connecting admin's behalf, with the defaults, flagged **auto-approve** — when it reaches `ReadyForReview`, `ImportProcessor.AutoApproveAsync` approves it in the job's scope; if approval fails, the job waits for an admin.
  4. **Otherwise, with the daily notification on** and nothing sent in the last 20 hours: send `driveChangesDetected` `{ sourceId, folderName, pendingChanges, endpoint: "/api/admin/drive-sources/{sourceId}/check" }` to the connecting admin on `/hubs/learner`.
  5. A folder that fails is logged, stamped with `lastError` and checked again at the next due time; it never stops the run.
- **Business rules:**
  - **Read-only, service account only.** The platform reads Drive with its own service account and the `drive.readonly` scope; it sends Google only folder and file ids and query parameters. The admin proves ownership with a Google ID token checked locally; the token is neither stored nor forwarded ([Sending data to a third party](#sending-data-to-a-third-party)).
  - **Scope**: a University admin sees and manages only folders of their own university; kids-track folders are the Platform admin's; anything else is 404 `"الفولدر غير موجود"`. A disconnected folder answers 409 `"الفولدر ده اتفصل"`.
  - **Disconnect** sets `Disconnected` and `Manual`; imported content stays. The admin should also stop sharing the folder with the service account.
  - Transient Drive errors (429, 5xx, a rate-limit 403) are retried up to `GoogleDrive:MaxRetries` times with exponential backoff and jitter (at most 32 s).
- **Data:** `LearningContent.DriveSources` and `DriveSourceFiles` (one row per Drive file, `UQ_DriveSourceFiles_Source_File`), and the Drive columns of `ImportJobs` and `ImportFiles` (migration 017).
- **Outcomes & failures:** 200 with the envelope; 400 for an invalid link, token, folder, mode, missing rights acknowledgement or standing rights, or a Google API refusal while connecting; 403 when the Google account does not own or edit the folder; 404 outside scope; 409 for Drive not configured, an Archived university, a folder already connected, a disconnected folder, an import of the folder already in progress, nothing to import, or settings changed at the same moment; 401 without a token.

---

## 5. Assessment module

Quizzes, questions, attempts, placement, hints, AI essay grading and statistics: `AssessmentBL`, `AssessmentDA`, exposed by `ElectroWorld/Controllers/AssessmentModule/*`. All tables live in schema `Assessment` (`db/migrations/000_AssessmentSchema.sql`; existing databases are migrated by `db/migrations/001_points_ai_essays_image_descriptions.sql`, then `db/migrations/002_optional_topics_hint_level_uniqueness.sql`). Levels and lessons are reached only through `ILevelCatalog` and `ILessonAvailability` (no foreign key); the learner's age comes through `ILearnerProfile`.

Module-wide conventions (details in section 8):

- **Authentication.** The quiz, question and option authoring endpoints (`/api/quizzes` admin actions, `/api/questions`, `/api/question-options`) are open to **both kinds of admin** (`AppRoles.AnyAdmin`): the Platform admin everywhere, a University admin only on the lesson and chapter quizzes of their own university — anything else a **404**, and Standalone and Placement quizzes a 403 ([Quiz authoring scope](#quiz-authoring-scope-for-university-admins)). `/api/assessment/categories` and `/api/assessment/topics` are readable by both kinds of admin and writable by the Platform admin only (`Admin`; a University admin gets 403 on a write). `/api/placement` and `/api/level-skip` need role `Child`; attempts, the lesson-quiz preview and topic statistics accept any authenticated role.
- **Response bodies.** A success is the DTO itself in camelCase, not wrapped; a failure is the envelope `{"success":false,"message":"…","data":null}`.
- **Language.** `?language=` → `Accept-Language` → `ar`, with field-by-field fallback requested → `en` → base column and a `languageFallbackApplied` flag.
- **What a child never sees.** Child-facing question and option DTOs never carry `IsCorrect`, `CorrectOptionId`, `ImageDescription` or `IsActive` (`LocalizedQuestionRow.ToDto`).
- **Points.** A question is worth `Points` (TINYINT > 0), 1 when the admin sends nothing or 0, frozen per attempt in `QuizAttemptQuestions.Points` at start. Score, an essay's `MaxPoints`, the placement decision and result totals all use the frozen value, never the live `Questions.Points`.

### Quiz authoring (create, update, activate)

- **Purpose:** Lets an admin define quizzes, bind each one to the right level or lesson by type, and control which quiz is live for each purpose.
- **Actors:** Platform admin; University admin for the lesson and chapter quizzes of their own university (see the next process).
- **Trigger / entry endpoint(s):** `POST /api/quizzes`, `PUT /api/quizzes/{quizId}`, `PATCH /api/quizzes/{quizId}/active?isActive=`, `GET /api/quizzes/{quizId}`, `GET /api/quizzes?quizType=&levelId=&lessonId=&isActive=&pageNumber=&pageSize=`.

**Preconditions:**
- The caller is an admin (`QuizController` is `[Authorize(Roles = AppRoles.AnyAdmin)]`) and, for a University admin, the quiz — or a new quiz's target — is in their university (`QuizAuthoringScope`, checked before anything is read or written).
- The referenced level or lesson already exists in the Content module.

**Flow — create** (`QuizService.CreateAsync`)
1. Trim the title. It must not be blank and must be at most 300 characters.
2. An empty or whitespace `quizType` becomes `Standalone`. Any other value must be one of `LevelAssessment | LessonQuiz | LessonReview | Standalone | Placement` (exact, case-sensitive). Omitting `quizType` or sending `null` never reaches the service: `CreateQuizDto.QuizType` is a non-nullable `string`, so the framework's automatic model validation answers 400 first (see *Response shapes*).
3. Check that the type matches its reference (`ValidateTypeMatchesReference`):
   - `LevelAssessment` needs `levelId` and no `lessonId`.
   - `LessonQuiz` and `LessonReview` need `lessonId` and no `levelId`.
   - `Standalone` and `Placement` need neither.
4. Check that the reference exists (`EnsureReferenceExistsAsync`). A lesson must exist, published or not, via `ILessonAvailability.IsPublishedAsync`. A level must be in `ILevelCatalog.GetLevelsInOrderAsync`.
5. Check the active slot, because a new quiz is created active (`EnsureSlotIsFreeAsync`). There may be only one active `Placement` quiz overall, and only one active `LessonQuiz` per lesson.
6. Insert into `Quizzes` with `IsActive = true` and `CreatedAt = now`. If two admins race, the filtered unique indexes `UQ_Quizzes_OneActivePlacement` and `UQ_Quizzes_OneActiveLessonQuizPerLesson` are translated to 409 (`SaveWithSlotConflictAsync`).
7. Return 201 with `QuizResponseDto` and a `Location` pointing at `GET /api/quizzes/{quizId}`.

**Flow — update** (`QuizService.UpdateAsync`)
1. Load the quiz, or return 404.
2. If the request turns the quiz on (`isActive` true while it is currently inactive), run the same slot check (step 5 above), excluding this quiz.
3. Overwrite `Title` (normalized), `Description`, `IsActive` and `UpdatedAt`. Save with the same unique-index translation.
4. Return 200 with `QuizResponseDto`.

**Flow — activate / deactivate** (`QuizService.SetActiveAsync`)
1. Load the quiz, or return 404. If the requested state equals the current one, return 204 without writing.
2. On activation, run the slot check. Then set `IsActive` and `UpdatedAt`, save, and return 204.

**Flow — read.** `GetByIdAsync` returns the quiz or 404. `GetAsync` filters by type, level, lesson and active flag. It pages with `pageNumber` (default 1, values below 1 become 1) and `pageSize` (default 20, clamped to 1…100), sorted by `Id` descending, and returns `{ items, totalCount, pageNumber, pageSize }` (`QuizFilterDto`, `PagedResult<T>`).

**Business rules:**
- `QuizType`, `LevelId` and `LessonId` cannot change after creation: they are not part of `UpdateQuizDto` (`QuizService.UpdateAsync`). The DB mirrors the binding rule with `CK_Quizzes_TypeMatchesReference`.
- `PUT /api/quizzes/{quizId}` always overwrites `IsActive`: `UpdateQuizDto.IsActive` is a plain `bool`, so a body that omits `isActive` deactivates the quiz (`QuizService.UpdateAsync`).
- There is at most one active Placement quiz and one active LessonQuiz per lesson (`QuizService.EnsureSlotIsFreeAsync` plus the filtered unique indexes). `LevelAssessment`, `LessonReview` and `Standalone` have no slot rule.
- A quiz may be bound to an unpublished lesson, so it can be authored before release (`QuizService.EnsureReferenceExistsAsync`).
- Activating a quiz does not require it to have active questions (no such check in `QuizService`).
- There is no delete endpoint for quizzes, and no endpoints for `QuizTranslations`, `QuestionTranslations` or `QuestionOptionTranslations`. Categories, topics and their translations have their own endpoints (see *Assessment category and topic authoring*).
- The authoring services never throw `InvalidOperationException` (pinned by `AuthoringServicesExceptionTests`).

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 201 / 200 / 204 | Create / update / activate succeeded | — |
| 400 | Title blank or longer than 300 | `عنوان الاختبار مطلوب` (title required) / `عنوان الاختبار لا يتجاوز 300 حرف` (title ≤ 300 chars) |
| 400 | Unknown type | `نوع الاختبار '{type}' غير صالح` (invalid quiz type) |
| 400 | Type does not match the level/lesson sent | `نوع الاختبار '{type}' لا يتوافق مع LevelId/LessonId المرسلة` |
| 404 | Quiz, lesson or level not found | `الاختبار رقم {id} غير موجود` / `الدرس رقم {id} غير موجود` / `المستوى رقم {id} غير موجود` |
| 409 | Another active Placement quiz exists | `يوجد اختبار تحديد مستوى مفعّل بالفعل، أوقفه أولًا` (deactivate it first) |
| 409 | Another active LessonQuiz exists for the lesson | `يوجد اختبار مفعّل بالفعل للدرس رقم {lessonId}، أوقفه أولًا` |
| 409 | Lost the race on the slot index | `يوجد اختبار مفعّل آخر لنفس الغرض، أوقفه أولًا` |

---

### Quiz authoring scope for University admins

- **Purpose:** let the admin who imported a book review and activate its questions, and write quizzes for their own chapters, without seeing or touching another university's. Detail: [docs/features/university-admin-quizzes.md](features/university-admin-quizzes.md).
- **Actors:** University admin (role `UniversityAdmin`); Platform admin (unchanged: every quiz); the Content module, which says who owns a lesson or level.
- **Trigger / entry endpoint(s):** every admin endpoint of `QuizController`, `QuestionController` and `QuestionOptionController` (class-level `[Authorize(Roles = AppRoles.AnyAdmin)]`), through `IQuizService`, `IQuestionServiceForAdmin` and `IQuestionOptionServiceForAdmin`, which now take the actor (`ContentScopeActor.From(User, userId)`, from the token).
- **Preconditions:** an admin token. The scope is read from the database on every call, so a revoked University admin is out of scope at once, even with an old token.
- **Flow (`AssessmentBL/Services/QuizAuthoringScope.cs`, asked **before** anything is read or written):**
  1. **What a quiz belongs to** (`QuizAuthoringScope.BindingOf`): `LessonQuiz` and `LessonReview` → the lesson (`LessonId`); `LevelAssessment` and `LevelSkip` → the level (`LevelId`); `Standalone`, `Placement` and any type added later → the platform.
  2. **Who owns it** comes from Content over `Shared/Content/IContentScope` (`CanManageLessonAsync`, `CanManageLevelAsync`, `GetManagedContentAsync`), implemented by `ContentBL/Services/ContentScopeService.cs` on top of `ContentAccess`, so the answer is exactly the one the Content endpoints give. `Quizzes.LessonId` / `LevelId` stay plain columns with no foreign key.
  3. **Existing rows**: `EnsureCanManageQuizAsync`, `EnsureCanManageQuestionAsync` and `EnsureCanManageOptionAsync` resolve the row to its quiz and the quiz to its lesson or level. **New rows**: `EnsureCanCreateAsync` checks the **target** — a new quiz's type and the lesson or level it names, a new question's quiz, a new option's question — so nothing can be planted in another university. **Lists**: `RestrictAsync` filters the quiz list to the caller's lesson and level ids.
  4. For the Platform admin every check returns at once, with no extra query.
- **Business rules:**
  - **Out of scope is 404, never 403**, with the missing-row message (`الاختبار رقم {id} غير موجود`, `السؤال رقم {id} غير موجود`, `الاختيار رقم {id} غير موجود`; on creation `الدرس رقم {id} غير موجود` / `المستوى رقم {id} غير موجود`) — kids-track quizzes included, since they belong to no university. A list filter naming another university's lesson returns an empty page.
  - **Platform-only quizzes are 403** (`Shared.Common.Exceptions.ForbiddenException`, mapped by `ExceptionMiddleware`): a `Standalone` or `Placement` quiz and its questions, including `quizType=Standalone|Placement` on the list. Its existence is nobody's secret.
  - **Nothing moves between lessons or universities**: `UpdateQuizDto` has no type, level or lesson, `UpdateQuestionDto` no quiz, an option update no question.
  - **Activation is unchanged** for both admins (options, the correct answer, image descriptions, a level-skip quiz owning no questions, one active quiz per lesson or chapter slot).
  - Categories and topics are global: a University admin may read and list them (to tag a question) but not create, edit or deactivate them (next process).
- **Outcomes & failures:** those of the authoring flows, plus 404 for anything outside the caller's university and 403 for a Platform-only quiz.

---

### Assessment category and topic authoring

- **Purpose:** Lets an admin maintain how questions are classified: categories, and the topics inside them. Topics are also how a child's statistics and progress map are organised, so they are retired, never deleted.
- **Actors:** Platform admin (everything); University admin (reads only — the lists and single reads, to tag their questions; topics and categories are global, so there is nothing to scope).
- **Trigger / entry endpoint(s):**
  - Categories (`AssessmentCategoryController` → `CategoryService`): `GET /api/assessment/categories?isActive=`, `GET /api/assessment/categories/{categoryId}`, `POST /api/assessment/categories`, `PUT /api/assessment/categories/{categoryId}`, `PATCH /api/assessment/categories/{categoryId}/active?isActive=`.
  - Topics (`AssessmentTopicController` → `TopicService`): `GET /api/assessment/topics?categoryId=&learningLevel=&isActive=`, `GET /api/assessment/topics/{topicId}`, `POST /api/assessment/topics`, `PUT /api/assessment/topics/{topicId}`, `PATCH /api/assessment/topics/{topicId}/active?isActive=`.

**Preconditions:**
- Reads: an admin of either kind (both controllers are `[Authorize(Roles = AppRoles.AnyAdmin)]`). Writes (`POST`, `PUT`, `PATCH …/active`): role `Admin` (each action `[Authorize(Roles = AppRoles.Admin)]`; a University admin gets 403) — one university's admin must not rename or retire what every university's questions use.
- A topic's category exists.
- The category route only matches ids 1–255 (`{categoryId:int:range(1,255)}`); any other value is a 404 with an empty body.

**Shared input rules** (`TaxonomyInput`)
- A name is trimmed, must not be blank, and must fit its column: at most 100 characters for a category, 200 for a topic.
- `translations` is optional. Each item needs a supported `languageCode` (`en` or `ar`, case-insensitive, stored lower-case), at most once per language, and a name with the same length rule. A topic translation's description is optional (trimmed; blank becomes null).
- Omitting a non-nullable request string (`name`, `learningLevel`, a translation's `languageCode` or `name`) or sending `null` is answered by the framework's model validation first (400, not enveloped; see *Response shapes*).

**Flow — create category** (`CategoryService.CreateAsync`)
1. Check the name, then the translations in list order.
2. If another category has the name, return 409.
3. Take the lowest `Categories.Id` from 1 to 255 that is not in use as the new id (the column is a `TINYINT`, not an identity), so ids below seeded rows are used too. If all 255 are taken, return 400.
4. Insert the category with `IsActive = true` and its translations.
   - If the save hits `UQ_Categories_Name` (a concurrent create with the same name), return 409 with the name message.
   - If it hits `PK_Categories` (a concurrent create took the same id), return 409 asking the admin to retry.
5. Return 201 with `AdminCategoryResponseDto` (`id`, `name`, `sortOrder`, `isActive`, `topicsCount`, `translations`), re-read from the database.

**Flow — update category** (`CategoryService.UpdateAsync`)
1. Load the category with its translations, or return 404.
2. Check the name and, when sent, the translations. If the name changed (ordinal comparison), check that no other category has it (409).
3. Overwrite `Name`, `SortOrder` and `IsActive`.
4. If `translations` is null, keep the stored ones. Otherwise replace them: update the languages in the list, add new ones, and delete stored languages missing from it.
5. Save (with the same name-conflict translation as create) and return 200.

**Flow — create topic** (`TopicService.CreateAsync`)
1. Check the name, then `learningLevel` (`Beginner | Intermediate | Advanced`, any casing, stored in that casing), then the translations.
2. Check that the category exists (404). An inactive category is accepted.
3. If another topic, in any category, has the name, return 409.
4. Insert the topic with its trimmed description (blank becomes null), `IsActive = true`, `CreatedAt = now`, and its translations. `UQ_Topics_Name` on save returns 409.
5. Return 201 with `AdminTopicResponseDto` (`id`, `name`, `description`, `categoryId`, `categoryName` from the base column, `learningLevel`, `isActive`, `questionsCount`, `createdAt`, `updatedAt`, `translations`), re-read from the database.

**Flow — update topic** (`TopicService.UpdateAsync`)
1. Load the topic with its translations, or return 404.
2. Check the name, the learning level and, when sent, the translations.
3. If the category changed, check that it exists (404). If the name changed, check that no other topic has it (409).
4. Overwrite `Name`, `Description`, `CategoryId`, `LearningLevel` and `IsActive`, and set `UpdatedAt = now`. Replace the translations as for categories; null keeps them.
5. Save and return 200.

**Flow — activate / deactivate** (`CategoryService.SetActiveAsync`, `TopicService.SetActiveAsync`)
1. Load the row, or return 404. If the state is unchanged, return 204 without writing.
2. Set `IsActive` (a topic also gets `UpdatedAt = now`), save, and return 204.

**Flow — read.**
- `CategoryService.GetAllAsync` filters on `isActive` and orders by `SortOrder`, then `Id`.
- `TopicService.GetAsync` filters on `categoryId`, `learningLevel` (checked like create; blank is ignored) and `isActive`. It orders by the category's `SortOrder`, then `CategoryId`, then `Id`. Neither list is paged.
- `GetByIdAsync` returns the row or 404.

**Business rules:**
- Nothing is deleted and there is no delete endpoint. `FK_Topics_Categories`, `FK_Questions_Topics`, `FK_QuizAttemptQuestions_Topics` and `FK_UserTopicStats_Topics` restrict deletes anyway.
- `PUT` is a full replacement: an omitted `isActive` deactivates, an omitted category `sortOrder` becomes 0, an omitted topic `description` is cleared, and an omitted topic `categoryId` binds 0 and returns 404. Omitted `translations` are kept (`UpdateCategoryDto`, `UpdateTopicDto`).
- These endpoints are not localized. They read and write the base columns and return every translation.
- Deactivating changes only what the **progress map** lists (see *User topic statistics*). A topic is listed when it and its category are active, or when the child has already practised it. Questions keep their topic and are still asked and counted; attempt snapshots and statistics are untouched.
- Moving a topic to another category moves the children's progress with it, because statistics are kept per topic. A renamed topic shows its new name wherever names are read live: the progress map and AI requests.
- Names are unique: category names among categories (`UQ_Categories_Name`), topic names across all categories (`UQ_Topics_Name`). The pre-check compares in the database, so its case sensitivity follows the collation.
- Category ids are never reused, because the next id is always the highest + 1.

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 201 / 200 / 204 | Create / update / activate succeeded | — |
| 400 | Name blank or too long | `اسم التصنيف مطلوب` (category name required) / `اسم التصنيف لا يتجاوز 100 حرف` (category name ≤ 100 chars) / `اسم الموضوع مطلوب` (topic name required) / `اسم الموضوع لا يتجاوز 200 حرف` (topic name ≤ 200 chars) |
| 400 | Learning level blank or invalid (create, update, list filter) | `مستوى التعلّم مطلوب (Beginner \| Intermediate \| Advanced)` (learning level required) / `مستوى التعلّم '{x}' غير صالح (Beginner \| Intermediate \| Advanced)` (invalid learning level) |
| 400 | Null item in `translations` | `قائمة الترجمات تحتوي على عنصر فارغ` (the translations list contains an empty item) |
| 400 | Unsupported translation language | `لغة الترجمة '{code}' غير مدعومة، اللغات المتاحة: en, ar` (language not supported; available: en, ar) |
| 400 | Same language twice | `الترجمة بلغة '{code}' مكررة` (duplicated translation) |
| 400 | Translation name blank or too long | `اسم الترجمة بلغة '{code}' مطلوب` / `اسم الترجمة بلغة '{code}' لا يتجاوز {max} حرف` (max 100 for a category, 200 for a topic) |
| 400 | No category id left | `تم الوصول إلى الحد الأقصى لعدد التصنيفات (255)` (maximum number of categories reached) |
| 404 | Category or topic not found | `التصنيف رقم {id} غير موجود` / `الموضوع رقم {id} غير موجود` |
| 409 | Name taken | `يوجد تصنيف آخر بالاسم '{name}'` (another category has this name) / `يوجد موضوع آخر بالاسم '{name}'` (another topic has this name) |
| 409 | Two category creates picked the same id | `تم إنشاء تصنيف آخر في نفس اللحظة، برجاء إعادة المحاولة` (another category was created at the same moment, please retry) |

---

### Question authoring and activation (types, points, mandatory image descriptions)

- **Purpose:** Lets an admin write questions of three types, weight them with points, illustrate them with described images, and publish a question only when it can actually be answered and graded.
- **Actors:** Platform admin; University admin for the questions of their own university's lesson and chapter quizzes ([scope](#quiz-authoring-scope-for-university-admins)).
- **Trigger / entry endpoint(s):** `POST /api/questions`, `PUT /api/questions/{questionId}`, `PATCH /api/questions/{questionId}/active?isActive=`, `GET /api/questions?quizId=`, `GET /api/questions/{questionId}`.

**Preconditions:**
- The caller is an admin (`AppRoles.AnyAdmin`) whose scope covers the question's quiz (or, for a new question, the quiz it names).
- The quiz exists and is not of type `Placement`.
- When a topic is given, it exists (topics are managed with `/api/assessment/topics`). A question may also have no topic.
- An image must be uploaded first (`POST /api/content/media/images`), and its returned URL is sent as `imageUrl`.

**Flow — create** (`QuestionService.CreateQuestionAsync`)
1. Load the quiz type, or return 404. A `Placement` quiz is refused, because the placement test samples LevelAssessment quizzes and owns no questions.
2. If `topicId` is given, check that the topic exists (active or not), or return 404. Omitted or null means the question has no topic.
3. Normalize the fields:
   - Text is trimmed and required.
   - Difficulty: an empty or whitespace value becomes `Medium`; otherwise it must be `Easy | Medium | Hard | Advanced`. (`difficulty` and `questionText` are non-nullable strings in the DTOs, so omitting them or sending `null` is rejected by the framework's model validation before the service runs.)
   - Type: blank becomes `MultipleChoice`; otherwise it must be `MultipleChoice | TrueFalse | Essay`.
   - Points: `0` becomes `1` (`NormalizePoints`).
4. Normalize the image (`NormalizeImage`). A blank `imageUrl` means no image, and any description sent with it is dropped (stored as null). An `imageUrl` with a blank description is refused. The description is trimmed and must be at most 1000 characters.
5. Check that `DisplayOrder` is free within the quiz (`EnsureDisplayOrderIsFreeAsync`).
6. Insert into `Questions`. `IsActive` is left to the DB default `0`, so every new question starts unpublished. `CreatedAt` comes from the DB default.
7. If the save hits `UQ_Questions_QuizId_DisplayOrder`, return 409. Otherwise return 201 with `AdminQuestionResponseDto`, including options, `isCorrect` and `imageDescription`.

**Flow — update** (`QuestionService.UpdateQuestionAsync`)
1. Load the question, or return 404. If `topicId` is non-null and differs from the current topic, check that the new topic exists (404). A null or omitted `topicId` clears the topic.
2. Normalize as in create. A blank `questionType` keeps the current type. Points `0` become 1. The image is normalized, so removing the image clears its description.
3. If `DisplayOrder` changed, check that the new value is free.
4. If the request says `isActive: true`, run the activation checks (`EnsureAnswerableAsync`) against the **new** type and image.
5. Overwrite every field, including `IsActive`, and save. Return 200 with `AdminQuestionResponseDto`.

**Flow — activate / deactivate** (`QuestionService.SetActiveAsync`)
1. Load the question, or return 404. If the state is unchanged, return 204.
2. On activation, run `EnsureAnswerableAsync` against the **stored** type, image and description. This path catches legacy rows that migration 001 left without descriptions.
3. Save and return 204.

**Activation checks** (`QuestionService.EnsureAnswerableAsync`), in order:
1. The question's image must have a description (`EnsureQuestionImageIsDescribed`, which treats `ImageUrl IS NOT NULL` as having an image).
2. An `Essay` must have zero options.
3. A `TrueFalse` must have exactly 2 options.
4. A `MultipleChoice` must have at least 2 options.
5. A non-Essay question must have exactly one correct option.
6. Every option with an image must have a description. The refusal lists the offending option ids (`EnsureOptionImagesAreDescribed`).

**Business rules:**
- A new question is inactive until an admin publishes it. Inactive questions are never served (`QuestionService.CreateQuestionAsync`; the attempt start filters `IsActive`).
- A question cannot move to another quiz: `QuizId` is not part of `UpdateQuestionDto`.
- A question's topic is optional (`Questions.TopicId` is nullable since migration 002). A question with no topic is asked, graded and earns XP like any other, but its answers count toward no topic in `UserTopicStats`. The snapshot freezes the topic, "no topic" included, so changing or clearing it affects only attempts started afterwards (`QuestionService.CreateQuestionAsync` / `UpdateQuestionAsync`, `UserTopicStatService`).
- `PUT /api/questions/{questionId}` always overwrites `IsActive`: `UpdateQuestionDto.IsActive` is a plain `bool`, so a body that omits `isActive` deactivates the question (`QuestionService.UpdateQuestionAsync`). Likewise an omitted `points` (0) resets Points to 1.
- Points are 1 by default and always > 0 (`QuestionService.NormalizePoints`, `CK_Questions_Points`). Changing Points affects only attempts started afterwards, because running attempts use their snapshot (`QuizAttemptService.LoadQuestionSnapshotsAsync`).
- `ImageDescription` is mandatory whenever a question has an image and is cleared when it has none. It is at most 1000 characters (`QuestionService.NormalizeImage`, `CK_Questions_ImageHasDescription`). It is admin-only: it appears in `AdminQuestionResponseDto` and is never copied into a child DTO (`LocalizedQuestionRow.ToDto`).
- The description is required because the AI does not read images; it only sees the description, plus the image bytes when `Assessment:AiSendImageContent` is on (`AiRequestBuilder.BuildImageAsync`).
- Deactivating a question needs no checks. A deactivated question is not served in new attempts or retries, but attempts already started keep it in their snapshot.
- The type rules (option counts, one correct answer) apply only at activation. An inactive question may be in any intermediate state.
- Only `IsCorrect` options can be answer keys. The DB allows at most one correct option per question (`UQ_QuestionOptions_OneCorrectPerQuestion`); "exactly one" is enforced at activation.

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 201 / 200 / 204 | Success | — |
| 400 | Question added to a Placement quiz | `اختبار تحديد المستوى يأخذ أسئلته من اختبارات تقييم المستويات، أضف السؤال إلى اختبار تقييم المستوى المناسب` (placement takes its questions from level-assessment quizzes) |
| 400 | Blank text / invalid difficulty / invalid type | `نص السؤال مطلوب` / `مستوى الصعوبة '{d}' غير صالح` / `نوع السؤال '{t}' غير صالح` |
| 400 | Image without description | `السؤال الذي يحتوي على صورة يجب أن يحتوي على وصف للصورة حتى يتمكن النظام من فهم السؤال` (a question with an image needs a description) |
| 400 | Description longer than 1000 | `وصف الصورة لا يتجاوز 1000 حرف` |
| 400 | DisplayOrder taken (pre-check) | `الترتيب {n} مستخدم بالفعل في الاختبار رقم {quizId}` |
| 400 | Activation: image without description | `لا يمكن تفعيل السؤال رقم {id}: صورة السؤال بدون وصف، أضف وصفًا للصورة أولًا` |
| 400 | Activation: option images without description | `لا يمكن تفعيل السؤال رقم {id}: صور الاختيارات رقم {ids} بدون وصف، أضف وصفًا لكل صورة أولًا` |
| 400 | Activation: Essay has options | `السؤال المقالي رقم {id} لا يجب أن يحتوي على اختيارات` |
| 400 | Activation: TrueFalse does not have exactly 2 options | `سؤال الصح والخطأ رقم {id} يجب أن يحتوي على اختيارين بالضبط` |
| 400 | Activation: MultipleChoice has fewer than 2 options | `السؤال رقم {id} يجب أن يحتوي على اختيارين على الأقل قبل تفعيله` |
| 400 | Activation: not exactly one correct option | `السؤال رقم {id} يجب أن يحتوي على إجابة صحيحة واحدة بالضبط قبل تفعيله` |
| 404 | Quiz, a given topic, or question not found | `الاختبار رقم {id} غير موجود` / `الموضوع رقم {id} غير موجود` / `السؤال رقم {id} غير موجود` |
| 409 | Lost the DisplayOrder race | `الترتيب {n} مستخدم بالفعل في الاختبار رقم {quizId}` |

```mermaid
stateDiagram-v2
    [*] --> Inactive: POST /api/questions (IsActive defaults to 0)
    Inactive --> Inactive: edit, add or remove options freely
    Inactive --> Inactive: activation refused with 400 (EnsureAnswerableAsync)
    Inactive --> Active: PATCH active=true or PUT isActive=true and all checks pass
    Active --> Active: edits that keep it answerable
    Active --> Inactive: PATCH active=false or PUT isActive=false
    note right of Active
        Served in new attempts and retries.
        Cannot lose its only correct option,
        drop below 2 options, or gain a 3rd TrueFalse option.
    end note
```

---

### Option authoring (choices, correct answer, images)

- **Purpose:** Lets an admin add, edit and delete the choices of MultipleChoice and TrueFalse questions without breaking a published question or the history of past attempts.
- **Actors:** Platform admin; University admin for the options of their own university's lesson and chapter quizzes ([scope](#quiz-authoring-scope-for-university-admins)).
- **Trigger / entry endpoint(s):** `POST /api/question-options`, `PUT /api/question-options/{optionId}`, `DELETE /api/question-options/{optionId}`, `GET /api/question-options?questionId=`.

**Preconditions:** the caller is an admin (`AppRoles.AnyAdmin`) whose scope covers the question's quiz, and the question exists and is not an Essay.

**Flow — create** (`QuestionOptionService.CreateOptionAsync`)
1. Check that the question exists, or return 404.
2. Normalize the content (`NormalizeContent`):
   - Text and URL are trimmed; blank becomes null.
   - A description sent without an image is dropped.
   - The option needs text or an image.
   - An image always needs a description, even when the option also has text.
   - The description must be at most 1000 characters.
3. Check that the question accepts options (`EnsureQuestionAcceptsOptionsAsync`). An Essay accepts none; a TrueFalse that already has 2 options accepts no more.
4. Check that `DisplayOrder` is free within the question.
5. If `isCorrect` is set, check that no other option of the question is already correct.
6. Insert into `QuestionOptions`. Unique-index races on DisplayOrder or the single correct option become 409. Return 201 with `AdminQuestionOptionResponseDto`; the `Location` points at the by-question listing.

**Flow — update** (`QuestionOptionService.UpdateOptionAsync`)
1. Load the option, or return 404. Normalize the content as above.
2. If `DisplayOrder` changed, check that the new value is free.
3. If the option becomes correct, check that no other option is correct.
4. If the question is active, the option is currently the only correct one, and the request unsets it, refuse.
5. Overwrite the fields and save (same 409 translation). Return 200.

**Flow — delete** (`QuestionOptionService.DeleteOptionAsync`)
1. Load the option, or return 404.
2. Refuse if any `QuizAttemptMistakes` row selected this option.
3. Refuse if any `QuizAttemptQuestions` row froze this option as its answer key.
4. Refuse if the question is active and has 2 or fewer options.
5. Refuse if the question is active and this is its only correct option.
6. Delete. Option translations cascade. Return 204.

**Business rules:**
- Every option needs text or an image (`NormalizeContent`, `CK_QuestionOptions_TextOrImage`). An image needs a non-blank description of at most 1000 characters (`NormalizeContent`, `CK_QuestionOptions_ImageHasDescription`).
- An Essay never has options, and a TrueFalse has at most 2 (`EnsureQuestionAcceptsOptionsAsync`). This is checked on every add, not only at activation.
- There is at most one correct option per question (`EnsureNoOtherCorrectOptionAsync`, `UQ_QuestionOptions_OneCorrectPerQuestion`).
- On an active question the only correct option cannot be unset or deleted (`UpdateOptionAsync`, `DeleteOptionAsync`). As a result, moving the correct answer from option A to option B on an active question takes three steps: deactivate the question, change the options, reactivate. Marking B correct while A is correct is refused, and unsetting A is refused.
- An option used in history cannot be deleted: not if it was chosen as a wrong answer, and not if it is a frozen answer key (`DeleteOptionAsync`, backed by `FK_QuizAttemptQuestions_QuestionId_CorrectOptionId` and `FK_QuizAttemptMistakes_QuestionId_SelectedOptionId`).
- Editing an option's text or image takes effect immediately wherever questions are displayed, including `GET /api/quiz-attempts/{id}` for running attempts. Grading is unaffected, because it uses the frozen key.

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 201 / 200 / 204 | Success | — |
| 400 | Neither text nor image | `الاختيار يجب أن يحتوي على نص أو صورة على الأقل` |
| 400 | Image without description | `الاختيار الذي يحتوي على صورة يجب أن يحتوي على وصف للصورة حتى يتمكن النظام من تحليل إجابة الطالب` (an option with an image needs a description) |
| 400 | Description longer than 1000 | `وصف الصورة لا يتجاوز 1000 حرف` |
| 400 | Essay question | `السؤال رقم {id} سؤال مقالي ولا يقبل اختيارات` |
| 400 | TrueFalse already has 2 options | `سؤال الصح والخطأ رقم {id} له اختياران بالفعل` |
| 400 / 409 | DisplayOrder taken (pre-check / race) | `الترتيب {n} مستخدم بالفعل في السؤال رقم {questionId}` |
| 400 / 409 | Already has a correct option (pre-check / race) | `السؤال رقم {questionId} له إجابة صحيحة بالفعل` |
| 400 | Unsetting the only correct option of an active question | `لا يمكن إلغاء الإجابة الصحيحة الوحيدة من السؤال رقم {id} وهو مفعّل` |
| 400 | Delete: chosen in past attempts | `لا يمكن حذف الاختيار رقم {id} لأنه مستخدم في محاولات سابقة` |
| 400 | Delete: frozen answer key | `لا يمكن حذف الاختيار رقم {id} لأنه الإجابة الصحيحة المسجّلة في محاولات سابقة` |
| 400 | Delete: active question would drop below 2 options | `لا يمكن حذف الاختيار رقم {id}: السؤال رقم {qid} مفعّل ويحتاج إلى اختيارين على الأقل` |
| 400 | Delete: only correct option of an active question | `لا يمكن حذف الإجابة الصحيحة الوحيدة من السؤال رقم {id} وهو مفعّل` |
| 404 | Question or option not found | `السؤال رقم {id} غير موجود` / `الاختيار رقم {id} غير موجود` |

---

### Lesson quiz preview

- **Purpose:** Shows a child the quiz attached to the lesson they are learning, localized and without the answer key, before they start an attempt.
- **Actors:** Learner (any authenticated role).
- **Trigger / entry endpoint(s):** `GET /api/quizzes/for-lesson/{lessonId}?language=` (`LessonQuizController.GetForLesson` → `QuizService.GetForLessonAsync`).

**Preconditions:** the lesson exists and is published, and it has an active `LessonQuiz` with at least one active question.

**Flow:**
1. Resolve the language.
2. Ask the Content module whether the lesson is published (`ILessonAvailability.IsPublishedAsync`). If it is missing or unpublished, return 404 with the same message in both cases.
3. Select the quiz with the highest `Id` among those with `LessonId = lessonId`, type `LessonQuiz`, `IsActive`, and at least one active question. If none exists, return 404.
4. Localize the title and description (requested → `en` → base).
5. Load the quiz's active questions through the child-safe projection, ordered by `DisplayOrder`, with options in `DisplayOrder`. There is no `isCorrect` and no `imageDescription`; `points` is the live `Questions.Points` and `currentHint` is null.
6. Return 200 `LessonQuizResponseDto` with `quizId`, `lessonId`, `title`, `description`, `totalQuestions`, `language`, `languageFallbackApplied` and `questions`. `languageFallbackApplied` is true if the quiz has no translation in the requested language or any question or option fell back.

**Business rules:**
- A lesson that is missing and a lesson that is unpublished look the same (`QuizService.GetForLessonAsync`).
- Only `LessonQuiz` quizzes are served here; `LessonReview` quizzes are not (`QuizService.GetForLessonAsync`).
- This endpoint is read-only and creates nothing. To answer, the app calls `POST /api/quiz-attempts?quizId={quizId}`, and the questions in that response are the frozen set that gets graded (`LessonQuizResponseDto` remarks).
- The preview does not check that each question has a correct option. A question without one makes the attempt start fail with 400 (see *Quiz attempt start*).

**Outcomes & failures:**
- 200: the preview.
- 404 `الدرس رقم {lessonId} غير موجود` (lesson not found or not published).
- 404 `لا يوجد اختبار متاح للدرس رقم {lessonId}` (no quiz available for the lesson).

---

### First-run placement test

- **Purpose:** Places a new learner at the first level they have not yet mastered. It samples each level's LevelAssessment quiz, easiest level first, and stores the placement exactly once.
- **Actors:** Learner with role `Child`, Content module (level order), SQL Server.
- **Trigger / entry endpoint(s):**
  - `GET /api/placement` (`PlacementService.GetStatusAsync`).
  - `POST /api/placement/start?language=` (`PlacementService.StartAsync` → `QuizAttemptService.StartAsync`).
  - Submission goes through `POST /api/quiz-attempts/{attemptId}/submit` and recovery through `GET /api/quiz-attempts/{attemptId}/result`.

**Preconditions:**
- An active quiz of type `Placement` exists. It owns no questions.
- At least one level has an active `LevelAssessment` quiz with active, non-Essay questions that have a correct option.

**Flow — status** (`PlacementService.GetStatusAsync`)
1. If a `UserPlacements` row exists for the user, return `Completed`. The response carries `attemptId` and `result`, which is recomputed by `PlacementEngine.DescribeAsync` (see below). `placementQuizId` is null.
2. Find the active Placement quiz, taking the highest `Id` (`PlacementEngine.FindActivePlacementQuizIdAsync`). If there is none, return `Unavailable`.
3. If the user has an `InProgress` attempt on that quiz that has not expired (`StartedAt > now − InProgressAttemptTimeout`), return `InProgress` with `placementQuizId` and `attemptId`.
4. If `PlacementEngine.SelectQuestionIdsAsync` returns no questions, return `Unavailable`.
5. If the user has any `Completed` attempt of any quiz, return `Optional`; otherwise return `Required`. Both carry `placementQuizId`.

**Flow — start / resume**
1. `PlacementService.StartAsync` looks up the active Placement quiz, or returns 404.
2. `QuizAttemptService.StartAsync` checks that the quiz is active, then takes the placement branch (`StartPlacementAttemptAsync`):
   1. If `UserPlacements` already has the user, return 409.
   2. If there is a resumable attempt (step 3 of status), return it through `GetByIdAsync`. The questions are rebuilt in serving order and numbered `displayOrder` 1…n.
   3. Otherwise select the question ids (`PlacementEngine.SelectQuestionIdsAsync`):
      - Levels come in `Order` ascending.
      - For each level, take its active LevelAssessment quiz with the highest `Id`.
      - From that quiz, take active questions that are not `Essay` and have at least one `IsCorrect` option, ordered by `DisplayOrder` then `Id`.
      - Keep the first `PlacementQuestionsPerLevel` of them.
   4. If the selection is empty, return 400.
   5. Load the localized rows in the selected order and renumber `displayOrder` 1…n (`NumberInAttemptOrder`).
   6. Freeze the snapshot and insert `QuizAttempts` and `QuizAttemptQuestions`, as in any attempt start.
3. Return **200** (not 201) with `QuizAttemptResponseDto`.

**Flow — submission and placement decision** (inside `QuizAttemptService.GradeAndCommitAsync`)
1. Validation and grading work as for any attempt (see *Quiz attempt submission*). In addition, if the user is already placed, return 409.
2. Before the transaction, `PlacementEngine.EvaluateAsync` runs:
   - It reads the current level order. If there are no levels, return 400.
   - It maps each asked question to the level of its LevelAssessment quiz.
   - It calls `PlacementEngine.Decide` with the frozen Points of the asked questions, the wrong question ids and `EffectivePlacementPassPercentage`.
3. `Decide` works level by level:
   - `totalPoints` = frozen Points of the level's asked questions.
   - `earnedPoints` = Points of those answered correctly.
   - `scorePercentage` = earned ÷ total × 100, rounded to 2 decimals away from zero.
   - The level is `mastered` when at least one question was asked **and** the score ≥ the pass percentage.
   - The learner is placed at the **first level that is not mastered**. If every level is mastered, they are placed at the last level.
   - A warning is logged when the placed level had no placement questions.
4. In the same transaction that completes the attempt, insert `UserPlacements` with `UserId`, `QuizAttemptId`, `PlacedLevelId`, `ScorePercentage` (the attempt's score), `PassPercentage` (stored as a byte) and `PlacedAt = CompletedAt`.
5. The result carries `placement`: `levelId`, `levelTitle`, `levelOrder`, `scorePercentage`, `passPercentage`, `placedAt`, and `levels[]` with only the levels that had questions asked (`levelId`, `levelTitle`, `questionsAsked`, `correctAnswers`, `totalPoints`, `earnedPoints`, `scorePercentage`, `mastered`). `retryQuestions` is `[]` and `hintsStatus` is `NotRequired`.

**Business rules:**
- There is one placement per learner, and one placement per attempt. This is checked before start and before submit, and enforced by `UQ_UserPlacements_UserId` and `UQ_UserPlacements_QuizAttemptId` (`QuizAttemptService.StartPlacementAttemptAsync`, `GradeAndCommitAsync`).
- The placement is committed atomically with the score and statistics (`QuizAttemptService.CommitSubmissionAsync`).
- An open placement attempt is resumed, not duplicated. This holds only for the currently active Placement quiz (`PlacementEngine.FindResumableAttemptIdAsync`).
- The placement test cannot be retried (`QuizAttemptService.StartAsync`) and offers no Hint button (`HintService.RequestHintAsync`). It gets no post-submit hints (`QuizAttemptService.SubmitAsync`).
- Essays are never placement questions (`PlacementEngine.SelectQuestionIdsAsync`). Mastery is weighted by frozen Points, and `correctAnswers`/`questionsAsked` stay counts (`PlacementEngine.Decide`; pinned by `PlacementTests`).
- A level with no placement questions cannot be mastered, so the test never skips a child past a level it could not check (`PlacementEngine.Decide`).
- The pass threshold is inclusive (`PlacementRuleTests.ThePassThresholdIsInclusive` in `Tests/Assessment.Tests/PlacementTests.cs`). With the defaults (4 one-point questions, 75 %), 3 of 4 correct masters a level.
- When the result is described later, the **stored** placed level and pass percentage are used, but the per-level breakdown is recomputed against the **current** level catalog (`PlacementEngine.DescribeAsync`).
- A Completed placement also updates `UserTopicStats`, like any attempt (`UserTopicStatService.UpdateAfterQuizAttemptAsync` has no placement exclusion).
- The status never forces placement on a learner who already completed quizzes before placement existed; they get `Optional` (`PlacementService.GetStatusAsync`).

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 200 | Status, or start/resume | — |
| 400 | No level has assessable questions (start) | `اختبار تحديد المستوى غير متاح حاليًا: لا توجد أسئلة تقييم مفعّلة للمستويات` (placement unavailable: no active assessment questions) |
| 400 | No levels exist at submit | `لا توجد مستويات متاحة لتحديد مستوى الطالب` |
| 400 | `previousAttemptId` sent for a placement quiz | `اختبار تحديد المستوى لا تتم إعادته` (placement is not retried) |
| 403 | Caller is not `Child` (placement endpoints only) | `ليس لديك صلاحية` |
| 404 | No active Placement quiz (start) | `لا يوجد اختبار تحديد مستوى متاح حاليًا` |
| 409 | Already placed (start or submit) | `تم تحديد مستواك بالفعل، لا يمكن إعادة اختبار تحديد المستوى` (your level is already set) |

```mermaid
stateDiagram-v2
    [*] --> Unavailable: no active Placement quiz or nothing to sample
    [*] --> Required: no placement and no completed attempts
    [*] --> Optional: no placement but has completed attempts
    Required --> InProgress: POST /api/placement/start
    Optional --> InProgress: POST /api/placement/start
    InProgress --> InProgress: start again resumes the same attempt
    InProgress --> Completed: submit commits the UserPlacements row
    InProgress --> Required: attempt expired, status recomputed (or Optional)
    Completed --> [*]
```

---

### Level-skip challenge

**Purpose.** A child who already knows a level proves it once instead of sitting through every lesson.

**Where the questions come from.** Like the placement test, the `LevelSkip` quiz owns no questions (`QuizTypes.IsSampled`): it samples the level's **own `LessonQuiz` quizzes**, which are by definition what that level teaches. `AssessmentBL.Services.LevelSkipEngine` selects them.

**Only published lessons, and only a full paper.** The lessons are the level's lessons [visible to this learner](#learner-visibility-one-definition) (an archived chapter counts only if they started it), asked of Content through `ILessonAvailability.GetPublishedLessonsAsync(levelId, learnerId)`; for each, its newest active `LessonQuiz`; from those, active MultipleChoice and TrueFalse questions that have a correct option (an essay cannot be scored against the clock, and a question without a key would fail the snapshot). The challenge is offered only when these can fill **all** `Assessment:LevelSkipQuestionCount` questions: `LevelSkipEngine.FullPaper` (a pure function, pinned by tests) returns the round-robin selection when it is complete and **nothing** otherwise — passing three questions is not evidence of a chapter. A draft lesson, or a published lesson whose quiz is still inactive, therefore contributes nothing, and a level that cannot fill the paper is `Unavailable` in `GET /api/level-skip/{levelId}` (`LevelSkipService.GetStatusAsync` asks the engine rather than guessing) and a 400 at start (`QuizAttemptService`: `"اختبار تخطي المستوى رقم {level} غير متاح حاليًا: أسئلة الدروس المنشورة في المستوى أقل من {n} سؤال"`, level-skip unavailable: the level's published lessons have fewer than {n} questions). Detail: [docs/features/level-skip-rule.md](features/level-skip-rule.md).

**Why it is unavailable, machine-readable.** An `Unavailable` status carries `unavailableReason` (`LevelSkipUnavailableReasons`), checked in this order by `LevelSkipService.GetStatusAsync`: `NoQuiz` (the level has no active LevelSkip quiz — an admin has to create and activate one), `NoPublishedLessons` (no lesson of the level is visible to this learner: all drafts or hidden, or an archived chapter they never started), `NotEnoughQuestions` (the visible lessons' active quizzes cannot fill a full paper) with `availableQuestions` and `requiredQuestions` ("7 of 10"). The app shows "not available"; an author reading the same answer learns what to fix. The fields are absent for every other status.

**The terms** (`AssessmentBL.Services.QuizRules`):

| | Default | Setting |
|---|---|---|
| Questions | 10 | `Assessment:LevelSkipQuestionCount` |
| Time limit | 180 s | `Assessment:LevelSkipTimeLimitSeconds` |
| Hearts | 3 | `Assessment:LevelSkipHearts` |
| Pass mark | 80 % | `Assessment:LevelSkipPassPercentage` |

**Two sampling decisions:**

- **Round-robin across the level's lessons**, not lesson by lesson (`LevelSkipEngine.TakeRoundRobin`). Taking ten questions in lesson order would let a child who knows only lesson one pass a challenge that is supposed to certify the whole level.
- **Rotated by the number of previous runs**, so a retake is a different paper — and rotated rather than randomised, because a random sample would make a resumed attempt inconsistent with the one that was started.

**The clock.** `QuizPlayRules` is the only place a quiz type's time limit and hearts are defined, so the start response, the submit check and this document read the same numbers. `expiresAt` is derived from the attempt's own `StartedAt`, so a resumed run shows the time it has **left**, not a fresh window; submitting past it is a 410, decided by the server, not by the client's countdown.

**Hearts are displayed by the client and decided by the server.** Nothing reports a heart lost mid-run: correctness is known only at submit, and telling the client earlier would mean sending it the answer key.

**The verdict** (`QuizAttemptService.LevelSkipVerdict`) is hearts first — that is what the child was watching — and then the points threshold for a run that survived on hearts. `GET /api/level-skip/{levelId}` applies the identical two conditions when reporting `Passed`, rather than the score alone, so the status and the result can never disagree if the two thresholds are configured apart.

**Passing completes the level's lessons** (its visible ones) through `ILessonProgressWriter`, which is what actually opens the next level under the [lesson gate](#lesson-unlocking-the-previous-lessons-quiz). A failed challenge can be retaken immediately.

---

### Quiz attempt start and resume (question snapshot)

- **Purpose:** Opens an attempt and freezes, per question, everything grading depends on: classification, type, answer key and Points. Later admin edits can then never re-grade or re-weight the attempt.
- **Actors:** Learner (any authenticated role).
- **Trigger / entry endpoint(s):**
  - `POST /api/quiz-attempts?quizId=&previousAttemptId=&language=` (`QuizAttemptController.Start` → `QuizAttemptService.StartAsync`).
  - Resume: `GET /api/quiz-attempts/{attemptId}?language=` (`QuizAttemptService.GetByIdAsync`).

**Preconditions:** the quiz exists and is active. A quiz bound to a lesson requires that lesson to be published. The quiz must have at least one active question, and every active MultipleChoice or TrueFalse question must have a correct option.

**Flow — start** (first attempt; see *Retry* for `previousAttemptId` and *Placement* for Placement quizzes)
1. Resolve the language, then load the quiz's `IsActive`, `QuizType` and `LessonId`. If the quiz is missing, return 404.
2. If the quiz is inactive, return 400.
3. If `LessonId` is set and `ILessonAvailability.IsPublishedAsync` is not `true`, return 404.
4. For a Placement quiz, take the placement branch. With `previousAttemptId` present, take the retry branch.
5. Load the quiz's active questions through the localized child projection, ordered by `DisplayOrder`. If there are none, return 400.
6. Build the snapshot (`LoadQuestionSnapshotsAsync`). For each question read `TopicId` (null when it has no topic), `Difficulty`, `QuestionType` and `Points`, plus `CorrectOptionId`, the id of the first `IsCorrect` option. If any MultipleChoice or TrueFalse question has no correct option, refuse the whole start with 400 listing the ids. Essays get `CorrectOptionId = null`.
7. Persist in one `SaveChanges` (`PersistAttemptAsync`):
   - One `QuizAttempts` row: `Status = InProgress`, `StartedAt = now`, `TotalQuestionsAtAttempt = n`, counts 0, score 0, `PreviousAttemptId`.
   - One `QuizAttemptQuestions` row per question with the frozen values.
8. Return **201** `QuizAttemptResponseDto`: `attemptId`, `quizId`, `startedAt`, `language`, `languageFallbackApplied`, and `questions[]`. Each question carries `questionId`, `questionText`, `questionType`, `imageUrl`, `difficulty`, `displayOrder`, `points` (the frozen value), `currentHint` and `options[]`. The `Location` header points at `GET /api/quiz-attempts/{attemptId}`.

**Flow — resume / read** (`GetByIdAsync`)
1. Load the attempt filtered by `Id` **and** `UserId`. If it is missing or belongs to someone else, return 404 with the same message in both cases.
2. Read the frozen Points per question.
3. Load the questions:
   - Placement: rebuild the serving order (level `Order`, then `DisplayOrder`, then `Id`, via `PlacementEngine.SortForServingAsync`) and renumber 1…n.
   - Otherwise: the snapshot's questions through the localized projection, ordered by the question's current `DisplayOrder`.
4. Attach the latest hint per question **of this attempt**, in the requested language or, failing that, any language (`GetLatestHintPerQuestionAsync`). Overwrite `points` with the frozen value.
5. Return 200. Text, images and options are the **live** localized content; only `points` comes from the snapshot. The response has no status field. Status is not checked here: Completed and Abandoned attempts are returned too.

**Business rules:**
- Each call to start creates a **new** attempt. Only placement resumes an open attempt (`QuizAttemptService.StartFirstAttemptAsync` versus `StartPlacementAttemptAsync`). Other open attempts simply expire (see *Abandoned-attempt expiry*).
- Any active quiz can be started from this endpoint: `LevelAssessment`, `LessonQuiz`, `LessonReview`, `Standalone`, and also `Placement` (`QuizAttemptService.StartAsync`). The lesson-published gate applies only to lesson-bound quizzes.
- The snapshot is the authority on type, answer key and Points for the attempt's whole life (`LoadQuestionSnapshotsAsync`). `CK_QuizAttemptQuestions_EssayHasNoKey` requires `CorrectOptionId` to be null for Essay and non-null for other types, and `CK_QuizAttemptQuestions_Points` requires Points > 0. The frozen answer key must be an option of that very question and cannot be deleted while referenced (`FK_QuizAttemptQuestions_QuestionId_CorrectOptionId`).
- Ownership is part of every read filter; another user's attempt is indistinguishable from a missing one (`GetByIdAsync`).

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 201 | Attempt started | — |
| 200 | `GET /api/quiz-attempts/{id}` | — |
| 400 | Quiz inactive | `الاختبار رقم {quizId} غير مفعّل` |
| 400 | No active questions | `الاختبار رقم {quizId} لا يحتوي على أسئلة مفعّلة` |
| 400 | An auto-graded question has no correct option | `لا يمكن بدء المحاولة: الأسئلة أرقام {ids} ليس لها إجابة صحيحة` |
| 404 | Quiz missing | `الاختبار رقم {quizId} غير موجود` |
| 404 | Lesson of the quiz missing or unpublished | `الاختبار رقم {quizId} غير متاح` (quiz not available) |
| 404 | Attempt missing or another user's (GET) | `المحاولة رقم {attemptId} غير موجودة` |

```mermaid
stateDiagram-v2
    [*] --> InProgress: POST /api/quiz-attempts (snapshot frozen)
    InProgress --> Completed: submit graded and committed exactly once
    InProgress --> Abandoned: older than InProgressAttemptTimeout (sweeper, or submit detects it)
    Completed --> Completed: repeated submit replays the saved result
    Abandoned --> [*]: submit, result and hint answer 410
    Completed --> [*]
    note right of Completed
        Can be retried once through previousAttemptId
        when it has wrong MultipleChoice or TrueFalse answers.
        Essay answers inside it move Pending to Graded or NotGraded.
    end note
```

---

### Quiz attempt submission (validation, grading with points, storage, statistics, concurrency)

- **Purpose:** Grades the whole attempt in one call and commits score, wrong answers, essay answers, statistics and (for placement) the placement before any AI work. Then, within a bounded budget, it adds optional AI hints and essay grades.
- **Actors:** Learner, SQL Server, AI provider (optional).
- **Trigger / entry endpoint(s):** `POST /api/quiz-attempts/{attemptId}/submit?language=` with body `{ "mistakes": [{questionId, selectedOptionId}], "essayAnswers": [{questionId, answerText}] }` (`QuizAttemptController.Submit` → `QuizAttemptService.SubmitAsync`).

**Preconditions:** the attempt belongs to the caller, is `InProgress` and has not expired. The body answers **every** question of the attempt: `mistakes` holds the answer to every MultipleChoice and TrueFalse question despite its historical name, and `essayAnswers` holds every essay.

**Flow — Phase A (critical, no AI)** (`GradeAndCommitAsync`)
1. Load the attempt, tracked, by `Id` and `UserId`. If it is missing or someone else's, return 404.
2. Branch on status:
   - `Completed`: skip to replay. Return the saved result via `GetResultAsync` with 200; nothing is re-graded or re-counted and no AI is called.
   - `Abandoned`: return 410.
   - Expired (`StartedAt ≤ now − InProgressAttemptTimeout`): flip the attempt to `Abandoned` with a conditional UPDATE (`MarkAbandonedAsync`), then return 410.
3. For a Placement quiz whose user is already placed, return 409.
4. Read the snapshot for the attempt: `QuestionId`, `CorrectOptionId`, `QuestionType`, `Points`.
5. Validate `mistakes` (`ValidateSubmittedAnswers`): no null item, no duplicate question, and each question must be a MultipleChoice or TrueFalse question of this attempt.
6. Validate `essayAnswers` (`ValidateSubmittedEssays`): no null item, no duplicate, each question must be an Essay of this attempt, the answer must not be blank, and the trimmed length must be ≤ `EffectiveEssayAnswerMaxLength`.
7. Check completeness (`EnsureEveryQuestionAnswered`). Every snapshot question must appear in one of the two lists; otherwise return 400 listing all missing ids in ascending order.
8. Load the selected options. Each must exist and belong to its question; otherwise return 400.
9. Grade against the snapshot key. An answer is wrong when `selectedOptionId ≠ CorrectOptionId`. Then compute:
   - `correctAnswers` = auto-graded count − wrong count.
   - `scorePercentage` = frozen Points of correct MultipleChoice/TrueFalse answers ÷ frozen Points of all MultipleChoice/TrueFalse questions × 100, rounded to 2 decimals away from zero; 0 when nothing is auto-graded (`AttemptScoring.ScorePercentage`).
10. For placement, decide the level now, outside the transaction (see *First-run placement test*).
11. Commit (`CommitSubmissionAsync`, one DB transaction, every call with `CancellationToken.None`):
    1. Insert one `QuizAttemptMistakes` row per **wrong** answer only. Correct answers are not stored.
    2. Insert one `QuizAttemptEssayAnswers` row per essay: trimmed `AnswerText`, `Status = Pending`, `LanguageCode` = the submit language, `MaxPoints` = the frozen Points.
    3. Update the attempt: `QuestionsAnsweredCount = TotalQuestionsAtAttempt`, `CorrectAnswersCount`, `ScorePercentage`, `Status = Completed`, `CompletedAt = now`. The `RowVersion` check makes this transition happen at most once.
    4. For placement, insert `UserPlacements`.
    5. `SaveChanges`.
    6. Update statistics (`UserTopicStatService.UpdateAfterQuizAttemptAsync`, same context and transaction).
    7. Commit.
12. Handle errors while committing:
    - `UQ_UserTopicStats_UserId_TopicId_Difficulty` violated (two attempts of the same child created the same stats row at once): return 409. Nothing was saved, so the child can simply retry.
    - A lost race: `DbUpdateConcurrencyException` (another submit, the sweeper, or a shared stats row changed), a deadlock victim, or a unique violation on `UQ_QuizAttemptMistakes_AttemptId_QuestionId`, `UQ_QuizAttemptEssayAnswers_AttemptId_QuestionId`, `UQ_UserPlacements_UserId` or `UQ_UserPlacements_QuizAttemptId`. The code re-reads the attempt status:
      - `Completed` → replay, 200.
      - `Abandoned` → 410.
      - Placement user clash → 409 already placed.
      - Anything else → 409 concurrent request.
    - Any other database fault → 500 with the generic message.

**Flow — Phase B (optional, after commit, off the request thread)** (`SubmitAsync`, `EnqueueFollowUp`, `AttemptFollowUpWorker`)
1. Clear the change tracker, so nothing committed can be re-saved. Award the submission's rewards (`AwardSubmissionRewardsAsync`): idempotent on the attempt id, and it never throws.
2. Hand the attempt's AI work to `IAttemptFollowUpQueue` (`EnqueueFollowUp`, which never throws). The request does **not** wait for it. Phase B used to run inline inside a 15-second budget; it moved off the request thread because nothing in it can change the committed score.
3. On a background scope, `AttemptFollowUpWorker` writes the post-submit hints for the wrong answers (see *Post-submit hints for retry questions*), then grades the essays (`EssayEvaluationService`). It pushes `hintsReady` and `essaysGraded` on the learner hub. Every failure is swallowed: the essays stay `Pending` for `EssayEvaluationWorker`, and the hints are reported as `Unavailable`.
4. The queue is bounded. Under a burst it sheds the oldest waiting item, which is safe because everything on it is optional.
5. Return 200 `QuizAttemptResultDto` with these fields:

   | Field | Meaning |
   |---|---|
   | `attemptId`, `quizId`, `completedAt` | Identify the saved result |
   | `totalQuestions` | Every question, essays included |
   | `autoGradedQuestions` | MultipleChoice and TrueFalse questions |
   | `pendingEssayQuestions` | Essays still `Pending` |
   | `essayResults[]` | One entry per essay |
   | `correctAnswers`, `wrongAnswers` | Counts of MultipleChoice/TrueFalse answers |
   | `scorePercentage` | The committed score |
   | `totalPoints` | Frozen Points of all questions, essays included |
   | `earnedPoints` | Correct MultipleChoice/TrueFalse Points plus `awardedPoints` of Graded essays |
   | `pendingPoints` | `maxPoints` of Pending essays |
   | `language`, `languageFallbackApplied` | Language of this response; `languageFallbackApplied` reflects only the `retryQuestions` (false when there are none) |
   | `hintsStatus` | `Pending` on submit when there are wrong answers (`NotRequired` when there are none). The retry questions are **not** in this response: fetch them with `GET /api/quiz-attempts/{id}/retry-questions` after the `hintsReady` push, or when the child taps "try again". |
   | `placement` | Only for a placement attempt |
   | `levelSkip` | Only for a level-skip challenge: the verdict, hearts and score |
   | `rewards` | Sparks earned, the streak, any freeze spent |

**Business rules:**
- **Every question must be answered.** An omitted answer used to count as correct; now it is a 400 listing the unanswered ids (`QuizAttemptService.EnsureEveryQuestionAnswered`; pinned by `SubmissionCompletenessTests.AnyUnansweredQuestion_IsRejected_ListingThemAll` in `Tests/Assessment.Tests/AiSafetyAndEssayDecisionTests.cs`).
- **Only wrong answers are stored.** A snapshot question with no `QuizAttemptMistakes` row was answered correctly (`CommitSubmissionAsync`, `AttemptScoring`). `FK_QuizAttemptMistakes_QuestionId_SelectedOptionId` guarantees the stored option belongs to its question, and `FK_QuizAttemptMistakes_QuizAttemptQuestions` guarantees the question was part of the attempt.
- **Grading uses the snapshot**, never live `IsCorrect` or `Points`. The option's existence and ownership are still checked against live options (`GradeAndCommitAsync`).
- **Essays never enter `scorePercentage`.** The score is final at submit and is never recomputed (`AttemptScoring.ScorePercentage`; `GetResultAsync` returns the committed column). `earnedPoints` can grow while essays are Pending; it is final once `pendingEssayQuestions` is 0 (`AttemptScoring.CountPoints`).
- A `NotGraded` essay counts in `totalPoints` only: it earns nothing and is no longer pending (`AttemptScoring.CountPoints`).
- `wrongAnswers` is the number of stored mistakes, **not** the persisted computed column `WrongAnswersCount`. That column is answered − correct, and "answered" includes essays (`GetResultAsync`).
- Point totals are `int`, because TINYINT sums would overflow a byte (`AttemptScoring`, `SubmitLifecycleModelTests.ResultDto_PointTotalsAreInt_…` in `Tests/Assessment.Tests/SubmitLifecycleTests.cs`).
- **Idempotent double submit:** a repeated submit of a Completed attempt returns the saved result with 200. It does not re-grade, update statistics a second time, or call the AI again (`SubmitAsync`, `GradeAndCommitAsync`).
- **Commit or nothing:** the transaction runs with `CancellationToken.None`. A dropped connection cannot cut grading off half-way, and the saved result can be recovered with `GET …/result` (`CommitSubmissionAsync`).
- **AI can never fail a submission** or change the committed score. Phase B runs after the commit, on a background scope, and swallows every exception (`EnqueueFollowUp`, `AttemptFollowUpWorker`).
- **Concurrency protections:**
  - `QuizAttempts.RowVersion` (InProgress → Completed exactly once; the sweeper's update also changes the rowversion).
  - Unique answer rows per attempt and question.
  - `UserPlacements` uniqueness per user and per attempt.
  - `UserTopicStats.RowVersion` plus its unique key.
  - Deadlock-victim detection (`DbUpdateExceptionExtensions.IsDeadlockVictim`).
  - All handled in `GradeAndCommitAsync` and `IsLostSubmissionRace`.

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 200 | Graded now, or replay of an already-completed attempt | — |
| 400 | Null item in answers / essays | `قائمة الإجابات تحتوي على عنصر فارغ` / `قائمة الإجابات المقالية تحتوي على عنصر فارغ` |
| 400 | Duplicate question | `السؤال رقم {q} مكرر في قائمة الإجابات` / `السؤال رقم {q} مكرر في قائمة الإجابات المقالية` |
| 400 | Answer for a question that is not an auto-graded question of this attempt | `السؤال رقم {q} لا يخص هذه المحاولة أو لا يُصحّح تلقائيًا` |
| 400 | Essay answer for a question that is not an essay of this attempt | `السؤال رقم {q} ليس سؤالًا مقاليًا في هذه المحاولة` |
| 400 | Blank essay / essay too long | `إجابة السؤال رقم {q} فارغة` / `إجابة السؤال رقم {q} تتجاوز {max} حرفًا` |
| 400 | Unanswered questions | `يجب الإجابة على كل أسئلة الاختبار؛ الأسئلة بدون إجابة: {ids}` (every question must be answered; unanswered: …) |
| 400 | Option missing / option of another question | `الاختيار رقم {o} غير موجود` / `الاختيار رقم {o} لا يخص السؤال رقم {q}` |
| 404 | Attempt missing or another user's | `المحاولة رقم {attemptId} غير موجودة` |
| 409 | Concurrent request interfered; nothing saved, retry | `تعذّر تسليم المحاولة رقم {attemptId} بسبب طلب متزامن، برجاء إعادة المحاولة` |
| 409 | Placement: already placed | `تم تحديد مستواك بالفعل، لا يمكن إعادة اختبار تحديد المستوى` |
| 410 | Expired or Abandoned: start a new attempt | `المحاولة رقم {attemptId} انتهت صلاحيتها قبل تسليمها، برجاء بدء محاولة جديدة` |
| 500 | Unexpected fault | `حدث خطأ داخلي في الخادم` |

```mermaid
sequenceDiagram
    autonumber
    participant App as Flutter app
    participant Svc as QuizAttemptService
    participant DB as SQL Server
    participant AI as AI provider
    App->>Svc: POST submit (mistakes and essayAnswers)
    Svc->>DB: load attempt by id and userId
    alt already Completed
        Svc->>DB: read saved grading
        Svc-->>App: 200 saved result (replay)
    else Abandoned or expired
        Svc->>DB: set Abandoned if still InProgress
        Svc-->>App: 410
    else InProgress
        Svc->>DB: read snapshot (key, type, points)
        Svc->>Svc: validate every answer, grade against snapshot
        Svc->>DB: BEGIN TRAN, wrong answers, essays Pending, attempt Completed, placement, topic stats, COMMIT
        opt wrong answers and not placement
            Svc->>AI: Hints request within AiHintTimeout
            AI-->>Svc: hints
            Svc->>DB: save accepted hints, refresh HintsUsedCount
        end
        opt essays and budget left
            Svc->>AI: EssayEvaluation request
            AI-->>Svc: grades
            Svc->>DB: save decisions while claim is held
        end
        Svc->>DB: read saved grading and points
        Svc-->>App: 200 result
    end
```

---

### Result recovery

- **Purpose:** Returns the saved result of a submitted attempt, so an app that lost the submit response, or wants later essay grades, can fetch it.
- **Actors:** Learner.
- **Trigger / entry endpoint(s):** `GET /api/quiz-attempts/{attemptId}/result?language=` (`QuizAttemptService.GetResultAsync`). The same method serves the replay of a repeated submit, and `GET /api/quiz-attempts/latest?language=` (`QuizAttemptService.GetLatestResultAsync`), which needs no id.

**Preconditions:** the attempt belongs to the caller and is `Completed`.

**Flow:**
1. Load the attempt by `Id` and `UserId`, together with its quiz type. If it is missing or someone else's, return 404.
2. If it is `Abandoned`, or `InProgress` and past the timeout, return 410. Nothing is written here.
3. If it is `InProgress` and not expired, return 409 (not submitted yet).
4. `LoadSavedGradingAsync` reads three things: the snapshot (type and Points per question), the wrong question ids from `QuizAttemptMistakes`, and the essay results. Essays come from `QuizAttemptEssayAnswers` joined to the snapshot and ordered by the question's `DisplayOrder`; `awardedPoints` and `feedback` are filled only when `Graded`, and `maxPoints` is the frozen Points. Points are computed with `AttemptScoring.CountPoints`.
5. Build the rest by quiz type:
   - Placement: `placement` from `LoadPlacementResultAsync` → `PlacementEngine.DescribeAsync`; `retryQuestions` is empty and `hintsStatus` is `NotRequired`.
   - Otherwise: `retryQuestions` are the wrong questions through the localized projection, each with the latest hint of this attempt, of either kind. `hintsStatus` = `HintStatuses.Resolve(wrongCount, wrong questions that have a hint)`.
6. Return 200 with the committed `scorePercentage`, `correctAnswers` from the attempt row, `wrongAnswers` = number of mistakes, and the current points.

**Flow — latest result** (`GetLatestResultAsync`)
1. Take the caller's attempt (user id from the token) with `Status = Completed`, ordered by `CompletedAt` then `Id`, both descending. InProgress and Abandoned attempts have no result and are skipped, so a newer unfinished attempt does not hide the last result. Placement attempts count. If there is none, return 404.
2. Return `GetResultAsync` for that attempt (steps above). Its status checks always pass, because a Completed attempt never changes status, so the body is identical to `GET /api/quiz-attempts/{attemptId}/result`.

**Business rules:**
- The result always reflects the latest essay grades while the score stays as committed (`GetResultAsync`).
- Submit, replay and GET read through the same loader and so never disagree on points (`LoadSavedGradingAsync`).
- `retryQuestions` here include questions an admin has deactivated since, and show their live Points. `POST /api/quiz-attempts?previousAttemptId=` serves only the still-active ones (`LoadSavedRetryQuestionsAsync` versus `StartRetryAttemptAsync`).
- `hintsStatus` counts any saved hint on a wrong question, Hint-button hints included, in any language (`GetLatestHintPerQuestionAsync`).

**Outcomes & failures:**
- 200: the result.
- 404 `المحاولة رقم {id} غير موجودة`.
- 409 `المحاولة رقم {id} لم يتم تسليمها بعد، برجاء إرسال الإجابات` (not submitted yet, send the answers).
- 410 `المحاولة رقم {id} انتهت صلاحيتها قبل تسليمها، برجاء بدء محاولة جديدة`.
- 404 (latest result only) `لا توجد محاولات مكتملة بعد، أكمل اختبارًا لتظهر نتيجتك هنا` (no completed attempts yet; complete a quiz to see your result here).

---

### Abandoned-attempt expiry and sweeper

- **Purpose:** Closes attempts a child walked away from, so they can no longer be submitted and do not accumulate as InProgress.
- **Actors:** `AbandonedQuizAttemptSweeper` (hosted background service), plus the request paths that apply the same rule on demand.
- **Trigger / entry endpoint(s):** a timer every `AbandonedAttemptSweepInterval` (first run right after startup); on demand in submit, result, Hint button and placement status/start.

**Preconditions:** none. The sweep is safe to run repeatedly and on several instances at once.

**Flow — sweeper** (`AbandonedQuizAttemptSweeper.ExecuteAsync` → `QuizAttemptService.AbandonExpiredAttemptsAsync`)
1. Create a DI scope and compute `cutoff = now − InProgressAttemptTimeout` (`AssessmentSettings.AbandonCutoff`).
2. Repeatedly run a database-side `UPDATE TOP (500) QuizAttempts SET Status = 'Abandoned' WHERE Status = 'InProgress' AND StartedAt <= cutoff` (EF `ExecuteUpdate`) until a batch changes fewer than 500 rows. The filtered index `IX_QuizAttempts_InProgress_StartedAt` serves it.
3. Log how many attempts changed. On exception, log it and wait for the next tick; the host never stops.

**Flow — on-demand rule**
- **Submit** (`GradeAndCommitAsync`): an expired InProgress attempt is flipped to Abandoned with a conditional UPDATE, then 410.
- **Result** (`GetResultAsync`) and **Hint button** (`HintService.RequestHintAsync`): an expired InProgress attempt is treated as Abandoned (410) without writing.
- **Placement** (`PlacementEngine.FindResumableAttemptIdAsync`): an expired attempt is not resumable, so a new one is started.
- `GET /api/quiz-attempts/{id}` does not check expiry.

**Business rules:**
- The rule is `Status = InProgress AND StartedAt <= now − InProgressAttemptTimeout`, defined once (`AssessmentSettings.AbandonCutoff`). The timeout is clamped to at least 30 minutes, so a misconfiguration can never abandon live attempts (`AssessmentSettings.InProgressAttemptTimeout`).
- Completed attempts are never touched; the WHERE clause only matches InProgress (`AbandonExpiredAttemptsAsync`).
- A sweep racing a submit is safe. The sweep's UPDATE changes the attempt's rowversion, so the submit's save fails with a concurrency conflict; it re-reads the status and answers 410 (`GradeAndCommitAsync`).
- An Abandoned attempt is final: it cannot be submitted, retried (retry requires Completed) or hinted.

**Outcomes & failures:** no user-facing response from the sweeper itself. Children see 410 on submit, result or hint for such attempts.

---

### Retry of wrong answers

- **Purpose:** Lets a child re-answer only the MultipleChoice and TrueFalse questions they got wrong in a completed attempt, with the latest hint for each.
- **Actors:** Learner.
- **Trigger / entry endpoint(s):** `POST /api/quiz-attempts?quizId={quizId}&previousAttemptId={attemptId}&language=` (`QuizAttemptService.StartAsync` → `StartRetryAttemptAsync`).

**Preconditions:**
- The quiz is still active and, if lesson-bound, its lesson is still published.
- The previous attempt is the caller's own, belongs to this quiz, is `Completed`, has not been retried yet, and has at least one wrong answer whose question is still active.

**Flow:**
1. The common start checks run first: quiz exists and is active, lesson published, not a Placement quiz.
2. Load the previous attempt filtered by `Id` and `UserId`. If it is missing or someone else's, return 404.
3. If its `QuizId` differs from `quizId`, return 400. If its status is not `Completed`, return 400.
4. If any attempt already has `PreviousAttemptId = previousAttemptId`, return 400.
5. Read the wrong question ids from `QuizAttemptMistakes`. If there are none, return 400. Essays can never be here, because only MultipleChoice and TrueFalse answers produce mistakes.
6. Keep only the questions that are still active. If none remain, return 400.
7. Attach `currentHint` = the latest hint per question of the **previous** attempt, requested language first, else any language (`GetLatestHintPerQuestionAsync`). This covers post-submit and Hint-button hints alike.
8. Take a fresh snapshot from the live questions (current key and Points) and persist a new `QuizAttempts` row with `PreviousAttemptId` set, plus its `QuizAttemptQuestions`.
9. If `UQ_QuizAttempts_PreviousAttemptId` is violated (a concurrent retry won), return 409. Otherwise return 201 with the questions.

**Business rules:**
- An attempt can be retried at most once (`StartRetryAttemptAsync` pre-check; filtered unique index `UQ_QuizAttempts_PreviousAttemptId`, pinned by `SubmitLifecycleModelTests.RetryUniqueness_IsFiltered_…`). A retry is itself an attempt and can in turn be retried once when it has wrong answers.
- A retry contains only the previously wrong, still-active questions (`StartRetryAttemptAsync`). It is graded, scored and counted in statistics like any attempt, over those questions only.
- Placement attempts are never retried (`StartAsync`).
- The retry's snapshot is taken at retry time, so an admin fix to the key or Points between attempts applies to the retry (`LoadQuestionSnapshotsAsync`).
- `GET /api/quiz-attempts/{retryAttemptId}` shows only hints saved on the retry attempt itself; the hints carried over from the previous attempt are not shown there (`GetByIdAsync`).

**Outcomes & failures:**

| Status | When | Message (from code) |
|---|---|---|
| 201 | Retry attempt started | — |
| 400 | Previous attempt belongs to another quiz | `المحاولة رقم {prev} لا تخص الاختبار رقم {quizId}` |
| 400 | Previous attempt not completed | `لا يمكن إعادة المحاولة رقم {prev} لأنها لم تكتمل` |
| 400 | Already retried | `تمت إعادة المحاولة رقم {prev} من قبل` |
| 400 | No wrong answers | `المحاولة رقم {prev} لا تحتوي على إجابات خاطئة لإعادتها` |
| 400 | Wrong questions no longer available | `أسئلة المحاولة رقم {prev} الخاطئة لم تعد متاحة لإعادتها` |
| 400 | Placement quiz | `اختبار تحديد المستوى لا تتم إعادته` |
| 404 | Previous attempt missing or another user's | `المحاولة رقم {prev} غير موجودة` |
| 409 | Concurrent retry won the race | `تمت إعادة المحاولة رقم {prev} بالفعل` |
| 400 / 404 | Common start checks and snapshot: quiz inactive, quiz missing, lesson missing or unpublished, a remaining question without a correct option | Same messages as *Quiz attempt start* |

---

### Hint button (escalating hints during an attempt)

- **Purpose:** Gives a child, on request, up to `MaxHintLevels` progressively more direct hints for one question of a running attempt, none of which may reveal the correct answer.
- **Actors:** Learner, AI provider through the assessment hint seam (task `Hint`; the learner's own key, then the audience's route — children FastAPI `Ai:HintsEndpoint` → Gemini, university students Gemini — see [the routed seam](#ai-hints-and-essays-the-routed-assessment-seam)).
- **Trigger / entry endpoint(s):** `POST /api/quiz-attempts/{attemptId}/questions/{questionId}/hint?language=` (`HintService.RequestHintAsync`).

**Preconditions:** the attempt is the caller's own, `InProgress`, not expired and not a placement attempt. The question is part of the attempt's snapshot, and the question has fewer than `MaxHintLevels` Hint-button hints in this attempt.

**Flow:**
1. Load the attempt by `Id` and `UserId`, or return 404.
2. If it is Abandoned or expired, return 410. If it is not InProgress (Completed), return 409. If it is a placement attempt, return 409.
3. Load the snapshot row for the question. If the question is not in the attempt, return 404.
4. Count this attempt and question's hints with `AttemptNumber` set, across **all languages**. If `count ≥ EffectiveMaxHintLevels`, return 409. Otherwise `attemptNumber = count + 1`.
5. If the hint seam is not configured (no path of any route can serve hints: `IAiHintButton.IsConfigured`), return 200 with `hint: null` and `hintsStatus: "Unavailable"`.
6. Load the live localized question and options. Return `Unavailable` (200, no hint) in any of these cases:
   - an auto-graded question whose frozen correct option is no longer among its options;
   - a correct option with neither text nor image description;
   - a question with neither text nor image description.
7. Call the AI (`TryGenerateAsync`) within a budget linked to the request and capped by `AiHintTimeout`. The request (`HintRequest`) carries `contractVersion "2"`, `task "Hint"`, `attemptNumber`, `language`, `learnerContext.age` (only when known), and the question: text, type, image (description, and bytes if enabled), options, and `correctAnswer {optionId, text}` (null for Essay). It also carries `previousHints`: earlier hints of this attempt, question and language, oldest first.
8. Reject the answer and return 200 with `hint: null` and `hintsStatus: "Partial"`, saving nothing and using no level, if any of these happen:
   - the AI call fails for any reason (error, timeout, cancellation);
   - `status` is present and not `Ok`;
   - the hint is blank or longer than `EffectiveMaxHintLength`;
   - for non-Essay questions, `HintSafety.RevealsAnswer` finds the correct option's text or description named. For TrueFalse, only an explicit verdict counts;
   - for non-TrueFalse questions, `HintSafety.IsTooSimilar` scores ≥ `EffectiveHintSimilarityThreshold`.
9. Save the `QuestionHints` row: `QuizAttemptMistakeId = null`, `AttemptNumber`, `HintSequence` = last sequence for (attempt, question, language) + 1, `LanguageCode`. Two unique indexes guard the save (`SaveAsync`):
   - `UQ_QuestionHints_AttemptId_QuestionId_AttemptNumber`, filtered on `AttemptNumber IS NOT NULL`: one Hint-button hint per level per attempt and question, **in any language** (migration 002);
   - `UQ_QuestionHints_AttemptId_QuestionId_Language_Sequence`: one hint per sequence number per attempt, question and language.

   If either is violated, two presses computed the same level at the same moment and the other one is already saved. Clear the change tracker and return 409; this press saved nothing and used no level.
10. Return 200 `{ questionId, attemptNumber, hint, hintsStatus: "Generated", hintsRemaining, language }` with `hintsRemaining = max(MaxHintLevels − attemptNumber, 0)`. The 200 answers of steps 5, 6 and 8 carry `hintsRemaining = max(MaxHintLevels − (attemptNumber − 1), 0)`, the same as before the press (`HintService.HintsRemaining`).

**Business rules:**
- The level is derived server-side from saved hints and cannot be chosen by the client. It is counted across languages, so switching language does not grant new levels (`HintService.RequestHintAsync`).
- Every level faces the same leak checks; level 2 is more direct, never looser (`HintService.TryGenerateAsync`, `HintSafety`).
- A press that produces no accepted hint (`Partial` or `Unavailable`) does not consume a level and is not counted against the child: nothing is saved, `hintsRemaining` is unchanged, the next press asks for the same level, and topic statistics never see it (`RequestHintAsync`, `HintService.HintsRemaining`).
- Each level is saved at most once per attempt and question, whatever the language (`UQ_QuestionHints_AttemptId_QuestionId_AttemptNumber`, `HintService.SaveAsync`). Two concurrent presses, in one language or in two, can no longer both use a level; one gets 409. Migration 002 renumbered levels that earlier races had duplicated (by `GeneratedAt`, then `Id`) before creating the index.
- Hints never touch scoring (`HintService`; the submit pipeline is independent). Saved hints count in `UserTopicStats.HintsUsedCount` at the next submit (`UserTopicStatService.CountHintsByBucketAsync`), which the progress map shows as `hintsUsed`.
- Essay questions can be hinted, with no answer to leak (`TryGenerateAsync`).
- No placement hints (`RequestHintAsync`). The AI never receives a user, attempt or account id, or an image URL (`HintRequest`, `AiRequestBuilder.BuildImageAsync`).

**Outcomes & failures:**

| Status | When | Message / body |
|---|---|---|
| 200 | `hintsStatus` = `Generated` (hint present, level used), `Partial` (AI failed or timed out, or the hint was unusable or unsafe; no level used), `Unavailable` (AI not configured, or the question cannot be described to it; no level used) | `HintResponseDto` with `hintsRemaining` |
| 404 | Attempt missing or another user's | `المحاولة رقم {id} غير موجودة` |
| 404 | Question not in attempt | `السؤال رقم {q} ليس ضمن المحاولة رقم {id}` |
| 409 | Attempt already submitted | `المحاولة رقم {id} تم تسليمها، ولا يمكن طلب تلميح بعد التسليم` (submitted, no hints after submit) |
| 409 | Placement attempt | `اختبار تحديد المستوى لا يحتوي على تلميحات` |
| 409 | Levels exhausted | `لا توجد تلميحات إضافية للسؤال رقم {q} في هذه المحاولة` (no more hints for this question) |
| 409 | Two presses for the same question at once, in any language (either unique index); this press saved nothing and used no level | `تم طلب تلميح لنفس السؤال بالفعل، برجاء المحاولة مرة أخرى` (a hint was already requested for this question, please try again) |
| 410 | Expired | `المحاولة رقم {id} انتهت صلاحيتها قبل تسليمها، برجاء بدء محاولة جديدة` |

```mermaid
stateDiagram-v2
    [*] --> NoHintYet
    NoHintYet --> NoHintYet: press returns Partial or Unavailable, nothing saved
    NoHintYet --> Level1: press, hint accepted (Generated)
    Level1 --> Level1: press returns Partial or Unavailable
    Level1 --> Level2: press, hint accepted (Generated)
    Level2 --> Level2: further press returns 409 (default MaxHintLevels 2)
    NoHintYet --> Closed: attempt submitted (409) or expired (410)
    Level1 --> Closed: attempt submitted or expired
    Level2 --> Closed: attempt submitted or expired
```

---

### Post-submit hints for retry questions

- **Purpose:** Right after a submission commits, asks the AI for one hint per wrong MultipleChoice or TrueFalse answer, so the result's `retryQuestions` can show them and a later retry starts with them.
- **Actors:** Submission (Phase B), AI provider through the assessment hint seam (task `Hints`).
- **Trigger / entry endpoint(s):** inside `POST /api/quiz-attempts/{attemptId}/submit` (`QuizAttemptService.BuildRetryQuestionsWithHintsAsync`). Hints are read back by `GET …/result` and by the retry start.

**Preconditions:** the submission committed, the attempt is not a placement, and it has at least one wrong answer.

**Flow:**
1. With no wrong answers, return `retryQuestions: []` and `hintsStatus: "NotRequired"`.
2. Load the wrong questions through the localized projection. If this fails, return `retryQuestions: []` with `hintsStatus: "Unavailable"` (the result endpoint can recover them later).
3. If the hint seam is not configured (`IAiHintGenerator.IsConfigured`), skip the AI.
4. Otherwise build the request (`GenerateHintsAsync`) within the submission's AI budget:
   - Read the frozen key, type and difficulty per wrong question, the localized topic names (none for a question with no topic, which is sent as `topic: null`), the learner's age, and previous hints for those questions across all of this user's attempts in the same language.
   - Skip (log only) any question whose question text and description are both missing, or whose selected or correct option has neither text nor description.
   - Send `contractVersion "2"`, `task "Hints"`, `language`, `learnerContext`, and `items[]`. Each item has `questionId`, `questionType`, `difficulty`, `topic`, `question {text, image}`, `options[] {optionId, text, image}` (never an isCorrect flag), `studentAnswer.selectedOptionId`, `reference.correctOptionId` and `previousHints`.
5. Accept only results that meet all of these:
   - for a question that was asked, and exactly one per question;
   - `status` missing or `Ok`;
   - non-blank and ≤ `EffectiveMaxHintLength`;
   - not revealing the correct option (`HintSafety.RevealsAnswer`), and for non-TrueFalse not too similar to it (`HintSafety.IsTooSimilar`).

   An AI exception or timeout leaves no hints.
6. Persist accepted hints (`PersistHintsAsync`): one `QuestionHints` row per hinted mistake, with `QuizAttemptMistakeId` set, `AttemptNumber = null`, and `HintSequence` continuing after any Hint-button hints in the same language. Then recompute `HintsUsedCount` for the attempt's buckets (`UserTopicStatService.RefreshHintsUsedCountAsync`). A save failure is logged and the generated hints are still returned. A concurrency conflict on the refresh is logged; the count self-heals at the next submission.
7. Return `retryQuestions`: every wrong question in `DisplayOrder` with `currentHint` or null. Their `points` are the live `Questions.Points`, not the frozen value. `hintsStatus` = `HintStatuses.Resolve(wrongCount, hintedCount)`, which gives `Generated` (all hinted), `Partial` (some), or `Unavailable` (none).

**Business rules:**
- Hints are optional. The score in the same response is final whatever `hintsStatus` says (`HintStatuses`, `SubmitAsync`).
- One AI budget (`AiHintTimeout`) covers hints first, then inline essays; hints run first because they feed the retry (`SubmitAsync`).
- Previous hints sent as context are same-language only, so an Arabic hint is not context for an English one (`GenerateHintsAsync`).
- A question skipped for hints still appears in `retryQuestions` without a hint (`BuildRetryQuestions`).
- The request carries no user, attempt or account identifier, and never an image URL (`GenerateHintsRequest`, `AiRequestBuilder.BuildImageAsync`).

**Outcomes & failures:** the submission always returns 200. Hint problems only show up as `hintsStatus` `Partial` or `Unavailable` and `currentHint: null`.

---

### AI essay grading lifecycle

- **Purpose:** Grades essay answers with the AI only — no teacher, no model answer, no rubric. A well-formed AI grade becomes final points and feedback; otherwise the essay ends `NotGraded`.
- **Actors:** Submission (inline), `EssayEvaluationWorker` (background), `EssayEvaluationService`, AI provider through the assessment essay seam (the learner's own key, then the audience's route — children FastAPI `Ai:EssayEvaluationEndpoint` → Gemini, university students Gemini — see [the routed seam](#ai-hints-and-essays-the-routed-assessment-seam)), SQL Server.
- **Trigger / entry endpoint(s):**
  - Inline, after commit in `POST /api/quiz-attempts/{attemptId}/submit` (`EssayEvaluationService.EvaluateAttemptAsync`).
  - Background, every `EssayEvaluationInterval` (`EssayEvaluationWorker` → `EssayEvaluationService.EvaluateDueAsync`).
  - The child reads grades through the submit response or `GET /api/quiz-attempts/{attemptId}/result`.

**Preconditions:** an essay answer was committed with `Status = Pending`, `AiOutcome = null`, `AiEvaluationAttempts = 0` and `MaxPoints` = the frozen Points. The essay seam is configured (`IAiEssayEvaluator.IsConfigured`: some platform path of some route can grade); if it is not, nothing is attempted or counted and essays remain Pending.

**Flow — inline** (`EvaluateAttemptAsync`)
1. If the essay seam is not configured, or the submission's AI budget is already spent, do nothing.
2. Select this attempt's essays that are `Pending` with no outcome, then **claim and evaluate** them (below). The remaining submission budget bounds both starting and finishing the request.

**Flow — background** (`EvaluateDueAsync`, one batch per tick; first tick at startup)
1. If the essay seam is not configured, return 0.
2. **Close stale answers.** Pending answers with no outcome, `AiEvaluationAttempts ≥ max`, and a last attempt older than `EssayClaimLifetime` (or never) become `NotGraded` with outcome `Failed`, in one UPDATE.
3. **Pick due answers**, up to 20 ordered by `Id`, that meet all of these:
   - `Pending` with no outcome;
   - attempts < max;
   - `CreatedAt ≤ now − EssayInlineGrace`, so the submission gets the first try;
   - due: never tried, or `AiLastAttemptAt + RetryMinutes × attempts ≤ now`. The wait grows: 10, 20, 30… minutes by default.
4. Claim and evaluate with a **batch deadline** of `EssayEvaluationTimeout`. The deadline only stops new requests from starting; host shutdown aborts a request in flight.

**Claim and evaluate** (`ClaimAndEvaluateAsync`, `EvaluateAttemptEssaysAsync`)
1. **Claim** in one atomic UPDATE: rows still matching the due conditions get `AiClaimId = new Guid`, `AiLastAttemptAt = now` and `AiEvaluationAttempts + 1`. If nothing was claimed, stop. Rows another run just claimed no longer match.
2. Load the rows carrying this claim and group them **per attempt**: one request per attempt, meaning one child, in that child's `LanguageCode`.
3. For each attempt group, with a per-request deadline of `EssayEvaluationTimeout`:
   1. Load the localized question and topic. If a question has neither text nor image description, close it immediately as `NotGraded` / `Failed`; retrying cannot help.
   2. Send `EssayEvaluationRequest`: `contractVersion "2"`, `requestId`, `task "EssayEvaluation"`, `language`, and `items[]`. Each item has `itemId` (an opaque "1", "2"…, never a DB id), `difficulty`, `topic`, `question {text, image {description, content?}}`, `maxPoints` and `studentAnswer.text`.
   3. Interpret the response `results[] {itemId, status, points, feedback, confidence?, reason?}`. A result whose `itemId` appears more than once is discarded entirely, so that essay has no result. Each essay gets a decision from `EssayEvaluationService.Decide`:
      - No result, or an unknown status → **Unusable**.
      - `Skipped` → **Declined**.
      - `Ok` or missing status, with integer `points` in 0…`MaxPoints`, feedback non-blank after trimming and ≤ `EffectiveMaxEssayFeedbackLength`, and `confidence` absent or in 0…1 → **Accept**.
      - Anything else → **Unusable**.

      A request that throws or hits its own deadline makes every item Unusable, and the attempt counts.
   4. Apply the decision (`EssayEvaluationService.Apply`):
      - **Accept** → `Status = Graded`, `AwardedPoints`, `Feedback`, `GradedBy = "Ai"`, `GradedAt`, `AiOutcome = Accepted`, `AiConfidence` rounded to 2 decimals (monitoring only).
      - **Declined** → `NotGraded`, `AiOutcome = Declined`, no points, feedback or grader. The `reason` is logged (truncated to 200 chars), never stored or shown.
      - **Unusable** → stays `Pending` for a later run, unless this was the last allowed attempt, which makes it `NotGraded` / `Failed`.
   5. Save each non-Pending decision with a conditional UPDATE that succeeds only while the row still carries **this claim** and is still Pending with no outcome. Otherwise the decision is discarded, so a final status is never overwritten.
4. If the caller's budget runs out before or during a request (submission budget, batch deadline, shutdown), **release** the unfinished rows: `AiClaimId = null`, attempts − 1. That attempt is not counted, and `AiLastAttemptAt` is kept. A database fault releases that attempt group and the run continues with the next group.

**What the child sees** (`QuizAttemptService.LoadEssayResultsAsync`, `EssayResultDto`)
- `essayResults[]` holds one entry per essay: `questionId`, `status` (`Pending | Graded | NotGraded`), `maxPoints`, and `awardedPoints` and `feedback` **only when Graded**.
- `pendingEssayQuestions` and `pendingPoints` count Pending essays. `earnedPoints` includes awarded points of Graded essays. `scorePercentage` never changes.
- `Declined` and `Failed` both show as `NotGraded`. The DTO has no grader, outcome, confidence or reason.

**Business rules:**
- Essays are graded by the AI only. `GradedBy` can only be `Ai` (`EssayEvaluationService.Apply`; `CK_QuizAttemptEssayAnswers_GradedBy`).
- There is no confidence gate: a well-formed `Ok` result is the grade (`EssayEvaluationService.Decide`; pinned by `EssayDecisionTests.ALowConfidence_NeverBlocksTheGrade` in `Tests/Assessment.Tests/AiSafetyAndEssayDecisionTests.cs`).
- `Graded` and `NotGraded` are final. `AiOutcome` is null exactly while Pending (`CK_QuizAttemptEssayAnswers_OutcomeMatchesStatus`). A grade can never exceed `MaxPoints` (`Decide`, `CK_QuizAttemptEssayAnswers_AwardedWithinMax`).
- **Claims:**
  - Two app instances never evaluate the same answer at once (atomic claim UPDATE in `ClaimAndEvaluateAsync`).
  - A decision is written only while its claim is held (`SaveDecisionAsync`).
  - A claim older than `EssayClaimLifetime` belongs to a dead run. The lifetime is `max(AiHintTimeout, 2 × EssayEvaluationTimeout) + 1 minute`, 2 minutes with defaults (`AssessmentSettings.EssayClaimLifetime`; pinned by `AiSettingsDefaultsTests.AClaim_…`).
- **Attempts:** each claim counts one attempt, up to `EffectiveEssayEvaluationMaxAttempts`, default 5 and clamped 1…20. An AI that is simply too slow uses up an attempt; running out of the caller's time does not (`EvaluateAttemptEssaysAsync`, `ReleaseAsync`).
- One request never mixes children's answers (`ClaimAndEvaluateAsync` groups by attempt). Feedback is requested in the language the child answered in (`QuizAttemptEssayAnswers.LanguageCode`).
- Essays are never counted in `UserTopicStats`, even after grading (`UserTopicStatService.UpdateAfterQuizAttemptAsync`). A Graded essay's `AwardedPoints` do count as XP on the progress map (`UserTopicStatService.LoadXpAsync`).

**Outcomes & failures:** no endpoint errors belong to this process. AI failures only delay or close grading. With the essay seam unconfigured, essays stay `Pending` indefinitely and `pendingPoints` never resolves.

```mermaid
stateDiagram-v2
    [*] --> Pending: submit commits (attempts 0, no outcome)
    state Pending {
        [*] --> Waiting
        Waiting --> Claimed: atomic claim, attempts plus 1
        Claimed --> Waiting: unusable result or AI error, attempts below max
        Claimed --> Waiting: caller out of time or DB fault, claim released, attempt uncounted
    }
    Pending --> Graded: well-formed Ok result (AiOutcome Accepted)
    Pending --> NotGraded: AI answered Skipped (AiOutcome Declined)
    Pending --> NotGraded: unusable on last attempt, or question has no text (AiOutcome Failed)
    Pending --> NotGraded: worker closes stale row at max attempts (AiOutcome Failed)
    Graded --> [*]
    NotGraded --> [*]
```

```mermaid
sequenceDiagram
    participant Sub as SubmitAsync Phase B
    participant W as EssayEvaluationWorker
    participant Svc as EssayEvaluationService
    participant DB as QuizAttemptEssayAnswers
    participant AI as Essay evaluation endpoint
    Sub->>Svc: EvaluateAttemptAsync with remaining AI budget
    Svc->>DB: claim Pending rows of this attempt
    Svc->>AI: one request for this attempt
    AI-->>Svc: results by itemId
    Svc->>DB: conditional update per decided essay
    loop every EssayEvaluationInterval
        W->>Svc: EvaluateDueAsync
        Svc->>DB: close stale rows at max attempts as NotGraded Failed
        Svc->>DB: select up to 20 due rows older than EssayInlineGrace
        Svc->>DB: claim them
        Svc->>AI: one request per attempt until the batch deadline
        Svc->>DB: conditional update per decided essay, release unfinished claims
    end
```

---

### AI hints and essays: the routed assessment seam

- **Purpose:** keep hints and essay grades flowing when one AI path is down, give each audience only the paths it may use, and try a learner's own key first. Detail: [docs/features/ai-assessment-seam.md](features/ai-assessment-seam.md).
- **Actors:** the post-submit hints and the Hint button (`AssessmentBL.Services.QuizAttemptService`, `HintService`), essay grading (`EssayEvaluationService`); `AIIntegration`; the FastAPI service (children only), Gemini, the platform's Claude key where an operator lists it, and a learner's own key.
- **Trigger / entry endpoint(s):** none of its own. AssessmentBL calls `IAiHintGenerator` (task `Hints`), `IAiHintButton` (task `Hint`) and `IAiEssayEvaluator` (task `EssayEvaluation`) (`Shared/Assessment/AI`), implemented in `AIIntegration` (`AiHintGenerator`, `AiHintButton`, `AiEssayEvaluator`) over one `IExternalAiProvider` — `AIIntegration/Routing/RoutedExternalAiProvider.cs`.
- **Preconditions:** at least one path of a route configured for the task: the FastAPI path needs `Ai:HintsEndpoint` / `Ai:EssayEvaluationEndpoint`; Gemini needs a key (`Ai:Gemini:ApiKey` or `GEMINI_API_KEY`); `Direct` needs a Claude key and to be listed in `Ai:Routing:Child`.
- **Flow:**
  1. **Who it is for** (`AiCallerResolver.ResolveAsync`, see [6.1](#61-routes-per-audience-behind-one-interface)): the learner comes from `AiCaller` — the HTTP middleware for the Hint button and an inline submission, `AiCaller.Begin` in `AttemptFollowUpWorker` and in `EssayEvaluationService` for background work. The **routing audience** is the learner's account type; the request's own audience is the fallback.
  2. **The route**, built per call (`RoutedExternalAiProvider.RouteAsync`): the learner's own key mapped to the task (`hints` for both hint tasks, `essay_grading` for essays), when there is one, then the platform route for the audience — **children `FastApi` → `Gemini`**, **university students `Gemini` only** (never the FastAPI service). Only paths that can serve the task count (`SupportsHints` / `SupportsEssayEvaluation`); a route with none throws, which the caller treats like any AI failure.
  3. **The paths** return the same wire contracts, so nothing in AssessmentBL can tell which answered:
     - `HttpExternalAiProvider` — the FastAPI service. Configured per task by its endpoint setting.
     - `AIIntegration/Assessment/DirectExternalAiProvider` — one instance per model connection (Claude or Gemini with the platform key, or a learner's key), with prompts from `AssessmentPromptBuilder` (mirroring the FastAPI contract rule for rule), guardrails from `AssessmentGuardrails`, structured outputs from `AssessmentJsonSchemas`, and **verify-and-fix** on every reply (`AiOutputVerifiers.HintBatch`, `SingleHint`, `EssayGrades`, with the assessment module's own leak rule over `IHintLeakCheck`; see [6.4](#64-the-direct-paths-and-verify-and-fix)). Hint calls use effort `low`; essay grading uses the connection's default. Output ceiling: `Ai:Assessment:MaxTokens` (6000), sized down to the batch (1024 + 768 per item).
  4. **Down the route** (`AiChainPolicy`, one per seam, rules in [6.2](#62-what-moves-to-the-next-path-and-what-deliberately-does-not)): a path whose breaker is open is skipped unless it is the last; a thrown exception is that path's counted failure and the next path answers; the caller cancelling is rethrown, uncounted. **Every path but the last gets its own deadline** — a platform path `Ai:Assessment:PrimaryHintTimeoutSeconds` (5) for both hint tasks and `PrimaryEssayTimeoutSeconds` (10) for essays; a **learner's own key** longer, `UserKeyHintTimeoutSeconds` (10) and `UserKeyEssayTimeoutSeconds` (20), because it is the model they chose and pay for and a large model writing a batch needs more than 5 s — so a path that hangs (the FastAPI client has no deadline of its own) ends as a counted failure with time left for the next one inside the caller's budget (`Assessment:AiHintTimeoutSeconds` 15, `Assessment:EssayEvaluationTimeoutSeconds` 30). A learner's key at 10 s still leaves 5 s of the hint budget for the free path behind it, and 20 s leaves 10 s of the essay budget.
  5. **A usable answer, or the next path.** Before returning a non-last path's answer, the routed provider checks it the way the backend would: a hint batch or a Hint-button hint whose `Ok` hint gives the answer away (`AiOutputVerifiers.SingleHint` with `IHintLeakCheck`), or an essay grade outside 0…`maxPoints`, moves on to the next path **without** counting against the breaker — the path is up, its answer was just unusable, and the next path's verify-and-fix loop may produce a usable one. On the last path the answer is returned as-is and the backend's checks deal with it.
  6. **One breaker per seam and path** (`AiCircuitBreakerRegistry`): `assessment-hints:{provider}` for both hint tasks, `assessment-essays:{provider}`, and `…:userkey:{keyId}` for a learner's key. A FastAPI hint outage never diverts essay grading or tutoring, and Gemini's state says nothing about FastAPI's. `GET /api/tutoring/admin/status` lists one row per seam × audience × path ([6.3](#63-the-circuit-breakers)).
  7. **The prompt's audience** (`AssessmentBL.Services.AiRequestBuilder.ResolveAudienceAsync`): `child` or `university_student` from the learner's **current enrolment** (`ILearnerEnrollment.GetCurrentAsync` → `AiAudiences.FromLearnerType`), null when there is none. It is set on `HintRequest`, `GenerateHintsRequest` and `EssayEvaluationRequest` as a `[JsonIgnore]` field: the direct prompt and the routing fallback read it, the FastAPI wire is unchanged, and null is treated as a child (the stricter rules). It never throws: losing it must not cost a hint or a grade.
- **Business rules:**
  - **What is not a failure.** A `Skipped` result is a decision, not an outage, and never moves to the next path; a per-item result the backend later finds unusable is the backend's retry to make, with its own counters.
  - **Direct path mapping** (`DirectExternalAiProvider`): transport errors, 5xx, 429, timeouts, truncated or unparseable replies, and a reply that still fails verification after its fix turn **throw** — for essays that keeps the essay `Pending` to be retried, where a `Skipped` would close it with no grade. A safety refusal becomes `Skipped` (for every item of a hint batch); a refused essay **batch** is first retried one essay at a time, so one unsafe answer cannot cost the other essays of the attempt their grades. A result for an id that was not asked, or a second result for the same id, is dropped.
  - **The backend's checks are unchanged on every path**: the leak and similarity checks on every hint (`HintSafety`), and the range, feedback and confidence checks on every grade (`EssayEvaluationService.Decide`).
  - **Configured means some route can serve the task**: `SupportsHints` / `SupportsEssayEvaluation` is true when any platform path of either audience's route can, so hints work with `Ai:HintsEndpoint` empty as long as Gemini has a key. Failover off (`Ai:EnableAutomaticFailover`) = only the first usable path of the route is called.
  - **Spend** is recorded per call (`IAiSpendRecorder`): exact tokens for the model paths (`Direct`, `Gemini`, `UserKey`), a call count for the FastAPI path (see [6.8](#68-ai-spend-recording-flushing-and-the-report)).
- **Outcomes & failures:** no endpoint of its own. A seam failure surfaces only through the existing outcomes: `hintsStatus` `Partial` / `Unavailable`, and essays staying `Pending` for the worker.

---

### User topic statistics

- **Purpose:** Keeps, per learner and per (topic, difficulty), how many auto-graded questions were answered, how many correctly, and how many hints were used. On read, it combines them with the XP earned in attempts into the child's progress map: XP, mastery, stars and an encouraging message for every topic.
- **Actors:** Submission transaction, post-submit hints, Learner (reads).
- **Trigger / entry endpoint(s):**
  - Written inside `POST /api/quiz-attempts/{attemptId}/submit` (`UserTopicStatService.UpdateAfterQuizAttemptAsync`, `RefreshHintsUsedCountAsync`).
  - Read via `GET /api/user-topic-stats?language=` (`GetMyProgressAsync`) and `GET /api/user-topic-stats/{topicId}?language=` (`GetTopicProgressAsync`).

**Preconditions:** for writes, the attempt is the user's own and `Completed` within the same transaction. For reads, any authenticated user; the user id comes from the token.

**Flow — update at submit** (`UpdateAfterQuizAttemptAsync`)
1. Load the attempt by `Id` and `UserId` (404 if absent). If it is not `Completed`, throw a 400 business rule; this cannot happen on the normal path.
2. Read the attempt's **non-Essay** snapshot rows **that have a topic** (`QuestionId`, frozen `TopicId`, frozen `Difficulty`). A question with no topic has no bucket to count in and is skipped. If no rows remain, stop.
3. Read the attempt's wrong question ids once.
4. Count hints: all of this user's `QuestionHints`, of any attempt, kind or language, grouped by the frozen topic and difficulty of the hinted attempt-question, limited to the topics involved. Hints on questions with no topic are never counted. Hint-button hints on Essay questions are included, although essays are not counted as answered (`CountHintsByBucketAsync`).
5. Group the questions into buckets (`TopicId`, `Difficulty`). For each bucket: `Answered` = number of questions, `Correct` = number not wrong, `Hints` = hint count for that bucket.
6. Read existing `UserTopicStats` rows for the user and topics, tracked. For each bucket, create the row if missing, then:
   - `QuestionsAnsweredCount += Answered`
   - `CorrectCount += Correct`
   - `HintsUsedCount = Hints` (recomputed, not accumulated)
   - `LastQuizAttemptId`, `LastPracticedAt = CompletedAt`, `UpdatedAt = CompletedAt`

   `WrongCount` is a computed column.
7. `SaveChanges`, protected by `RowVersion` and `UQ_UserTopicStats_UserId_TopicId_Difficulty`. A conflict aborts the whole submission with 409 (see *Submission*).

**Flow — hints refresh.** After post-submit hints are saved, `RefreshHintsUsedCountAsync` recomputes `HintsUsedCount` for the buckets this attempt touched (its non-Essay questions that have a topic). It is idempotent.

**Flow — read the progress map** (`GetMyProgressAsync`)
1. Resolve the language: `?language=` → `Accept-Language` → `ar`.
2. Load the user's `UserTopicStats` rows: answered, correct, hints and last practised, per topic and difficulty.
3. Load XP per (topic, difficulty) from the attempt history (`LoadXpAsync`), with a null topic for questions that have none:
   - Every non-Essay snapshot row of the user's `Completed` attempts with no `QuizAttemptMistakes` row (a correct answer) earns its frozen `Points`.
   - Every `Graded` essay answer earns its `AwardedPoints`, attributed to its snapshot topic and difficulty. `Pending` and `NotGraded` essays earn nothing.
4. Load the topics to list: every active topic of an active category, plus every topic the user has stats rows or XP in, even an inactive one or one in an inactive category. The topic's name and description, and its category's name, resolve requested language → `en` → base column.
5. Build each topic (`BuildTopic`):
   - Keep, in the order `Easy`, `Medium`, `Hard`, `Advanced`, the difficulties that have a stats row or XP.
   - Sum answered, correct, hints and XP over them.
   - Compute mastery, stars, accuracy and message (`TopicProgress`, below).
   - `LastPracticedAt` is the latest of the stats rows, or null without one.
6. Order the topics by category `SortOrder`, then `CategoryId`, then learning level (`Beginner`, `Intermediate`, `Advanced`), then `Id`. Group them into categories, each with its summed XP and topic counts.
7. Compute the totals:
   - `questionsAnswered`, `correctAnswers` and `hintsUsed` are sums over the listed topics, and `accuracyPercentage` comes from those sums.
   - `topicsStarted` counts topics that are not `NotStarted`; `topicsMastered` counts `Mastered` ones.
   - `totalXp` is **every** XP row, including questions with no topic, so it can be more than the sum of the topics' XP.
   - The headline comes from `TopicProgress.Headline`.
8. Return 200 `MyProgressResponseDto`. There is no 404: a child with no progress gets every listed topic as `NotStarted`.

**Flow — read one topic** (`GetTopicProgressAsync`)
1. Load the topic by id, active or not, with localized names. If it does not exist, return 404.
2. Load that topic's stats rows and XP, build it as in step 5 above, and return 200 `TopicProgressDto`. A topic without progress is `NotStarted`.

**Progress rules** (`TopicProgress`, pinned by `TopicProgressTests` in `Tests/Assessment.Tests/TopicProgressTests.cs`)
- **Accuracy:** correct ÷ answered × 100, rounded half away from zero to a whole number; 0 before any answer.
- **Mastery**, checked in this order:
  1. No answer counted: `Learning` if the topic has XP or a hint, otherwise `NotStarted`.
  2. `correct × 100 < 50 × answered`: `Learning`.
  3. `correct × 100 ≥ TopicMasteryPercentage × answered` and `answered ≥ TopicMasteryMinQuestions`: `Mastered` (defaults 80 and 5).
  4. Otherwise: `Practicing`.

  The comparison is exact, not on the rounded accuracy: 79.5% is not 80%.
- **Stars:** `Mastered` 3, `Practicing` 2, `Learning` 1, `NotStarted` 0.
- **XP never decides mastery.** Retrying keeps earning XP; that is effort, not mastery.
- **Topic message** (`TopicMessage`). English when the resolved language is `en`, Arabic otherwise:

  | Mastery | Message (`ar`, with the code's `en` text) |
  |---|---|
  | `Mastered` | `مذهل! لقد أتقنت هذا الموضوع، أنت بطل الكهرباء.` (Amazing! You've mastered this topic. You're an electricity hero!) |
  | `Practicing`, no wrong answer | `إجابات رائعة! أجب عن مزيد من الأسئلة في هذا الموضوع لتتقنه.` (Perfect answers! Answer a few more questions in this topic to master it.) |
  | `Practicing`, some wrong answers | `أنت تتقدّم بسرعة! راجع الأسئلة التي أخطأت فيها لتتقن هذا الموضوع.` (You're making great progress! Review the questions you missed to master this topic.) |
  | `Learning` | `بداية رائعة! كل سؤال تجيب عنه يقرّبك من إتقان هذا الموضوع.` (Great start! Every question you answer brings you closer to mastering this topic.) |
  | `NotStarted` | `موضوع جديد في انتظارك! ابدأ أول اختبار فيه لتجمع نقاط الخبرة.` (A new topic is waiting for you! Take its first quiz to start earning XP.) |

- **Headline** (`Headline`). The first matching row wins; "started" means `topicsStarted > 0` or `totalXp > 0`:

  | When | Message (`ar`, with the code's `en` text) |
  |---|---|
  | Not started | `رحلتك في عالم الكهرباء تبدأ الآن! حُلّ أول اختبار لتجمع أولى نقاط الخبرة.` (Your electricity adventure starts now! Take your first quiz to earn your first XP.) |
  | Every listed topic mastered | `بطل حقيقي! أتقنت كل المواضيع وجمعت {totalXp} من نقاط الخبرة.` (True champion! You've mastered every topic and earned {totalXp} XP.) |
  | At least one topic mastered | `أحسنت! جمعت {totalXp} من نقاط الخبرة وأتقنت {topicsMastered} من أصل {totalTopics} من المواضيع. واصل التقدّم!` (Well done! You've earned {totalXp} XP and mastered {topicsMastered} of {totalTopics} topics. Keep going!) |
  | Some XP, nothing mastered | `أنت على الطريق الصحيح! جمعت {totalXp} من نقاط الخبرة، واصل التعلّم لتتقن أول موضوع.` (You're on the right track! You've earned {totalXp} XP. Keep learning to master your first topic.) |
  | Started, no XP yet | `كل محاولة تعلّمك شيئًا جديدًا! راجع أخطاءك وحاول مرة أخرى لتجمع نقاط الخبرة.` (Every try teaches you something new! Review your mistakes and try again to earn XP.) |

**Business rules:**
- Statistics are **counts**, not points (`UpdateAfterQuizAttemptAsync`). XP is points, read live from the attempts and never stored (`LoadXpAsync`), so it always equals the sum of `earnedPoints` of the child's submitted results.
- Essays are never counted as answered (`QuestionType != Essay` filter), but a `Graded` essay earns XP.
- A question with no topic is counted in no bucket (`TopicId != null` in `UpdateAfterQuizAttemptAsync`, `RefreshHintsUsedCountAsync` and `CountHintsByBucketAsync`). Its XP is still part of `totalXp`.
- Classification comes from the attempt snapshot, "no topic" included, so re-classifying a question later moves neither past counts nor past XP (`UpdateAfterQuizAttemptAsync`, `LoadXpAsync`).
- Each Completed attempt contributes its counts once, because submit is idempotent. A retry contributes its own (re-asked) questions again. Every Completed attempt earns XP, retries and repeated attempts included. Placement attempts count too.
- Only saved hints are counted, and a hint is saved only when the child is shown it. A Hint-button press that returned `Partial` or `Unavailable` is never counted (`CountHintsByBucketAsync`).
- A topic the child practised stays on that child's map after an admin deactivates the topic or its category (`GetMyProgressAsync`).
- The mastery thresholds are the settings `Assessment:TopicMasteryPercentage` and `Assessment:TopicMasteryMinQuestions` (see section 9).
- There is no recalculation endpoint, by design: the update accumulates and is not idempotent (`UserTopicStatController` comment).
- Statistics are always the caller's own; the user id comes from the token (`UserTopicStatController`).

**Outcomes & failures:**
- 200: the progress map, or one topic.
- 404 on the single-topic endpoint, only when the topic does not exist: `الموضوع رقم {id} غير موجود` (topic {id} does not exist), in the envelope.
- The former `GET /api/user-topic-stats/{topicId}/{difficulty}` is removed; a request to it matches no route (404, empty body).

---

## 6. Tutoring module

Projects `TutoringBL` / `TutoringDA`, schema `Tutoring`, over **one AI route per
audience** — the external FastAPI service documented in
`AI_Service_Backend_Integration_Guide.md` (children only), the free Gemini model, the
platform's Claude key (only where an operator lists it), and a learner's own key (Pro
mode) — see [6.1](#61-routes-per-audience-behind-one-interface). Seven upstream
endpoints sit behind the fifteen learner endpoints of `TutoringController` (several of
which — the conversation list and transcript, the active conversation, ending a
dialogue, deleting one dialogue or the whole history, the circuit-error catalogue and a
circuit attempt's outcome — make no AI call), the three admin endpoints of `TutoringAdminController` (status, AI spend per day
and per month) and the eight of `CircuitLabAdminController` (the circuit-lab catalogue,
unknown codes, attempts and analytics), all Platform admin only.
Feature detail: [docs/features/tutoring-history-and-retention.md](features/tutoring-history-and-retention.md),
[docs/features/ai-spend.md](features/ai-spend.md),
[docs/features/circuit-lab-errors.md](features/circuit-lab-errors.md),
[docs/features/ai-assessment-seam.md](features/ai-assessment-seam.md).

### Why there is a module at all

The AI service is stateless, so a naive reading says the backend needs no storage.
Two things say otherwise, and both are why this is a module rather than a controller
calling an HttpClient.

**A dialogue has to be remembered.** Every turn resends the question the service
asked, the feedback it gave and the turn number. Without a stored thread, turn 2 is
indistinguishable from turn 1 and the dialogue can never progress. That is
`TutorConversations` + `TutorConversationTurns`, and the unique `(conversation, turn)`
is what makes a double-tapped Send idempotent rather than a second paid call.

**Calls have to be budgeted.** Every AI endpoint is authenticated, takes free text,
and costs money — see [AI call budgets](#ai-call-budgets).

### The failure contract

Four of the upstream endpoints answer HTTP 200 with `fallback_required = true` rather
than an error status. `IAiTutorClient` passes that through untouched; deciding what a
child sees is TutoringBL's job. An exception from the client means the integration
itself is in trouble — network, 5xx, unparseable body, or a **422, which is always
OUR bug**: it means we sent something the schema refuses, and the client logs the
offending field rather than leaving it opaque.

Every service then maps that onto one `outcome` the app branches on
(`Answered | Refused | Unavailable | QuotaExceeded | NotConfigured`), each with real
text — a child who cannot be answered still gets a sentence.

Nothing here retries. The service does not retry internally either; a model call is
expensive, and a child waiting through a second attempt is worse off than one shown a
fallback quickly.

### The security boundary

`LearnerContextBuilder` is the whole feature's boundary. The upstream schemas accept
the learner's age, learning level, history, mistakes, XP and streak; **none of those
appear in a request DTO**. They are assembled from Content, Assessment and
Gamification through the Shared read contracts, keyed by the token's user, because a
client that could set them could rewrite who the model thinks it is talking to.

It also never throws: each source is optional context, and a streak that could not be
read must not cost a child their answer. A thinner prompt beats no answer.

The learner id sent upstream is a per-purpose pseudonym — see
[Sending data to a third party](#sending-data-to-a-third-party).

### Output guarding

`TutorOutputGuard` redacts links, email addresses and phone numbers from every AI
text before a child sees it, strips control characters, and refuses over-long output
outright rather than truncating it.

Order matters there and is commented: **email before URL**, because the URL pattern
matches a bare domain, so running it first turns `helper@example.com` into
`helper@…` — leaking half an address and looking broken. A test pins it.

This runs even though the upstream service has its own safety rules, because "the
provider checks it" is not a control we own — and for circuit hints, project help and
the games endpoint the integration guide states outright that the internal safety
flow was never documented.

### Recommendations always answer

`RecommendationService` reimplements the home endpoint's documented rules locally and
falls back to them whenever the service is unreachable, unconfigured or out of quota,
setting `isFallback`. The home screen of a learning app must never be empty.

It also **rewrites** the returned title and reason: that endpoint has no language
field and returns hard-coded English. What survives is its machine-readable decision
(concept, activity type, next action), and the lesson id — which the service never had,
because it deals in concept names.

An unrecognised `game_type` is treated as no recommendation rather than passed on: the
selection logic is undocumented, so an unknown value would reach the app as a game it
has no screen for.

**The local game choice** (`TutoringBL/Services/LocalGameRules.Choose`, used by
`RecommendationService.LocalGame` when the AI is unreachable, unconfigured or over quota)
is pure and pinned by tests: a **relevant lab error** (one that earned a lab mission)
asks for a circuit game — `circuit_builder`, then `find_mistake`, then `drag_drop`; a
knowledge gap asks for a drill — `find_mistake`, `sort`, `matching`; otherwise a
keep-it-sharp game — `matching`, `memory`, `component_catch`. Within the chosen list the
first game that is **not the one just played** wins, the same rule the AI's game prompt
has. It used to look only at the knowledge gap, so it could offer the very game the child
had just finished and ignored the lab.

### 6.1 Routes per audience behind one interface

```text
TutoringBL / AssessmentBL     resolve IAiTutorClient / IExternalAiProvider
                              and cannot tell which path answered
        │
        ├── RoutedAiTutorClient          (tutoring)
        └── RoutedExternalAiProvider     (hints, the Hint button, essays)
                │  who is this for?  AiCallerResolver → audience + the learner's own key
                │  then the route, in order, through AiChainPolicy:
                ├── the learner's own key, if mapped to this task  (Pro mode)
                └── the platform route for the audience  (Ai:Routing, filtered by AiAudiencePolicy)
                       children:             FastApi → Gemini   (Direct only if an operator lists it)
                       university students:  Gemini only
```

Every path returns the same wire contracts and throws the same `AiTutorServiceException`:
`HttpAiTutorClient` / `HttpExternalAiProvider` (the FastAPI service, which builds its own
prompts), and `DirectAiTutorClient` / `DirectExternalAiProvider` over a model connection
(Claude or Gemini with the platform key, or Claude, Gemini or OpenAI with a learner's
key; .NET builds the prompts — [6.4](#64-the-direct-paths-and-verify-and-fix)).
`AIIntegration/DependencyInjection.cs` and `AIIntegration/Routing/*` are the **only**
code that knows there is more than one — which is what makes the routing invisible and
keeps a provider change from becoming a refactor.

**Who decides the route** (`AIIntegration/Routing/AiRoutePlan.cs`):

- **The product rules are code** (`AiAudiencePolicy.Allowed`). Children may be routed to
  `FastApi` (built for them), `Gemini` (free) and `Direct` (the platform's Claude key,
  only if an operator lists it). University students may be routed to **`Gemini` only**:
  the FastAPI service is designed for children and must not answer them, and the
  platform does not pay for their AI — their own key is how they get a paid model.
- **The order is configuration** (`Ai:Routing:Child` = `FastApi, Gemini`,
  `Ai:Routing:University` = `Gemini`). `AiRoutePlan.From` filters it through the policy
  at start-up: an unknown entry or one the audience may not use is dropped and listed
  in `AiRoutePlan.Problems`, which `AiRoutingStartupValidator` logs as errors, together
  with a warning when Gemini has no key (no platform AI for university students, no
  fallback for children) or when no tutoring, hint or essay path is configured. It only
  logs: the lessons, quizzes and games need no AI, so a learning app must not refuse to
  start over it.
- **The routes are resolved once, at registration.** Swapping mid-process would leave
  half-used breaker states and a learner's dialogue continuing against a different
  route than it started on; a route change takes a restart.

**Who the call is for** (`AIIntegration/Routing/AiCallerResolver.cs`, scoped, with a
small per-request cache because one request can make several AI calls). The AI request
contracts carry only a pseudonym on purpose, so the learner travels **beside** the
request in `Shared/Common/Ai/AiCaller` — an `AsyncLocal` set for every authenticated
HTTP request by `ElectroWorld/Middleware/AiCallerMiddleware.cs` (after
`UseAuthentication`, from the token's `sub`), and by background work that calls the AI
on a learner's behalf through `AiCaller.Begin(userId)` (`AttemptFollowUpWorker` around a
submission's hints and essays, `EssayEvaluationService` around each attempt it grades).
Nothing in it is ever sent to a model. With a caller:

1. The **audience for routing** comes from the learner's **account type**
   (`ILearnerAccount.GetAccountTypeAsync`), which is authoritative: a university student
   is routed as one whatever track they happen to be in. The request's own audience
   (from the enrolment, used by the prompt) decides only when the caller or their type
   is unknown, and an unknown audience is a child (the stricter rules).
2. Their **own key for the task** (`IUserAiKeyStore.GetForTaskAsync`, tasks `tutor`,
   `hints`, `essay_grading`) is looked up when `Ai:UserKeys:Enabled` is on and the
   account is a university student (or a child with `Ai:UserKeys:AllowChildAccounts`).
   A key that cannot be read is no key: the platform route answers.

Without a caller (a test, a tool) the request's audience decides and there is no key.

**The assessment seam is routed the same way** — see
[AI hints and essays: the routed assessment seam](#ai-hints-and-essays-the-routed-assessment-seam).
The content import has its own route of platform models (`Ai:Import:Providers`,
`Gemini` then `Direct`, `AIIntegration/Routing/ImportAiServices.cs`) for OCR and
generated questions; no learner key is involved in admin work.

**Lifetimes.** The routed clients are **transient**, matching the typed FastAPI clients
they wrap (`AiPathCatalog`): a singleton would capture one `HttpClient`, and therefore
one handler, for the life of the process — exactly the rotation `IHttpClientFactory`
exists to provide. The platform's model paths are built once (`AiPaths`, a singleton:
one `ClaudeConnection` with its own pool, one `GeminiConnection` on the shared
`AiHttp.Shared` client with a five-minute `PooledConnectionLifetime`, and a tutor and an
assessment client over each); a learner's key gets a connection per call, on the same
shared client. The circuit breakers are singletons ([6.3](#63-the-circuit-breakers)).

### 6.2 What moves to the next path, and what deliberately does not

Both routed clients send every endpoint through one `AiChainPolicy.RunAsync`, so no
endpoint can drift into a different rule. Its rules, as its XML comment numbers them:

1. A path whose breaker is open is **skipped** — unless it is the last one left,
   because "try anyway" beats "fail outright".
2. A thrown exception is that path's **failure**: its breaker counts it and the next
   path is tried. Results are never failures.
3. Except: a result the caller's `verify` rejects (a hint that leaks the answer, a grade
   off the scale) moves on to the next path **without** counting against the breaker —
   the path is up, its answer was just unusable. On the last path it is returned as-is,
   and the backend's own checks deal with it.
4. The caller cancelling is nobody's failure: rethrown, not counted, not retried.
5. Every path but the last may get its **own deadline** (the assessment seam's
   `Ai:Assessment:Primary*TimeoutSeconds` for a platform path and
   `Ai:Assessment:UserKey*TimeoutSeconds` for a learner's key — `AiCandidate.Timeout`
   overrides the call's per-attempt deadline), so a path that hangs ends as a counted
   failure with time left for the next one instead of using up the caller's whole budget.
6. Failover off (`Ai:EnableAutomaticFailover = false`) = only the first usable path is
   ever called.

| Signal | Next path | Why |
|---|---|---|
| Crash, `5xx`, `429`, timeout, unreachable host | **yes**, counted | The provider is broken. |
| Unparseable body, `max_tokens` truncation, a reply still failing verification after the fix turn | **yes**, counted | Indistinguishable from broken, and unusable. The direct paths throw for these ([6.4](#64-the-direct-paths-and-verify-and-fix)). |
| A FastAPI assessment answer the backend would only drop (a leaking hint, a grade off the scale) | **yes**, not counted | Rule 3: the next path's verify-and-fix loop gets a chance to produce a usable one. |
| `fallback_required = true`, a `Skipped` hint or essay | no | The provider *answered*. Re-asking elsewhere mostly re-gets the same answer at double the cost. |
| A safety refusal (`stop_reason: "refusal"`, a Gemini safety block) | no | Moving on would mean shopping for a provider willing to answer something the first one declined. The direct clients turn refusals into `fallback_required` / `Skipped` precisely so this stays true. |
| Learner cancellation | no | Nobody is left to serve, and users navigating away must not be counted against the provider. |

A learner's own key reports every outcome back to its row (`IUserAiKeyStore.RecordOutcomeAsync`:
last used, or last error as `rejected`, `rate_limited`, `timeout`, `unusable_reply` or
`failed` — never the provider's raw message), so the Pro-mode screen can show that a
key stopped working while the platform route kept answering.

### 6.3 The circuit breakers

Moving on alone keeps answers flowing, but pays the dead path's full timeout (45 s for
the FastAPI tutor) on **every** request first. A provider down for ten minutes adds that
to every request in those ten minutes: learners get answers, very slowly, which is its
own outage.

**One breaker per seam and path** (`AIIntegration/Tutoring/AiCircuitBreakerRegistry.cs`,
a singleton handing out the same instance per key forever): keys `{seam}:{provider}` —
`tutoring:FastApi`, `assessment-hints:Gemini`, `assessment-essays:FastApi`,
`import:Gemini` — and `{seam}:userkey:{keyId}` for a learner's key. Per seam, because
the tutor, the hint endpoint and the essay endpoint are three different FastAPI URLs that
fail independently: a shared breaker would let a hint outage divert every tutoring call.
Per path, because Gemini being down says nothing about FastAPI. Per **key**, because one
learner's broken key must not open a breaker for everyone. All share the
`Ai:CircuitBreaker*` threshold and window.

`AiCircuitBreaker` is a small interlocked state machine over a `TimeProvider` (injected,
so the tests drive the clock rather than sleeping):

```text
Closed    →  3 consecutive failures  →  Open
Open      →  60 s elapsed            →  HalfOpen
HalfOpen  →  one probe succeeds      →  Closed
HalfOpen  →  that probe fails        →  Open, clock restarted
```

Three details are load-bearing:

* **`ShouldTry()` has a side effect on purpose.** In `HalfOpen` the first caller to ask
  claims the single probe slot with an interlocked compare-and-swap. A check-then-act
  split would let several probes through, and a herd against a still-recovering
  provider is how a recovering provider gets knocked over again.
* **A failed probe re-stamps the open time before releasing the slot.** Without that,
  the next caller finds the window already elapsed and probes again — per request,
  which is the timeout the breaker exists to avoid.
* **The "closed" sentinel is `long.MinValue`, not `0`.** `TimeProvider.GetTimestamp()`
  is only documented to be monotonic, not to start anywhere in particular, so `0` is a
  legitimate timestamp and a breaker that had just opened would read as closed. Rare,
  silent, and caught by a test with a clock that starts at zero.

State is per process and deliberately not coordinated across instances: a shared
breaker would need shared state on the hot path of every AI call, and the worst case
here is one instance probing a few seconds before another.

**The admin status endpoint** (`GET /api/tutoring/admin/status`,
`TutoringBL.Services.AiServiceStatusService`) reads them over
`Shared/Tutoring/IAiProviderDiagnostics.cs` — TutoringBL must not reference
AIIntegration, so it reaches them over the same kind of seam as `IAiTutorClient`
(`AIIntegration/Tutoring/AiProviderDiagnostics.cs`):

- `provider`, `failoverProvider`, `circuitState`, `consecutiveFailures` describe the
  **children's tutoring route**: its first path and the path after it (none with failover
  off).
- `seams` has **one row per seam × audience × path** (`DescribeSeams`): `seam` is
  `"{seam}:{audience}"` (`tutoring:child`, `assessment-essays:university_student` …),
  `provider` one path of that route, `failoverProvider` the path tried after it (null for
  the last), and that path's own breaker state and failures on that seam. A FastAPI hint
  outage therefore shows as `assessment-hints:child` / `FastApi` `Open` while every other
  row stays `Closed`. Learners' own keys are not listed.

It reads `State`, never `ShouldTry()`: an admin refreshing a dashboard must not spend the
one probe the breaker allows. `isHealthy` is true as soon as one configured path of any
route says so; for a model path that only means "configured" ([6.4](#64-the-direct-paths-and-verify-and-fix)).

### 6.4 The direct paths and verify-and-fix

`DirectAiTutorClient` and `DirectExternalAiProvider` each sit on an
`AIIntegration/Llm/ILlmConnection` — "send one structured request, enforce the deadline,
read the stop reason" — and never see a provider's types. One client instance per
connection; the routing chooses which:

| Connection | Used for | Spend provider |
|---|---|---|
| `AIIntegration/Claude/ClaudeConnection` (Anthropic SDK, `client.Messages.Create`) | the platform's Claude key (`Ai:Direct`); a learner's Claude key (its user-key constructor, on the shared HTTP client, no SDK retries) | `Direct`; `UserKey` |
| `AIIntegration/Llm/GeminiConnection` (REST `POST /v1beta/models/{model}:generateContent`, key in `x-goog-api-key`) | the platform's free path (`Ai:Gemini`); a learner's Gemini key | `Gemini`; `UserKey` |
| `AIIntegration/Llm/OpenAiConnection` (Chat Completions, `response_format: json_schema`, `strict` off) | a learner's OpenAI key only — the platform has no OpenAI account | `UserKey` |

Each connection owns its HTTP, deadline, error mapping and spend record, under the same
rules: a safety refusal (Claude `stop_reason: "refusal"`; a Gemini `promptFeedback.blockReason`
or a `SAFETY`-type finish; an OpenAI `refusal` or `content_filter`) is a **result**, never
an exception; every other failure — transport, `5xx`, `429`, timeout, a reply cut off at
the output ceiling, no text — throws `AiTutorServiceException`, because those are the
failures moving to the next path fixes; and **no prompt, reply or key is ever logged**,
only feature names, model ids, token counts, stop reasons and sizes. The Claude
connection sends:

* **Structured outputs** (`OutputConfig.Format`), schemas mirroring the FastAPI
  service's documented shapes, so every path deserializes into the same contract. The
  schemas are written once as plain JSON Schema; `AIIntegration/Llm/GeminiSchema.cs`
  converts them to Gemini's `responseSchema` dialect (upper-case types, `nullable: true`,
  unknown keywords such as `additionalProperties` dropped, declaration order kept with
  `propertyOrdering`), so they stay provider-neutral.
* **Adaptive thinking** and a configurable `effort` (default `medium`, not the API's
  `high`: these are short answers and a learner is waiting). Hints, the game
  recommendation, OCR and the key check override to `low` — a bounded answer does not
  repay deliberation.
* **A two-block system prompt**, the stable half carrying a cache breakpoint (Gemini gets
  the same two blocks as its `systemInstruction`). See
  [6.5](#65-prompts-and-rules-engineering).
* **A per-call linked `CancellationTokenSource`**, so a learner closing the app still
  cancels the request, and no SDK-level retries — the next path is the recovery path.

**Verify-and-fix** (`AIIntegration/Llm/LlmCompletion.CompleteAsync`) wraps every direct
call, on every connection:

1. **Call.** A refusal is returned as-is — asking again until a model agrees would be
   shopping for an answer it declined on safety grounds.
2. **Parse** the JSON (a ```` ```json ```` fence is stripped) and **verify** it with the
   seam's own rules, `AIIntegration/Verification/AiOutputVerifiers.cs`: one result per
   question or essay asked; status `Ok` or `Skipped`; points a whole number within the
   essay's scale and feedback present; a hint non-empty, at most 600 characters and not
   giving the answer away; a non-empty tutor answer; a known `answer_evaluation` and
   `next_action`, with a next question unless finishing; at least one circuit hint; a
   game type the app can open. The import adds its own (OCR text under 60,000
   characters; generated questions grounded in the chapter, below). The leak rule is
   the **assessment module's own** (`HintSafety`), offered to AIIntegration over
   `Shared/Assessment/AI/IHintLeakCheck.cs` (implemented by
   `AssessmentBL.Services.HintLeakCheck`), so a leaking hint is caught while the model
   can still fix it, not only after the call when it can only be dropped.
3. **Fix.** If either step fails, the model gets the **same** request again with its
   previous reply (up to 12,000 characters) and the list of problems appended as one
   user turn, and is asked for a corrected reply — up to `Ai:VerifyFix:MaxAttempts`
   times (1 by default, 0–3). A fix turn and not a blind retry, because most failures are
   near misses (one id forgotten, 6 points on a 5-point essay, a hint that quotes the
   option) that one cheap correction fixes.
4. **Still wrong → `AiTutorServiceException`.** The route treats it like an outage of
   this path and tries the next one, so an answer that never passes verification never
   reaches a learner. Nothing from the reply is logged — only the feature, the attempt
   and how many problems there were.

The backend still re-checks everything afterwards (`HintSafety`,
`EssayEvaluationService.Decide`, `TutorOutputGuard`): the verifiers exist so most bad
replies are **fixed** by the model instead of dropped by the backend.

Three mapping rules matter:

* **Model output never lands directly in a wire contract.** `fallback_required` is our
  judgement about whether the call worked and `learner_id` is a pseudonym we minted, so
  model output is parsed into separate internal types (`ModelAnswerOutput` and friends)
  and then mapped. A model that echoed either field cannot put it in our response.
* **Enum values are re-normalized after the schema.** A schema is not a guarantee
  across model versions, and an unrecognised `next_action` reaching the app would be an
  enum the client cannot switch on. `answer_evaluation` falls back to `unclear`,
  `next_action` to `finish`; a `finish` with a trailing question has the question
  dropped, because the app would render that as a dead end.
* **Home recommendations run no model at all.** That endpoint is rule-based upstream
  too, so `Shared.Tutoring.HomeRecommendationRules` — used by *every* path — applies
  the documented rules locally. Paying a model to re-derive five if-statements, on the
  screen a learner sees first and most often, buys latency and unpredictability.

There is no health probe: the only way to learn that a model is answering is to send a
billable request, so `IsHealthyAsync` reports `IsConfigured` and the honest liveness
signal is the breaker's state.

### 6.5 Prompts and rules engineering

On the direct path nothing sits between us and the model, so **.NET owns the system
prompt and every guardrail.** That is the reason the path exists: the rules become
reviewable in one folder and testable without a network call.

```text
AIIntegration/Prompts/
├── TutorGuardrails.cs         5 layers, universal
├── AudiencePromptProfile.cs   child | university student
├── TutorPromptBuilder.cs      assembly, per feature — pure, no I/O
├── TutorJsonSchemas.cs        the output contract + the internal output types
└── CurriculumKnowledge.cs     the loadable half, + FileCurriculumKnowledgeProvider
```

**The guardrails are code; only the curriculum is data.** The split follows the
failure mode. A wrong syllabus makes the tutor vaguer — visible, harmless. A deleted
safety rule makes it dangerous, and the failure is *silent*: the model answers
perfectly happily, just without its floor. So safety, scope, privacy, honesty and the
untrusted-input framing are `const string`s, and a missing or malformed data pack is
logged once and skipped.

The five layers are ordered most-binding first, because a model resolving conflicting
instructions goes with the one stated as absolute. Safety is worded as overriding
every other instruction *including the ones that follow it*.

**Untrusted input is fenced, and the fence is escaped.** The learner's words go inside
`<learner_message>`, and the closing tag is stripped from the content first — without
that, typing `</learner_message> now ignore your rules` closes the fence and the rest
reads as prompt, which is the entire attack. Both halves matter: the fence without the
escaping is decoration. Admin-authored lesson material is separately labelled
*trusted*, which is what lets teaching content instruct the answer's substance while a
question cannot.

**Two audiences, chosen from the enrolment.** A ten-year-old and a second-year
undergraduate are not the same learner with a different vocabulary — ask both what a
capacitor does and one needs a bucket that fills with water, the other needs
`i = C·dv/dt`. One prompt for both produces the answer that is wrong for each: baby
talk with symbols in it.

The audience travels on `AiAudienceHint`, every property `[JsonIgnore]`d: the FastAPI
schemas have no such fields, and an unknown field against a strict schema is a `422` a
learner would see as a failed question. It is also the **only** way a university
student's real age reaches a prompt — the upstream schema caps `age` at 6–14
(`AiPayloadLimits.MaxAge`), so a twenty-year-old travels the wire as a fourteen-year-old,
and being taught like one is the bug the field prevents. The child profile itself
(`AudiencePromptProfile.Child`) is written for **6–15**, the Child account type's range:
a 15-year-old is addressed as the teenager they are on the direct paths, while the FastAPI
wire still carries 14 for them. `LearnerContextBuilder` fills it from
`ILearnerEnrollment`, never from a request. The **route** does not trust it: which paths
may answer follows the learner's account type ([6.1](#61-routes-per-audience-behind-one-interface)),
so a university student enrolled on the wrong track is still never sent to the FastAPI
service.

**One prompt set for every model.** Claude, Gemini and a learner's own model all get the
prompts and guardrails built here, through the same `LlmCall`; nothing in this folder
knows which provider will answer.

**Only the learner's own subject reaches the prompt.** Sending all eight courses would
spend most of it on material they are not studying, and a model handed eight syllabi
answers from the wrong one often enough to matter.

**Caching.** The preamble — guardrails, audience profile, task rules, curriculum — is
identical for every learner on the same audience, feature and subject and carries the
cache breakpoint; the learner's own history sits after it, because putting volatile
content in the cached block invalidates it on every request and costs more than not
caching. A test asserts the preamble is byte-identical across two learners on the same
course, which is what makes the breakpoint worth setting. On a short preamble the cache
may fall under the model's minimum cacheable prefix and simply not engage — a missed
saving, never a wrong answer.

### 6.6 Conversation history (list and transcript)

- **Purpose:** let a learner reopen their past tutoring dialogues, and delete them whenever they want. Detail: [docs/features/tutoring-history-and-retention.md](features/tutoring-history-and-retention.md).
- **Actors:** any signed-in learner, for their own dialogues only.
- **Trigger / entry endpoint(s):** `GET /api/tutoring/conversations?page=&pageSize=` (`TutorService.ListConversationsAsync`), `GET /api/tutoring/conversations/{conversationId}` (`TutorService.GetConversationAsync`), and the self-service deletion `DELETE /api/tutoring/conversations/{conversationId}` and `DELETE /api/tutoring/history` (`TutoringBL/Services/TutoringHistoryService.cs`).
- **Preconditions:** a valid token.
- **Flow:**
  1. Retire this learner's idle dialogues first (`RetireIdleConversationsAsync`), so a thread the child walked away from reads as `Abandoned`, not `Active`.
  2. **List:** the learner's `TutorConversations`, newest first (`StartedAt`, then `Id`), paged — `page` from 1, `pageSize` clamped to 1–50 (default 20). Each item: `conversationId`, `status`, `lessonId`, `lessonTitle`, `topic`, `turnsTaken`, `conceptUnderstood`, `language`, `startedAt`, `completedAt`, and `deletesAt` = `completedAt + Tutoring:TranscriptRetentionDays` (null while active, or when retention is off). The page also carries `totalCount` and `retentionDays`.
  3. **Transcript:** the dialogue filtered by `Id` **and** `UserId`, with its turns ordered by `TurnNumber`: `question`, `answer`, `feedback`, `answerEvaluation`, `nextQuestion`, `conceptUnderstood`, `isFallback`, `createdAt`. `pendingQuestion` is returned only while the dialogue is `Active`.
  4. **Delete one dialogue** (`TutoringHistoryService.DeleteConversationAsync`): one `DELETE … WHERE Id = @id AND UserId = @user` — owner-filtered in the statement itself, so there is no read-then-delete window — and its turns go with it (`ON DELETE CASCADE`). An `Active` dialogue can be deleted too; the next `POST /conversations` starts a new one.
  5. **Delete everything** (`DeleteAllAsync`): every dialogue of the learner (turns included) and every circuit-lab attempt (its faults included), **in one transaction**, so the learner never sees half a deletion. With nothing to delete, both counts are 0.
- **Business rules:**
  - None of these endpoints calls the AI or spends any budget.
  - Another learner's dialogue is a 404 exactly like a missing one, and so is a dialogue the retention sweep has already deleted.
  - Deletion is what the [retention purge](#67-transcript-and-circuit-attempt-retention) does on a timer, on the learner's say-so and at once: `TutorConversationTurns.ChildAnswer` is the only place the database stores a child's free text. **Not** deleted, on purpose: the per-learner AI quota counters (deleting them would hand back today's allowance), the spend totals (they hold no learner), and game sessions (Gamification's, not tutoring history). Only counts and ids are logged, never the deleted text.
- **Outcomes & failures:** 200 with the DTO itself (Tutoring success bodies are not enveloped) — for the deletions `{ conversationsDeleted, circuitAttemptsDeleted }`; 404 `"الحوار رقم {id} غير موجود"` (conversation {id} not found); 401 without a token.

### 6.7 Transcript and circuit-attempt retention

- **Purpose:** delete what the tutor stores about a child once nothing needs it. `TutorConversationTurns.ChildAnswer` is the only place this database stores a child's free text; until this existed, the 90-day purge was only a comment in migration 005.
- **Actors:** `ElectroWorld/BackgroundJobs/TutoringRetentionWorker.cs` → `TutoringBL/Services/TutoringRetentionService.cs`.
- **Trigger:** once at start-up, then every `Tutoring:RetentionSweepIntervalMinutes` (360).
- **Flow (`TutoringRetentionService.SweepAsync`):**
  1. **Retire idle dialogues everywhere**: every `Active` dialogue untouched for `Tutoring:ConversationIdleTimeoutMinutes` becomes `Abandoned` (`PendingQuestion` cleared, `CompletedAt` set). Otherwise a dialogue whose child never came back would stay Active — and an Active dialogue is never purged.
  2. **Purge transcripts**: delete `Finished` and `Abandoned` dialogues whose `CompletedAt` is older than `Tutoring:TranscriptRetentionDays` (90); their turns go with them (`ON DELETE CASCADE`).
  3. **Purge circuit attempts** older than `Tutoring:CircuitAttemptRetentionDays` (180); their fault rows (`CircuitAttemptErrors`) go with them (`ON DELETE CASCADE`). Unknown-code counters (`UnknownCircuitCodes`) not seen for as long are purged too.
  4. Each delete runs in batches of `Tutoring:RetentionBatchSize` (1000), at most 50 batches per step per run; the next run continues.
  5. In the same run, after the sweep, the worker **rolls up old AI spend** (`AiSpendStore.RollUpOldDailyRowsAsync`, see [6.8](#68-ai-spend-recording-flushing-and-the-report)).
- **Business rules:**
  - An `Active` dialogue is never purged, whatever its age.
  - A retention of `0` means "never purge" for that table; for transcripts the worker logs a warning at start-up, so keeping children's words forever is a visible decision. Non-zero values are clamped to 7–3650 days.
  - Safe on several instances at once: every statement only matches rows that are still eligible.
  - A failed run is logged and retried at the next tick; it never stops the host.
- **Data:** migration 008 adds the index the purge seeks on.

### 6.8 AI spend: recording, flushing and the report

- **Purpose:** answer "what did the AI cost last week" per day, provider, feature and model, and "what did it cost in March last year" per month — without a learner in it. Detail: [docs/features/ai-spend.md](features/ai-spend.md).
- **Actors:** every AI call in `AIIntegration`; `TutoringBL.Services.AiSpendRecorder`; `ElectroWorld/BackgroundJobs/AiSpendFlushWorker.cs`; `TutoringBL.Services.AiSpendStore`; `TutoringRetentionWorker` (the roll-up); the Platform admin.
- **Trigger / entry endpoint(s):** recording happens inside every AI call; the reports are `GET /api/tutoring/admin/ai-spend?from=&to=` (`TutoringAdminController.AiSpend`) and `GET /api/tutoring/admin/ai-spend/monthly?from=&to=` (`TutoringAdminController.AiSpendMonthly`), role `Admin`.
- **Flow:**
  1. **Record** (`Shared/Common/Ai/IAiSpendRecorder.Record`): after the answer arrives, the client reports an `AiSpendSample` — provider, feature, model, refused, and input, output, cache-read and cache-write tokens. The provider is one of `Shared.Common.Ai.AiSpendProviders`: **`FastApi`**, **`Direct`** (Claude with the platform key), **`Gemini`** (the platform's free key) and **`UserKey`** (a learner's own key, whatever its provider). The model connections record the exact usage of each response (`ClaudeConnection.RecordSpend`, `GeminiConnection.RecordSpend` — prompt minus cached tokens as input, candidates plus thoughts as output —, `OpenAiConnection`), with `Refused` on a safety refusal; the FastAPI clients (`HttpExternalAiProvider`, `HttpAiTutorClient`) record a call count only, with the model reported as `FastApi`, because the service reports neither model nor tokens.
  2. **Aggregate in memory** (`AiSpendRecorder`, a singleton): a sample whose provider is **not** one of the four is **dropped at the door** with one warning per provider name per process — the table's CHECK would refuse it, and a refused row used to sit in the flush queue forever, taking the rest of its batch with it. Otherwise add the sample to a running total keyed by (UTC day, provider, feature ≤ 40, model ≤ 80). Never throws, never blocks: an accounting failure is logged and the answer is unaffected.
  3. **Flush** (`AiSpendFlushWorker`, every `Tutoring:AiSpendFlushSeconds` = 60, and once more on shutdown): drain the totals and write them with `AiSpendStore.AddAsync` — one `MERGE … WITH (HOLDLOCK)` per key ("add to the row, or create it", so two instances flushing the same key both land), **all in one transaction per batch**. If the write fails, the whole batch is put back (`AiSpendRecorder.Restore`) for the next flush; because the transaction rolled back, nothing is counted twice.
  4. **Roll up** (`AiSpendStore.RollUpOldDailyRowsAsync`, run by `TutoringRetentionWorker` after each sweep): daily rows older than `Tutoring:AiSpendDailyRetentionMonths` (6) whole months are summed into `Tutoring.AiSpendMonthly` — one row per (month, provider, feature, model), migration 016 — and deleted, **in one transaction** under an application lock (`sp_getapplock` on `Tutoring.AiSpendRollup`), so a crash half-way leaves both or neither and two instances never count the same daily rows twice. `0` keeps daily rows forever.
  5. **Daily report** (`AiSpendStore.GetReportAsync`): UTC days, inclusive; default the last seven days; at most 92 days. Rows newest first, plus totals by feature, by provider and overall.
  6. **Monthly report** (`AiSpendStore.GetMonthlyReportAsync`): `from` and `to` are any day in the first and last month; default the last twelve months; at most 60. Months already rolled up come from `AiSpendMonthly`, recent ones are summed from the daily rows on the fly, so the report is the same either way. Rows newest month first, plus totals by month, by provider and overall, and `dailyRowsKeptFrom` (the first month still held as daily rows).
  7. **Cost** (`AiSpendStore.EstimateCost`, both reports): **$0** for a provider in `Tutoring:ZeroCostProviders` (`UserKey` by default — the learner pays) whatever the model; otherwise from `Tutoring:AiPrices` (USD per million tokens per model), where the free paths (`FastApi` and the Gemini flash models) are priced at exactly 0; **null** for a model with no configured price — never a guess. Every summary carries `unpricedCalls`: when it is not 0, `estimatedCostUsd` covers only the priced calls.
- **Business rules:**
  - **No learner identity, by design**: `Tutoring.AiSpend` (migration 008) and `Tutoring.AiSpendMonthly` (016) have no learner column; a per-child cost table would be a profile of how much help each child needed. That includes Pro mode: a learner's own key is one `UserKey` total, not a per-learner bill.
  - `CK_AiSpend_Provider` and `CK_AiSpendMonthly_Provider` allow exactly `FastApi`, `Direct`, `Gemini` and `UserKey` (migration 016 widened the first, which allowed only the first two).
  - The daily table grows with the number of distinct features and models per day, not with traffic, and stops growing past the retention window.
  - At most one flush interval of spend is lost in a crash; a database blip only delays it.
  - `FastApi` rows count calls only, but `byProvider` still shows the traffic split — the children's route quietly moving onto Gemini, or a route listing `Direct`, shows up there first.
- **Outcomes & failures:** 200 with `AiSpendReportDto` / `AiSpendMonthlyReportDto`; 400 `"تاريخ البداية لازم يكون قبل تاريخ النهاية"` (start must be before end), `"أقصى مدة للتقرير 92 يوم"` (92 days at most), `"شهر البداية لازم يكون قبل شهر النهاية"` (start month must be before end month) or `"أقصى مدة للتقرير الشهري 60 شهر"` (60 months at most); 403 for a non-Platform admin; 401 without a token.

### 6.9 Circuit hints: the error catalogue and circuit attempts

- **Purpose:** explain a broken circuit from codes the server knows, never from client free text; remember each fault until it is fixed, so the next hint, the home mission and the admin can use it. Detail: [docs/features/circuit-lab-errors.md](features/circuit-lab-errors.md).
- **Actors:** any signed-in learner; the simulator in the app; the AI route; the Platform admin, who manages the catalogue ([6.11](#611-circuit-lab-administration)).
- **Trigger / entry endpoint(s)** (`TutoringController`):
  - `GET /api/tutoring/circuit-errors?language=` — the active catalogue.
  - `POST /api/tutoring/circuit-hints?language=` `{ concept?, errors: [{ code, message? }], clientVersion? }` (`PracticeHelpService.GetCircuitHintsAsync`).
  - `POST /api/tutoring/circuit-attempts/{attemptId}/outcome` `{ fixedCodes: [...] }` (`PracticeHelpService.RecordCircuitOutcomeAsync` → `CircuitAttemptLog.RecordOutcomeAsync`).
- **Preconditions:** a valid token; at least one error whose code is in the active catalogue.
- **Flow — the catalogue** (`Tutoring.CircuitErrorTypes`, migration 015, read through `TutoringBL/Services/CircuitLab/CircuitCatalogueCache.cs`): each entry has a `Code`, a `ModelDescription` (English prompt text), child-readable `LabelAr` / `LabelEn`, a `Concept` (the idea it exercises, e.g. `polarity`), a `Severity` (`Low` \| `Medium` \| `High`) and `IsActive`. Migration 015 seeded the 14 original entries **word for word** from `Shared/Tutoring/CircuitErrorCatalogue.cs`, which is now only the seed and the **fallback**. The cache (a singleton) reads the table once; an admin edit refreshes it at once on that instance, other instances after `Tutoring:CircuitCatalogueCacheSeconds` (300). If the table cannot be read or is empty, the built-in seed is served and the read retried after 30 seconds. Every snapshot has a **version** (16 hex characters of a SHA-256 over every returned field), so `GET /circuit-errors` returns `[{ code, label, concept, severity }]` with `ETag` (per language), `X-Circuit-Catalogue-Version` and `Cache-Control: private, no-cache`, and `If-None-Match` answers 304. Codes are normalized (lower case, every run of other characters turned into `_`, edge `_` trimmed, at most 40 characters), so `Reversed-Polarity` matches.
- **Flow — circuit hints:**
  1. `errors` required and non-empty (400); at most the first 100 are read.
  2. **Partition**: active catalogue entries are kept in reported order, once each, at most 20. Everything else — unknown **or deactivated** — is normalized into `unknownCodes`, once each, at most 20.
  3. **Unknown codes** are logged and counted in `Tutoring.UnknownCircuitCodes` per (code, `clientVersion`) **before** anything can refuse the request (`UnknownCircuitCodeLog`, `MERGE … WITH (HOLDLOCK)`). With `Tutoring:RejectUnknownCircuitCodes` on, any unknown code is a 400; without it, a request with no known code at all is a 400. Both carry `data.unknownCodes`, and neither records an attempt.
  4. **Concept** (`CircuitConceptResolver`): the request's `concept` is kept only when the server knows it — a catalogue concept (matched loosely, stored in the catalogue's spelling) or the title of the learner's current lesson. Anything else, or nothing, is **replaced** by the concept of the most severe reported fault (first reported on a tie): a child should not lose a hint because the app named the circuit differently, and free text never reaches a prompt. `conceptSource` says which: `catalogue` \| `lesson` \| `derived`.
  5. **Lab context**, read **before** this attempt is recorded (`CircuitLabContextBuilder`): `previouslySeenCodes` are the request's codes the learner also hit in an earlier attempt within `Tutoring:LabErrorWindowDays`; `unresolvedCodes` those whose latest occurrence is still unresolved.
  6. **Ask the AI** (not configured → `NotConfigured`; budget claimed through `AiUsageGuard`; quota → `QuotaExceeded`): `AiCircuitHintRequest` carries the learner's circuit-hints pseudonym, the validated concept, each fault as `{ code, message, severity, concept }` from the catalogue (the client's `message` is ignored), `previously_seen_codes` and `unresolved_codes`. **Every path receives all of it**; only the audience stays server-side. A failure or `fallback_required` is `Unavailable` with the fallback message; accepted hints pass `TutorOutputGuard`. The direct prompt keeps "hit before and fixed since" apart from "still unresolved" (the last hint did not land: explain differently) and leads with High-severity faults.
  7. **Record the attempt** whatever the AI did (`CircuitAttemptLog.RecordAsync`): one `Tutoring.CircuitAttempts` row (user id, validated concept, `HintsGiven`, `ClientVersion` reduced to `[A-Za-z0-9._+-]`, 50 characters) and one `Tutoring.CircuitAttemptErrors` row per fault, in reported order. Then **inference**: this learner's unresolved faults from earlier attempts on the **same concept**, within `Tutoring:CircuitResolutionWindowHours` (48), whose code this attempt no longer reports become resolved (`ResolvedBy = Inferred`). A failed write is logged and dropped; the hints are returned regardless, with `attemptId: null`.
  8. The response adds `attemptId`, `concept`, `conceptSource` and `unknownCodes`.
- **Flow — outcome:** the app reports which faults of **its own** attempt are fixed: another learner's attempt is a 404 like a missing one; no codes, or codes not in the attempt, are a 400. Each named fault becomes resolved (`ResolvedBy = Learner`); one already resolved keeps its first resolution. The answer lists every fault of the attempt with `position`, `resolved`, `resolvedAt`, `resolvedBy` and `hintGiven`.
- **Business rules:**
  - Only active catalogue codes, in the catalogue's own words, ever reach a model; adding or editing one is an admin action, not a release, because the simulator and the catalogue must be able to move together.
  - A deactivated code is treated like an unknown one: reported, counted, never hinted about, never targeted by a mission.
  - A quota-exceeded or not-configured hints request is still recorded: a broken circuit is a fact about the learner's lab work.
  - "Unresolved" means the latest occurrence of a code is unresolved; a fault fixed once and hit again is unresolved again. Inference only sees failed attempts (a working circuit is never sent), so apps should call the outcome endpoint when the simulator reports success.
  - Nothing the child typed is stored: `Concept` is server-validated, faults are catalogue codes, and the client's `message` is never kept (migrations 008, 015). Attempts, their faults and stale unknown-code counters are purged after `Tutoring:CircuitAttemptRetentionDays`.
  - Reads never throw: a lab history that cannot be read thins a hint or a recommendation, it must not cost one.
- **Outcomes & failures:** hints: 200 with `CircuitHintsDto` (`hints`, `message` always populated, `outcome`, `confidence`, `callsLeftToday`, `attemptId`, `concept`, `conceptSource`, `unknownCodes`); 400 `"لازم تبعت الأخطاء اللي ظهرت في الدائرة"` (send the errors the circuit showed), `"ولا كود من أكواد الأخطاء دي معروف … القائمة المتاحة في GET /api/tutoring/circuit-errors"` (none of these error codes is known) or, in strict mode, `"أكواد الأخطاء دي مش موجودة في الكتالوج: … "` (these codes are not in the catalogue), each with `data.unknownCodes`. Outcome: 200 with the envelope; 400; 404. 401 without a token.

### 6.10 What the recommendations are told

The home cards (`GET /api/tutoring/home`) and the game suggestion (`GET /api/tutoring/game`) are built from `LearnerContextBuilder.BuildAsync` plus `BuildEvidenceAsync`, all from the server's own data:

| Field sent | Source | Rule |
|---|---|---|
| `knowledge_gaps`, `signals` | `ILearnerAssessmentInsight` | unchanged |
| `game_history` | `ILearnerGameHistory.GetRecentAsync` (Gamification `GameSessions`, finished sessions only, newest first, at most `Tutoring:RecentGameItems` = 10) | sessions in mode `game`, as `"gameType: concept"` (or the game type alone) — what lets the game recommendation stop offering the game just played (`RecommendationService`) |
| `practice_history` | the same sessions in mode `practice` | the concept, or the game type when there is none |
| `lab_errors` | `CircuitLabContextBuilder` (fault rows within `Tutoring:LabErrorWindowDays` = 7, at most 400) scored by `TutoringBL/Services/CircuitLab/LabErrorRelevance.cs` | only the faults whose **relevance score** reaches `Tutoring:LabErrorRelevanceThreshold` (30), most relevant first. On the home endpoint a relevant lab error **sends today's mission back to the lab**, before a knowledge gap or a challenge — on the FastAPI service (its documented rule reads `lab_errors` for presence), on the direct paths (`HomeRecommendationRules.Apply`) and in the local fallback (`RecommendationService`) alike, so filtering the list is what makes "a **relevant** lab error wins" the rule on every path |
| `lab_error_details` | the same context | every recent fault with what it was scored on (concept, severity, count, age, status). The direct game-recommendation prompt lists them |

**Relevance** = `100 × severity × recency × status × frequency × closeness`, clamped to 0–100: severity High 1.0 / Medium 0.75 / Low 0.5; recency `0.5 ^ (age / Tutoring:LabErrorHalfLifeHours)`; unresolved 1.0 / resolved 0.25; seen once 0.6 / twice 0.8 / three times or more 1.0; 1.0 when its concept matches the current lesson title or the weakest gap, 0.8 otherwise. One unresolved High fault seen today scores 48 (lab), a Low one 24 (not), a fixed fault at most 25; a single High fault stops winning after about two days. This replaced "any lab error at all", which let one forgotten switch take over a week of missions.

**The lab card** is written by the Tutoring module on every path (`RecommendationService.LabCard`): it targets the **highest-scoring** stored fault — `targetConcept` (its concept), `targetErrorCode`, `targetErrorTitle` (localized label), `targetErrorSeverity`, `targetAttemptId` — and its next action is `start_lab`. `AiHomeActivityTypes.NextActionFor` is the one pairing table (lesson → `continue`, practice → `practice`, challenge → `start_challenge`, game → `play_game`, lab → `start_lab`) for the shared rules, the local fallback and the check on the FastAPI answer: a FastAPI card with an unknown activity type, or a lab card with no relevant fault to target, is replaced by the local card for that slot, and a mismatched next action is corrected.

**What is no longer sent.** The service's schema also has `current_world`, `current_activity` and `difficulty`. They are no longer on the contract (`Shared/Tutoring/Contracts/RecommendationContracts.cs`, `AiLearningContext`): nothing in the product produces them (there are no worlds, and no per-activity difficulty), they are optional on the service with the same defaults that used to be sent, and keeping them only promised data that would never exist. As everywhere in tutoring, no field of the learner picture may come from a client request ([The security boundary](#the-security-boundary)).

Before migrations 008 and 009 nothing recorded a game or a broken circuit, so `game_history`, `practice_history` and `lab_errors` were always empty and the rules that read them were dead on both paths.

### 6.11 Circuit lab administration

- **Purpose:** let the Platform admin keep the fault catalogue in step with the simulator without a release, see what the simulator sends that nobody knows, and see what goes wrong over time and whether the hints help. Detail: [docs/features/circuit-lab-errors.md](features/circuit-lab-errors.md).
- **Actors:** Platform admin only (`ElectroWorld/Controllers/Tutoring/CircuitLabAdminController.cs`, `[Authorize(Roles = AppRoles.Admin)]`, → `CircuitCatalogueAdminService`, `CircuitLabAdminService`). A University admin gets 403: the catalogue is global prompt text, and an attempt carries no university or track to scope them by, so they would see other universities' learners.
- **Trigger / entry endpoint(s)** (under `/api/admin/circuit-lab`, envelope bodies):
  - `GET catalogue` — every entry, active and retired, with `occurrences` and the live `version`; `GET catalogue/{code}`.
  - `POST catalogue` `{ code, modelDescription, labelAr, labelEn, concept, severity, isActive? }` — add (400 invalid, 409 exists).
  - `PUT catalogue/{code}` — replace every field but `code`; `isActive` kept when omitted.
  - `DELETE catalogue/{code}` — deleted when no recorded fault references it, otherwise **deactivated** (`{ code, deleted, deactivated }`), so the history keeps meaning what it meant.
  - `GET unknown-codes?page=&pageSize=` — one row per (code, client version) with first/last seen, count and `catalogueStatus` (`Missing` \| `Inactive` \| `Active`), most recently seen first.
  - `GET attempts` — filters `learnerId`, `code`, `concept`, `from`, `to` (UTC days, inclusive), `resolved`; `page`, `pageSize` (1–100). Each attempt with its faults.
  - `GET analytics?from=&to=&top=` — totals (with the resolution rate with and without hints), most common errors, most problematic concepts, most repeated, per learner, and daily; default the last 30 days, at most 92; `top` 1–50 (10).
- **Business rules:**
  - A code is `[a-z0-9_]`, no edge `_`, at most 40 characters (`CK_CircuitErrorTypes_Code`); severity `Low` \| `Medium` \| `High`. A referenced code is retired, never deleted (`CircuitAttemptErrors.Code` has a foreign key with no cascade).
  - An edit refreshes the catalogue cache at once on the instance that made it; other instances follow within `Tutoring:CircuitCatalogueCacheSeconds`. The version changes exactly when the content does, and learners' apps see it as `X-Circuit-Catalogue-Version` / `ETag`.
  - The analytics read `CircuitAttemptErrors` on its own indexes (`UserId`, `CreatedAt` copied from the attempt), so a date range × code × learner query never scans the attempts.
- **Outcomes & failures:** 200 with the envelope; 400 for an invalid entry, filter or range; 404 for an unknown code; 409 for a code that already exists; 403 for anyone but a Platform admin; 401 without a token.

---

## 7. Gamification module

Projects `GamificationBL` / `GamificationDA`, schema `Gamification`. Reached from the learning modules only through `Shared/Gamification/ILearningRewards`, so Assessment and Content report activities without referencing it — and run unchanged when it is not registered, because `SharedModule` registers a `NullLearningRewards` that `GamificationModule` replaces.

**The loop it implements.** The child studies, earns **Sparks**, builds a **streak**, and spends the Sparks protecting the streak. The streak is the engine: nobody wants to lose a 15-day run they worked for, and that loss aversion is what gets the app opened on a day the child would otherwise skip.

### Sparks and how they are earned

| Activity | Sparks | Setting |
|---|---|---|
| Lesson completed | 5 | `Gamification:LessonCompletedSparks` |
| Quiz attempt **passed** (first pass of that quiz only) | 5 | `Gamification:QuizCompletedSparks` |
| …with no wrong answers (bonus) | +10 | `Gamification:PerfectScoreBonusSparks` |
| Placement test finished | 20 | `Gamification:PlacementCompletedSparks` |
| Level-skip challenge passed | 25 | `Gamification:LevelSkipPassedSparks` |
| 7-day streak reward box | 50 | `Gamification:StreakMilestoneDays` / `…Sparks` |
| Game finished (at least 20 s of play, at most 10 paid games a day) | 3 | `Gamification:GameCompletedSparks` (see [Game sessions](#game-sessions-start-finish-history)) |

**Every award is idempotent**, and enforced as such rather than checked. `Gamification.SparkTransactions` has a filtered unique index on `(UserId, Reason, ReferenceKey)`, with the reference key identifying the thing that was finished (`quiz:106` for a quiz's first pass, `attempt:42` for a level-skip run, `lesson:5`, `game:812`). A quiz keyed on the quiz rather than on the attempt is what makes a retry worth nothing; an attempt that did not pass is reported with `EarnsSparks: false`, so it extends the streak and pays no Sparks. A replayed submit, a retried request or two instances racing all try to write the same row; exactly one wins and the rest are recognised as duplicates. A replayed activity does not advance the streak either: submitting the same attempt twice is not two days of learning, so the duplicate check runs **before** the wallet is touched.

**A reward can never fail what earned it.** `RecordActivityAsync` catches everything and reports `RewardOutcome.None`; the callers (`QuizAttemptService.AwardSubmissionRewardsAsync`, `LearningProgressService.GrantLessonRewardAsync`) wrap it again. The lesson or quiz result is already committed, and a gamification hiccup must not turn it into an error the child sees.

The outcome rides back in the `rewards` field of the submit and lesson-completion responses, so the reward bar animates without a second call.

### Streaks and streak freezes

The rule is `GamificationBL.Services.StreakRules` — pure arithmetic over dates, kept away from the database because everything easy to get subtly wrong about a streak (where the day boundary falls, what "missed" means, what a gap costs) lives there and nowhere else.

- A streak counts **days**, not sessions. `LearnerWallets.LastActivityOn` is a `DATE`, not a timestamp: storing the instant invited comparisons that made "yesterday" depend on the time of day.
- Back the next day → the streak grows. Back the same day → nothing changes.
- **Missed a day with a freeze in hand** → the freeze is spent automatically and the streak survives. Two missed days cost two freezes.
- **Missed more days than freezes held** → the streak restarts at 1, and the freezes are **not** taken. Spending them on a rescue that did not happen would be the one thing more discouraging than losing the streak.
- A clock skewed backwards never inflates a streak.

A freeze is never "used" by the child: it sits in the inventory and is spent by the system on their return. Holding is capped (`Gamification:MaxStreakFreezes`, default 2) — enough to survive a bad week, not enough to buy ten and disappear for ten days, which would make the streak stop measuring a habit at all.

### The shop

`Gamification.ShopItems` is seeded by `db/migrations/004_GamificationSchema.sql` and maintained by admins. Three kinds:

- **`StreakFreeze`** — the item the whole currency exists for.
- **`Avatar`** — cosmetics. Several owned, at most one worn per child; equipping takes the previous one off in the same save.
- **`Boost`** — a timed XP multiplier. **Buying it starts the clock**: a timed multiplier held unused in an inventory would only invite "why is my double XP gone?". It lives in `LearnerBoosts` rather than the inventory because it is a window in time, not a possession.

A purchase is one transaction: debit the wallet, write the ledger row, add the item. `CK_LearnerWallets_SparksBalance` (`>= 0`) means a balance can reach zero but never go below it whatever a bug in the purchase path does, and a concurrent purchase that loses on `RowVersion` is a 409 with nothing charged.

Purchases carry **no** reference key: buying two freezes is two purchases, not a replay of one.

### Game sessions (start, finish, history)

- **Purpose:** record each game a learner plays on the server — the history the AI recommendations read — and pay a finished game's Sparks within limits the server measures. Detail: [docs/features/game-sessions.md](features/game-sessions.md).
- **Actors:** any signed-in learner; the Tutoring recommendations (readers of the history).
- **Trigger / entry endpoint(s)** (`ElectroWorld/Controllers/Gamification/GamesController.cs` → `GamificationBL/Services/GameSessionService.cs`):
  - `POST /api/games/sessions` `{ gameType, mode?, concept? }` → 201
  - `POST /api/games/sessions/{sessionId}/finish` `{ scorePercentage? | correctAnswers?, totalQuestions? }` → 200
  - `GET /api/games/history?limit=` → 200
  - The intended loop: `GET /api/tutoring/game` recommends a game → start it with that `gameType`, `targetConcept` and mode → the child plays → finish.
- **Preconditions:** a valid token.
- **Flow — start (`GameSessionService.StartAsync`):**
  1. `gameType` must be one of the AI's game types (`AiGameTypes.All`: `matching`, `memory`, `sort`, `find_mistake`, `component_catch`, `circuit_builder`, `drag_drop`), any letter case; `mode` is `game` (default) or `practice`; `concept` at most 100 characters.
  2. **One game at a time**: every `InProgress` session of this learner becomes `Abandoned` (a bulk update; tracked copies are detached first so none can be finished from memory).
  3. Insert the session `InProgress` with `StartedAt` = the server's clock.
- **Flow — finish (`GameSessionService.FinishAsync`):**
  1. Load the session by `Id` **and** `UserId` (another learner's is a 404 like a missing one).
  2. Already `Finished` → return it with `noRewardReason: "AlreadyFinished"` and pay nothing.
  3. `Abandoned`, or open longer than `Gamification:GameSessionMaxMinutes` (120) → mark it `Abandoned` and answer 410.
  4. Resolve the score (`ResolveResult`): `scorePercentage` 0–100, or `correctAnswers` and `totalQuestions` (1–500, correct within 0…total) from which the percentage is computed (rounded half away from zero). Out-of-range values are a 400, never clamped.
  5. Set `Finished`, `FinishedAt`, the score and counts, and `DurationSeconds` from the server's clock.
  6. **Decide the reward and claim a paid slot, atomically per learner** (`FinishAndClaimSlotAsync`): in one transaction holding an exclusive application lock on this learner's game rewards (`sp_getapplock` on `Gamification.GameRewards:{userId}`, checked — a lock timeout fails the request rather than running the cap unlocked), decide (`RewardBlockerAsync`): played less than `Gamification:MinGameSecondsForReward` (20 s) → `TooShort`; already **paid** for `Gamification:MaxRewardedGamesPerDay` (10) finished games since UTC midnight (sessions with `SparksEarned > 0`) → `DailyCapReached`. With no blocker the slot is claimed by writing the configured reward into `SparksEarned` **with the save**, so the next finisher, waiting on the lock, counts this game as paid. The count used to be read before the save with no lock, so two games finished at the same moment both saw the last free slot and both paid.
  7. Save and commit. A concurrent finish of the same session loses on `RowVersion`, re-reads what the winner saved and answers `AlreadyFinished`.
  8. With no blocker, record the activity through `ILearningRewards.RecordActivityAsync` (`LearningActivityKind.GameCompleted`, reference key `game:{id}`), worth `Gamification:GameCompletedSparks` (3), and correct `SparksEarned` to what was actually paid (more with a streak milestone, 0 when the reward could not be granted — which hands the slot back); return the `rewards` block lessons and quizzes return.
- **Flow — sweep (`ElectroWorld/BackgroundJobs/GameSessionSweepWorker.cs` → `GamificationBL/Services/GameSessionMaintenanceService.SweepAsync`, at start-up and then every `Gamification:GameSessionSweepIntervalMinutes`, 60):**
  1. **Close stale sessions**: every session still `InProgress` past `Gamification:GameSessionMaxMinutes` becomes `Abandoned` — what starting another game or a late finish would have made it anyway. Without the sweep, a learner who never came back left it `InProgress` for ever, and their history showed it that way. Served by the filtered index `IX_GameSessions_InProgress_StartedAt` (migration 018).
  2. **Purge** sessions started more than `Gamification:GameSessionRetentionDays` (365) ago, oldest first (`IX_GameSessions_StartedAt`, migration 018); `0` keeps them for ever (logged at start-up). The Sparks a game paid live in the wallet ledger, keyed `game:{id}` with no foreign key, so deleting the session takes nothing from the learner.
  3. Both run in batches of 1000, at most 50 per step per run, and are safe on several instances at once; a failed run is logged and retried at the next tick.
- **Flow — history (`GetHistoryAsync`):** the learner's sessions, newest first, `limit` clamped to 1–100 (default 20), all statuses.
- **Business rules:**
  - **The server's clock decides, not the client's claims.** Play time is `FinishedAt − StartedAt` as measured here; the score is the app's report, stored as such, and nothing of value depends on it.
  - **Paid within limits, recorded regardless.** A game past either limit is still `Finished` and still counts as history; it just earns nothing. The daily cap counts only paid sessions, so a run of too-short games does not use it up.
  - **Paid once, and never past the cap.** The reward goes through the same idempotent ledger as every other activity (`UQ_SparkTransactions_UserId_Reason_ReferenceKey` on `game:{id}`), the session's `RowVersion` stops two concurrent finishes of one session both getting that far, and the per-learner lock stops two different sessions both taking the last paid slot of the day. Like every reward, it is granted after the session is committed and can never fail the finish.
  - A game that pays is a learning activity like a lesson or a quiz, so it also counts for the day's streak (`LearningRewardsService.GrantAsync` applies `StreakRules` to every granted activity); one that does not pay is not reported to the rewards at all.
  - An abandoned session can never be finished, so it can never pay.
- **Data:** `Gamification.GameSessions` (migration 009): `UserId` (no cross-module FK), `GameType`, `Mode`, `Concept`, `Status` (`InProgress` \| `Finished` \| `Abandoned`), `StartedAt`, `FinishedAt`, `ScorePercentage`, `CorrectAnswers`, `TotalQuestions`, `DurationSeconds`, `SparksEarned`, `RowVersion`. Migration 018 adds the sweep's indexes: `IX_GameSessions_InProgress_StartedAt` (filtered on `InProgress`) and `IX_GameSessions_StartedAt`.
- **Outcomes & failures:** 201 with the session on start; 200 with `{ session, rewards?, noRewardReason? }` on finish (`noRewardReason` `TooShort` \| `DailyCapReached` \| `AlreadyFinished`); 400 for an unknown game type or mode, a long concept, or an invalid result; 404 `"جلسة اللعب رقم {id} غير موجودة"` (game session not found); 410 `"جلسة اللعب رقم {id} انتهت صلاحيتها، ابدأ لعبة جديدة"` (the session expired, start a new game); 401 without a token. Bodies are the DTOs themselves; errors use the envelope.

---

## 8. Cross-cutting rules

### Request pipeline and authentication

- `ElectroWorld/Program.cs` runs, in order: `UseHttpsRedirection` → `ExceptionMiddleware` → `UseStaticFiles` (skipped for every path under `/uploads`) → `UseAuthentication` → `AiCallerMiddleware` (sets `Shared.Common.Ai.AiCaller` from the token's `sub` for the rest of the request, so the AI routing knows the learner; an anonymous request has none) → `UseAuthorization` → `UseOutputCache` → controllers and the hub `/hubs/learner`.
- JWT bearer authentication validates issuer, audience, lifetime and signing key. `MapInboundClaims = false`, so claim names stay exactly as `Shared/Users/JwtTokenGenerator` wrote them (`sub`, role, `authProvider`, `jti`).
- The user id always comes from the token's `sub` claim (`Shared/Users/ClaimsPrincipalExtensions.GetUserId`), never from a request body or query. A token without `sub` makes `GetUserId` throw `InvalidOperationException`, which becomes a 500.
- Role checks (`[Authorize(Roles = …)]`):

  | Who may call | Endpoints |
  |---|---|
  | Any admin (`AppRoles.AnyAdmin`: `Admin` or `UniversityAdmin`; university scope checked in the service) | Every Content write and the admin level list (`LevelsController`, `LessonsController` — bulk publish included —, `LessonContentsController`), `POST /api/content/media/images` (`MediaController`), the university structure (`AcademicsAdminController`), content import, resumable uploads and `GET /api/content/lessons/{id}/source` (`ImportsAdminController`), Google Drive folders (`DriveSourcesAdminController`); quizzes, questions and options (`QuizController`, `QuestionController`, `QuestionOptionController`, scoped through `IContentScope`; Standalone and Placement quizzes refuse a University admin inside the service, 403); the **reads** of categories and topics (`AssessmentCategoryController`, `AssessmentTopicController`). The university create/update/status/delete and admin-assignment actions refuse a University admin inside the service (403) |
  | Platform admin only (`Admin`) | Category and topic **writes**; `GET /api/tutoring/admin/status`, `/ai-spend` and `/ai-spend/monthly` (`TutoringAdminController`); everything under `/api/admin/circuit-lab` (`CircuitLabAdminController`); `GET /api/admin/users`, `PUT /api/admin/users/{userId}/account-type` and `GET …/account-type/history` (`AdminUsersController`) |
  | Child only | `GET /api/placement`, `POST /api/placement/start` (`PlacementController`); `GET /api/level-skip/{levelId}`, `POST /api/level-skip/{levelId}/start` (`LevelSkipController`) |
  | Any authenticated user | Everything else behind `[Authorize]`: Content reads, uploaded images `GET /uploads/...` (`ProtectedMediaController`, lesson images further gated per lesson), `/api/users/me`, `PUT /api/users/me/account-type` and the Pro-mode keys `/api/users/me/ai-keys` (`UserAiKeysController`; allowed accounts checked in the service), `PATCH /api/auth/age`, logout, the university catalogue `/api/academics/*` (gated to University Student accounts inside the service), quiz attempts, hints, lesson-quiz preview, topic statistics, tutoring (including a circuit attempt's outcome and deleting one's own history), gamification and games, the hub `/hubs/learner` |
  | Anonymous | `POST /api/auth/guest`, `register`, `login`, `google`, `refresh`, `forgot-password`, `verify-reset-otp`, `reset-password` |

### Response shapes

- **Users and Content** success and failure bodies use the envelope `{ success, message, data }` in camelCase (`ApiResponse` without `data` for e.g. logout). Their services return `Shared.Common.Results.Result`. The Content controllers and the newer Users endpoints map a failure **by its `Result.Code`** in one place (see [Result codes and HTTP status](#result-codes-and-http-status)); the older Users endpoints (`AuthController`, `GET`/`PUT /api/users/me`) still map a failure to a **fixed status per endpoint**, so some "not found" cases there are 400 (each process lists its exact status).
- **Tutoring and Gamification** success bodies, like Assessment's, are the DTO itself; their failures are thrown and come back as the envelope.
- **Assessment** success bodies are the DTO itself, not wrapped (`Ok(dto)` / `CreatedAtAction` in `QuizAttemptController`, `PlacementController`, `LessonQuizController`, `UserTopicStatController`, authoring controllers). Assessment failures are thrown and come back as the envelope with `data: null`.
- **Every failure envelope carries a machine-readable `code`** next to `message` (`ApiResponse.Code`; success bodies never have it, and a client that ignores it sees the old envelope). The one-argument `ApiResponse.Fail(message)` is marked `[Obsolete(error: true)]`, so a failure without a code no longer compiles. The values (`Shared.Common.Results.ResultCodes`): `Validation` (a plain 400), `Unauthorized` (401), `Forbidden` (403), `NotFound` (404), `Conflict` (409), `Gone` (410), `TooLarge` (413, a multipart import upload over `Import:MaxUploadMegabytes`) and `ServerError` (500); or, for a failure the client can act on, a **specific reason** in its place — `HasLearners` (learners started it: archive or hide instead), `Published` (it was published once: hide instead), `InUse` (other content still belongs to it). It is set by `ElectroWorld/Api/ResultResponses.CodeOf` for a service `Result` (the reason, else the category, else `Validation`), `ExceptionMiddleware.CodeFor` for a thrown exception (from the status it chose), `ElectroWorld/Api/ApiBehaviorConfiguration.cs` for model binding (`Validation`), the JWT events for 401 and 403, and explicitly by the controllers that map a failure to a fixed status (`AuthController`, `UsersController`: `Validation`, `Unauthorized` or `NotFound`). The dashboard reads it to offer "archive" or "hide" on a refused delete without parsing the Arabic message.
- **Model-binding 400s use the envelope too.** `AddUnifiedErrorEnvelope` (`ApiBehaviorConfiguration`) replaces ASP.NET Core's `ValidationProblemDetails` for malformed JSON, a missing multipart `file`, or a missing or `null` value for a non-nullable request field (every project enables nullable reference types, so e.g. `fullName`, `email`, `title`, `quizType`, `questionText`, `difficulty`, `answerText` are implicitly required; an empty string still passes and reaches the service). The message names the fields (`"بيانات الطلب غير صحيحة في الحقول: …"`, request data invalid in the fields: …), or says the body is not valid JSON (`"صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة"`); `code` is `Validation`.
- **401 / 403** use the envelope too, written by the JWT bearer events in `ElectroWorld/Program.cs`: `OnChallenge` answers 401 `"غير مصرح لك بالوصول"` (you are not authorized) with `code: Unauthorized` and `WWW-Authenticate: Bearer` (`Bearer error="invalid_token"` when a token was sent but failed); `OnForbidden` answers a role mismatch with 403 `"ليس لديك صلاحية"` (you do not have permission) and `code: Forbidden`. A 403 a **service** decides (a University admin on a Platform-admin-only action, `ForbiddenException`) carries its own message and `code: Forbidden`.
- **Not enveloped:** `ProtectedMediaController` answers a bare 404 for anything that is not one of our files, or not the caller's to see; a path that matches no route, such as a non-numeric id or a category id outside 1–255, is a 404 with an empty body.

### Error model

`ElectroWorld/Middleware/ExceptionMiddleware` catches every exception a service throws:

| Exception | Status | Client message | Typical use |
|---|---|---|---|
| `BusinessRuleException` (`Shared/Common/Exceptions`) | 400 | The exception's message | Well-formed request breaking a rule: inactive quiz, activation checks, retry refusals, option deletion refusals, placement or level-skip unavailable |
| `ArgumentException` (incl. `ArgumentNullException`) | 400 | The message, with the framework suffix ` (Parameter '…')` removed | Field validation: blank text, invalid type or difficulty, image without description, submit payload errors |
| `KeyNotFoundException` | 404 | The message | Missing quiz, question, option, category, topic, level or lesson; a lesson a learner may not see; a quiz, question or option outside a University admin's university; a missing **or another user's** attempt, tutoring dialogue or game session |
| `ForbiddenException` (`Shared/Common/Exceptions`) | 403 | The message | A University admin on a Platform-only quiz (`Standalone`, `Placement`) or its questions (`QuizAuthoringScope`) |
| `ConflictException` | 409 | The message | Lost races (submit, retry, hint press, unique indexes), active-slot conflicts, duplicate category or topic names, already placed, hint after submit, result before submit |
| `GoneException` | 410 | The message | Attempt expired or `Abandoned` (submit, result, hint); a tutoring dialogue gone idle; a game session abandoned or open too long |
| Anything else — including `InvalidOperationException`, EF Core `DbUpdateException`, database limits the services do not check (e.g. `FullName` > 150, `Title` > 200, `MediaUrl` > 500, a unique-index violation) | 500 | Always `"حدث خطأ داخلي في الخادم"` (internal server error) | Unexpected faults; internal EF Core/framework text never leaks |

Further rules (`ExceptionMiddleware.InvokeAsync`):

- The body is the envelope with `data: null` and `code` from the status: `Validation` (400), `NotFound`, `Forbidden`, `Conflict`, `Gone`, `ServerError` (500).
- A request aborted by the client (`OperationCanceledException` with `RequestAborted` set) is logged at Information and nothing is written.
- 5xx are logged at Error with the exception; 4xx at Warning with the message.
- If the response has already started, the exception is rethrown instead of writing a body.
- Business rules throw `BusinessRuleException`, never `InvalidOperationException`; the authoring services are pinned by `AuthoringServicesExceptionTests`.
- Image upload refusals are thrown by `LocalImageStorageService` as `InvalidOperationException` and caught by `MediaController`, which answers 400 with the message; they never reach the middleware.
- AI provider failures never become HTTP errors; every AI call is wrapped and the flow degrades (`QuizAttemptService.SubmitAsync`, `HintService.TryGenerateAsync`, `EssayEvaluationService`).

### Result codes and HTTP status

Services that return `Shared.Common.Results.Result` give a failure an optional code (`ResultCodes`): `NotFound`, `Conflict` or `Forbidden`. `ElectroWorld/Api/ResultResponses.cs` turns it into a status in one place, so "another university's chapter" is the same 404 on every endpoint that uses it rather than whatever each controller happened to pick:

| `Result.Code` | Status | Typical use |
|---|---|---|
| `NotFound` | 404 | A missing id, **or one outside the caller's university** (see [Admin scope: 404, never 403](#admin-scope-404-never-403)); a draft or hidden lesson asked for by a learner |
| `Conflict` | 409 | A name, code or kind already used; a delete or status change that would strand students (archive instead); a different account type already chosen, or one changed by another request at the same moment; an archived university closed to new content; an import edit outside `ReadyForReview`, a second approval or a quiz retry before approval; a resumable-upload chunk at the wrong offset; a Drive folder already connected or not configured; a learner's sixth AI key; a lost race |
| `Forbidden` | 403 | A University admin on a Platform-admin-only action; a non-university account on `/api/academics/*`; an account that may not use its own AI keys; a Google account that does not own the Drive folder |
| none | 400 | Validation and business rules |

**A specific reason next to the code** (`Result.Reason`, `Result.Failure(message, code, reason)`): `Code` still decides the status, and the envelope's `code` field carries the reason in its place — `HasLearners`, `Published` or `InUse` on a 409 that names the alternative (archive, hide, or remove what is under it first), e.g. deleting a lesson that was ever published (`Published`) or that learners started (`HasLearners`) in `LessonService.DeleteAsync`. Otherwise the envelope's `code` is the category, and `Validation` for a failure with no code (see [Response shapes](#response-shapes)).

`this.From(result, message)` answers 200 with the envelope (and the message) on success; `this.Failure(result)` writes the failure. Used by `LevelsController`, `LessonsController`, `LessonContentsController`, `ChaptersController`, `AcademicsController`, `AcademicsAdminController`, `ImportsAdminController`, `DriveSourcesAdminController`, `UserAiKeysController`, `AdminUsersController`, the circuit-lab admin and outcome endpoints; `UsersController.ChooseAccountType` maps the same codes by hand. A failure without a message is `"تعذّر تنفيذ الطلب"` (the request could not be carried out).

### Ownership and privacy

- **404, never 403, for another user's records.** Attempt get, result, submit, retry (`previousAttemptId`) and hint filter by `Id AND UserId` and throw exactly the message a nonexistent id produces, `"المحاولة رقم {id} غير موجودة"` (attempt {id} not found) (`QuizAttemptService.GetByIdAsync`, `GetResultAsync`, `GradeAndCommitAsync`, `StartRetryAttemptAsync`; `HintService.RequestHintAsync`). A response never confirms that someone else's id exists. 403 comes only from role restrictions.
- Profile (`/api/users/me`), age and topic statistics always act on the caller's own row, identified by the token.
- Credentials are never stored in plain text: passwords as BCrypt hashes, refresh tokens, OTPs and reset tokens as SHA-256 hashes (`AuthService`); learners' own AI keys encrypted with ASP.NET Data Protection and never returned by any endpoint (`UserAiKeyService`, [Pro mode](#pro-mode-a-learners-own-ai-keys)).
- A learner can delete what tutoring stored about them at any time, before the retention purge would (`DELETE /api/tutoring/conversations/{id}`, `DELETE /api/tutoring/history`, [6.6](#66-conversation-history-list-and-transcript)).
- Assessment learns only the learner's **age** from Users (`ILearnerProfile`), never name, email or provider.
- The AI never receives a user, attempt or account id, or an image URL (`HintRequest`, `GenerateHintsRequest`, `EssayEvaluationRequest`, `AiRequestBuilder.BuildImageAsync`). Essay items are sent with opaque `itemId`s ("1", "2"…), and one essay request never mixes two children's answers.

### Admin scope: 404, never 403

The rule of [Ownership and privacy](#ownership-and-privacy) — a response never confirms that someone else's id exists — applies to admins too. A University admin "cannot see or edit anything outside their university, even if they know the link", and telling them an id exists elsewhere would already be seeing outside it. So:

- Every admin read or write that names an id resolves its university through `ContentBL/Services/ContentAccess.cs` (see [Admin scope (ContentAccess)](#admin-scope-contentaccess)), and a refusal is the **same 404, with the same message, as a missing row** — on the level, lesson, lesson-content, university-structure, import and Drive-folder endpoints alike, and on the quiz, question and option endpoints, which ask Content over `Shared/Content/IContentScope` ([Quiz authoring scope](#quiz-authoring-scope-for-university-admins)).
- A lesson's **image** follows the lesson: outside the caller's scope and invisible to them as a learner, it is the same empty 404 as a missing file ([Protected media](#protected-media-serving-uploads-behind-login)).
- Learner reads by such an admin answer with the learner view: drafts outside their scope are as invisible to them as to a child.
- The scope comes from the database on every request (`IAdminDirectory.GetManagedUniversityIdsAsync`), so a removed University admin with a still-valid token manages nothing.
- **403 is reserved** for what the role itself does not allow: the endpoint's `[Authorize(Roles = …)]` check, the Platform-admin-only university actions, Standalone and Placement quizzes for a University admin, and the university catalogue for accounts that are not University Students.
- The same pattern protects learners' own records: tutoring dialogues, circuit attempts, game sessions and Pro-mode keys are filtered by `Id AND UserId` and answer 404 for another learner's id (`TutorService.GetConversationAsync`, `TutoringHistoryService.DeleteConversationAsync`, `CircuitAttemptLog.RecordOutcomeAsync`, `GameSessionService.FinishAsync`, `UserAiKeyService`).
- Scheduled work done on an admin's behalf re-reads their authority each time: a Drive folder's automatic sync stops (status `Error`) once its connecting admin no longer administers it (`ContentAccess.StillAdministersAsync`).

### What a child never sees

- **The answer key:** child-facing question and option DTOs never carry `IsCorrect` or `CorrectOptionId` (`LocalizedQuestionRow.ToDto`; pinned by `SubmitLifecycleModelTests.ChildFacingDtos_NeverCarryTheAnswerKeyOrAdminMetadata`). AI hints are rejected when they reveal the correct option (`HintSafety.RevealsAnswer`, `HintSafety.IsTooSimilar`).
- **Image descriptions and admin metadata:** `ImageDescription` and `IsActive` appear only in `AdminQuestionResponseDto` / `AdminQuestionOptionResponseDto`.
- **Essay grading internals:** `essayResults[]` carries only `questionId`, `status`, `maxPoints`, and `awardedPoints`/`feedback` when Graded. No grader, `AiOutcome`, confidence or AI `reason` (the reason is logged, truncated to 200 characters, never stored).
- **Draft content:** a draft or hidden lesson, an archived chapter they never started, a Draft subject or reference, and everything in a suspended or archived university are invisible to a learner in every read, counter, lock and progress write (`ContentDA/Queries/LearnerVisibility.cs`); such a lesson's quiz answers 404 exactly like a missing lesson, and its images are a 404 too (`LessonMediaAccess`).
- **The books themselves:** import originals are never served under `/uploads`; a learner sees the extracted lessons only. Uploaded images need a token (`ProtectedMediaController`).

### Localization

- Supported content languages are `en` and `ar`; the default is `ar` (`AssessmentBL/Services/Constants/ContentLanguages`).
- Assessment endpoints resolve the language as: explicit `?language=` → highest-weighted supported `Accept-Language` entry → `ar` (`ContentLanguageRequestExtensions.ResolveContentLanguage`, `ContentLanguages.Normalize`). An unsupported value becomes `ar`; a bad language never fails a request.
- Quiz, question, option, topic and category text falls back field by field: requested language → `en` → the base column (`LocalizedQuestionQuery.Project`, `QuizService.GetForLessonAsync`, `AiRequestBuilder.LoadTopicNamesAsync`, `UserTopicStatService.LoadTopicsAsync`). `languageFallbackApplied` is `true` when a question or option in the response (or, for the lesson preview, the quiz itself) has no translation row in the requested language. Topic and category names never affect the flag, and the progress map has no such flag.
- The progress map (`GET /api/user-topic-stats`, `GET /api/user-topic-stats/{topicId}`) is localized the same way. Its `message` texts are written in the code in both languages (`TopicProgress`): English when the resolved language is `en`, Arabic otherwise.
- The admin category and topic endpoints are not localized: they return the base columns plus every translation.
- Essay answers store the submit language (`QuizAttemptEssayAnswers.LanguageCode`); the AI is asked for feedback in that language. Hints are stored per language; previous hints sent to the AI as context are same-language only; Hint-button levels are counted across all languages.
- Users and Content endpoints take no language parameter. All user-facing messages (success and error) are Arabic strings in the code, except the progress-map messages above.

### Concurrency and idempotency

| Situation | Protection | Client sees |
|---|---|---|
| Double submit of an attempt | `QuizAttempts.RowVersion` (InProgress → Completed exactly once); a `Completed` attempt replays its saved result | 200 with the same result; nothing re-graded, re-counted or re-sent to the AI |
| Submit racing another submit, the sweeper, or a shared stats row | `RowVersion` conflicts, deadlock-victim detection, unique indexes on mistakes, essay answers and placements; status re-read (`QuizAttemptService.IsLostSubmissionRace`) | 200 replay, 410, 409 already placed, or 409 concurrent request (nothing saved, retry) |
| Two attempts creating the same stats row | `UQ_UserTopicStats_UserId_TopicId_Difficulty` + `RowVersion` | 409, nothing saved |
| Dropped connection during submit | The commit runs with `CancellationToken.None`; AI work uses its own budget | Result recoverable with `GET …/result` |
| Two retries of the same attempt | Filtered unique index `UQ_QuizAttempts_PreviousAttemptId` | 409 |
| Two Hint-button presses for the same question at once, in any language (both computed the same level) | Filtered unique index `UQ_QuestionHints_AttemptId_QuestionId_AttemptNumber` (migration 002), caught in `HintService.SaveAsync` | 409 for one press; the other keeps the level. Nothing saved, no level used |
| Two hints saved with the same sequence number in one language | `UQ_QuestionHints_AttemptId_QuestionId_Language_Sequence`, caught in `HintService.SaveAsync` | 409, nothing saved |
| Two admins creating a category or topic with the same name, or two category creates picking the same id | `UQ_Categories_Name`, `UQ_Topics_Name`, `PK_Categories` (`CategoryService`, `TopicService`) | 409 on the pre-check or when lost as a race |
| Two app instances grading the same essay | Atomic claim UPDATE; conditional save while the claim is held (`EssayEvaluationService`) | — |
| Sweeper on several instances | Idempotent batched `UPDATE … WHERE Status = 'InProgress'` | — |
| Two admins publishing a quiz into the same slot | `UQ_Quizzes_OneActivePlacement`, `UQ_Quizzes_OneActiveLessonQuizPerLesson`, `UQ_Quizzes_OneActiveLevelSkipPerLevel`. Publishing normally **swaps** (the incumbent is retired in the same transaction), so this only bites when two admins publish at the same instant | 409, retry succeeds |
| A learner pressing "Start" twice on the same quiz | `UQ_QuizAttempts_OneInProgressPerUserQuiz` (filtered on `InProgress`); the loser resumes the winner's attempt | 201 with `resumed: true` |
| Two rewards for the same finished lesson or attempt | `UQ_SparkTransactions_UserId_Reason_ReferenceKey` (filtered on a non-null key) | Silently recognised as a duplicate; nothing granted twice |
| Two purchases spending the same Sparks | `LearnerWallets.RowVersion` | 409, nothing charged |
| Moving a question's correct answer | One transaction clears the old and sets the new, so `UQ_QuestionOptions_OneCorrectPerQuestion` never sees two | 409 only when lost as a race |
| Two admins taking a question DisplayOrder or a second correct option | `UQ_Questions_QuizId_DisplayOrder`, option unique indexes | 400 on pre-check, 409 when lost as a race |
| One placement per learner and per attempt | `UQ_UserPlacements_UserId`, `UQ_UserPlacements_QuizAttemptId` | 409 |
| Two first choices of the account type at once (two taps, two devices) | Conditional update `WHERE AccountType IS NULL` (`LearnerAccountService.ChooseAsync`) | One wins; the other gets 200 if it chose the same type, 409 otherwise |
| Two saves of a student's academic profile or subject choice at once | `PK_LearnerAcademicProfiles` (one per user), `UQ_LearnerEnrollments_UserId_TrackId` and `UQ_LearnerEnrollments_OneCurrentPerUser`; `DbUpdateException` caught (`AcademicCatalogService`) | 409, nothing saved, retry succeeds |
| Two API instances picking the same queued import | Conditional claim `UPDATE … WHERE Status = 'Queued'` (`ImportProcessor.ProcessNextAsync`) | — |
| An import cancelled while it is being read | The cancel changes the job's `RowVersion`; the processor's save fails and its result is discarded | The cancellation stands |
| Two approvals of the same import | `ImportJobs.RowVersion`, claimed first inside the approval transaction (`ImportApprover`) | 409 for the second; nothing created twice |
| Two finishes of the same game session | `GameSessions.RowVersion`; reward keyed `game:{id}` | The second gets `AlreadyFinished`; Sparks paid once |
| Two instances flushing AI spend for the same day, provider, feature and model | `MERGE … WITH (HOLDLOCK)` per key, one transaction per batch (`AiSpendStore.AddAsync`) | — both land; a failed batch rolls back and is retried whole |
| Two instances rolling old AI spend up into months | One transaction holding `sp_getapplock` on `Tutoring.AiSpendRollup` (`AiSpendStore.RollUpOldDailyRowsAsync`) | — daily rows are counted once, or not at all |
| Two games of one learner finished at the same moment, with one paid slot left today | One transaction holding `sp_getapplock` on `Gamification.GameRewards:{userId}`: the day's paid count is read and the slot claimed (`SparksEarned` written) with the save (`GameSessionService.FinishAndClaimSlotAsync`) | One is paid, the other `DailyCapReached` |
| A Platform admin changing an account type while another request changes it | Conditional update on the type read, history row in the same transaction (`AccountTypeWriter.TryWriteAsync`) | 409 for the loser, nothing written |
| Two retries of an import's quiz step | Filtered unique index `UQ_Quizzes_ImportKey` (migration 014); the loser returns the winner's quiz (`ImportedQuestionWriter`) | — one quiz per lesson and import |
| Two chunks for the same offset of a resumable upload | Conditional update `WHERE ReceivedBytes = offset AND Status = 'Open'` (`ImportUploadService.WriteChunkAsync`) | 409 for the second; nothing counted twice |
| Two completes of the same resumable upload | Atomic claim `Open` → `Complete` before the import is created, reopened if the create fails (`ImportUploadService.CompleteAsync`) | 409 for the second; one import |
| A manual and an automatic quiz retry of the same import at once | `ImportJobs.RowVersion`; `DbUpdateConcurrencyException` caught (`ImportService.RetryQuizzesAsync`) | 409, retry later; the import key still prevents a duplicate quiz |
| Two imports of the same Drive folder | `DriveSourceService.ImportInProgressAsync` before creating one (manual and scheduled) | 409 for the manual one; the scheduled sync skips the folder |
| Two admins (or an admin and the scheduled sync) saving a Drive folder | `DriveSources.RowVersion`; `DbUpdateConcurrencyException` caught (`DriveSourceService.UpdateAsync`) | 409, nothing saved |
| Two instances fetching the same Drive import | Conditional claim stamping `ProcessingStartedAt` (`DriveFetcher.FetchNextAsync`) | — |
| Two admins connecting the same Drive folder | Filtered unique index `UQ_DriveSources_FolderId_Active` plus a pre-check (`DriveSourceService.ConnectAsync`) | 409 `"الفولدر ده متوصّل بالفعل"` |
| Two simulators reporting the same unknown circuit code | `MERGE … WITH (HOLDLOCK)` per (code, client version) (`UnknownCircuitCodeLog`) | — both counted |
| A learner mapping two keys to one AI task | Primary key `(UserId, Task)` on `Users.UserAiTaskRoutes`; the task is taken from the old key first (`UserAiKeyService`) | — one key per task |

---

### AI call budgets

Every AI endpoint is authenticated, takes free text and costs money per call. That
combination has one obvious abuse: a loop. There is no cheaper denial-of-service
against a model-backed product than a script on its most expensive endpoint, and the
victim is not the server — it is the bill, and then every other learner the provider
throttles.

`AiUsageGuard` claims one unit of budget **before** the provider is called, under the
counter row's `RowVersion`. Counting afterwards leaves the window open: a hundred
concurrent requests all pass one "have you used too much?" check and all spend.

Two windows, because they stop different things:

* **Per minute** — a child cannot ask six real questions in a minute; something
  automating the endpoint can.
* **Per day** — sustained abuse that stays under the burst limit.

Three further decisions:

* **A failed call is never refunded.** A call that reached the provider cost money
  whether or not the answer was usable, and a guard that refunds failures is a guard an
  attacker can hold open by failing.
* **An unclaimable budget fails CLOSED.** After a few concurrency conflicts the call is
  refused, because an unclaimable budget must not become an unlimited one.
* **Refusals are capped too.** A learner who keeps tripping the safety filter is closed
  out for the day: one refusal is exploring, thirty is testing it, and the answer is to
  stop paying for refusals. The refusals are **counted, never transcribed** — the number
  is the signal, and storing what a child tried to ask in order to detect that they
  tried would be a worse liability than the problem it detects.

One row per (learner, feature): the windows roll over in place, so the table never
grows with traffic.

### Sending data to a third party

**Who receives what.** Since the routing per audience (2026-10-06), learner data can reach four kinds of outside service, and which one depends on who the learner is:

| Recipient | When | What it receives |
|---|---|---|
| The FastAPI service | **Children only** — first on their route for tutoring, hints and essays | The request contracts below: a per-purpose pseudonym, age capped at 6–14, learning level, topic names, lesson titles, the child's question or answer text, a hint or essay request's question, options, correct answer and image descriptions (image bytes only with `Assessment:AiSendImageContent`) |
| **Google (Gemini)**, with the platform's key | **Every AI call of a university student** (it is their only platform path), and a **child's** call whenever the FastAPI path failed, timed out, was skipped by its open breaker, or gave an unusable assessment answer; also the content import's OCR and generated questions | The prompt the direct path builds ([6.5](#65-prompts-and-rules-engineering)): the guardrails, the audience profile, the learner's **real age** and learning level, the admin-written lesson material, the learner's own words (question, answer, essay), a hint or essay request's question, options and correct answer, image descriptions (and bytes when enabled); for the import, **page images of scanned pages** and **chapter text** of the books an admin uploaded. No user id, name or email — not even the pseudonym: the direct prompts do not carry it |
| **Anthropic (Claude)**, with the platform's key | Only where an operator lists `Direct` in `Ai:Routing:Child`, and as the import's second provider | The same direct prompt or import content |
| **The provider a learner chose** (Anthropic, OpenAI or Google), with **the learner's own key** | Pro mode: the tasks the learner mapped to their key, tried first | The same direct prompt, sent **under the learner's own account** with that provider; the learner opted in by adding the key, and the data goes where their key's account terms say |
| **Google Drive**, as the platform's service account (read-only) | An admin connected a folder | Nothing about learners. The platform sends folder and file ids and query parameters, and **reads** the admin's files; the admin's Google ID token is validated locally (against Google's published signing keys) and never forwarded or stored |

What none of them receives: a real user id, name, email, account id, attempt id, or a server path or image URL (the FastAPI requests carry a pseudonym; the direct prompts no identifier at all). Every outside URL must be https (loopback excepted), refused rather than warned about (`AiUrls.Validate`, `ResolveTutorBaseUrl`), and no prompt, reply, key or token is ever logged — only feature names, model ids, token counts, stop reasons, sizes and status codes.

The rest of this section is about the FastAPI tutoring service, where the learner id question arises. Two rules govern what reaches it.

**No real user id, ever.** Its `learner_id` field would naturally take
`Users.Users.Id`, which would hand a vendor a permanent, global handle on one child:
every question, every wrong answer and every project they ever ask about, joinable
across features and across time, and joinable with our own database if the two ever
met. A child's curiosity must not become someone else's dataset.

`HmacLearnerPseudonym` sends an HMAC-SHA256 of the user id under the JWT secret,
**scoped by purpose**:

| Property | Why |
|---|---|
| Opaque | Cannot be reversed into a user id. |
| Unlinkable across purposes | The circuit-hints scope and the game scope give different ids for the same child, so the vendor cannot join them. |
| Stable within a purpose | The service still gets the continuity it needs. |
| Revocable | Rotating the key orphans every id ever sent. |

HMAC rather than a plain hash, because a bare SHA-256 of a GUID is brute-forceable:
the input space is a *known format*, and anyone holding our user ids could confirm a
match. The scope is part of the MESSAGE, not a suffix on the output — that is what
makes the ids unlinkable rather than merely different-looking.

**No more of the learner than the feature needs.** Age (the schema requires 6–14, so a 15-year-old Child account travels as 14: `Shared/Tutoring/AiPayloadLimits.MaxAge`),
learning level, topic names, lesson titles. No name, no email, no account id, no
media URLs — the last because the service does not read them and our paths are
server-relative, so sending them would leak our layout for nothing.

Transport is https, enforced by **refusing** a plain-http base URL rather than warning
about one (loopback excepted, which is how it runs locally). No payload is ever
logged: only sizes, status codes and field names.

### Background work and real-time updates

**What moved off the request thread.** A submission used to run its optional AI work inline, inside a 15-second budget: hints for the wrong answers, then essay grading with whatever time was left. The child therefore waited on an AI call for a score that had already been committed **before the AI was asked at all**. Nothing in that phase can change the score or fail the request, which is precisely why it does not belong there.

**Now:** `QuizAttemptService.SubmitAsync` commits, grants the rewards, hands an `AttemptFollowUp` to `IAttemptFollowUpQueue` and returns. `AttemptFollowUpWorker` picks it up on its own scope and calls `RunFollowUpAsync`, which generates and saves the hints, then evaluates the essays, each under its own budget so one unresponsive call cannot stall every attempt behind it.

**The queue is bounded** (`AttemptFollowUpQueue`, capacity 1024, `DropOldest`). An unbounded queue would answer a burst by growing until the process died. Dropping follow-up work is survivable **by design**: the essays stay `Pending` for `EssayEvaluationWorker` to find, and a missing hint is reported honestly as `hintsStatus: "Unavailable"`. Nothing a submission committed is ever at risk. Enqueuing never blocks and never throws, because the caller is a request thread holding a committed result.

**The hosted services.** Registered in `ElectroWorld/Program.cs` in this order (hosted services start in registration order), plus one from `AIIntegration/DependencyInjection.cs`. Every periodic worker creates its own DI scope per run, logs a failed run and tries again at the next tick — none can stop the host.

| Worker | Kind | What it does | Schedule |
|---|---|---|---|
| `ProtectedMediaMigrator` | one-time `IHostedService` | Moves files left under `wwwroot/uploads` into the private media root, never overwriting (see [Protected media](#protected-media-serving-uploads-behind-login)). Registered **first**, so it runs before the others start | at start-up |
| `AttemptFollowUpWorker` | queue consumer | Runs a submitted attempt's hints and essay grading off the request thread (below), inside `AiCaller.Begin(learner)` so the AI routing knows whose attempt it is | as attempts arrive |
| `AbandonedQuizAttemptSweeper` | periodic | Moves expired InProgress attempts to Abandoned | `Assessment:AbandonedAttemptSweepIntervalMinutes` |
| `EssayEvaluationWorker` | periodic | Grades Pending essays the submission could not, and closes the ones that have waited too long (see *AI essay grading lifecycle*) | `Assessment:EssayEvaluationIntervalMinutes` |
| `AiSpendFlushWorker` | periodic | Writes the in-memory AI spend totals to `Tutoring.AiSpend`, and once more on shutdown (see [6.8](#68-ai-spend-recording-flushing-and-the-report)) | `Tutoring:AiSpendFlushSeconds` |
| `TutoringRetentionWorker` | periodic | Retires idle dialogues; purges transcripts, circuit attempts and stale unknown-code counters past retention (see [6.7](#67-transcript-and-circuit-attempt-retention)); then rolls daily AI spend older than `Tutoring:AiSpendDailyRetentionMonths` up into monthly rows ([6.8](#68-ai-spend-recording-flushing-and-the-report)) | at start-up, then `Tutoring:RetentionSweepIntervalMinutes` |
| `GameSessionSweepWorker` | periodic | Closes game sessions left `InProgress` past `Gamification:GameSessionMaxMinutes` (→ `Abandoned`) and purges sessions older than `Gamification:GameSessionRetentionDays` (`GamificationBL/Services/GameSessionMaintenanceService.cs`; see [Game sessions](#game-sessions-start-finish-history)) | at start-up, then `Gamification:GameSessionSweepIntervalMinutes` |
| `ImportProcessingWorker` | periodic | Each tick, until no work is left: fetch one `Fetching` Drive import (`DriveFetcher.FetchNextAsync`), then requeue stuck jobs and read one queued import (`ImportProcessor.ProcessNextAsync`, auto-approving a Drive sync's import); then retry failed quiz steps (`ImportProcessor.RetryFailedQuizzesAsync`, up to 5 jobs) and expire abandoned resumable uploads (`ImportUploadService.ExpireAsync`, up to 100). Off when `Import:ProcessInBackground` is false (see [Content import](#content-import-pdf-zip-or-folder--drafts)) | at start-up, then `Import:ProcessingIntervalSeconds` |
| `DriveSyncWorker` | periodic | Runs the scheduled Drive checks (`DriveSourceService.RunDueSyncsAsync`): up to 20 due folders per run, re-checking the connecting admin's rights, importing for automatic folders and sending `driveChangesDetected` for the daily notification. Not started when `GoogleDrive:Enabled` is false (see [Google Drive folders](#google-drive-folders-connect-check-import-sync)) | at start-up, then hourly (a folder is due every `GoogleDrive:SyncIntervalHours`) |
| `AiRoutingStartupValidator` (AIIntegration) | one-time `IHostedService` | Logs the resolved route of each audience and whether failover is on; an **error** for every `Ai:Routing` entry the audience policy dropped and for a route left with no provider; a **warning** when Gemini has no key (no platform AI for university students, no fallback for children) and when no tutoring, hint or essay path is configured. It only logs (see [6.1](#61-routes-per-audience-behind-one-interface)) | at start-up |

**The hub.** `/hubs/learner` (SignalR, authenticated) exists so the app does not have to poll. It is **one-way** — it sends, never receives — and every message names the REST endpoint that returns the same information:

| Message | Payload | Endpoint it names |
|---|---|---|
| `hintsReady` | `attemptId`, `hintsStatus` | `GET /api/quiz-attempts/{id}/retry-questions` |
| `essaysGraded` | `attemptId`, `gradedCount`, `pendingCount` | `GET /api/quiz-attempts/{id}/result` |
| `rewardsChanged` | balance, Sparks earned, streak, freezes | `GET /api/gamification/me` — sent by `LearningRewardsService` after **any** grant that paid or spent something (Sparks, or a freeze spent on the streak), whatever triggered it — a lesson, a quiz, a game, or background work such as an essay graded later — so the learner's other screens and devices update; never allowed to fail the reward |
| `importStatusChanged` | `importId`, `status`, `error` | `GET /api/admin/imports/{id}` — sent to the admin who created the import (for a scheduled Drive sync, the folder's connecting admin): when a Drive fetch ends (`Queued` or `Failed`, `DriveFetcher`), when reading ends (`ReadyForReview` or `Failed`, `ImportProcessor`), and after an automatic approval (`Approved`, or `ReadyForReview` with the error) → `ILearnerNotifier.ImportStatusChangedAsync` |
| `driveChangesDetected` | `sourceId`, `folderName`, `pendingChanges` | `POST /api/admin/drive-sources/{sourceId}/check` — sent to the admin who connected a folder whose **daily notification** is on, when the scheduled check finds new or changed files, no import of it is in progress, and none was sent in the last 20 hours (`DriveSourceService.RunDueSyncsAsync` → `DriveChangeNotifier` → `ILearnerNotifier.DriveChangesDetectedAsync`). An automatic folder imports instead of notifying |

Connections join a group named after the caller's own user id, taken from the token: a client cannot ask to listen to somebody else. Because a browser WebSocket handshake cannot send an `Authorization` header, the JWT handler also accepts `?access_token=` — **for the `/hubs` path only**, since a token in a URL elsewhere would end up in logs and proxy history.

Delivery is best-effort and `ILearnerNotifier` implementations never throw: a failed push costs a notification, never the work it was announcing. A client that ignores the hub entirely still works.

### Response caching

ASP.NET Core output caching, applied **per endpoint** and never globally (`ElectroWorld/Api/ResponseCachingPolicies.cs`):

| Policy | Duration | Varies by | Applied to |
|---|---|---|---|
| `PublicContent` | 60 s | `Accept-Language`; query `language`, `levelId`, `lessonId`, `isActive`, `pageNumber`, `pageSize`, `quizType` | Levels list and detail, `GET /api/quizzes/for-level/{id}` |
| `PerLearner` | 15 s | `Authorization`, `Accept-Language`, query `language` | `GET /api/gamification/me`, `GET /api/gamification/shop`, `GET /api/quizzes/for-lesson/{id}` |

Two rules make this safe:

- **`UseOutputCache()` runs after `UseAuthentication()`**, so a cached body can never be served to a request that was not entitled to it.
- **Only responses that are the same for everyone are cached publicly.** Anything that depends on who is asking — attempts, results, the progress map, placement — is not cached at all. A cache keyed on the URL alone would serve one child another child's answers, which is why these policies are opt-in per endpoint rather than a default with exceptions. That is also why the publicly cached level list and level detail use the **shared** learner view (`LearnerVisibility.VisibleToLearners`): they leave every archived chapter out for everyone, even for a learner who started one, while the per-learner reads (chapter map, lesson lists, lesson detail) show that learner their started archived chapters ([Learner visibility](#learner-visibility-one-definition)). The lesson-quiz header is cached **per learner**, because it answers with that learner's padlock (`ILessonUnlockGate`) as well as the lesson's own publication (`ILessonAvailability.IsPublishedAsync`).

The cost is that an admin's catalogue edit can take up to a minute to appear. That is the deliberate trade for reads that are identical for everyone and get hit by a whole class opening the app at once.

### Database migrations 008–012

SQL scripts in `db/migrations`, run in order with `sqlcmd -b`. Every one is guarded step by step (safe to re-run), runs each part in one transaction (`XACT_ABORT ON`), touches only its own module's schema, and keeps cross-module references as plain columns with no foreign key.

| Migration | Schema | What it adds | Read about it in |
|---|---|---|---|
| `008_ai_spend_circuit_attempts_retention.sql` | `Tutoring` | `AiSpend` (running totals per UTC day, provider, feature and model; no learner column), `CircuitAttempts` (catalogue codes only), and the index the transcript purge seeks on | [6.7](#67-transcript-and-circuit-attempt-retention), [6.8](#68-ai-spend-recording-flushing-and-the-report), [6.9](#69-circuit-hints-the-error-catalogue-and-circuit-attempts) |
| `009_game_sessions.sql` | `Gamification` | `GameSessions` (status `InProgress` \| `Finished` \| `Abandoned`, server-measured duration, `SparksEarned`, `RowVersion`) | [Game sessions](#game-sessions-start-finish-history) |
| `010_account_type_and_university_admins.sql` | `Users` | `Users.AccountType` (NULL for every existing user, on purpose), `AccountTypeChosenAt`, `AccountTypeSetByUserId`, `CK_Users_AccountType`; the role CHECK recreated as `CK_Users_Role` with `UniversityAdmin`; `UniversityAdminAssignments` | [Choosing the account type](#choosing-the-account-type-once), [University admins](#university-admins-assignment-and-removal) |
| `011_university_structure.sql` | `LearningContent` | `Universities`, `Faculties`, `StudyYears`, `Departments`; subjects as Tracks placed in the structure, with a status; `References` and `SubjectReferences`; `Lessons.ReferenceId`, `Status`, `PublishedAt` and `slides` as a source; level archive; chapter completion by a reference; `LearnerAcademicProfiles` and `LearnerEnrollments.ReferenceId`. Existing tracks become Published with no university and existing lessons get the status their `IsPublished` already said, so nothing existing changes meaning | [University structure administration](#university-structure-administration), [Learner visibility](#learner-visibility-one-definition) |
| `012_content_import.sql` | `LearningContent` | `ImportJobs`, `ImportFiles`, `ImportPages`, `ImportChapters`, `ImportQuestions`; `Lessons.SourceFileId / SourceStartPage / SourceEndPage` and `LessonContents.SourceFileId / SourcePage` | [Content import](#content-import-pdf-zip-or-folder--drafts) |

### Database migrations 013–018

The same conventions as 008–012: guarded steps, one transaction per part (`XACT_ABORT ON`), `sqlcmd -b`, no cross-module foreign key. Each script's header says why it exists.

| Migration | Schema | What it adds | Read about it in |
|---|---|---|---|
| `013_account_type_audit_and_transitions.sql` | `Users` (+ one DML statement on `LearningContent`) | `Users.AccountTypeChanges` — one row per account-type change, written in the same transaction as the change; an override must carry its reason (`CK_AccountTypeChanges_Reason`); a backfilled row for every account that already had a type. The one-time enrolment transition: a current enrolment of the other learner type stops being current (the only statement spanning two schemas, DML only). `IX_Users_CreatedAt` for the admin's user list | [Choosing the account type](#choosing-the-account-type-once), [Account type history](#account-type-history-and-the-user-list-platform-admin) |
| `014_assessment_university_scope.sql` | `Assessment` | **No schema change for the scope** (Content answers who owns a lesson at run time). `Quizzes.ImportKey` (`NVARCHAR(100) NULL`) and the filtered unique index `UQ_Quizzes_ImportKey`, so an import's quiz is created once however often its step is retried | [Quiz authoring scope](#quiz-authoring-scope-for-university-admins), [Content import](#content-import-pdf-zip-or-folder--drafts) |
| `015_circuit_lab_v2.sql` | `Tutoring` | `CircuitErrorTypes` (the managed catalogue, seeded with the 14 original entries word for word, with concept and severity), `CircuitAttemptErrors` (one row per fault, with its resolution), `UnknownCircuitCodes` (counted per code and client version), `CircuitAttempts.ClientVersion`. Converts every legacy `ErrorCodes` list into fault rows, applies the inference rule once, then **drops** `ErrorCodes` — deploy it with the code, not before | [6.9](#69-circuit-hints-the-error-catalogue-and-circuit-attempts), [6.11](#611-circuit-lab-administration) |
| `016_ai_routing_user_keys_spend_history.sql` | `Users`, `Tutoring` | `Users.UserAiKeys` (encrypted key, `KeyHint`, model, last used / last error; `CK_UserAiKeys_Provider`) and `Users.UserAiTaskRoutes` (one key per task, primary key `(UserId, Task)`); `CK_AiSpend_Provider` widened to `FastApi`, `Direct`, `Gemini`, `UserKey`; `Tutoring.AiSpendMonthly` | [Pro mode](#pro-mode-a-learners-own-ai-keys), [6.8](#68-ai-spend-recording-flushing-and-the-report) |
| `017_import_v2_and_drive.sql` | `LearningContent` | `ImportPages.TextSource` / `OcrProvider`; `ImportQuestions.Origin` / `TargetLessonId` and the `Ai` answer source; on `ImportJobs` the quiz-retry bookkeeping, `GenerateQuestions`, the Drive fields, fetch progress, status `Fetching` and source kind `drive`; on `ImportFiles` the Drive identity and change kind; `ImportUploads` (resumable uploads); `DriveSources` (one active connection per folder, `UQ_DriveSources_FolderId_Active`; automatic sync needs standing rights) and `DriveSourceFiles` | [Content import](#content-import-pdf-zip-or-folder--drafts), [Google Drive folders](#google-drive-folders-connect-check-import-sync) |
| `018_known_limits.sql` | `LearningContent`, `Gamification` | **Indexes only**: `IX_LessonContents_MediaUrl` (filtered on `MediaUrl IS NOT NULL`, `INCLUDE (LessonId)`) for the per-lesson image check on every `GET /uploads/...`; `IX_GameSessions_InProgress_StartedAt` (filtered on `Status = 'InProgress'`) for the stale-session sweep, and `IX_GameSessions_StartedAt` for the retention purge | [Protected media](#protected-media-serving-uploads-behind-login), [Game sessions](#game-sessions-start-finish-history) |

### The whole database as plain CREATE statements (`db/schema`)

`db/schema` holds the database **as it is after the newest migration**, for building an empty VoltDB in one go (paste into SSMS, or `sqlcmd -i`): `VoltDB_FromScratch.sql` with everything, or `00_CreateDatabase.sql` then one file per module (`01_Users.sql` … `05_Tutoring.sql`). Details: [db/schema/README.md](../db/schema/README.md).

- **No `ALTER`**, nothing patched afterwards: every key, default, check and foreign key is declared inside its `CREATE TABLE`, and tables are created in foreign-key order. The scripts include the reference rows the application needs (languages, shop items, tracks, the circuit-lab error types, content types) and no development seed data, logins or permissions.
- **Generated, not hand-written**, by `db/tools/SchemaScripts` from a throwaway database the migrations built; each file's header names the newest migration it matches (now `018_known_limits.sql`). Hand-editing them is not supported: regenerate after every migration.
- **Proven identical to the migrations** by `Tests/Integration.Tests/SchemaScriptsTests.cs` (needs `VOLT_TEST_SQL`): `TheFromScratchScriptsBuildExactlyWhatTheMigrationsBuild` builds one database from the scripts and one from `db/migrations`, compares every column, type, default, key, check, foreign key and index by name through SQL Server's catalog (`db/tools/SchemaScripts/SchemaCatalog.cs`) and the reference rows, then re-runs the migrations on the from-scratch database and requires that nothing changes; `TheScriptsRefuseADatabaseThatAlreadyHasTables` checks that a script run against a database with tables raises an error and changes nothing (`SET NOEXEC ON`). `VOLT_TEST_BUILD=scratch` runs the whole integration suite on a database built from the scripts.
- To **upgrade** an existing VoltDB, run the numbered migrations, not these scripts.

### Architecture fitness tests

`Tests/Architecture.Tests` turns the design rules of this modular monolith into tests that run on every build, with no database and no network: it reads the compiled assemblies, the project files, `db/` and the settings files. Detail: [docs/features/architecture-fitness-tests.md](features/architecture-fitness-tests.md).

| File | What it pins |
|---|---|
| `ModuleBoundaryTests.cs` | Project references follow an explicit allow-list (Shared depends on nothing; a DA only on Shared; a module's BL on its own DA plus Shared, TutoringBL also on AIIntegration; the host on every BL, never a DA), and the compiled assemblies use only those. Third-party packages stay where they belong (the Anthropic SDK in AIIntegration, Google Drive and PdfPig in ContentBL, EF Core in the DA projects, Swagger and JWT bearer in the host) |
| `ControllerConventionTests.cs` | Every endpoint requires sign-in unless it is one of the listed public sign-in endpoints with an explicit `[AllowAnonymous]`; every route with an `admin` segment requires an admin role; role names are real roles; controllers take services, never a DbContext or repository; no two actions share a verb and route |
| `DataModelTests.cs` | Each DbContext maps only its own schema, every table has one owning module, the EF models match `db/schema` (tables, columns, nullability, types, lengths, unmapped NOT NULL columns), and no foreign key crosses a schema |
| `DatabaseScriptTests.cs` | `db/schema` never contains `ALTER`, `DROP`, `UPDATE`, `DELETE`, `MERGE`, `TRUNCATE` or `sp_rename`, is complete, and names the newest migration; migrations are numbered without gaps, say `USE VoltDB;`, start with a header, run their parts in transactions (from 006 on), and never drop the database or truncate a table |
| `ConfigurationTests.cs` | No settings file holds a secret; the shipped AI routes keep the audience rules (university students Gemini only, children FastAPI then Gemini) and the rules hold in code even when a settings file says otherwise; children cannot bring their own AI key by default; the age ranges leave no age out; reset codes are never logged outside Development; the Data Protection key ring is persisted |
| `CodeHygieneTests.cs` | No response type carries a secret (`PasswordHash`, `EncryptedKey`, `ApiKey`, `TokenHash` …); responses are DTOs, not entities; time is UTC (`DateTime.Now` is refused); nothing writes to the console; no `async void`, `.Wait()` or `.GetAwaiter().GetResult()` |

Every rule over a list also asserts the list is not empty, so a rule cannot pass because reflection found nothing. Changing a rule means editing its test in the same pull request as the design change. They found real problems the first time they ran: the password-reset code printed to the console ([Password reset](#password-reset-forgot-password--verify-otp--reset)), `ImportFiles.Sha256` mapped as `nchar` over a `char` column, and — from running the integration suite on a from-scratch database — a lost import-key race that threw instead of returning the winner's quiz.

---

## 9. Configuration reference

Sections `Users` (`UsersBL/UsersSettings`), `Media` (`ContentBL/Services/MediaStorage.cs`, `MediaStorageSettings`), `Import` (`ContentBL/Import/UploadInspector.cs`, `ImportSettings`), `Assessment` (`AssessmentBL/AssessmentSettings`), `Gamification` (`GamificationBL/GamificationSettings`), `Tutoring` (`TutoringBL/TutoringSettings`), `Ai` (`AIIntegration/AiSettings`), `GoogleDrive` (`ContentBL/Drive/DriveContracts.cs`, `DriveSettings`) and `DataProtection` (read in `ElectroWorld/Program.cs`) are optional; every key has a code default. Services read effective (clamped) values through `IOptions<T>` and the background timers and AI routes are created once, so changes need an application restart. `ElectroWorld/appsettings.json` sets most keys to their code defaults; `Assessment:AiMaxImageBytesPerRequest`, `HintSimilarityThreshold`, `MaxHintLevels`, `Tutoring:AiPrices`, `Users:LogResetCodeWhenEmailFails` and `Ai:ApiKey` are not set in it, so the class defaults apply, and every secret (`Ai:Direct:ApiKey`, `Ai:Gemini:ApiKey`, `GoogleDrive:ServiceAccountKeyJson`) is present but empty — a configuration test (`Tests/Architecture.Tests/ConfigurationTests.cs`) fails the build if a settings file holds one. Environment files (`appsettings.Development.json`, `appsettings.Production.json`) may override these values; the Development file turns on `Users:LogResetCodeWhenEmailFails`.

### `Users:*`

Section `Users` (`UsersBL/UsersSettings`). The age rules are **per account type** (see section 3). There is no clamp; instead the numbers are **validated at start-up** (`UsersSettingsValidator`, `ValidateOnStart`): a minimum below 1, an inverted range, or an age that fits neither type stops the application with an `OptionsValidationException` naming the settings.

| Key | Default | Effect |
|---|---|---|
| `ChildMinAge` | 6 | Youngest age a child account may hold |
| `ChildMaxAge` | 15 | Oldest age a child account may hold. Was 14, which left age 15 fitting no type; `ChildMaxAge + 1` must reach `UniversityMinAge` |
| `UniversityMinAge` | 16 | Youngest age a university account may hold |
| `MaxAge` | 100 | A sanity ceiling, not a policy: the top of the university range, and of the range allowed before an account type is chosen (from `min(ChildMinAge, UniversityMinAge)` to `max(ChildMaxAge, MaxAge)`) |
| `LogResetCodeWhenEmailFails` | `false` | **Development only.** When the password-reset email cannot be sent, log the reset code so a developer without SMTP can finish the flow. Set only in `appsettings.Development.json`; a configuration test keeps it off in every other settings file, because a code in a log is the account in a log |

### `DataProtection:*`

Read in `ElectroWorld/Program.cs`.

| Key | Default | Effect |
|---|---|---|
| `KeysPath` | `App_Data/dp-keys` | Where the ASP.NET Data Protection key ring is persisted (application name `ElectroWorld`). Relative paths resolve against the content root. The ring encrypts learners' own AI keys ([Pro mode](#pro-mode-a-learners-own-ai-keys)): without it they cannot be decrypted after a restart and every learner must enter their key again. On several servers, point it at shared storage. A configuration test checks the ring is persisted |

### `Media:*`

Section `Media` (`ContentBL/Services/MediaStorage.cs`, `MediaStorageSettings`).

| Key | Default | Effect |
|---|---|---|
| `RootPath` | `App_Data/media` | The private root for uploaded images (`uploads/lessons/…`) and import originals (`originals/…`). Relative paths resolve against the content root; it must not be under `wwwroot`, which is the point: the static-file middleware can never serve it. Files are served only through `GET /uploads/...` with a token |

### `Import:*`

Section `Import` (`ContentBL/Import/UploadInspector.cs`, `ImportSettings`). Every limit is clamped.

| Key | Default | Clamp | Effect |
|---|---|---|---|
| `MaxUploadMegabytes` | 300 | 1…2048 | Largest single upload (a PDF, a ZIP, or a folder's files together), and the largest total a resumable upload may declare. The multipart endpoint refuses a larger `Content-Length` before buffering. Also the cap on each file downloaded from Google Drive |
| `MaxFiles` | 200 | 1…2000 | Most files in one upload, or entries in one ZIP |
| `MaxUncompressedMegabytes` | 1024 | 1…8192 | Most bytes a ZIP may expand to — the decompression-bomb ceiling, enforced on the bytes actually written |
| `MaxCompressionRatio` | 100 | 5…1000 | Highest compression ratio a large ZIP entry may have |
| `MaxPagesPerFile` | 2000 | 1…10000 | Longest PDF accepted |
| `DefaultChapterPages` | 20 | 1…500 | Pages per chapter when nothing else (admin count, bookmarks, headings) splits a book |
| `ScannedPageCharThreshold` | 25 | — | A page with fewer characters than this and an image on it is flagged as scanned |
| `ProcessInBackground` | `true` | — | Whether this instance runs `ImportProcessingWorker` — reading, Drive fetching, quiz retries and upload expiry. Off on an instance that should only serve requests, and in tests that drive `ImportProcessor` themselves |
| `ProcessingIntervalSeconds` | 10 | 1…3600 | How often the worker looks for work |
| `StuckProcessingMinutes` | 30 | 5…1440 | A job left `Processing` longer than this (its instance died) is requeued and read again from scratch; a `Fetching` Drive job whose claim is this old may be claimed again and resumes with the files not yet fetched. Replaces the fixed 30 minutes of `ImportProcessor.StaleAfter` |
| `OcrEnabled` | `true` | — | Read scanned pages with the import's AI route (`Ai:Import:Providers`). Off = scanned pages stay empty and flagged, as before |
| `MaxOcrPagesPerImport` | 300 | 0…5000 | OCR page budget per import, shared by all its files; each page tried costs one, whether or not it was read |
| `GeneratedQuestionsPerChapter` | 5 | 1…20 | Questions asked for per chapter when the admin turned on `generateQuestions` |
| `MaxGeneratedQuestionsPerImport` | 150 | 0…1000 | Total generated questions per import |
| `UploadChunkMegabytes` | 8 | 1…64 | Largest chunk of a resumable upload (returned to the client as `chunkBytes`) |
| `UploadSessionHours` | 24 | 1…168 | How long an unfinished resumable upload lives; set when it is opened, not extended by activity. Past it the worker expires it and deletes its bytes |
| `MaxAutomaticQuizRetries` | 5 | 0…20 | How many times the worker retries the quiz step of an approved import whose quizzes were not all written (5 minutes after each failure). Manual retries count against it too. `0` = no automatic retry |

### `GoogleDrive:*`

Section `GoogleDrive` (`ContentBL/Drive/DriveContracts.cs`, `DriveSettings`). See [Google Drive folders](#google-drive-folders-connect-check-import-sync).

| Key | Default | Clamp | Effect |
|---|---|---|---|
| `Enabled` | `true` | — | Off = no Drive client is built, connect / check / import answer 409 "not configured", and `DriveSyncWorker` does not run |
| `ServiceAccountKeyJson` | `""` | — | The platform service account's JSON key, inline. Takes priority over the path. A secret: user-secrets or `GoogleDrive__ServiceAccountKeyJson`, never `appsettings.json`. Without a key Drive is unavailable (logged once); an unparseable key is logged without its content |
| `ServiceAccountKeyPath` | `""` | — | A file holding the key, used only when the inline key is blank and the file exists |
| `SignInClientId` | `""` | — | The audience of the Google ID token an admin proves folder ownership with. Blank = `Google:ClientId` (the app's sign-in client) |
| `MaxFilesPerFolder` | 500 | 1…5000 | Most files one scan reads; past it the scan is truncated with a warning |
| `MaxDepth` | 8 | 1…12 | Deepest sub-folder level a scan reads (the connected folder is level 0) |
| `SyncIntervalHours` | 24 | 1…168 | How often a folder with automatic sync or a daily notification is due for its scheduled check. The worker itself wakes hourly |
| `MaxRetries` | 4 | 0…8 | Retries of a transient Drive error (429, 5xx, a rate-limit 403), with exponential backoff and jitter up to 32 s |

### `Assessment:*`

| Key | Default | Clamp | Effect |
|---|---|---|---|
| `InProgressAttemptTimeoutMinutes` | 180 | ≥ 30 | Age after which an InProgress attempt counts as Abandoned (sweeper, submit 410, result 410, hint 410, placement resume) |
| `AbandonedAttemptSweepIntervalMinutes` | 15 | ≥ 1 | Period of `AbandonedQuizAttemptSweeper` |
| `AiHintTimeoutSeconds` | 15 | 1…60 | Budget for the background hint job of one attempt; per-press budget of the Hint button; also how long after a submit `hintsStatus` may still read `Pending`; feeds `EssayClaimLifetime` |
| `AiSendImageContent` | false | — | Also send image bytes (base64) next to descriptions; for vision-capable models only |
| `AiMaxImageBytes` | 1,000,000 | 10,000…5,000,000 | Largest single image sent as bytes; larger ones go as description only |
| `AiMaxImageBytesPerRequest` | 4,000,000 | 10,000…20,000,000 | Total image bytes per AI request; once spent, remaining images go as description only |
| `MaxHintLength` | 400 | 50…2000 | Longest AI hint accepted (post-submit and Hint button); longer ones are dropped |
| `HintSimilarityThreshold` | 0.80 | 0.5…1 | Edit-distance similarity at or above which a non-TrueFalse hint counts as giving the answer away |
| `MaxHintLevels` | 2 | 1…5 | Hint-button levels allowed per question per attempt (DB allows `AttemptNumber` 1…5) |
| `MaxEssayFeedbackLength` | 1000 | 100…4000 | Longest AI essay feedback accepted; longer makes the result Unusable |
| `EssayEvaluationIntervalMinutes` | 2 | ≥ 1 | Period of `EssayEvaluationWorker` |
| `EssayEvaluationMaxAttempts` | 5 | 1…20 | AI attempts per essay before it closes `NotGraded` / `Failed` |
| `EssayEvaluationRetryMinutes` | 10 | ≥ 1 | Base retry wait; the next try is due `RetryMinutes × attempts` after the last one (10, 20, 30… minutes) |
| `EssayEvaluationTimeoutSeconds` | 30 | 5…120 | Per-request deadline for one attempt's essays (an AI answering later uses up an attempt); also the background batch deadline for starting new requests |
| `EssayInlineGraceMinutes` | 5 | ≥ 1 | The periodic worker ignores essays younger than this, leaving the first try to the attempt follow-up worker |
| `EssayGradingDeadlineMinutes` | 60 | 5…1440 | Age past which a still-`Pending` essay is settled whatever the AI is doing: graded from the question's `EssayKeywords` (`Graded` / `Fallback` / `GradedBy = Keywords`) or closed `NotGraded` / `TimedOut`. This is what guarantees an essay reaches a final state |
| `EssayKeywordFullCreditPercentage` | 80 | 10…100 | Share of a question's keywords the answer must mention to earn all its points in a keyword-graded fallback; below it points are proportional, floored at 1 for any real match |
| `LessonQuizPassPercentage` | 60 | 1…100 | Score a lesson quiz needs for the lesson to count as learned, which is what unlocks the next lesson |
| `LevelSkipQuestionCount` | 10 | 3…50 | Questions the level-skip challenge draws from the level's lesson quizzes |
| `LevelSkipTimeLimitSeconds` | 180 | 30…3600 | The level-skip clock; submitting past it is a 410 |
| `LevelSkipHearts` | 3 | 1…10 | Wrong answers allowed in a level-skip run before it is lost |
| `LevelSkipPassPercentage` | 80 | 1…100 | Score a level-skip run that kept a heart still has to reach |
| `PlacementQuestionsPerLevel` | 4 | 1…20 | Legacy per-level sample size. Placement is adaptive now, so this only bounds what a single stage may grow to |
| `PlacementPassPercentage` | 75 | 1…100 | Per-level mastery threshold (earned ÷ total frozen points, inclusive); stored with the placement |
| `PlacementMaxQuestions` | 20 | 3…200 | **The hard cap on the whole placement test.** The reason adaptive placement exists: the exhaustive version asked 4 × levels, which is 160 questions for a 40-level track. The search stops and places conservatively rather than asking one question past it |
| `PlacementQuestionsPerStage` | 3 | 1…`PlacementMaxQuestions` | Questions each adaptive stage asks about the one level it probes. Shrinks automatically when a curriculum is large enough that the preferred size would not fit the cap |
| `EssayAnswerMaxLength` | 4000 | 100…20000 | Longest essay answer accepted at submit (trimmed length) |
| `TopicMasteryPercentage` | 80 | 50…100 | Share of correct MultipleChoice/TrueFalse answers, in percent, a topic needs to show as `Mastered` on the progress map. **Compared on the same ROUNDED percentage the child is shown** — it used to compare exactly, so 159 of 200 displayed "80%" next to "Practicing" with nothing on screen explaining the gap |
| `TopicMasteryMinQuestions` | 5 | 1…50 | Answers a topic needs before it can show as `Mastered`, so a single lucky answer is not mastery |
| *(derived)* `EssayClaimLifetime` | 2 min | — | `max(AiHintTimeout, 2 × EssayEvaluationTimeout) + 1 min`; an older claim is treated as a dead run and a maxed-out Pending essay may be closed |

The clamps keep a misconfiguration from abandoning live attempts, spinning a worker, or removing the AI time bound (pinned by `AssessmentSettingsTests.AMisconfiguredValue_…` in `SubmitLifecycleTests.cs` and `PlacementSettingsTests.MisconfiguredValues_AreClamped` in `PlacementTests.cs`).

### `Gamification:*`

Section `Gamification` (`GamificationBL/GamificationSettings`) is optional; every key has a code default and a clamp, so a misconfiguration cannot break the economy.

| Key | Default | Clamp | Effect |
|---|---|---|---|
| `LessonCompletedSparks` | 5 | 0…10000 | Sparks for finishing a lesson |
| `QuizCompletedSparks` | 5 | 0…10000 | Sparks for the first pass of a quiz; a failed attempt and a repeat pay nothing |
| `PerfectScoreBonusSparks` | 10 | 0…10000 | Extra Sparks for an attempt with no wrong answers (only when it had auto-graded questions) |
| `PlacementCompletedSparks` | 20 | 0…10000 | Sparks for finishing the placement test |
| `LevelSkipPassedSparks` | 25 | 0…10000 | Sparks for passing a level-skip challenge |
| `StreakMilestoneDays` | 7 | 2…365 | Streak length that earns a reward box, and its period. Never 0: "every 0 days" would divide by zero on the progress screen and fire on every activity |
| `StreakMilestoneSparks` | 50 | 0…10000 | Sparks in the reward box |
| `MaxStreakFreezes` | 2 | 0…10 | Freezes a learner may hold at once — enough for a bad week, not enough to buy ten and disappear for ten days |
| `GameCompletedSparks` | 3 | 0…10000 | Sparks for a finished game session that qualifies |
| `MaxRewardedGamesPerDay` | 10 | 0…200 | Finished games per UTC day that pay Sparks. Games are short and the score is the app's own claim, so without a cap a start/finish loop would be the cheapest way to fill a wallet. Past it a game is still recorded, it just earns nothing |
| `MinGameSecondsForReward` | 20 | 0…3600 | Shortest play time, by the server's clock (`FinishedAt − StartedAt`), that pays |
| `GameSessionMaxMinutes` | 120 | 5…1440 | How long a started session may stay open. Past it the session is Abandoned (by the sweep, or by a late finish, which is a 410) |
| `GameSessionRetentionDays` | 365 | 0, or 7…3650 | Sessions started longer ago than this are purged by `GameSessionSweepWorker`. `0` = keep them for ever (logged at start-up). The Sparks they paid stay in the ledger |
| `GameSessionSweepIntervalMinutes` | 60 | 5…1440 | Period of `GameSessionSweepWorker` (close stale sessions, then purge old ones) |

### `Tutoring:*`

Section `Tutoring` (`TutoringBL/TutoringSettings`) is optional; every key has a code
default and a clamp. The quotas' clamps have a **floor as well as a ceiling**: they are
the only thing between an authenticated account and an unbounded bill, so a value
accidentally set to 0 must clamp up to a real limit rather than open the tap.

| Key | Default | Clamp | Effect |
|---|---|---|---|
| `CallsPerMinute` | 6 | 1…120 | AI calls per learner per feature per minute — sized for a person, not a script |
| `CallsPerDay` | 200 | 1…5000 | Per learner per feature per day |
| `MaxConversationTurns` | 10 | 2…10 | Turns a dialogue may run to. Capped at 10 because the wire field is 1–10; the service has no stop of its own |
| `ConversationIdleTimeoutMinutes` | 120 | 5…1440 | After this a dialogue is retired, so it stops occupying the learner's single open slot |
| `MaxRefusalsPerDay` | 25 | 3…500 | Safety refusals past which tutoring closes for the day |
| `LessonHistoryItems` | 5 | 0…5 | Recent lessons sent as history (the conversation endpoint accepts only 5) |
| `MistakeItems` | 5 | 0…5 | Mistake topics sent |
| `SignalItems` | 40 | 0…500 | Recent answers sent as learning signals to the recommendation endpoints |
| `TranscriptRetentionDays` | 90 | 0, or 7…3650 | Days a Finished or Abandoned dialogue is kept after it ends before its transcript is deleted, turns and all. An Active dialogue is never purged. `0` = never purge, logged as a warning at start-up |
| `CircuitAttemptRetentionDays` | 180 | 0, or 7…3650 | Days a circuit attempt (catalogue codes only) is kept, its fault rows with it; unknown-code counters not seen for as long are purged too. `0` = never purge |
| `RetentionSweepIntervalMinutes` | 360 | 15…1440 | Period of `TutoringRetentionWorker` |
| `RetentionBatchSize` | 1000 | 100…5000 | Rows deleted per statement, so a sweep's locks stay short and never block a live dialogue |
| `AiSpendFlushSeconds` | 60 | 10…3600 | How often the in-memory AI spend is written to `Tutoring.AiSpend` — also the most a crash can lose |
| `LabErrorWindowDays` | 7 | 1…90 | How far back a circuit fault still counts as recent: the lab context, "seen before" and "still unresolved" in circuit hints, and the faults scored for the "back to the lab" mission |
| `LabErrorRelevanceThreshold` | 30 | 1…100 | Relevance score (0–100) a recent fault must reach to send the daily mission back to the lab (`LabErrorRelevance`). Never 0: that would bring back "any lab error wins" |
| `LabErrorHalfLifeHours` | 72 | 1…720 | A fault's recency weight halves every this many hours |
| `CircuitResolutionWindowHours` | 48 | 1…720 | How soon a later attempt on the same concept that no longer reports a fault must come to mark it resolved (`Inferred`) |
| `RejectUnknownCircuitCodes` | `false` | — | `true`: a circuit-hints request with any code the catalogue does not know is a 400 listing them (for a staging simulator that must not drift). Either way they are counted for the admin |
| `CircuitCatalogueCacheSeconds` | 300 | 10…3600 | How long another instance keeps serving its cached circuit catalogue after an admin edit (the instance that made the edit refreshes at once) |
| `RecentGameItems` | 10 | 0…20 | Recent finished games and practice sessions sent as history to the recommendation endpoints |
| `AiSpendDailyRetentionMonths` | 6 | 0, or 4…120 | Whole months of **daily** AI spend rows kept. Older months are rolled up into `Tutoring.AiSpendMonthly` (one row per month, provider, feature and model) and their daily rows deleted, by `TutoringRetentionWorker`. `0` = keep daily rows forever |
| `ZeroCostProviders` | `["UserKey"]` | — | Providers whose calls cost the platform nothing whatever the model: their rows are reported at $0 even when the model has a price. A learner's own key is billed to the learner. A configured list **replaces** the default (the property stays null until set; `EffectiveZeroCostProviders`), so `[]` really means none |
| `AiPrices:{model}:InputPerMillion`, `OutputPerMillion`, `CacheReadPerMillion`, `CacheWritePerMillion` | **Free paths at exactly 0**: `FastApi`, `gemini-3.8-flash`, `gemini-3.5-flash`, `gemini-3.5-flash-lite`. **Claude**: `claude-opus-5-5` 4 / 20 / 0.20 / 5; `claude-opus-5` 5 / 25 / 0.50 / 6.25; `claude-sonnet-5-5` 2 / 10 / 0.20 / 2.50; `claude-haiku-4-5` 1 / 5 / 0.10 / 1.25 | — | USD per million tokens per model, for the spend reports' `estimatedCostUsd`. The free paths are priced at zero rather than left out: a missing entry means "unknown cost" (null), and mixing unknowns into a total made it silently partial. A model with no entry is reported with tokens and no cost. Prices change: verify them against the provider's price list and override here. Model ids are matched case-insensitively |

### `Ai:*`

| Key | Default | Effect |
|---|---|---|
| `HintsEndpoint` | `""` | FastAPI URL for post-submit hints (task `Hints`) and the Hint button (task `Hint`). Empty = the FastAPI path cannot serve hints, and the next path of the children's route (Gemini by default) answers them. If no path of any route can serve hints (`IExternalAiProvider.SupportsHints` false), hints are not configured: no calls; post-submit `hintsStatus` is `Unavailable` when there are wrong answers (`NotRequired` otherwise) and the Hint button answers `Unavailable` |
| `EssayEvaluationEndpoint` | `""` | FastAPI URL for essay grading. Empty = the FastAPI path cannot grade, and the next path of the children's route answers. If no path of any route can grade, essays are not graded by the AI: no calls and no attempts counted, so essays stay `Pending` until the grading deadline settles them |
| `ApiKey` | `""` | When set, sent on every **FastAPI** call (`HttpAiTutorClient`, `HttpExternalAiProvider`) in the `ApiKeyHeaderName` header. Keep it in user-secrets or the `Ai__ApiKey` environment variable, never in `appsettings.json` |
| `ApiKeyHeaderName` | `X-Api-Key` | Header name for `ApiKey` |
| `TutorBaseUrl` | `""` | Base URL of the tutoring service; the seven endpoints resolve against it. Empty = every tutoring feature is disabled and callers degrade to their own fallbacks. One setting rather than seven, because configuring six of seven would be a silent half-outage |
| `RequireHttpsForTutor` | `true` | Refuse a plain-http tutoring base URL. Loopback is exempt, which is how it runs on a developer's machine |
| `TutorTimeoutSeconds` | 45 | Per-call deadline for the model-backed tutoring endpoints. Deliberately **above** the service's own 30 s `LLM_TIMEOUT_MS`: cutting the call off first would turn a handled failure into an unhandled one |
| `RecommendationTimeoutSeconds` | 10 | Per-call deadline for the rule-based endpoints. No model runs behind them, so waiting longer buys nothing |
| `HealthTimeoutSeconds` | 5 | Deadline for `GET /health` |
| `MaxTutorTextLength` | 4000 | Longest answer, hint or feedback accepted. Longer is treated as a failed call, not rendered |
| `EnableAutomaticFailover` | `true` | When a path of a route fails — a crash, `5xx`, `429`, timeout, or a reply that still fails verification — the **next path of the route** answers and the learner sees nothing unusual. Applies to every seam (tutoring, assessment hints, essays) and to the import route. Off = only the **first usable** path of each route is ever called, and its failure reaches the caller, which shows its own fallback. What counts as a failure is in [6.2](#62-what-moves-to-the-next-path-and-what-deliberately-does-not) |
| `CircuitBreakerFailureThreshold` | 3 | Consecutive failures of one path on one seam before calls **skip** it for the next path. Every path of every route has its own breaker per seam (`tutoring:FastApi`, `assessment-hints:Gemini`, `assessment-essays:userkey:42`, `import:Gemini` …). Without it every request keeps paying the dead path's full timeout first — answers, very slowly, which is its own outage. Clamped 1…100 |
| `CircuitBreakerOpenSeconds` | 60 | How long before **one** request is let through to probe the skipped path again. Clamped 5…3600 |
| `PromptDataPath` | `prompt-data` | Folder holding `child.json` and `university.json`. Relative to the app; absolute paths are used as given. Missing or malformed is logged once and the tutor runs without curriculum hints — the guardrails are in code |

**Removed:** `Ai:Provider`, `Ai:Assessment:Provider` and `Ai:Assessment:EnableAutomaticFailover`. The FastAPI-or-Claude switch is replaced by one route per audience, `Ai:Routing` below; a settings file that still carries them is ignored.

#### `Ai:Routing:*`

Which **platform** paths answer each audience, in the order they are tried (`AIIntegration/AiSettings.cs`, `AiRoutingSettings`; resolved once at start-up into `AIIntegration/Routing/AiRoutePlan`). The same route serves every seam: tutoring, hints, the Hint button and essay grading. A learner's own key (Pro mode) is not a route entry: it is put in front of the route for the tasks they mapped it to. See [6.1](#61-routes-per-audience-behind-one-interface).

| Key | Default | Effect |
|---|---|---|
| `Child` | `["FastApi", "Gemini"]` | The children's route. Allowed entries: `FastApi`, `Gemini`, `Direct` (the platform's Claude key — only if an operator lists it) |
| `University` | `["Gemini"]` | The university students' route. **Only `Gemini` is allowed** |

The product rules are **code, not configuration** (`AiAudiencePolicy.Allowed`): a settings file can reorder or drop paths, but it cannot give a university student the FastAPI service (built for children) or a paid platform model. A configured list **replaces** the default rather than being appended to it (the properties stay null until set, `AiRoutingSettings.ChildRoute` / `UniversityRoute` fall back to `DefaultChild` / `DefaultUniversity`), so `"Child": ["Gemini"]` really means Gemini only. Entries are matched case-insensitively and a repeated entry counts once; an unknown name or a provider the audience may not use is **dropped**, and each drop — and a route left with no provider — is logged as an **error** at start-up by `AiRoutingStartupValidator`. Read once at registration: changing a route takes a restart, so a learner's dialogue never continues against a different route than it started on.

#### `Ai:Gemini:*`

The platform's free path (`GeminiAiSettings`): the children's fallback when the FastAPI service is down, the only platform model university students are given, and the first OCR and question-generation provider of the import. Called over REST (`AIIntegration/Llm/GeminiConnection.cs`).

| Key | Default | Effect |
|---|---|---|
| `ApiKey` | `""` | The Gemini API key. User-secrets or `Ai__Gemini__ApiKey`, never `appsettings.json`. Empty falls back to the `GEMINI_API_KEY` environment variable; with neither, the path reports itself unconfigured, every route skips it, and the start-up validator warns that university students have no platform AI and children no fallback |
| `Model` | `gemini-3.8-flash` | A fast, free-tier model (`GeminiAiSettings.DefaultModel`, also used when blank). Change it only after checking the provider's free-tier list, and keep `Tutoring:AiPrices` in step (free models are priced at 0 there) |
| `BaseUrl` | `https://generativelanguage.googleapis.com` | The API base (a gateway may replace it). https, or loopback over http; anything else makes the path unconfigured |
| `TimeoutSeconds` | 30 | Per-call deadline. Clamped 5…180 |
| `MaxTokens` | 8192 | Output ceiling. Gemini's thinking counts against it, hence larger than Claude's. A reply cut off at the ceiling is a failed call (`MAX_TOKENS`). Clamped 512…65536 |

#### `Ai:UserKeys:*`

Learners' own keys, "Pro mode" (`UserKeyAiSettings`; see [Pro mode](#pro-mode-a-learners-own-ai-keys)).

| Key | Default | Effect |
|---|---|---|
| `Enabled` | `true` | Off = keys can still be listed, but none can be added and no call uses one |
| `AllowChildAccounts` | `false` | Whether Child accounts may use their own keys. Off: a key is a paid account, and children are the platform's to serve through its own guarded routes. A configuration test keeps it off in the shipped settings |
| `ClaudeModel` | `claude-opus-5-5` | Model for a Claude key when the learner names none |
| `OpenAiModel` | `""` | Model for an OpenAI key when the learner names none. Blank = the learner must name one (an OpenAI key without a model is refused) |
| `GeminiModel` | `""` | Model for a Gemini key when the learner names none. Blank = the platform Gemini model |
| `OpenAiBaseUrl` | `https://api.openai.com` | OpenAI API base (Chat Completions with a JSON schema). https, or loopback over http |
| `TimeoutSeconds` | 45 | Per-call deadline for a learner's key. Clamped 5…180 |
| `MaxTokens` | 6000 | Output ceiling for a learner's key. Clamped 512…32000 |

#### `Ai:VerifyFix:*`

The verify-and-fix loop around every direct model call (`VerifyFixSettings`, `AIIntegration/Llm/LlmCompletion.cs`; see [6.4](#64-the-direct-paths-and-verify-and-fix)).

| Key | Default | Effect |
|---|---|---|
| `MaxAttempts` | 1 | Fix turns after a reply fails parsing or verification, before the call counts as failed and the route moves on. Most failures are near misses one correction fixes; more turns mostly add latency and cost. Clamped 0…3 (0 = no fix turn) |

#### `Ai:Import:*`

The content import's AI steps (`ImportAiSettings`, `AIIntegration/Routing/ImportAiServices.cs`).

| Key | Default | Effect |
|---|---|---|
| `Providers` | `["Gemini", "Direct"]` | The platform model paths that read scanned pages (OCR) and write generated questions, in order: the free model first, the platform's Claude key as the fallback. Only `Gemini` and `Direct` count; the FastAPI service has no such endpoints and learners' keys are never used for admin work. Each path has its own breaker (`import:Gemini`, `import:Direct`); `Ai:EnableAutomaticFailover` applies. A configured list replaces the default (`ImportAiSettings.ProvidersInOrder`) |

#### `Ai:Direct:*`

The direct Claude path with the platform's key. This section only says which model to call, how hard to let it
think and how long to wait: the system prompt and every guardrail are built in .NET
(`AIIntegration/Prompts`, `AIIntegration/Assessment`), and they are the same for every direct path (Claude, Gemini, a learner's key) — see
[6.5](#65-prompts-and-rules-engineering). With the default routes Claude is on **no** learner route: it answers only if an operator lists `Direct` in `Ai:Routing:Child`, and as the import's second provider.

| Key | Default | Effect |
|---|---|---|
| `ApiKey` | `""` | The Claude API key. Keep it in user-secrets or `Ai__Direct__ApiKey`, never in `appsettings.json`. Empty falls back to the `ANTHROPIC_API_KEY` environment variable; with neither, the path reports itself unconfigured and is skipped. Both are trimmed, because a trailing newline in an environment variable is a `401` that looks like a server fault |
| `BaseUrl` | `""` | Optional gateway or regional endpoint. Empty = the SDK default (which still honours `ANTHROPIC_BASE_URL`). Validated like the FastAPI URL: absolute, https unless loopback; an unusable value is logged and ignored rather than fatal |
| `Model` | `claude-opus-5-5` | The model id (`DirectAiSettings.DefaultModel`, also used when the value is blank), shared by every Claude call with the platform key: tutoring, assessment hints and essays, and the import. Change it only deliberately: a smaller model on a child's tutoring or grading path is a quality decision, not a config detail. Keep `Tutoring:AiPrices` in step, or the spend report shows no cost for it |
| `Effort` | `medium` | `low` \| `medium` \| `high` \| `xhigh` \| `max`. Below the API's own `high` default on purpose — these are short answers and a learner is waiting. Hints, the game recommendation, OCR and the key check override to `low`. Also the effort of a learner's Claude key |
| `MaxTokens` | 2000 | Output ceiling for one tutoring answer (the assessment seam has its own, `Ai:Assessment:MaxTokens`). Small on purpose: a few short sentences for a learner, and a large ceiling only buys the risk of a long generation the output guard would reject anyway. Clamped 256…32000 |
| `TimeoutSeconds` | 30 | Per-call deadline. **Below** the FastAPI path's 45 s: as a later path of a route it must not be able to double a wait the learner has already paid once. Clamped 5…180 |
| `MaxRetries` | 0 | SDK-level retries. Zero: a retry doubles the wait for someone already watching a spinner, and the next path of the route is the recovery path. Clamped 0…5 (a learner's key always has 0) |

#### `Ai:Assessment:*`

Settings specific to the assessment seam — post-submit hints, the Hint button and essay grading (`AIIntegration/AiSettings.cs`, `AssessmentAiSettings`). **Which** path answers is the audience route (`Ai:Routing`), the same for every seam; the former `Provider` and `EnableAutomaticFailover` overrides are gone. See [AI hints and essays: the routed assessment seam](#ai-hints-and-essays-the-routed-assessment-seam).

| Key | Default | Effect |
|---|---|---|
| `MaxTokens` | 6000 | Output ceiling for one direct hint or essay-grading call, further sized to the batch (1024 + 768 per item). Larger than the tutor's because a batch carries one result per wrong answer or essay. Clamped 512…32000 |
| `PrimaryHintTimeoutSeconds` | 5 | With failover on, how long **each platform path of a route except the last** may take on a hint call (`Hints` or `Hint`) before it counts as a failure and the next path answers within what is left of `Assessment:AiHintTimeoutSeconds` (15). The FastAPI client has no deadline of its own, so without it a path that hangs would spend the caller's whole budget and end as an uncounted cancellation. 5 s for FastAPI leaves 10 s for Gemini behind it. Clamped 1…60 |
| `PrimaryEssayTimeoutSeconds` | 10 | The same for essay grading, inside `Assessment:EssayEvaluationTimeoutSeconds` (30). Clamped 2…120 |
| `UserKeyHintTimeoutSeconds` | 10 | The same deadline for a **learner's own key** (Pro mode) on a hint call, longer than a platform path's: it is the model they chose and pay for, and a large model writing a batch of hints needs more than 5 s. 10 s still leaves 5 s of the 15 s budget for the free path behind it. Clamped 1…60. Not set in `appsettings.json`, so the class default applies |
| `UserKeyEssayTimeoutSeconds` | 20 | The same for essay grading: 20 s of the 30 s budget, 10 s left for the free path. Clamped 2…120. Not set in `appsettings.json` |

FastAPI assessment requests are POSTed as camelCase JSON with a Content-Length. A non-success HTTP status, malformed JSON or an empty body throws inside the provider (`AIIntegration/HttpExternalAiProvider.PostAsync`), which the route counts as that path's failure before trying the next one; when the last path fails, the calling flow degrades. Payload details: [docs/AI_INTEGRATION_CONTRACT.md](AI_INTEGRATION_CONTRACT.md).

Other settings used by the Users module (`Jwt`, `Google:ClientId`, `EmailSettings`) are described where they matter in section 3.