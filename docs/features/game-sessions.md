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
