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
