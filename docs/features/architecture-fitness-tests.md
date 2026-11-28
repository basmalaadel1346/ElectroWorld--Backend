# Architecture Fitness Tests

> **Status:** Implemented · **Owner:** Eng. Basmala Adel Mohamed · **Last updated:** 2026-10-06
> **Spec:** "Make Architecture Fitness Tests" and "database schemas from scratch, no ALTER" (2026-10-06 requests)

## Why

The backend is a modular monolith. That only holds while nobody takes the shortcut, for
example a controller reading a DbContext, Assessment joining a Content table, or a setting
that quietly routes university students to the children's AI service. Each shortcut compiles
and passes every feature test. It is only noticed months later, when changing one module
breaks another.

Fitness tests turn these design rules into tests that run on every build. They need no
database and no network: `Tests/Architecture.Tests` reads the compiled assemblies, the
project files, `db/` and the settings files. One extra check needs SQL Server and lives with
the integration tests: the from-scratch database scripts must build exactly what the
migrations build.

They already caught real problems the first time they ran:

- **The password-reset code was printed to the console** whenever the email failed, in
  every environment (`UsersBL/Services/AuthService.cs`). Found by "nothing writes to the
  console". It now goes through `ILogger`. The code itself is logged only when
  `Users:LogResetCodeWhenEmailFails` is on, and only `appsettings.Development.json` turns it
  on. The code is also generated with `RandomNumberGenerator` now, not `Random.Shared`.
- **`ImportFiles.Sha256` was mapped as `nchar(64)` over a `char(64)` column.** EF sent
  Unicode parameters, so SQL Server had to convert the column on every duplicate-file
  lookup. Found by "the model matches the database schema". It is now mapped
  `.IsUnicode(false)`.
- **Losing a concurrent import retry threw instead of returning the winner's quiz.** This
  was found while running the integration suite on a from-scratch database:
  `ImportedQuestionWriter.Forget` detached entities while looping over the same
  collection. It is fixed, and a deterministic regression test covers it.
- **A settings file could not remove an AI path.** The configuration binder *appends* to a
  list that already has items, so `"Ai:Routing:Child": ["Gemini"]` bound as
  `FastApi, Gemini, Gemini`, and the children's route could never drop the FastAPI service.
  The same was true for `Ai:Import:Providers` and `Tutoring:ZeroCostProviders`. These lists
  are now `null` until configured, with defaults in code. The rule "no settings list is
  pre-filled" keeps it that way.

## Who can do what

Nobody configures anything. The tests run with the other test projects. A rule changes
only by editing its test, in the same pull request as the design change and next to the
reason for it.

## How it works

### `Tests/Architecture.Tests` (no SQL Server)

