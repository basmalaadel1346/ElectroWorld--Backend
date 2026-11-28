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
