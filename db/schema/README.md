# db/schema — VoltDB from scratch

The whole database as plain `CREATE` statements, for building an **empty** VoltDB in one go:
paste a script into SSMS (or run it with `sqlcmd`) and execute.

- **No `ALTER`**, nothing patched afterwards. Every primary key, unique key, default, check and
  foreign key is declared inside its `CREATE TABLE`, and tables are created in foreign-key order.
- **Generated, not hand-written**, from a database the migrations built. Each file's header
  names the newest migration it matches.
- **Proven identical to the migrations.** An integration test builds one database from these
  scripts and one from `db/migrations`, then compares every column, type, default, key, check,
  foreign key and index by name. It also re-runs the migrations on the from-scratch database
  and checks that nothing changes.

## Files

| File | What it creates |
|---|---|
| `VoltDB_FromScratch.sql` | **Everything in one file:** the database, all five schemas and the reference rows. Most people only need this one. |
| `00_CreateDatabase.sql` | The empty `VoltDB` database (`SQL_Latin1_General_CP1_CI_AS`), if it does not exist. |
| `01_Users.sql` | Users, accounts, parent links, sign-in tokens, account-type history, University admins, Pro-mode AI keys. |
| `02_LearningContent.sql` | Tracks, levels/chapters, lessons, progress, universities → faculties → years → departments → subjects, imports, Google Drive sources. Reference rows: the tracks and the three content types. |
| `03_Assessment.sql` | Quizzes, questions, attempts, AI hints, essays, level skip, placement. Reference rows: the two languages. |
| `04_Gamification.sql` | Sparks, streaks, the shop, inventory, games. Reference rows: the shop items. |
| `05_Tutoring.sql` | Conversations, the circuit lab and its error catalogue, AI spend. Reference rows: the circuit error types. |

The numbered files do the same work as `VoltDB_FromScratch.sql`, split by module. Run `00`
first and then `01` to `05` in order. No foreign key crosses between schemas, so each file
only needs the database to exist.

## Running it

**SSMS:** open `VoltDB_FromScratch.sql`, press Execute. It switches to `master`, creates
`VoltDB` if needed, switches to it, and builds. The last message is
`VoltDB is ready: 65 tables.`

**sqlcmd:**

```bash
sqlcmd -S <server> -E -i db/schema/VoltDB_FromScratch.sql                    # Windows authentication
sqlcmd -S <server> -U sa -P '<password>' -C -i db/schema/VoltDB_FromScratch.sql
```

The files are UTF-8 with a byte-order mark, so SSMS reads the Arabic in the reference rows
correctly. When pasting into SSMS, paste into a new query window as usual.

### On a database that already has tables

The scripts refuse to run. If any of the five schemas already has a table, they raise an
error and switch on `SET NOEXEC ON`, so SSMS compiles the remaining batches without
executing them. **Nothing is changed.** Running a script twice is harmless.

To upgrade an existing VoltDB, run the numbered scripts in `db/migrations` instead; they are
guarded and safe to re-run. A database built from these scripts is already at the newest
migration. Running the migrations on it changes nothing, and the integration test checks
exactly that.

## After a new migration: regenerate

The scripts describe the database *after* the migration named in their headers. When you
add `db/migrations/NNN_*.sql`:

```bash
# 1. a throwaway database built by the baseline + every migration (Docker SQL Server)
db/test/run-all.sh volt-sql-test

# 2. regenerate db/schema from it
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project db/tools/SchemaScripts -- \
  "Server=localhost,14333;Database=VoltDB;User Id=sa;Password=Volt_Test_Pass1!;TrustServerCertificate=True"
```

Point the generator only at a database built from the migrations alone. It copies the
reference rows from that database, so a database with development seed data would put that
data into the scripts.

Two tests make sure this step is never forgotten:

- `Tests/Architecture.Tests` → `DatabaseScriptTests` (no SQL Server needed) fails when the
  headers do not name the newest migration, or when a script contains `ALTER`, `DROP`,
  `UPDATE`, `DELETE`, `MERGE` or `TRUNCATE`.
- `Tests/Integration.Tests` → `SchemaScriptsTests` (needs `VOLT_TEST_SQL`) fails on any
  difference between the two databases and lists it, for example:

  ```
  Only in the migrated database:
    COLUMN Users.Users #2 Email nvarchar(255) NULL
  Only in the from-scratch database:
    COLUMN Users.Users #2 Email nvarchar(256) NULL
  ```

To compare two databases by hand, run
`dotnet run --project db/tools/SchemaScripts -- describe "<connection string>"`. It prints
the schema one fact per line, sorted, so two outputs can be `diff`ed.

To run the **whole integration suite on a from-scratch database**, set
`VOLT_TEST_BUILD=scratch` next to `VOLT_TEST_SQL`.

## What is and is not in the scripts

In the scripts:

- The 5 schemas and 65 tables.
- Computed columns.
- Named defaults. The old test baseline left 12 unnamed; the scripts name them
  `DF_<Table>_<Column>`.
- Primary and unique keys, checks, foreign keys with their `ON DELETE` actions, and every
  index, including filtered and `INCLUDE` indexes.
- Reference rows:
  - **Languages**: ar, en.
  - **Shop items**: 4.
  - **Tracks**: 9.
  - **Circuit-lab error types**: 14.
  - **Content types**: Text, Image, TextAndImage. The original database had these before
    the first migration, so no migration inserts them.

Not in the scripts:

- **Logins, users and permissions.** These belong to the server, not the schema.
- **Development seed data** (`db/seeds/`).
- **Database options beyond the collation.** The application needs none.
