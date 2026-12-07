# database-operations Specification

## Purpose

Defines how the app's PostgreSQL database is configured, created, migrated, seeded, exported and backed up outside HTTP requests, and the order in which the container and the local Aspire host run those steps. It also covers the startup settings the API needs and how its logs and telemetry are configured. Operators and developers use it. It does not cover the in-app portable backup and restore or the DbExporter tool (see `portable-backup`), the JWT signing-key check (see `authentication`), the health endpoints (see `api-conventions`), the embedding model's own download and warmup (see `embedding-runtime`), or the category-assistance state that a restore resets (see `category-assistance`).

## Requirements

### Requirement: Database connection settings
The API and the database tools SHALL take the database connection from `ConnectionStrings:receiptsdb` when it is set and not empty. Otherwise they SHALL build it from `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_USER`, `POSTGRES_PASSWORD` and `POSTGRES_DB`. The database SHALL count as configured only when the connection string is present or all five variables are non-empty.

#### Scenario: Aspire connection string wins
- **WHEN** both `ConnectionStrings:receiptsdb` and all five `POSTGRES_*` variables are set
- **THEN** the connection string is used and the `POSTGRES_*` values are ignored

#### Scenario: One variable missing
- **WHEN** there is no connection string and `POSTGRES_DB` is empty
- **THEN** the database counts as not configured

#### Scenario: Empty connection string
- **WHEN** `ConnectionStrings:receiptsdb` is an empty string and all five `POSTGRES_*` variables are set
- **THEN** the connection is built from the `POSTGRES_*` variables

### Requirement: Tools refuse to run without a database
DbMigrator and DbSeeder SHALL each check the database settings first. When the database is not configured, each SHALL write `Database is not configured. Set POSTGRES_* env vars or an Aspire connection string.` to standard error and exit with code 1, without touching any database. When its work fails, each tool SHALL write the error to standard error and exit with code 1. On success it SHALL exit with code 0.

#### Scenario: Migrator without settings
- **WHEN** DbMigrator runs with no connection string and no `POSTGRES_*` variables
- **THEN** it prints the not-configured message and exits with code 1

### Requirement: The API does not migrate or seed
The API SHALL NOT apply migrations, create the schema, or seed roles or users at startup. It SHALL NOT check that the schema is current before serving, and it SHALL start even when the database settings are missing. A request that reads a missing table SHALL return 500 with a problem document carrying `errorId` and `correlationId` and no internal detail. Health reporting is defined in `api-conventions`.

#### Scenario: Unmigrated database
- **WHEN** the API starts against an empty PostgreSQL database and a request reaches a handler that reads the receipts table
- **THEN** the API keeps running, that request returns 500 with `errorId` and `correlationId`, and no table is created

### Requirement: DbMigrator applies all pending migrations
DbMigrator SHALL apply every pending schema migration in order. It SHALL keep the migrations history in `public."__EFMigrationsHistory"`, whatever the connecting role's `search_path` is. Running it on an up-to-date database SHALL apply nothing and succeed. It SHALL log each PostgreSQL notice that a migration raises at Information level, so data-precondition counts appear in the deploy log. A migration whose precondition fails SHALL stop the run with exit code 1.

#### Scenario: Role name matches a schema
- **WHEN** the database role is `receipts` and a schema named `receipts` exists, and DbMigrator runs a second time
- **THEN** it reads the history from the `public` schema and applies nothing

#### Scenario: Precondition failure
- **WHEN** the transaction-account migration finds transactions whose account disagrees with their card's account
- **THEN** that migration is rolled back, the column is not dropped, and DbMigrator exits with code 1

### Requirement: One-time envelope backfill after migrating
After the schema migrations, DbMigrator SHALL run the envelope backfill in its own transaction. It SHALL run only when no backfill is recorded and the database has historical purchases or node-keyed YNAB category mappings. It SHALL log counts of historical items, items given an envelope, envelopes and item-type defaults. It SHALL fail, and DbMigrator SHALL exit with code 1, when envelopes or item-type defaults already exist.

#### Scenario: Fresh install
- **WHEN** DbMigrator runs on a new, empty database
- **THEN** the schema is created and no backfill runs or is recorded

#### Scenario: Upgraded database
- **WHEN** DbMigrator runs on a database with historical purchases and no backfill record
- **THEN** the backfill runs once, logs its counts, and is recorded so later runs skip it

