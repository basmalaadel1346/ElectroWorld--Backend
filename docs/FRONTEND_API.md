# ElectroWorld API: QUICKSTART

One path through the API, end to end: a child signs up, chooses an account type,
opens a lesson, takes its quiz, gets a score, retries the wrong answer, and watches
the Sparks land.

Every call below exists in `FRONTEND_API.md`, which stays the reference: exact
validation rules, every error message, and everything this walkthrough leaves out
(admin authoring, imports, university academics, placement, level-skip, games,
circuit lab). Field names here are copied from that document, not invented.

## Before the first call

- **Base URL.** `https://volt-backend.runasp.net` (the live host), or
  `http://localhost:5183` locally. Swagger UI is at `/index.html` on the same host.
- **Outside `/api`:** uploaded images at `/uploads/{**path}`, the SignalR hub at
  `/hubs/learner`.
- **Auth.** Everything after step 1 sends `Authorization: Bearer <accessToken>`.
- **Two body shapes.** Auth, Users and Content answer with the envelope
  `{ "success", "message", "data" }`; Assessment, Gamification and Tutoring answer
  with the bare DTO. Decode by shape, and read `code` on failures.
- **Absent means null.** A field with no value is missing from the JSON, not
  `"field": null`. Never assert that a key exists.
- **Images are not public.** Prefix `/uploads/...` with the base URL *and* send the
  token, or the request is refused.

## Step 1. Create the account

`POST /api/auth/register`

```json
{ "email": "mona@example.com", "password": "S3cure-pass",
  "fullName": "Mona Adel", "role": "Child", "age": 11 }
```

`200` returns `data.accessToken`, `data.refreshToken`, `data.userId` and
`data.accountTypeRequired: true`. Keep both tokens; the refresh token is what
survives the access token.

- `400` `البريد الإلكتروني مستخدم بالفعل` means the email is taken. Recover with
  `POST /api/auth/login`, do not retry the registration.
- `age` must be 6 to 100 here. The narrower range of the chosen account type is
  checked in step 2.
- A guest can be upgraded instead: `POST /api/auth/guest`, then send its `userId` as
  `existingGuestUserId` here and its progress is kept.

## Step 2. Choose the account type, once

`PUT /api/users/me/account-type` with `{ "accountType": "Child" }`.

`200` returns the profile with `accountType` set and `accountTypeRequired: false`.

- `Child` or `UniversityStudent`, any letter case.
- **This cannot be undone from the app.** The same type again is a `200`; a
  *different* type is a `409` and only Support can change it, so confirm first.

## Step 3. Pick the track

`GET /api/content/learner-type` draws the chooser: `data.learnerTypes[]` (both types,
each with its `tracks[]`) and `data.trackSelectionRequired`.

`PUT /api/content/learner-type` with `{ "learnerType": "Child" }` → `200`, message
`تم حفظ اختيارك`, and the enrolment (`trackId`, `trackCode`, `trackTitle`).

- `trackId` is omitted only when the type has exactly one open track, which is the
  case for a child. A university student sends
  `{ "learnerType": "UniversityStudent", "trackId": 4 }`.
- Idempotent: the same choice again creates nothing and resets nothing.

## Step 4. The home feed

`GET /api/content/lessons/published` → `data[]` of
`{ lessonId, levelName, lessonName, lessonType, lessonStatus }`, ordered by the
level's `order` then the lesson's.

- `lessonStatus` is `completed`, `inProgress` (the first uncompleted lesson of the
  whole list) or `locked`, enough to draw the home screen.
- It is a linear reading of the list and does **not** apply the quiz gate. For real
  padlocks use step 5.

## Step 5. Which lessons are open

`GET /api/content/levels/{levelId}/access` → one object per published lesson:

```json
{ "lessonId": 6, "isUnlocked": false, "isCompleted": false,
  "requiredLessonId": 5, "requiredLessonTitle": "ما هي الكهرباء",
  "reason": "PreviousLessonQuizNotPassed",
  "message": "لازم تنجح في اختبار درس \"ما هي الكهرباء\" الأول عشان تفتح الدرس ده." }
```

- `reason` is the code to switch on: `Unlocked`, `PreviousLessonQuizNotPassed`,
  `ChapterAlreadyComplete`. `message` is a ready-to-show sentence; show it rather
  than composing your own.
