# prompt-data — per-audience teaching data for the direct AI path

These two files are the **curriculum half** of the tutoring prompt. They are read
once at start-up by `AIIntegration.Prompts.FileCurriculumKnowledgeProvider` and
injected into the system prompt of every direct Claude call, scoped to the one
subject the learner is actually enrolled in.

```
prompt-data/
  child.json        → the kids' track
  university.json   → the eight university courses
```

## ⚠️ The university chapter lists here are a STARTING POINT, not your syllabus

They were written from standard undergraduate course outlines so the feature works
out of the box. **They are not your department's syllabus and nobody should assume
they are.** Before going live, replace each subject's `chapters`, `key_relations`
and `common_mistakes` with the real ones from your course.

Getting them wrong is not dangerous — the safety and scope guardrails live in code
(`AIIntegration/Prompts/TutorGuardrails.cs`) and cannot be edited from here — but it
is visible: the tutor will name a chapter your students have never been set.

The single most valuable field is `common_mistakes`. It is what turns a generic
explanation into one aimed at the error the student actually made, and it is the one
thing only the person who marks the papers knows.

## What goes where

| Field | Effect on the prompt |
|---|---|
| `code` | **Must match** a `LearningContent.Tracks.Code` value, or the subject is never selected. |
| `title`, `title_ar` | Named to the model as the course the learner is taking. |
| `chapters` | Listed in teaching order, so the tutor can place a question in the course. |
| `key_relations` | The notation to answer in. Write them exactly as the course writes them. |
| `common_mistakes` | What learners get wrong here. Aims the explanation. |
| `preferred_terms` / `avoid_terms` | Vocabulary for the whole audience, across subjects. |
| `notes` | Free text appended verbatim. House style, marking conventions. Max 2000 chars. |

Keys the loader does not recognise (such as `_README`) are ignored, so you can leave
notes to yourself in the files.

## Changing them

Edit and restart. The files are copied to the output directory on build; the path is
`Ai:PromptDataPath` in appsettings (default `prompt-data`, relative to the app).

A missing, empty or malformed file is **not** fatal: it is logged once and the tutor
runs without curriculum hints for that audience.