### Requirement: DbSeeder seeds roles and the first Admin
DbSeeder SHALL create the roles `Admin` and `User` when missing. When `AdminSeed:Email` and `AdminSeed:Password` are both set, it SHALL create a user with that email as email and user name, that password, and the optional `AdminSeed:FirstName` and `AdminSeed:LastName`. The user SHALL get both roles and SHALL have to reset the password. The seed SHALL be recorded as `RolesAndAdmin_v1`, and later runs SHALL skip the whole step.

#### Scenario: First seed
- **WHEN** DbSeeder runs on a migrated database with `AdminSeed__Email=admin@example.com` and a password
- **THEN** both roles exist, `admin@example.com` is an Admin and a User who must reset the password, and `RolesAndAdmin_v1` is recorded

#### Scenario: Second run
- **WHEN** DbSeeder runs again with a different `AdminSeed__Email`
- **THEN** it logs that `RolesAndAdmin_v1` was already applied and creates no user

### Requirement: Seeding without Admin settings
When `AdminSeed:Email` or `AdminSeed:Password` is missing or blank, DbSeeder SHALL create the roles, log a warning naming `AdminSeed__Email` and `AdminSeed__Password`, create no user, and SHALL NOT record the seed. A later run with both settings SHALL then create the Admin.

#### Scenario: Settings added later
- **WHEN** DbSeeder first runs without `AdminSeed__Password` and later runs with it
- **THEN** the first run seeds only roles, and the second creates the Admin and records `RolesAndAdmin_v1`

### Requirement: Existing user with the seed email
When a user with the seed email already exists, DbSeeder SHALL NOT create another or change its password. It SHALL add the `Admin` and `User` roles that the user lacks.

#### Scenario: Orphaned user from an earlier failure
- **WHEN** `admin@example.com` exists without any role and DbSeeder runs
- **THEN** the user gains both roles and keeps their password

### Requirement: Seeding failures leave a retryable state
A failure to create a role or the user SHALL stop seeding with an error, record nothing, and make DbSeeder exit with code 1. When the user was created in this run and a role assignment then fails, DbSeeder SHALL delete that user before failing, so the next run can start clean. It SHALL NOT delete a user that existed before the run.

#### Scenario: Role assignment fails
- **WHEN** DbSeeder creates `admin@example.com` and adding the `Admin` role fails
- **THEN** the new user is deleted, `RolesAndAdmin_v1` is not recorded, and DbSeeder exits with code 1

### Requirement: Optional sample data
When `SampleData:Enabled` is `true` (any letter case), DbSeeder SHALL also add a sample dataset after the roles step. It SHALL be written in one transaction, SHALL create no audit-log entries, and SHALL be recorded as `SampleData_v1` so it is added at most once. It SHALL be refused, and DbSeeder SHALL exit with code 1, when the database has already run the legacy classification migration.

#### Scenario: Demo database
- **WHEN** DbSeeder runs with `SampleData__Enabled=true` on a fresh database
- **THEN** three years of receipts exist, `SampleData_v1` is recorded, and the audit log has no entries for them

#### Scenario: Flag off
- **WHEN** `SampleData:Enabled` is unset or `false`
- **THEN** no sample data is added

#### Scenario: After legacy migration
- **WHEN** sample data is enabled and the database has a legacy migration record
- **THEN** no sample data is written and DbSeeder exits with code 1

### Requirement: Sample dataset shape
The sample dataset SHALL hold accounts, cards, receipts, line items, adjustments and one transaction per receipt. It SHALL cover the three years ending on the server's local today, at 3 to 5 receipts per week. A receipt SHALL stop adding items once they would pass $400, provided it has the store's minimum item count. About 2% of receipts SHALL be out of balance by $1 to $15. The same local date SHALL produce the same dataset.

#### Scenario: Reconciliation content
- **WHEN** sample data is seeded
- **THEN** the out-of-balance report lists a small number of receipts whose transaction differs from the receipt total

#### Scenario: Repeatable on the same day
- **WHEN** two empty databases are seeded on the same local date
- **THEN** they hold identical sample data

### Requirement: Local Aspire start order
The Aspire host SHALL run PostgreSQL from `pgvector/pgvector:0.8.7-pg17` with a persistent volume and pgAdmin, with database `receiptsdb`. DbMigrator SHALL wait for the database. DbSeeder SHALL wait for DbMigrator to finish and SHALL run with `AdminSeed__Email=admin@receipts.local`, `AdminSeed__Password=Admin123!@#` and `SampleData__Enabled=true`. The API SHALL start only after DbSeeder finishes. The frontend SHALL use plain HTTP port 5173.

#### Scenario: Fresh local run
- **WHEN** a developer starts the Aspire host with no data volume
- **THEN** the schema is migrated, `admin@receipts.local` and sample data are seeded, and only then does the API start

