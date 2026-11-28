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
