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