### Requirement: Container start sequence
The container entry point SHALL exit with an error when any of `/secrets/pg_password`, `/secrets/jwt_key` or `/secrets/admin_password` is missing. It SHALL export them as `POSTGRES_PASSWORD`, `Jwt__Key` and `AdminSeed__Password`. It SHALL then run DbMigrator, then DbSeeder, then the API, and a failing step SHALL stop the start. When `/data/.seeded` is absent, it SHALL print the seed Admin's email and where to read the password, and then create that file. It SHALL NOT print any secret's value.

#### Scenario: Missing secret
- **WHEN** the secrets volume has no `jwt_key`
- **THEN** the container prints `ERROR: /secrets/jwt_key not found` and exits without migrating

#### Scenario: Migration fails
- **WHEN** DbMigrator exits with code 1 during start
- **THEN** neither DbSeeder nor the API runs

#### Scenario: First start
- **WHEN** the container starts with `/data/.seeded` absent
- **THEN** the log names the seed Admin's email and `/secrets/admin_password`, and does not contain the password

#### Scenario: Second start
- **WHEN** the container starts again with `/data/.seeded` present
- **THEN** it migrates, seeds and starts the API, and does not print the Admin banner

### Requirement: Container runtime environment
The container SHALL run the app as the `app` user with `PUID` and `PGID`, both defaulting to 1654. It SHALL set `TMPDIR=/data/tmp`, recreated empty on each start, when that folder is writable, and SHALL keep `/tmp` otherwise. Read-only parts of `/data` SHALL NOT stop the start. A command starting with `--chatgpt-` SHALL run the API with that command and skip migration and seeding.

#### Scenario: Read-only model mount
- **WHEN** `/data/models` is a read-only bind mount
- **THEN** the container notes that parts of `/data` are read-only and starts normally

#### Scenario: Operator command
- **WHEN** the container is run with `--chatgpt-login`
- **THEN** the API runs that command without migrating or seeding

### Requirement: Compose generates secrets once
The bundled Compose file SHALL generate `pg_password`, `jwt_key` and `admin_password` in the `secrets` volume before the database starts, and SHALL keep any that exist. `pg_password` and `jwt_key` SHALL be 48 characters from `A-Za-z0-9+/`. `admin_password` SHALL be 44 letters and digits, then 2 symbols from `!@#%&*`, 1 digit and 1 uppercase letter. The app SHALL start only after the database reports healthy.

#### Scenario: Restart keeps secrets
- **WHEN** `docker compose up -d` runs a second time
- **THEN** the existing secrets are kept and the init step reports each one as skipped

### Requirement: Required API settings
The API SHALL refuse to start without a valid `Jwt:Key`, as defined by `authentication`; the container supplies it from `/secrets/jwt_key`. Error reporting to Sentry SHALL use `SENTRY_BACKEND_DSN`, then `SENTRY_DSN`, and SHALL be off when both are empty. When `/data` exists, data-protection keys SHALL be stored in `/data/DataProtection-Keys` so they survive restarts.

#### Scenario: Sentry off by default
- **WHEN** neither `SENTRY_BACKEND_DSN` nor `SENTRY_DSN` is set
- **THEN** the API starts and reports no errors to Sentry

#### Scenario: Backend DSN wins
- **WHEN** both `SENTRY_BACKEND_DSN` and `SENTRY_DSN` are set
- **THEN** the API reports to the `SENTRY_BACKEND_DSN` project

### Requirement: Console logging
The API SHALL always write logs to the console in the form `[HH:mm:ss LVL] [CorrelationId] message`. The minimum level SHALL be Debug in Development and Information elsewhere. Framework `Microsoft.*` logs SHALL be limited to Warning, except host-lifetime messages at Information.

#### Scenario: Production log level
- **WHEN** the API runs with `ASPNETCORE_ENVIRONMENT=Production`
- **THEN** Debug messages are not written and Information messages are

### Requirement: Telemetry export settings
The API SHALL export traces, metrics and logs over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set and not blank. `OTEL_EXPORTER_OTLP_PROTOCOL` SHALL accept `grpc` (the default) and `http/protobuf`, which treats the endpoint as a base URL. Any other protocol SHALL stop startup with a message naming the variable. `service.name` SHALL come from `OTEL_SERVICE_NAME`, then `OTEL_RESOURCE_ATTRIBUTES`, then the app's name. Health-endpoint requests SHALL NOT be traced.

#### Scenario: No collector
- **WHEN** `OTEL_EXPORTER_OTLP_ENDPOINT` is unset
- **THEN** the API logs to the console only and exports no telemetry