- One call draws every padlock on the lesson list. An unknown or empty level is a
  `200` with `[]`.

## Step 6. Read the lesson

`GET /api/content/lessons/{id}` → the lesson plus `contents[]`, sorted by
`sortOrder`, each with `contentTypeName` (`Text`, `Image`, `TextAndImage`),
`content` and `mediaUrl`.

- `mediaUrl` is server-relative (`/uploads/lessons/<guid>.png`). Prefix the base URL
  and send the token, or you get a `401`.
- `403` means the lesson is locked. The app should not have offered it. `404` means
  draft, hidden, or an archived chapter the learner never started: go back to the
  list, do not retry.
- Render defensively: the server does not check that `contentTypeName` matches which
  of `content` and `mediaUrl` are present.

## Step 7. Mark it complete

`POST /api/content/lessons/{id}/progress`, no body. `200`, message
`تم تسجيل إكمال الدرس بنجاح`, and `data.rewards`:

```json
{ "sparksEarned": 5, "sparksBalance": 150, "currentStreakDays": 4,
  "streakExtendedToday": true, "freezesSpent": 0, "freezesAvailable": 1,
  "lines": [ { "reason": "LessonCompleted", "sparks": 5, "message": "‏+5 شرارة لإنهاء الدرس" } ] }
```

- Idempotent. A second call returns the original `completedAt`, `sparksEarned: 0`
  and the current balance, so a retry is safe.
- `403` means the lesson is **locked** for this learner: the previous lesson's quiz
  has not been passed yet. Nothing is recorded, no Sparks are paid, and the next
  lesson stays shut. The message is the same one step 6 returns.
- The reward bar redraws from this payload; no second call needed.

## Step 8. The quiz card

`GET /api/quizzes/for-lesson/{lessonId}`

```json
{ "quizId": 15, "lessonId": 5, "title": "اختبار الدائرة الكهربية",
  "totalQuestions": 3, "totalPoints": 5, "language": "ar" }
```

- A **summary, not the questions**: those arrive from step 9.
- `404` means the lesson has no active quiz: hide the card.
- `403` means the lesson is locked for this learner (same message as step 6): hide the
  card too, and send them back to the previous lesson's quiz.
- `totalPoints` is what a perfect attempt is worth; show it on the card.

## Step 9. Start the attempt

`POST /api/quiz-attempts?quizId=15&language=ar` → `201 Created`, `Location` pointing
at `GET /api/quiz-attempts/{attemptId}`:

```json
{ "attemptId": 42, "quizId": 15, "startedAt": "2026-09-10T18:30:00.1234567Z",
  "questions": [
    { "questionId": 101, "questionText": "ما هو الجهد الكهربي؟",
      "questionType": "MultipleChoice", "displayOrder": 1, "points": 1,
      "currentHint": null,
      "options": [ { "optionId": 1001, "optionText": "فرق الجهد بين نقطتين", "displayOrder": 1 } ] } ] }
```

- This is the **frozen** set: the questions and their `points` are fixed for the
  attempt, and the submission is scored against them.
- `resumed: true` means the call re-served an attempt that was already open. Safe to
  press twice: one live attempt per quiz, enforced by the database.
- `400` `الاختبار رقم 15 غير مفعّل` means not active. `400` with
  `اختبار تحديد المستوى يبدأ من POST /api/placement/start` means it is the placement
  test, which is answered stage by stage, not here.

## Step 10. Answer, then submit

`POST /api/quiz-attempts/{attemptId}/submit`

```json
{ "answers": [ { "questionId": 101, "selectedOptionId": 1001 },
               { "questionId": 102, "selectedOptionId": 1005 } ],
  "essayAnswers": [ { "questionId": 104, "answerText": "لأن غلق الدائرة يعمل مسار كامل للتيار." } ] }
```

Every MCQ/TrueFalse question is answered **exactly once** in `answers`; essays go in
`essayAnswers`. A missing list is treated as empty, so an incomplete body is a `400`
listing the unanswered questions.

`200` returns the score immediately:

```json
{ "attemptId": 42, "totalQuestions": 4, "pendingEssayQuestions": 1,
  "correctAnswers": 2, "wrongAnswers": 1, "scorePercentage": 50,
  "totalPoints": 7, "earnedPoints": 2, "pendingPoints": 3,
  "hintsStatus": "Pending",
  "rewards": { "sparksEarned": 5, "sparksBalance": 145, "currentStreakDays": 4 } }
```

