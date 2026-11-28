# Feature Documentation

One document per feature. Each one answers the same questions in the same order, so you can jump straight to the part you need: **Why**, **Who can do what**, **How it works**, **API**, **Data**, **Configuration**, **Rules and edge cases**, **Tests**, and **Known limits and next steps**.

**Owner of every feature:** Eng. Basmala Adel Mohamed.

## University track (University/Child spec, phases 1–2)

| Feature | In one line |
|---|---|
| [Account types](account-types.md) | A learner is a Child or a University Student, chosen once at first sign-in. Only an admin can change it. |
| [University structure](university-structure.md) | University → Faculty → Year → Department → Subject → Reference → Chapter → Lesson, with Platform and University admins. |
| [Draft publishing and visibility](draft-publishing-and-visibility.md) | Draft → Published → Hidden. One definition of "visible to learners", used everywhere. Progress is never lost. |
| [Protected media](protected-media.md) | Uploaded files are served behind login, never from `wwwroot`. File types come from the bytes. |
| [Content import](content-import.md) | PDF, ZIP or folder → checked → read (Arabic order rebuilt, scanned pages OCR'd) → matched → editable preview and split-screen → approved as Drafts. Resumable uploads, AI-suggested questions, quiz retry. |
| [Google Drive import](google-drive-import.md) | An admin shares a Drive folder with the platform's service account. Changes are checked on demand (or daily, or fully automatically) and arrive as new Drafts or as updates. |
| [University admin quizzes](university-admin-quizzes.md) | University admins review, edit and activate their own university's lesson and chapter quizzes, imported ones included. |
| [Level skip rule](level-skip-rule.md) | The skip challenge uses only published lessons, and needs the full question count. |

## AI and learning signals (proposal phases A, B, C)

| Feature | In one line |
|---|---|
| [AI routing and Pro mode](ai-routing-and-pro-mode.md) | Each audience has its own AI route: children get FastAPI with Gemini behind it; university students get Gemini only, or their own Claude/OpenAI/Gemini key. |
| [AI verify-and-fix](ai-verify-and-fix.md) | Every model answer is checked; a broken one gets one corrective turn before the next path is tried. |
| [AI assessment seam](ai-assessment-seam.md) | Hints and essay grading through the routed AI paths, each with its own circuit breaker and timeout. |
| [AI spend](ai-spend.md) | AI usage per day, provider, feature and model, rolled up into months after six months. No learner ids. Free models cost exactly $0. |
| [Tutoring history and retention](tutoring-history-and-retention.md) | Learners reopen their conversations. Transcripts are purged after a retention period. |
| [Game sessions](game-sessions.md) | Games started and finished on the server. The history feeds the tutor and the recommendations. |
| [Circuit lab errors](circuit-lab-errors.md) | A server-side catalogue of circuit error codes. Recent lab mistakes feed hints and recommendations. |

## Keeping the design honest

| Feature | In one line |
|---|---|
| [Architecture fitness tests](architecture-fitness-tests.md) | Module boundaries, endpoint security, EF-model-vs-schema, migrations, settings and code hygiene, checked on every build. |
| [Database from scratch](../../db/schema/README.md) | The whole VoltDB as plain `CREATE` statements (no `ALTER`), proven identical to what the migrations build. |

## Where else to look

- [Frontend API reference](../FRONTEND_API.md): request and response payloads for every endpoint.
- [AI service integration contract](../AI_INTEGRATION_CONTRACT.md): what the FastAPI AI service receives and returns.
- [Backend architecture](../BACKEND_ARCHITECTURE.md): modules, flows, migrations, workers and configuration.
- [README](../../README.md): the overview, design decisions, and how to run the tests.

## Writing a new feature doc

Copy this skeleton. Keep it concrete: real endpoints, real setting names, real test files. If something is not decided yet, say so under *Known limits*; never guess.

```markdown
# <Feature name>

> **Status:** Implemented | In progress | Planned · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** YYYY-MM-DD
> **Spec:** <the part of the spec it implements>

## Why
## Who can do what
## How it works
## API
## Data
## Configuration
## Rules and edge cases
## Tests
## Known limits and next steps
```
