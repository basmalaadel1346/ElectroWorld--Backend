# ElectroWorld Backend

Backend for **ElectroWorld**, an electronics learning platform with two tracks: a gamified path for children and a course-based path for university students. It handles authentication, learning content, assessments, gamification, AI-assisted tutoring, background processing and the APIs the Flutter client consumes.

**Basmala Adel** · [LinkedIn](https://linkedin.com/in/basmala-adel-elmahdy) · [GitHub](https://github.com/basmalaadel1346)

**Live API:** https://volt-backend.runasp.net

---

## Why I built this

ElectroWorld started as an app for children. Most kids who are curious about electronics never get to try it: the ones whose families can't get them to a center, and the ones who can but still spend the session watching an instructor build the circuit for them. I wanted a place where a child can wire something, get it wrong, and be told why, with nobody taking the parts out of their hands. That is why the tutor never hands over a final answer. It hints, the learner tries again, and the solution ends up being theirs. The app was built for up to 14, then I raised the ceiling to 16.

The university track came later, from the same question pointed at a different person: an engineering student needs the same honesty about what they got wrong, but with the structure of a real course behind it. That is why the two tracks share a backend but not a pedagogy.

## At a glance

- **6 modules**, each with its own DbContext and data-access layer, behind boundaries that are tested on every build
- **1,100 tests**, including architecture fitness tests that fail the build when a boundary is crossed
- **Two audiences** on one backend, with a different AI policy and a different tutor prompt for each
- **Arabic-first** content pipeline, from a scanned page to a reviewed draft quiz

## Key features

- **Adaptive assessment and grading engine.** Deterministic grading, automated retries, AI-assisted hints, and role-based quiz review and activation for university admins.
- **Multi-audience AI routing and cost control.** A tiered gateway with a free Gemini path, a bring-your-own-key Pro mode, a verify-and-fix pipeline, and monthly token and spend tracking.
- **Smart content ingestion.** Resumable uploads, Google Drive service-account import, Arabic-aware OCR, and AI-suggested questions with an editable split-screen preview.
- **Virtual circuit lab.** A managed component and fault catalogue, resolution tracking, and telemetry on student circuit attempts.
- **Multi-tenant access and data integrity.** Strict draft isolation, protected media, account-type lifecycle (Child 6–15 vs. University 16+), architecture fitness tests and schema parity checks.

## What was hard

The content. A platform like this lives or dies on how much material it can take in, and typing lessons and questions one at a time was never going to scale. The Content module is my answer: resumable uploads of PDFs, ZIPs and folders, Google Drive import, Arabic text, scanned pages, and AI-suggested questions that a human reviews and edits before they become anything. Everything lands as a draft, and a draft is never visible to a learner.

## Tech stack

- .NET 8, C# 12, ASP.NET Core Web API
- Entity Framework Core 8 (Database First) on SQL Server
- JWT Bearer authentication, BCrypt
- Swagger / OpenAPI, SignalR, Background Services
- AI: FastAPI service, Google Gemini, Anthropic Claude, OpenAI (learner keys only)
- Google Drive API v3, PdfPig

The full list is in [Architecture and Project Overview](docs/architecture.md#technology-stack).

## How to run

**Prerequisites:** the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and a SQL Server instance (local, or the Docker one below).

```bash
git clone https://github.com/basmalaadel1346/ElectroWorld--Backend
cd ElectroWorld--Backend

# start a local SQL Server (skip if you already have one)
docker run -d --name volt-sql -e ACCEPT_EULA=Y -e 'MSSQL_SA_PASSWORD=<StrongPassword1!>' \
  -p 1433:1433 mcr.microsoft.com/mssql/server:2022-latest

# create the database, store secrets, run the API
sqlcmd -S localhost,1433 -U sa -P '<StrongPassword1!>' -C -i db/schema/VoltDB_FromScratch.sql

cd ElectroWorld
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<your-connection-string>"
dotnet user-secrets set "Jwt:SecretKey" "<a-long-random-secret>"
dotnet run
```

Swagger is at `/index.html` on the URL printed at start-up. Step-by-step setup, optional AI keys and email settings are in [Getting Started](docs/getting-started.md). To run the tests, see [Testing](docs/testing.md).

## Documentation

| Topic | What it covers |
| --- | --- |
| [Architecture and Project Overview](docs/architecture.md) | Responsibilities, module ownership, the modular-monolith layout and the full stack. |
| [Getting Started](docs/getting-started.md) | Prerequisites, database setup, secrets, first run. |
| [Modules](docs/modules.md) | Users, Content and Assessment, including quiz and question types. |
| [Assessment](docs/assessment.md) | Lifecycle, grading, frozen data, retries, hints, essay evaluation, placement, level skip, gating, image-based questions. |
| [Learning Content](docs/learning-content.md) | Tracks, university chapters, import, games and lab errors, gamification, mastery. |
| [AI](docs/ai.md) | Integration, tutoring, per-audience routing, prompts and rules, guardrails. |
| [Security and Concurrency](docs/security-and-concurrency.md) | Authorization, idempotency, parallel requests. |
| [Data and Infrastructure](docs/data-and-infrastructure.md) | Localization, database, background workers, real-time, caching. |
| [API and Flutter Integration](docs/api-and-integration.md) | Conventions, error shape, Swagger, the backend/frontend split. |
| [Testing](docs/testing.md) | Projects and counts. |
| [Design Decisions](docs/design-decisions.md) | Why the main choices were made. |
| [Documentation index](docs/README.md) | Every section, linked. |

Three reference documents go deeper than the pages above:

- [Frontend API Reference](docs/FRONTEND_API.md): every endpoint, with the exact request and response JSON and the real error message.
- [AI Service Integration Contract](docs/AI_INTEGRATION_CONTRACT.md): the wire contract for the AI service, pinned by tests.
- [Backend Business Flows](docs/BACKEND_ARCHITECTURE.md): process by process, who can trigger it, what must be true first, and every outcome a client can see.

## Scope

This repository is the **ElectroWorld Backend Track**: the implemented backend modules, APIs, business rules, database, AI integration, background processing, testing and Flutter integration support. The Flutter client is separate and not included here.