#### Scenario: Unsupported protocol
- **WHEN** the endpoint is set and `OTEL_EXPORTER_OTLP_PROTOCOL=http/json`
- **THEN** the API fails to start with a message naming `OTEL_EXPORTER_OTLP_PROTOCOL`

### Requirement: Telemetry headers and attributes
`OTEL_EXPORTER_OTLP_HEADERS` SHALL be read as comma-separated `key=value` pairs, split at the first `=`, trimmed and percent-decoded. Empty entries SHALL be skipped. An entry with no key SHALL stop startup with a message that gives only its position, never a header value. A malformed `OTEL_RESOURCE_ATTRIBUTES` entry SHALL be skipped.

#### Scenario: Malformed header
- **WHEN** `OTEL_EXPORTER_OTLP_HEADERS` is `Authorization=Basic abc,=secret`
- **THEN** startup fails with a message that entry 2 is not in key=value form, and the message does not contain `secret` or `abc`

#### Scenario: Base64 header value
- **WHEN** the header is `Authorization=Basic dXNlcjpwdw==`
- **THEN** the exporter sends `Authorization: Basic dXNlcjpwdw==` with its `=` padding kept

### Requirement: Operator database backup script
`scripts/backup.cs` SHALL dump the Compose database with `pg_dump --clean --if-exists`, using `POSTGRES_USER` and `POSTGRES_DB` (defaults `receipts`, read from `.env` when present). It SHALL write the dump gzip-compressed to `receipts_<yyyyMMdd_HHmmss>.sql.gz` in `./backups`, or in the folder given as its argument. It SHALL then delete `receipts_*.sql.gz` files in that folder last written more than 7 days ago. When `pg_dump` fails, it SHALL exit with code 1.

#### Scenario: Nightly backup
- **WHEN** the script runs with `/mnt/usb` and that folder holds a 10-day-old backup
- **THEN** a new `receipts_<timestamp>.sql.gz` is written there and the 10-day-old file is deleted

### Requirement: Operator database restore script
`scripts/restore.cs <backup.sql.gz>` SHALL do nothing unless the operator answers `y`. It SHALL stop the app first and exit with code 1, database unchanged, if that fails. It SHALL save the current assistance usage ledger beside the backup and restore the dump in one transaction; an empty dump SHALL fail. It SHALL then apply the `category-assistance` restore fence, which turns consent off, and restart the app. On failure, it SHALL leave the app stopped.

#### Scenario: Declined
- **WHEN** the operator answers `n` at the prompt
- **THEN** the script exits with code 0 and nothing is stopped or changed

#### Scenario: Restore succeeds
- **WHEN** the operator confirms a valid backup
- **THEN** the app is stopped, the database is replaced, assistance consent is disabled, the app is started, and the script prints that the restore was reconciled

### Requirement: Recovering a failed restore
When a restore fails after the app was stopped, the script SHALL print the error and the saved ledger path, and exit with code 1. `scripts/restore.cs --reconcile [ledger.csv]` SHALL re-run only the fence and the restart. It SHALL refuse with an error, leaving the app stopped, when the assistance schema is missing. Without a ledger, it SHALL mark today's assistance allowance as used up.

#### Scenario: Restored dump predates assistance
- **WHEN** the restored dump has no assistance tables
- **THEN** the script stops with "Assistance schema is absent. Apply migrations, then run --reconcile with the saved ledger before starting the app." and the app stays stopped

### Requirement: Update script backs up and rolls back
`scripts/update.cs [tag]` SHALL back up the database first, continuing with a warning if that fails. It SHALL pull and start the app with `IMAGE_TAG` set to the tag (default `latest`). It SHALL poll `http://localhost:<APP_PORT>/api/health` (port default 8080) every 2 seconds for up to 60 seconds, and exit with code 0 on a successful response. Otherwise it SHALL restart the previous image, when known, and exit with code 1.

#### Scenario: New image never becomes healthy
- **WHEN** the new image's health endpoint does not answer successfully within 60 seconds
- **THEN** the script starts the previous image again and exits with code 1

### Requirement: Secret file permissions
On every run, the bundled Compose file's init step SHALL set `jwt_key` and `admin_password` to owner `root:root` and mode `0600`, and `pg_password` to owner `root`, group `999` (the database's group) and mode `0640`, whether it generated the file or kept it.

#### Scenario: Upgraded installation
- **WHEN** the secrets volume holds files with mode `0644` from an earlier release and `docker compose up -d` runs
- **THEN** the files keep their contents and end with those owners and modes, and the database and app start