- `scorePercentage` covers MCQ/TrueFalse only. An essay is graded after the fact, so
  `earnedPoints` grows and `pendingPoints` shrinks as grades land.
- `hintsStatus: "Pending"` means the AI is still writing hints for the wrong answers.
- The request does not wait for the AI, so a normal client timeout is right.
- `rewards.sparksEarned` is `0` unless this is the **first pass** of the quiz: a failed
  attempt, and a repeat of a quiz already passed, pay nothing and leave the balance
  unchanged (`sparksBalance` is still the real balance). `scorePercentage` is the real
  score either way — the reward bar just shows nothing.

## Step 11. Read the result again

`GET /api/quiz-attempts/{attemptId}/result` returns the submit shape, re-read: essays come
back `Graded` with `awardedPoints` and `feedback`, or `NotGraded` with 0.

- **Recovery after a submit with no response:** `200` → show it; `409` → not
  submitted yet, resubmit the same body; `410` → expired, start a new attempt.
- `rewards` is all zeros here: rewards are granted once, by the submit.
- Prefer the push in step 14 over polling; if you poll, poll while
  `pendingEssayQuestions > 0`.

## Step 12. Ask for a hint while answering

`POST /api/quiz-attempts/{attemptId}/questions/{questionId}/hint`

```json
{ "questionId": 102, "attemptNumber": 1, "hint": "افتكر إن الوحدة اسمها على اسم عالم ألماني.",
  "hintsStatus": "Generated", "hintsRemaining": 1, "language": "ar" }
```

- The level escalates on its own; the client cannot choose it. `hintsRemaining: 0`
  means the next press is a `409`.
- A hint that would give the answer away is rejected, so a press can come back with
  a `hintsStatus` other than `Generated` and cost no level.

## Step 13. Retry the wrong answers

1. `GET /api/quiz-attempts/{attemptId}/retry-questions` returns the wrong questions with
   their hints in `questions[].currentHint`, and `hintsStatus` saying whether the
   hints are written yet.
2. `POST /api/quiz-attempts?quizId=15&previousAttemptId=42` creates a new `attemptId`
   holding only the still-active wrong questions. Render from **that** response.
3. Submit it like any other attempt. Each attempt can be retried once, so a retry of
   a retry is possible while wrong answers remain.

## Step 14. Wallet, streak, progress, and push

- `GET /api/gamification/me` → `sparksBalance`, `currentStreakDays`,
  `streakFreezes`, `daysToNextMilestone`, `items[]`. Cached per learner for 15 s.
- `GET /api/user-topic-stats?language=ar` → `totalXp`, `topicsMastered`, and
  `categories[].topics[]` with `mastery`, `stars` and `hintsUsed` per topic. Never
  empty: a child who has done nothing gets every topic as `NotStarted`.
- `wss://<host>/hubs/learner?access_token=<accessToken>` pushes `hintsReady`
  (`{ attemptId, hintsStatus, endpoint }`), `essaysGraded`
  (`{ attemptId, gradedCount, pendingCount, endpoint }`) and `rewardsChanged`
  (`{ sparksBalance, sparksEarned, currentStreakDays, ..., endpoint }`). Treat the
  hub as an optimisation, never the source of truth: re-read the endpoint when a
  screen opens, and keep a relaxed poll while essays are pending.

## The failures you will actually meet

| Status | `code` | What it means here |
|---|---|---|
| 400 | `Validation` | A body the server cannot accept: a missing answer, an inactive quiz, an age out of range. |
| 401 | `Unauthorized` | No token, or an expired one. Refresh, then retry once. |
| 403 | `Forbidden` | A locked lesson, or a role that may not call this endpoint. |
| 404 | `NotFound` | Not visible to this learner: draft, hidden, archived, or someone else's attempt. The same 404 as a missing id, never a permission hint. |
| 409 | `Conflict` | A state conflict: an attempt not submitted yet, or a second account-type choice. |
| 410 | `Gone` | The attempt expired. Start a new one. |

That is the whole loop: register, choose a type, choose a track, read a lesson, take
its quiz, retry what you missed, and let the Sparks and the streak follow. Everything
else in `FRONTEND_API.md` hangs off these same conventions.
