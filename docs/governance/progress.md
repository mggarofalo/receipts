# Architecture governance progress

Branch `refactor/architecture-entropy-reduction`. Each round is one closed loop: verify the
finding against real callers, change and migrate every caller, delete the replaced code, verify,
add a guard where one is cheap, and record it here. Open work lives in the [task pool](task-pool.md).

## Baseline (2026-11-27, main `ff35bd3f`)

- `dotnet build Receipts.slnx`: 0 warnings, 0 errors.
- Unit tests: 4,947 passed (Domain 133, Application 1,243, Infrastructure 1,878, API 1,667,
  AppHost 3, Infrastructure.IntegrationTests non-integration 23).
- Client: `tsc -b` clean, ESLint 0 errors / 1 warning, Vitest 4,037 passed in 322 files.
- Client `audit:dead-code`: exits 1 (2 unreachable files, 15 unused exports).

## Architecture map (summary)

- **Projects:** Common ← Domain ← Application ← Infrastructure ← API; Tools (DbMigrator, DbSeeder,
  DbExporter) depend on Infrastructure; AppHost orchestrates. No project cycles.
- **Application:** CQRS handlers for core entities (`Commands/`, `Queries/`) plus feature ports
  (`Taxonomy/`, `Classification/`, `Normalization*/`, `Envelopes/`, `Duplicates/`).
- **Infrastructure:** EF Core/PostgreSQL, 12 repositories behind core-entity services, ~87 feature
  services using `ApplicationDbContext` directly, YNAB/Jev/ChatGPT adapters, background workers.
- **API:** 38 controllers — 18 via Mediator, 20 calling Application ports directly (see P3).
- **Client:** React 19 + TanStack Query; generated `openapi-fetch` client with error
  normalisation middleware; `useSessionMutation` wraps every mutation; `queryKeys` factory and
  `invalidateDomainChange` policy in `lib/query-invalidation.ts`.

## Rounds

### Round 1 — build hygiene

- `Directory.Build.targets`: the git-hooks target no longer uses cmd-only redirection, so restores
  on macOS/Linux stop creating a `nul` file. (X1)
- Deleted orphan `tests/Common.Tests` and `tests/Presentation.Shared.Tests`. (X0)

### Round 2 — tier-1 backend, client dead code, first guards

Fixed:
- **Bug:** `GET /api/categories|subcategories?sortBy=isActive` passed validation but sorted by name.
  Both repositories now map `isActive`. (B1)
- Account merge audit rows go through `AddSemanticAuditEntry`, so they honour `AuditingEnabled`
  like every other semantic audit; the private builder and the service's accessor dependency are
  gone. (B12)

Consolidated or deleted:
- Eight `Response.OnStarting` content-type hacks; every problem result already writes
  `application/problem+json`. (B2)
- Dead service and repository members: `IService<T>.GetCountAsync`, unfiltered `GetAllAsync` on
  seven services (kept on Transaction and Adjustment), `GetSubcategoryCountAsync`,
  `ICardService.GetByTransactionIdAsync`, and test-only repository overloads. (B3)
- Auth policy and claim names now come from `AuthPolicies` and `AuthClaimTypes`. (B6)
- Config keys read as literals now come from `ConfigurationVariables`; the API's unused
  `AdminSeed` block is gone. (X4)
- `RegisterApplicationServices` lost its unused `IConfiguration` parameter. The migration partial
  `OrganizationDiscoveryTriggers` stays in `Configurations/` (the pre-commit migration check would
  read it as a migration); a comment now explains its namespace. (B22)
- The embedding-model download client opts out of the inherited resilience handler, as its
  comment always claimed; the `EXTEXP0001` suppression covers only the calls that need it. (X6, X16)
- Client: 2 unreachable files, 9 dead hooks/helpers and their tests, the dead
  `ynabUnmappedEnvelopes` cache key and a deprecated test alias. (C1)
- `docs/react` no longer contradicts the invalidation and error-presentation docs. (C22)
- The hooks target in `Directory.Build.targets` no longer reports git's config-lock races as
  build warnings (a regression from round 1's fix, caught by the strict build).

Guards added:
- `SortableColumnsParityTests`: every Application sort allowlist has a matching repository
  dictionary, and new allowlists must join the test. Verified to fail without the B1 fix. (E3)
- `audit:dead-code --check` now also fails on unused exports, with an explicit
  `retainedExports` list for test seams, and a stale-entry check. (E6, partly)
- ESLint: bare `fetch`, direct `useMutation` and `axios` are errors outside their owners. (C2/E5)

Dropped after the deletion test: C14 (`showApiError` is the only 401 teardown for `/api/auth/*`),
X11 (CLI tools need Infrastructure's `TimeProvider` registration), the `useFuzzySearch` debounce.
