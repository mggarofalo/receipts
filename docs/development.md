# Development Guide

Local development uses **.NET Aspire** to orchestrate all services — API, PostgreSQL, and PgAdmin — with a single F5 press in VS Code.

## Prerequisites

| Tool | Version | Purpose |
|------|---------|---------|
| [.NET 10 SDK](https://dot.net) | 10.0+ | Build and run the API |
| [Aspire CLI](https://aspire.dev/get-started/install-cli/) | Any | Orchestrate local dev stack from CLI |
| [Docker Desktop](https://www.docker.com/products/docker-desktop/) | Any | PostgreSQL container (Aspire manages it) |
| [Node.js](https://nodejs.org) | 26.x LTS (≥ 26.13.0) | React client and OpenAPI tooling; range in `package.json`, exact 26.13.0 in CI and Docker |
| [VS Code](https://code.visualstudio.com) | Any | Recommended IDE |
| [C# Dev Kit](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csdevkit) | Any | VS Code C# support |

> **Docker is required** — Aspire provisions PostgreSQL as a container automatically. You don't need to manage the database manually.

## Initial Setup

```bash
# Clone the repository
git clone https://github.com/mggarofalo/Receipts.git
cd Receipts

# Use any Node 26.x at or above 26.13.0 (e.g. `nvm use`, or Homebrew's node)
node --version

# Install Aspire CLI (if not already installed)
dotnet tool install --global Aspire.Cli

# Restore .NET packages and install tools (also configures native Git hooks)
dotnet restore Receipts.slnx

# Install Node dependencies (OpenAPI linting tools)
npm ci

# Pre-download the ONNX embedding model (~1.34 GB)
# Optional: the app fetches this itself on first start. Running it up front just means
# semantic features work immediately instead of a few minutes in.
dotnet run scripts/download-onnx-model.cs
```

Both npm workspaces use committed lockfiles and `npm ci`. Project lifecycle scripts remain
enabled because the client intentionally runs `patch-package` after installation. Dependency
install scripts are blocked unless listed in `allowScripts`: the client approves the locked
`esbuild` and `@sentry/cli` installers, while optional `fsevents` and `msw` scripts are explicitly
denied. Do not substitute `npm install` in setup or CI, as that can rewrite the lockfiles.
See [npm dependency security](npm-dependency-security.md) for the audit and update policy.

The model is stored per-machine, not per-checkout — `%LOCALAPPDATA%\Receipts\models` on
Windows, `~/.local/share/Receipts/models` elsewhere — so every clone and worktree shares one
copy. Override the location with `Embeddings__ModelPath`, or set `Embeddings__AutoDownload=false`
to require it be staged in by hand.

## F5 Debugging (Recommended)

1. Open the repository root in VS Code
2. Press **F5** (or **Run → Start Debugging**)
3. Select **"Launch Aspire AppHost"** if prompted
4. Wait ~30 seconds for all services to start

VS Code will automatically open the **Aspire Dashboard** in your browser.

### What Starts

| Service | Default URL | Description |
|---------|-------------|-------------|
| Aspire Dashboard | http://localhost:15888 | Observability — logs, traces, metrics |
| Frontend (Vite) | http://localhost:5173 | React client — **pinned**, see below |
| API (HTTP) | http://localhost:5000 | REST API |
| API (HTTPS) | https://localhost:5001 | REST API (HTTPS) |
| API Docs (Scalar) | http://localhost:5000/scalar | Interactive API documentation |
| PgAdmin | auto-assigned | PostgreSQL admin UI |

> **Note:** Aspire assigns dynamic ports and the defaults above may differ. Check the **Aspire Dashboard → Resources** view for the actual URLs assigned to each service in your session.

The frontend is the exception: `AppHost.cs` pins its endpoint to 5173 so tooling
that hardcodes the port, including Playwright's `webServer`, keeps working.
The endpoint is plain HTTP — there is no dev certificate on it, so `https://localhost:5173`
will fail the TLS handshake. Do not add a second endpoint to the frontend resource;
`AddViteApp` already declares one, and a duplicate produces a proxy that accepts
connections and then hangs forever (RECEIPTS-882, guarded by `tests/Receipts.AppHost.Tests`).

### Running Through aspire-broker

Agents start the AppHost with `aspire-broker`, which runs it in Aspire's isolated mode by
default. Register the AppHost with the `http` launch profile, so that it starts on a machine
with no HTTPS dev certificate, then start it:

```bash
aspire-broker register src/Receipts.AppHost/Receipts.AppHost.csproj \
  --arg --launch-profile --arg http --env ASPIRE_ALLOW_UNSECURED_TRANSPORT=true
aspire-broker start
```

Aspire gives the API the launch profile with the AppHost profile's name, which is why the API
has an `http` profile too. Under isolation the URLs in the table above don't apply:

- **The frontend port is random.** The 5173 pin is ignored, so read the URL from
  `aspire describe` or the dashboard. The Vite proxy still reaches this copy's API, because
  Aspire passes it the API's port.
- **Each worktree gets its own Postgres volume**, named from the AppHost's path
  (`receipts.apphost-<hash>-postgres-data`). It is kept across starts, so two worktrees can run
  side by side with separate data.
- **`aspire-broker register --no-isolated`** (with the same `--arg` and `--env` options) gives
  the fixed ports instead: the frontend on 5173 and the API on 5000. Only one copy can run that way.

`start` returns once the AppHost is up, before its resources are. The first start in a new
worktree also runs `npm install` in `src/client`, so the frontend can take a minute or two more:
wait until `aspire describe` shows `api` and `frontend` as `Running`.

### Debug Configurations

- **Launch Aspire AppHost** — Starts the entire stack (API + DB + Dashboard)
- **Attach to API** — Attach debugger to a running API process for breakpoints
- **Debug All (AppHost + API)** — Launch AppHost and immediately attach the debugger to the API

## Aspire Dashboard

The dashboard provides full observability without any external tooling:

| View | What You See |
|------|-------------|
| **Resources** | All running services with health status |
| **Traces** | Distributed request traces across API → DB |
| **Metrics** | Request rates, response times, runtime stats |
| **Logs** | Structured logs from all services, searchable |
| **Console** | Raw stdout/stderr from each service |

### Database Tracing

EF Core queries are automatically traced and visible in the Traces view. Each HTTP request shows the full span tree including SQL statements executed against PostgreSQL.

## Running Without Aspire

If you prefer to run the API directly (without Docker/Aspire):

```bash
# Set database environment variables
export POSTGRES_HOST=localhost
export POSTGRES_PORT=5432
export POSTGRES_USER=postgres
export POSTGRES_PASSWORD=yourpassword
export POSTGRES_DB=receiptsdb

# Apply migrations and seed the database (required before first run)
dotnet run --project src/Tools/DbMigrator/DbMigrator.csproj
dotnet run --project src/Tools/DbSeeder/DbSeeder.csproj

# Run the API
dotnet run --project src/Presentation/API/API.csproj
```

The API does not self-migrate or self-seed. You must run DbMigrator and DbSeeder before starting the API. Re-run DbMigrator after pulling new migrations.

### Admin User Seeding

The DbSeeder creates an initial admin user when `AdminSeed__Email` and `AdminSeed__Password` are set. Under **Aspire**, these are passed automatically via `AppHost.cs`. For **standalone** runs, set the environment variables manually:

```bash
export AdminSeed__Email=admin@receipts.local
export AdminSeed__Password="Admin123!@#"
export AdminSeed__FirstName=Admin
export AdminSeed__LastName=User
dotnet run --project src/Tools/DbSeeder/DbSeeder.csproj
```

If the variables are absent, the seeder logs a warning and seeds only roles (no admin user). The seed is not recorded in `__SeedHistory` when admin config is missing, so you can re-run the seeder with the correct variables later.

> **Tip:** The `src/Tools/DbSeeder/appsettings.Development.json` file provides these defaults when
> you explicitly set `DOTNET_ENVIRONMENT=Development`; this tool has no launch profile that sets it
> automatically for `dotnet run`.

## Build and Test

These are the supported clean-checkout verification lanes. Use a Node 26.x runtime
at or above 26.13.0, run `dotnet restore Receipts.slnx` and `npm ci`, then use the
commands below. The PostgreSQL lane requires Docker; the model lane provisions and
verifies the pinned ONNX artifact before running real inference tests.

```bash
# Build entire solution
dotnet build Receipts.slnx

# Materialize openapi/generated/API.json in an isolated contract-generation process
dotnet run scripts/generate-api-contract.cs

# Run unit tests (same as CI)
dotnet test Receipts.slnx --filter "Category!=Integration"

# Run the real PostgreSQL/pgvector suite (requires Docker, not the ONNX model)
dotnet run scripts/run-prerequisite-tests.cs -- postgres

# Provision/check the pinned model, then run only real-model tests
dotnet run scripts/run-prerequisite-tests.cs -- model

# Measure catalog shortlist recall (Docker + model + a database to measure; a measurement, not a gate)
RECEIPTS_RECALL_CONNECTION="Host=...;Database=...;Username=...;Password=..." \
RECEIPTS_RECALL_OUTPUT=~/private/catalog-recall \
  dotnet run scripts/run-prerequisite-tests.cs -- catalog-recall

# Integration tests with no Docker/model prerequisite
dotnet test Receipts.slnx --filter "Category=Integration&Prerequisite!=Postgres&Prerequisite!=Model&Prerequisite!=CatalogRecall"

# Run tests for a specific project
dotnet test tests/Application.Tests/Application.Tests.csproj
```

### Integration Tests (Testcontainers)

The `Infrastructure.IntegrationTests` project runs EF Core against a real PostgreSQL instance via [Testcontainers](https://dotnet.testcontainers.org/). These tests catch bugs that InMemory unit tests cannot, such as:

- **DateTimeOffset UTC validation** — Npgsql rejects non-UTC offsets for `timestamptz` columns
- **Column type mapping** — `decimal(18,2)`, `uuid`, `text`, `date`, enum-to-string, pgvector
- **Soft-delete cascades** — parent deletion cascades `DeletedAt` to owned children via real SQL
- **Audit logging** — full `SaveChangesAsync` pipeline with real database round-trips
- **Query filters** — `HasQueryFilter` generates real SQL `WHERE` clauses

**Requirements:** Docker must be running. The tests automatically start and stop a PostgreSQL container — no manual database setup or ONNX model is needed. The lane command checks Docker first and exits with a prerequisite-specific message if it is unavailable.

**CI note:** Integration tests remain excluded from the CI unit-test step. PostgreSQL-backed tests additionally declare `Prerequisite=Postgres` and run in the **PostgreSQL Persistence** job. Real-model tests declare `Prerequisite=Model` and remain an explicit local lane because provisioning the pinned model downloads about 1.34 GB. The catalog recall harness declares `Prerequisite=CatalogRecall` and runs only through its own lane; see [catalog shortlist recall](normalization-evaluation/catalog-recall.md).

## Git Hooks

Git hooks are installed automatically by `dotnet restore` (or `bash .githooks/setup.sh`). Two hooks run on every commit:

### Commit Convention

All commits follow [Conventional Commits](https://www.conventionalcommits.org/) format: `<type>(<scope>): <description>`

| Types | `feat`, `fix`, `docs`, `refactor`, `test`, `chore` |
|-------|-----------------------------------------------------|
| Scopes | `api`, `client`, `domain`, `application`, `infrastructure`, `infra`, `common`, `shared`, `ci`, `deps`, `docs`, `hooks` |

Multiple scopes are allowed with a comma separator (e.g., `feat(api,client): add pagination`).

Examples:
- `feat(api): add pagination to receipts endpoint`
- `fix(client): prevent infinite re-render in TransactionForm`
- `chore: update dependencies`

**Enforcement:**
- **Local:** `commit-msg` hook runs `commitlint` on every commit (see `.githooks/commit-msg`)
- **CI:** PR title validation via `amannn/action-semantic-pull-request`, as the first step of the required `CI OK` check (squash-merge means the PR title becomes the commit on `main`). Fixing a bad title re-runs only `CI OK`, through `.github/workflows/pr-metadata.yml`; the commit is not re-tested.
- **Config:** `commitlint.config.mjs` at the repo root defines allowed types, scopes, and header length (100 chars max)

### `pre-commit` hook

Every `git commit` runs the quality pipeline, scoped to what is staged:

0. **Prerequisites** — `dotnet run scripts/worktree-setup.cs -- --check`
1. **OpenAPI spec lint** — `npx spectral lint openapi/spec.yaml`
2. **Code format check** — `dotnet format --verify-no-changes`
3. **Build with warnings-as-errors** — compiles without starting the API or requiring runtime secrets
4. **Server contract generation** — starts a non-serving extraction process with a scoped synthetic key
5. **Semantic drift check** — compares spec vs generated output for structural differences
6. **Unit tests** — `dotnet test --no-build --filter "Category!=Integration"`
7. **TypeScript types** — uses the client-pinned compiler
8. **ESLint** — uses the client-pinned ESLint version
9. **Frontend tests** — `vitest run`

Both modes also check migration integrity and regenerate staged OpenAPI client types.
When files under `runner/` are staged, both modes run its built-in Node protocol
tests. These use fake runtimes and require no SDK installation, credentials, or network.

**Scoping.** The hook reads `git diff --cached --name-only --no-renames` and runs
only the blocks those paths can affect. The rules live in
`.githooks/precommit-scope.sh`; in short:

| Staged path | Spec lint | .NET (format, build, contract, drift, tests) | Client (tsc, eslint, vitest) | Runner tests |
| --- | :-: | :-: | :-: | :-: |
| `docs/`, `openspec/`, `.claude/`, `.agents/`, `AGENTS.md`, `CLAUDE.md`, any `README.md`, `LICENSE` | | | | |
| `src/client/` | | | ✓ | |
| `src/`, `tests/`, `tools/`, `scripts/`, `Directory.*`, `Receipts.slnx`, `nswag.json`, `.config/` | | ✓ | | |
| `openapi/`, `.spectral.yaml` | ✓ | ✓ | ✓ | |
| root `package*.json`, `scripts/*.mjs` | ✓ | ✓ | | |
| `runner/` | | ✓ | | ✓ |
| `test-data/` | | ✓ | ✓ | |
| anything else (`.githooks/`, `.github/`, `.editorconfig`, Docker files, new top-level files) | ✓ | ✓ | ✓ | ✓ |

The hook prints the chosen scope, and each skipped step says why. An unknown path runs
everything, so add a rule only once you know what reads the path, and cover it in
`.githooks/precommit-scope.test.sh`. To force every block:
```bash
PRECOMMIT_ALL=1 git commit -m "message"
```

For faster iteration, quick mode runs prerequisites, format, tsc, and eslint plus those conditional checks (still scoped):
```bash
PRECOMMIT_QUICK=1 git commit -m "message"
```

## OpenAPI Spec-First Workflow

All API changes follow a spec-first workflow:

1. Edit `openapi/spec.yaml` — this is the single source of truth
2. `npm run lint:spec` — validate the spec
3. `dotnet build` — regenerates DTOs and compiles without runtime secrets
4. `dotnet run scripts/generate-api-contract.cs` — materialize the server contract in extraction mode
5. `npm run check:drift` — verify spec and implementation stay in sync

See **[docs/api-guidelines.md](api-guidelines.md)** for the full spec-first workflow details.

## Troubleshooting

### Port conflicts
If ports 5000/5001 are in use, Aspire will pick alternative ports. Check the Dashboard Resources view for the actual URLs.

### Docker not running
Aspire requires Docker to provision the PostgreSQL container. Start Docker Desktop before pressing F5.

### Database connection issues
The API waits for PostgreSQL to be healthy before starting (`.WaitFor(db)` in AppHost). If the API starts before the database is ready, Aspire restarts it automatically.

### Pre-commit hook failures
- **Spec lint fails** — fix the OpenAPI spec error reported by Spectral
- **Format fails** — run `dotnet format Receipts.slnx` to auto-fix
- **Drift check fails** — the spec and generated API are out of sync; update the spec or the implementation to match
- **Tests fail** — fix the failing tests before committing

## Releases

See **[docs/releases.md](releases.md)** for the full release process. Releases are tag-driven: pushing a `vX.Y.Z` git tag on `main` publishes Docker images to GHCR and creates a GitHub Release with auto-generated notes. The .NET version is derived from the tag by MinVer.

### Dependency security validation (RECEIPTS-986)

The XML cryptography packages are pinned to 10.0.13 and MessagePack to 2.5.303,
including AppHost's explicit package reference. Package resolution alone does not
prove runtime remediation: the API can prune XML package references in favor of
the ASP.NET shared framework. Update the installed runtime and pull/redeploy the
patched `aspnet:10.0-noble` container image as well.

The refactor baseline also exposed ImageSharp 3.1.12 advisories. Its replacement
and removal of the unused PDF converter are tracked in RECEIPTS-988. Validate the
combined dependency changes with strict server-contract extraction; an ordinary
build is not equivalent evidence. Do not disable audit or lower warning severity.
CI configuration and coverage thresholds remain unchanged.