| File | Rules |
|---|---|
| `ModuleBoundaryTests.cs` | **Project references follow an explicit allow-list** (`AllowedReferences`). Shared depends on nothing. A DA project depends only on Shared. A module's BL depends on its own DA plus Shared, and TutoringBL may also use AIIntegration. The API host references every BL and never a DA. A guard test makes sure the allow-list itself never lets one module reach another. **The compiled assemblies use only those references.** The compiler records an assembly reference only when the code uses its types, so this catches what a project file cannot, such as the host using a DbContext it only reaches transitively. **Third-party packages stay where they belong:** the Anthropic SDK in AIIntegration, Google Drive and PdfPig in ContentBL, EF Core in the DA projects, Swagger and JWT bearer in the host. |
| `ControllerConventionTests.cs` | **Every endpoint requires sign-in** unless it is one of the eight sign-in endpoints in `PublicEndpoints`, which carry `[AllowAnonymous]` explicitly. An endpoint with neither `[Authorize]` nor `[AllowAnonymous]` fails ("public by omission"). **Every route with an `admin` segment requires an admin role** (Admin or UniversityAdmin); a bare `[Authorize]` is not enough. **Role names are real roles**: `Roles = "Admn"` compiles, then locks everyone out. **Controllers take services, never a DbContext or a repository.** **No two actions share a verb and route.** |
| `DataModelTests.cs` | **Each DbContext maps only its own schema** (Users → `Users`, Content → `LearningContent`, and so on). **Every table has exactly one owning module.** **The EF models match `db/schema`**: every mapped table and column exists; a nullable column is never read into a non-nullable `int`/`bool`/`Guid`; column types agree (`nvarchar` vs `char` included); no model allows more characters than its column; and every NOT NULL column without a default is mapped, otherwise inserts would fail. **No foreign key crosses a schema**, which with one schema per module means no cross-module foreign key. |
| `DatabaseScriptTests.cs` | **`db/schema` never contains `ALTER`**, `DROP`, `UPDATE`, `DELETE`, `MERGE`, `TRUNCATE` or `sp_rename`. Comments, string literals and a foreign key's `ON DELETE` are ignored. **The scripts are complete** (00–05 plus the all-in-one). **They are regenerated with every migration**: each header names the newest migration. **Migrations are numbered `000…` without gaps or duplicates.** **Every migration says `USE VoltDB;` and starts with a header explaining why.** **From 006 on, every migration runs its parts in transactions** (`SET XACT_ABORT ON`, `BEGIN TRANSACTION`, `COMMIT`). **No migration drops the database or truncates a table.** |
| `ConfigurationTests.cs` | **No settings list is pre-filled.** Every `*Settings` class is reflected, and a collection property with default items fails, because the binder would append to it. **A configured route replaces the default.** **No settings file holds a secret.** Keys named `ApiKey`, `SecretKey`, `Password`, `ServiceAccountKeyJson`, and so on must be empty; connection strings carry no password; nothing looks like a real Anthropic, OpenAI or Google key, or a PEM private key. **The shipped AI routes keep the audience rules**: university students get Gemini only, and children get FastAPI first with Gemini behind it. **These rules are code, not configuration**: a settings file that lists FastAPI for university students is filtered back to Gemini. **Children cannot bring their own AI key by default.** **The age ranges leave no age out**, and reset codes are never logged outside Development. **The Data Protection key ring is persisted**, because Pro-mode keys are encrypted with it and an in-memory ring would lose every key on restart. |
| `CodeHygieneTests.cs` | **No response type carries a secret** (`PasswordHash`, `EncryptedKey`, `ApiKey`, `TokenHash`, …). **Responses are DTOs, not entities**: no response property's type comes from a DA assembly. **Time is always UTC** (no `DateTime.Now`). **Nothing writes to the console.** **No `async void`, `.Wait()` or `.GetAwaiter().GetResult()`.** |

**The compiler enforces one rule as well:** every failure response carries a
machine-readable `code` (`Shared/Common/Results/ResultCodes`). The one-argument
`ApiResponse.Fail(message)` is `[Obsolete(error: true)]`, so a failure without a code does
not compile. The same work made 401 and 403 answer in the envelope, through
`JwtBearerEvents.OnChallenge` and `OnForbidden` in `Program.cs`. Before, they had an empty
body, which contradicted the API reference.

Every rule over a list also asserts that the list is not empty, so a rule cannot pass just
because reflection found nothing. Examples are "more than 100 endpoints found" and
"more than 50 response types".

### `Tests/Integration.Tests/SchemaScriptsTests.cs` (needs `VOLT_TEST_SQL`)

- **`TheFromScratchScriptsBuildExactlyWhatTheMigrationsBuild`**:
  1. It builds `VoltDB_Check_Migrations` from the test baseline plus every migration, and
     `VoltDB_Check_Scratch` from `db/schema/VoltDB_FromScratch.sql`.
  2. It reads both through SQL Server's catalog (`db/tools/SchemaScripts/SchemaCatalog.cs`):
     every column with its type, nullability, identity, computed definition and default;
     every key, check, foreign key with its actions, and index with its filter and included
     columns, by name. The only exceptions are names SQL Server invented for unnamed
     defaults.
  3. It requires the two to be identical. It also compares the reference rows and checks
     the three content types.
  4. It runs migrations 001 onward on the from-scratch database and requires that nothing
     changed.
