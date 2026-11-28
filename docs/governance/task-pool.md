# Architecture governance task pool

The open list of architectural entropy found by the 2026-11-27 scan, ordered within each tier
by value over risk. [Progress](progress.md) records what each round changed. Items that need a
product or architecture decision are under **Pending confirmation** and are not worked until
the owner decides.

Status: `open`, `done (round N)`, `pending` (needs a decision), `dropped` (with reason).

## Tier 1 — mechanical, low risk

| ID | Area | Finding | Status |
|----|------|---------|--------|
| B1 | API sort | Category/Subcategory accept `sortBy=isActive` but repositories only map `name`; the request silently uses the default sort. Sort allowlists are defined twice (Application `SortableColumns`, repository dictionaries). | done (round 2) |
| B2 | API errors | 8 `Response.OnStarting(... "application/problem+json")` hacks left over from before `ApiProblem`. | done (round 2) |
| B3 | Dead code | `IService<T>.GetCountAsync` (0 callers), unfiltered `GetAllAsync` on 7 services, `ICategoryService.GetSubcategoryCountAsync`, `ICardService.GetByTransactionIdAsync`. | done (round 2) |
| B6 | Auth | `"RequireAdmin"` (~36), `"ApiKeyId"`, `"must_reset_password"` as string literals; `AuthClaimTypes` exists. | done (round 2) |
| B12 | Audit | `AccountMergeService` hand-builds audit rows, skipping the `AuditingEnabled` switch that `AddSemanticAuditEntry` honours. | done (round 2) |
| B13 | Persistence | Postgres unique-violation catch inlined 7 times; `IsViolation` helper exists in `EnvelopeServices`. | done (round 4) |
| B14 | Persistence | LIKE escaping copied 3 times. | done (round 4) |
| B20 | Domain | API `ReceiptItemMapper` recomputes line totals with its own rounding and hard-coded USD. | done (round 4) |
| B22 | Misc | Unused `IConfiguration` parameter; namespace/folder mismatch in `OrganizationDiscoveryTriggers.cs`; redundant `NullCommittedChangePublisher` fallbacks; `HealthController` injects `ApplicationDbContext` and duplicates ServiceDefaults health checks. | done (round 6) |
| X1 | Build | `Directory.Build.targets` hook target used cmd syntax and wrote `nul` on Unix. | done (round 1) |
| X0 | Tests | Orphan `tests/Common.Tests` and `tests/Presentation.Shared.Tests` (referenced a deleted project). | done (round 1) |
| X4 | Config | Config keys read as literals outside `ConfigurationVariables`; OTLP endpoint key duplicated. | done (round 2) |
| X11 | DI | `TimeProvider` registered 3 times plus 2 `?? TimeProvider.System` fallbacks. | dropped: Infrastructure's registration is needed by the CLI tools; the two `?? TimeProvider.System` fallbacks now resolve from DI (round 2) |
| X6 | HTTP | YNAB and embedding-download clients stack the standard resilience handler under their own. | partly done (round 2): embedding download opts out; YNAB moved to P8 |
| X16 | Build | `EXTEXP0001` suppression wraps ~30 unrelated lines. | done (round 2) |
| C1 | Client dead code | 2 unreachable files and 13 unused exports; `audit:dead-code` exits non-zero on main. | done (round 2) |
| C2 | Client lint | No lint rule bans bare `fetch`, direct `useMutation`, or `axios`; all are clean today. | done (round 2) |
| C9 | Client errors | 38 redundant `throw toApiError(...)`; stale comment in `problem-details.ts`. | done (round 6) |
| C13 | Client queries | 35 query functions drop the abort signal. | done (round 8) |
| C14 | Client toast | `showApiError` duplicates the 401 teardown owned by `api-client`. | dropped: not a duplicate. `/api/auth/*` 401s bypass the refresh middleware, so `showApiError` is their only teardown |
| C24 | Client misc | `attemptTokenRefresh` re-export; empty `src/types/`; `useFuzzySearch` hand-rolled debounce. | partly done (round 2): empty `src/types/` removed; `useFuzzySearch` kept (its clear resets the debounced value immediately); re-export kept (low value) |

## Tier 2 — consolidation, moderate effort

