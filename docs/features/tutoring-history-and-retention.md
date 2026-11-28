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
