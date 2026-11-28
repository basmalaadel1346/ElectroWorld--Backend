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
