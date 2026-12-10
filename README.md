# ElectroWorld Backend

Backend system for **ElectroWorld**, an electronics learning application with two tracks: a gamified path for children and a course-based path for university students.

The backend provides authentication, learning content, assessments, gamification-related data, AI-assisted assessment features, background processing, and APIs.

This repository contains the **ElectroWorld Backend Track**.

## Project Overview

ElectroWorld is designed to provide both children and university engineering students with tailored learning environments for electronics, through lessons, assessments, virtual labs, projects, games, and progression systems.

Full detail on responsibilities, ownership and design: [Architecture and Project Overview](docs/architecture.md).

## Tech Stack

* .NET 8, C# 12, ASP.NET Core Web API
* Entity Framework Core 8 (Database First) on SQL Server
* JWT Bearer authentication, BCrypt
* Swagger / OpenAPI, SignalR, Background Services
* AI: FastAPI service, Google Gemini, Anthropic Claude, OpenAI (learner keys only)
* Google Drive API v3, PdfPig

The complete list is in [Architecture and Project Overview](docs/architecture.md#technology-stack).

## Key Features

- **Adaptive Assessment & Grading Engine:** Deterministic grading, automated retries, AI-assisted hints, and role-based quiz review/activation workflows for university admins.
- **Multi-Audience AI Routing & Cost Control:** Tiered AI gateway supporting a free Gemini path, Bring-Your-Own-Key (BYOK) Pro mode, automated verify-and-fix pipelines, and monthly token/spend tracking.
- **Smart Content Ingestion :** Resumable file uploads, Google Drive service-account integration, Arabic-aware OCR, and AI-suggested question generation with an editable split-screen preview.
- **Virtual Circuit Lab Engine:** Managed component/fault catalogue, resolution tracking, and telemetry analytics for student circuit attempts.
- **Multi-Tenant Access & Data Integrity:** Strict draft isolation, protected media delivery, account-type lifecycle tracking (Child 6–15 vs. University 16+), architecture fitness tests, and schema parity verification.

## How to Run

**Prerequisites:** the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and a SQL Server instance (local, or the Docker one below).

```bash
git clone <repository-url>
cd Project_Volt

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

Then open the Swagger UI at `/index.html` on the URL printed at start-up. Step-by-step setup, optional AI keys and email settings are in [Getting Started](docs/getting-started.md). To run the tests, see [Testing](docs/testing.md).

## Documentation

| Topic | What it covers |
| --- | --- |
| [Architecture and Project Overview](docs/architecture.md) | What the backend is responsible for, project ownership by module, the modular-monolith architecture, the full technology stack and the repository layout. |
| [Getting Started: Running Locally](docs/getting-started.md) | Prerequisites, database setup, secrets and the first run. |
| [Modules](docs/modules.md) | The Users, Content and Assessment modules, including quiz and question types. |
| [Assessment](docs/assessment.md) | Quiz lifecycle, submission and grading, frozen data, retries, hints, essay evaluation, placement, level skipping, lesson gating and image-based questions. |
| [Learning Content](docs/learning-content.md) | Learning tracks, university chapters and content import, games and lab errors, gamification, and learning statistics. |
| [AI](docs/ai.md) | AI integration, tutoring, per-audience routing, prompts and rules, and AI security. |
| [Security and Concurrency](docs/security-and-concurrency.md) | Authorization rules and how the backend stays correct under double submits, retries and parallel requests. |
| [Data and Infrastructure](docs/data-and-infrastructure.md) | Localization, the database, background workers, real-time updates and response caching. |
| [API and Flutter Integration](docs/api-and-integration.md) | Flutter integration mocks, technical documentation links, API conventions, Swagger and the backend/Flutter split of responsibilities. |
| [Testing](docs/testing.md) | Test projects and counts. |
| [Important Design Decisions](docs/design-decisions.md) | The reasoning behind the main architectural choices. |
| [Documentation index](docs/README.md) | Every section of every document, linked |

Also available: [Frontend API Reference](docs/FRONTEND_API.md) · [AI Service Integration Contract](docs/AI_INTEGRATION_CONTRACT.md) · [Backend Business Flows & Architecture](docs/BACKEND_ARCHITECTURE.md) .

## Repository Scope

This repository represents the **ElectroWorld Backend Track**.

The repository is intentionally focused on backend implementation and backend/frontend integration support.
The repository focuses on the implemented backend modules, APIs, business rules, database integration, AI integration, background processing, testing, and Flutter integration support.
