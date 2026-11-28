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

### Round 3 — one rejection contract; taxonomy writes and shared client queries

Backend ([ADR](../decisions/2026-11-27-rejection-exceptions.md), designed from two independent
proposals and a synthesis):
- `RejectionException` is the base of the four status-carrying exceptions. `ApiProblem` holds the
  only status → title/type table; `ForbiddenProblem` and `ServiceUnavailableProblem` use it.
- The middleware translates every rejection the same way. Fixes: an uncaught Taxonomy 403 is
  titled "Forbidden" (was "Conflict"), Taxonomy problems keep their extensions, an uncaught
  `NormalizationAiException` keeps its status instead of becoming a 500, and 5xx rejections are
  logged.
- 36 controller catch arms delegate to typed `ApiProblem` overloads; ten 409 responses that
  dropped extensions now carry them. Deliberate overrides (ChatGPT text, fixed 404, catalog → 400,
  restructure `errors` join) are unchanged.
- Guards: reflection test (a status-carrying exception must derive from `RejectionException`),
  status-table theory, wire characterisation tests across 13 controllers.

Client:
- `useTaxonomyChange` is the one writer of `/api/taxonomy/changes` (was two inline copies). It
  settles through the shared taxonomy policy with stale-read cancellation, so local edits now also
  refresh the category-trends report. A non-409 failure no longer refetches anything. (C6)
- `useCategoryAssistanceStatus` replaces four copied queries. (C7)
- Raw query keys identical to `queryKeys` entries now use the factory; a historical taxonomy
  revision shares its cache entry with category mapping (same endpoint and type). (C5, partly)
- A React render-cycle review found that the first version of the hook dropped the old
  cancel-before-invalidate step; fixed, with tests that fail without it.

### Round 4 — shared helpers, time, and enforcement in CI

Backend:
- One claim lookup: `UserClaims.FindUserId()` (nullable) and `ActorId()` (empty when missing)
  replace ~35 copies, including eight private `Actor` members; `CurrentUserAccessor` delegates to
  it. Every replaced read used `NameIdentifier`, and each site kept its null handling. (B11)
- `PostgresErrorExtensions.IsUniqueViolation` replaces nine inline catches and a private helper. (B13)
- `LikePattern` replaces three copies of LIKE escaping. (B14)
- `ReceiptItem.ComputeTotal` is the one line-total rule; the API mapper and sample seeder use it. (B20)
- Dashboard and report date defaults, the earliest-year fallback and the sample seeder read
  "today" from the injected `TimeProvider` (`LocalToday`), so tests can control it. (X9)

Enforcement:
- `BannedApiAnalyzers` bans `DateTime.Now` and `DateTime.Today` in every `src/` project (RS0030,
  an error under warnings-as-errors). (E2)
- `ApiInfrastructureDependencyTests`: the API may use Infrastructure only from `Program.cs` and
  `Configuration/`, plus a ratcheting allowlist of nine files, each with its reason. (E1)
- CI now runs what only pre-commit ran: spec drift and problem contract, Spectral, the script and
  runner tests, and the client dead-code audit. (E6)

Client:
- `lib/format.ts` owns currency (`formatCurrency`, `formatCurrencyWhole`, `formatMilliunits`),
  date (`formatTimestampDate`, `formatDateTime`) and relative time; ~20 local copies are gone. (C3, C4)
- Visible fixes: YNAB split comparison and recycle-bin amounts gain thousands separators, and
  recycle-bin negatives read `-$5.00` (was `$-5.00`). Two views that used the browser locale now
  use en-US like the rest of the app.

### Round 5 — paging, notifications, soft delete, project settings; client types and shared UI

Backend:
- `PageRequest` validates offset, limit and sort for 28 endpoints with byte-identical messages
  (including the two negative-offset wordings). Endpoints that combine paging with other
  conditions keep their own checks. (B4)
- `CommittedEntityType` names all 18 notified entities and `EntityChangeNames` is the only map to
  SignalR wire strings; controllers no longer pass string names, and `CommittedChangePublisher`
  lost its copy of the table. A test pins every wire string. (B17)
- The soft-delete query filter is applied once for every `ISoftDeletable` root (11 copies gone);
  a test asserts the filter set exactly. `has-pending-model-changes` reports none. (B18)
- `YnabSplitCalculator` and `YnabConvert` (pure code) moved from Infrastructure to Application. (B21)
- `Directory.Build.props` sets the target framework, implicit usings and nullable for all 24
  projects; each project's evaluated settings are unchanged. (X13)

Client:
- Hand-written API row types and their casts are gone (11 casts). Removing them exposed a bug: the
  command palette read `userId` where the API sends `id`, so user rows had undefined React keys.
  (C10)