| ID | Area | Finding | Status |
|----|------|---------|--------|
| B4 | API paging | Offset/limit/sort validation copied 24 times in 13 controllers. | done (round 5); RestructurePlans, HistoricalReclassifications, CategoryAssistance and Reports keep combined/page-based checks |
| B7 | API errors | Four status-carrying exception types mapped to ProblemDetails in ~18 controller switches plus the middleware, which disagree (403 labelled Conflict, extensions dropped, `NormalizationAiException` unmapped → 500). | batch 1 done (round 3, [ADR](../decisions/2026-11-27-rejection-exceptions.md)); collapses and 403 codes → P11 |
| B9 | API | Delete-in-use checks done in 4 controllers, separate from the delete (race). | done (round 6) |
| B10 | YNAB | `YnabController` mixes Mediator, services and the YNAB client; catches an Infrastructure exception. | done (round 7) |
| B11 | Auth | Current-user id resolved ~30 ways; `Actor` property copied into 8 controllers. | done (round 4) |
| B17 | Realtime | Controllers notify with 56 string entity names; Infrastructure uses `CommittedEntityType`. | done (round 5) |
| B18 | Persistence | Soft-delete query filter repeated in 11 configurations. | done (round 5) |
| B21 | Layering | `YnabSplitCalculator` is pure logic living in Infrastructure. | done (round 5) |
| X5 | Config | Options bound four different ways; `YnabClientOptions` never bound. | done (round 6) |
| X7 | Workers | ~12 background services hand-roll the same delay loop, bypassing `TimeProvider`. | done (round 6) |
| X9 | Time | `DateTime.Today` defaults in Dashboard/Reports controllers use server-local zone. | done (round 4) |
| X10 | Time | `DateTimeOffset.UtcNow` direct use (~74) alongside injected `TimeProvider` (~75). | done (round 7) |
| X13 | Build | Each csproj repeats TFM/Nullable/ImplicitUsings; warnings-as-errors only on CLI. | done (round 5) |
| X19 | Client format | `src/client/.prettierrc.json` sets `endOfLine: "crlf"` while committed client files are LF, and the tree is not Prettier-clean; `format:check` runs nowhere. Pick one formatter contract and enforce it. | config fixed (round 8): `endOfLine: lf`; tree-wide reformat and enforcement → P13 |
| X18 | Scripts | `GetRepoRoot`/`LoadEnvFile` copied into 9/4 file-based scripts. | done (round 8): `scripts/Shared/ScriptSupport.cs` via `#:include` for the six development scripts; update/rollback/backup keep their copies because the deployment host's SDK is unpinned |
| C3 | Client format | Currency formatting reimplemented ~14 times. | done (round 4) |
| C4 | Client format | Relative-time and date helpers duplicated; local `formatDate` shadows the shared one. | done (round 4) |
| C5 | Client queries | ~86 raw query-key arrays; several duplicate factory entries. | done (round 7) |
| C6 | Client taxonomy | Taxonomy change implemented twice; both skip the shared invalidation policy (stale category trends). | done (round 3) |
| C7 | Client | Category-assistance status query copied 4 times. | done (round 3) |
| C8 | Client | ~37 direct `client.*` calls in 9 pages/components. | done (round 7) |
| C10 | Client types | Hand-written API row types plus casts in Cards/Accounts/Receipts/ReceiptItemForm. | done (round 5) |
| C11 | Client reports | CSV exports repeat report hooks' request mapping. | done (round 6) |
| C12 | Client | Fetch-all-pages loop written six times. | done (round 5) |
| C15 | Client UI | Bulk-delete confirm dialog copied 4 times. | done (round 5) |
| C17 | Client | Status-filter `localStorage` access unguarded, copied twice. | done (round 5) |
| C19 | Client UI | Raw `className="empty"` markup instead of `EmptyState`/`ErrorState`. | done (round 6) |
| C20 | Client UI | Unused `Chip`/`Tag` primitives; duplicate `Checkbox`. | done (round 5) |
| C25 | Client UI | Bulk-delete confirm text is built from the live selection, so during the close animation it reads "delete 0 item(s)" (pre-existing). Capture the count when the dialog opens. | done (round 8) |
| C26 | Client dead code | The dead-code audit counts a file's own uses, so ~100 exports used only inside their file (mostly props types) pass. Decide whether same-file-only exports should be un-exported. | open |
| C27 | Client tests | `NewReceiptPage.suggestion-errors.test.tsx` "preserves a manually entered complete-receipt draft…" runs an 11-step userEvent flow in 1.3–3 s alone but exceeded the 5 s default under the pre-commit hook's parallel .NET + client load (seen once in round 7; passed on retry). Make it cheaper (e.g. `userEvent.setup({ delay: null })`) rather than raising the timeout. | done (round 8): delay-free userEvent, paste where typing is not under test; fixed two hidden races the timers masked |
| B23 | Persistence | Receipt items reference categories by name and item writers never lock category rows, so a delete-in-use check cannot stop a concurrent item insert using that name (accounts/cards are fully closed by the round-6 row lock). Needs a writer-side lock or an id reference. | dropped (round 8): not a bug under the current contract. Item labels are free-text snapshots and writers accept any name, so an item saved just after a category delete is a legal state either way; a writer-side lock was built, shown to block correctly, and reverted because it enforced no invariant → P12 |
| B24 | Dead code | `ResourceInUseException.AccountHasTransactions` (the account delete's transaction guard) is unreachable since `DropTransactionAccountId`: a counted transaction always has a live card on the account, so the card guard fires first. The RECEIPTS-754 comment no longer matches. Remove after checking the spec documents no `transactionCount` 409 for account delete. | done (round 7) |
| C21 | Client | Default exports on 29 pages and `api-client`. | done (round 6) |
| C22 | Docs | `docs/react/*` contradict query-invalidation and request-errors docs. | done (round 2) |

## Tier 3 — enforcement

| ID | Rule | Status |
|----|------|--------|
| E1 | Architecture tests: API uses Infrastructure only from composition roots (allowlist current exceptions). | done (round 4) |
| E2 | BannedSymbols: `DateTime.Now/Today/UtcNow`, raw `TypedResults.BadRequest(string)`/`Conflict(object)`/`StatusCode(int)` in controllers. | done (round 4) |
| E3 | Sort-allowlist parity test (B1). | done (round 2) |
| E4 | Every problem-exception type has a central mapping (B7). | done (round 3): reflection test |
| E5 | Client ESLint restricted imports/globals (C2), named exports (C21). | done (round 6): restricted fetch/useMutation/axios and default exports |
| E6 | Run `audit:dead-code`, `check:drift`, `lint:spec` and script tests in CI. | done (round 4) |

## Pending confirmation

| ID | Question | Why it waits |
|----|----------|--------------|
<!-- Plane: C26 = RECEIPTS-1142; P1–P13 = RECEIPTS-1143–1155 in order. -->
| P1 | **Balance tolerance (B8).** Writes accept ±$0.01, the receipt list flags anything ≥ $0.005, and the out-of-balance report flags any non-zero difference. Which rule is "balanced"? | Changes what users see in the list and the report. |
| P2 | **Repository layer (B15).** For the 9 core entities, handler → service → repository is a 3-hop forward; the service layer is the shallow one. Retire `I*Repository` for new work, or collapse services? | Architectural direction; large test churn. |
| P3 | **Controller styles (B16).** 18 controllers use Mediator, 20 call Application ports directly. Codify "CRUD via Mediator, feature ports direct", or converge? | Architectural direction. |
| P4 | **YNAB 503 body (B5).** YNAB returns bodiless 503s; switching to `ServiceUnavailableProblem` adds a body (spec change). | External contract change. |
| P5 | **Paged client search (C18).** Accounts, Cards and Receipts fuzzy-filter only the current page although the API supports `q`. | Behaviour change. |
| P6 | **Backup formats (X18).** Two backup formats and six backup/restore implementations. | Data-compatibility decision. |
| P7 | **Native vs Radix select (C24).** | Design-system decision. |
| P8 | **YNAB resilience (X6).** The YNAB client stacks its own retry/circuit breaker on the inherited standard handler (30 s attempt, 90 s total, second breaker). Removing the inherited one also removes YNAB's only timeouts; the pipeline needs a deliberate design. | Changes timeout behaviour against an external API. |
| P9 | **Unsorted YNAB sync events.** `sortBy` for the YNAB sync-event log is never checked against an allowlist; an unknown key silently sorts by `occurredAt`. Rejecting it with 400 is a contract change. | API behaviour change. |
| P11 | **Rejection status collapses (B7).** Several controllers answer undeclared rejection statuses with 400 (`_ => BadRequest`; e.g. `HistoricalReclassificationsController` sends 403 as 400), 502 `invalid_output` falls to 409, and administrator 403s use both `admin_required` and `enabled_admin_required`. | Changes statuses and codes clients see. |
| P12 | **Deleted category names on new items (B23).** Receipt item writers accept any category/subcategory name, including one just deleted, because labels are free-text snapshots. Should writers reject a name with no active category? | API behaviour change (new 4xx on item writes). |
| P13 | **Client formatter contract (X19).** 280 client files are not Prettier-clean and 36 are committed as CRLF; `.gitattributes` has no `*.ts`/`*.tsx` rule and `format:check` runs nowhere. A one-time reformat plus a CI check would settle it but touches most client files, conflicting with in-flight branches. | Repository-wide churn; timing is the owner's call. |
| P10 | **Unmapped-envelopes endpoint.** The client no longer calls the YNAB unmapped-envelopes endpoint (round 2 removed the dead hook). The endpoint is part of the public API. | External contract. |