- **`TheScriptsRefuseADatabaseThatAlreadyHasTables`**: running the script a second time
  raises "already has tables" and changes nothing.

On a difference, the failure lists it. For example:

```
db/schema no longer matches db/migrations. Regenerate it: see db/schema/README.md.
Only in the migrated database:
  COLUMN Users.Users #2 Email nvarchar(255) NULL
Only in the from-scratch database:
  COLUMN Users.Users #2 Email nvarchar(256) NULL
```

Setting `VOLT_TEST_BUILD=scratch` makes the whole integration suite run on a database built
from the from-scratch script instead of the migrations. All 69 integration tests pass that
way too.

## API

None. These are tests.

## Data

- `db/schema/`: the database as plain `CREATE` statements. See its
  [README](../../db/schema/README.md).
- `db/tools/SchemaScripts/`: the generator (`dotnet run --project db/tools/SchemaScripts -- "<connection>"`)
  and its `describe` command, which prints a database's schema one fact per line for diffing.

## Configuration

| Setting / variable | Default | Effect |
|---|---|---|
| `VOLT_TEST_SQL` | unset | Server for the integration tests, including the schema comparison. Unset means those tests are skipped. |
| `VOLT_TEST_BUILD` | unset | `scratch` builds the integration database from `db/schema` instead of the migrations. |
| `Users:LogResetCodeWhenEmailFails` | `false` | Development only (set in `appsettings.Development.json`). A configuration test keeps it off everywhere else. |

## Rules and edge cases

- **Adding a project reference or a package** means adding it to `AllowedReferences` or to
  the package rule, which is a visible decision in review. Adding a reference from one
  module to another fails the guard test even if it is in the list.
- **Adding a public endpoint** means adding `[AllowAnonymous]` and its route to
  `PublicEndpoints`.
- **Adding a migration** fails `TheFromScratchScriptsAreRegeneratedWithEveryMigration`
  until `db/schema` is regenerated. If the scripts were regenerated from the wrong database,
  the integration comparison fails.
- The schema-script parser in `DataModelTests` reads the generator's own fixed format, not
  arbitrary SQL. Hand-editing `db/schema` is not supported; regenerate it.
- Text rules (time, console, blocking waits) ignore comments, so prose about
  `DateTime.Now` is fine.

## Tests

- `Tests/Architecture.Tests`: 130 tests in 6 files. Run:
  `dotnet test Tests/Architecture.Tests/Architecture.Tests.csproj`.
- `Tests/Integration.Tests/SchemaScriptsTests.cs`: 2 tests.
- `Tests/Integration.Tests/UniversityAdminQuizTests.cs`:
  `LosingTheImportKeyRaceReturnsTheWinnersQuiz`, the regression test for the race fix. It
  fails on the old code and passes on the new.

Each rule was also checked against a deliberate violation: a plain `[Authorize]` on an admin
controller, a `DateTime.Now`, a `Console.WriteLine`, the `Sha256` mapping, and a widened
column in the from-scratch script. Each one failed with the message shown above.

## Known limits and next steps

- **Type-level dependencies inside an assembly are not checked.** For example, nothing stops
  one ContentBL folder from using another's internals. The rules work at assembly and
  project level. A library such as NetArchTest could add namespace rules if they become
  necessary.
- **Background workers are not checked for creating a DI scope or setting the AI caller.**
  Both are conventions today, covered by the integration tests rather than a rule.
- **`docs/FRONTEND_API.md` coverage is not enforced.** A test that every controller route
  appears in the reference is a natural next rule. It needs the reference's route spelling
  to be consistent first.