- `fetchAllOffsetPages` replaces five fetch-all loops. (C12)
- `ConfirmDeleteDialog` (alert dialog) replaces four bulk-delete dialog copies; Escape still
  closes it, an outside click no longer does, as with the app's other destructive confirmations. (C15)
- `usePersistedChoice` guards the Accounts/Cards status-filter storage, keeping saved values. (C17)
- Unused `Chip`/`Tag` primitives and the duplicate primitive `Checkbox` are deleted; the dead-code
  audit no longer counts `X.displayName = …` as a use, which is what had hidden them. (C20)

### Round 6 — delete guards in the write path, workers, options; client exports and errors

Backend:
- Account, card, category and subcategory deletes check for references inside the delete's own
  transaction after `SELECT … FOR UPDATE` (`RowLock`), and reject with `ResourceInUseException`
  (a `RejectionException`) carrying the same 409 detail and extensions. Four controllers lost their
  second dependency. A lost race on accounts/cards now returns that 409 instead of a 500 from the
  foreign key. Category/subcategory references by name remain open (B23). (B9)
- Options bind one way, `AddOptions<T>().BindConfiguration(T.SectionName)` (Infrastructure binds the
  section it is given); every section name is unchanged. `YnabClientOptions` stays unbound on
  purpose. (X5)
- `PollingDelay.WaitAsync` on the injected `TimeProvider` replaces 15 hand-rolled delay loops in 11
  workers; intervals and error handling are unchanged. (X7)
- `ICommittedChangePublisher` is a required dependency (seven services, eight convenience
  constructors removed). `/api/health` keeps its route and body but checks the database through a
  new Application port, so `HealthController` left the architecture allowlist. (B22)

Client:
- Every module uses named exports, including `client` (202 files codemodded); ESLint rejects
  default exports. Report views stay lazily loaded. (C21, E5)
- Report CSV exports reuse each report hook's fetch function. (C11)
- `if (error) throw error` is the one failure path for the shared client (38 `toApiError` copies
  gone); the middleware now also stamps the HTTP status over a body whose `status` disagrees. Fixed:
  a bodiless 409 from card merge became a malformed conflict object. (C9)
- Raw `.empty` markup uses `EmptyState`. (C19)

Verification beyond unit tests: the PostgreSQL lane (1,198 tests) passes on this branch.

### Round 7 — YNAB through Application, one clock; pages talk to hooks only

Backend:
- `YnabController` uses only Application: `GetYnabAccountsQuery` owns the closed-account filter,
  the categories handler owns the hidden filter, the selected budget is always read through its
  query, and `YnabAuthException` is part of the Application port contract. The controller left the
  architecture allowlist. Wire tests pin every YNAB response, including the bodiless 503s. (B10)
- The unreachable account-delete transaction guard is gone; the card guard covers it. (B24)
- Every `DateTime(Offset).UtcNow` in `src/` reads the injected `TimeProvider` (68 sites, no
  exemptions), and the banned-API list now includes `UtcNow` and `DateTimeOffset.Now`. (X10)

Client:
- No page or component calls the API client; ~35 calls moved into hooks
  (`useHistoricalOperations`, `useApiKeys`, `useJevConnection`, `useCategoryAssistance`).
  Mutations that pages await opt out of offline pausing (`failFastOffline`) so they fail fast like
  the direct calls did, a review finding. ESLint now rejects `client` imports in pages/components. (C8)
- Every query key comes from the `queryKeys` factory (85 replaced, identity checked by script), and
  ESLint rejects inline `queryKey` arrays. (C5)

Verification beyond unit tests: the PostgreSQL lane (1,213 tests) passes.

### Round 8 — cancellation, stable dialog text, robust hook tests, shared script helpers

Client:
- Every TanStack query function forwards the abort signal (33 fixed); ESLint rejects a `queryFn`
  that takes no context. (C13)
- `ConfirmDeleteDialog` keeps the text the person confirmed through its close animation, fixing
  "delete 0 item(s)" for all four bulk-delete callers. (C25)
- The slowest pre-commit tests use delay-free `userEvent` and paste where typing is not under test.
  That exposed two races the per-keystroke timers had masked: a category picker still loading, and
  a request recorder shared across tests. Both are fixed. (C27)
- Prettier's `endOfLine` matches the LF tree; the reformat decision is P13. (X19)

Backend and scripts:
- Six development scripts share `scripts/Shared/ScriptSupport.cs` through `#:include`. The three
  scripts run on the deployment host keep their own copies, because that host's SDK is not pinned
  and may predate `#:include`. (X18)
- B23 was investigated and dropped: item labels are free-text snapshots, so a writer-side lock was
  built, shown to work, and reverted because it enforced no invariant. Whether writers should reject
  deleted names is P12.

Process note: the pre-commit hook failed four times in round 7 under heavy machine load (load
average 25–90 from other sessions). Every failure was a 5 s test timeout or its fallout, and timing
showed no regression from the change. C27 makes those tests cheaper.
