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
