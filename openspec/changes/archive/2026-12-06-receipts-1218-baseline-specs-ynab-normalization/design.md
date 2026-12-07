# Design

## Context

See proposal.md (Why). This change writes specs only. The specs describe what the code does today. The one exception is a wording fix in `envelope-attribution`. This change touches no code, OpenAPI or schema, so there is no layer ownership to assign and no migration plan.

The specs were drafted from the code, the tests and `openapi/spec.yaml`, with file and line evidence for each requirement. Two second readers then checked the most consequential claims. They checked 99 claims, and 88 held. Every correction was applied to the specs before this design was written.

The change adds thirteen capabilities and modifies one:

- YNAB: `ynab-connection`, `ynab-transaction-push`, `ynab-memo-sync`.
- Envelopes: `envelope-catalog`, plus a MODIFIED delta to the accepted `envelope-attribution` spec.
- Product normalization: `normalized-descriptions`, `normalization-catalog`, `normalization-catalog-operations`, `normalization-review-inbox`.
- ChatGPT: `chatgpt-connection`, `normalization-ai`.
- Category assistance support: `organization-discovery`, `jev-connection`.
- Shared runtime: `embedding-runtime`.

## Goals / Non-Goals

**Goals:**
- Give every caller-visible behaviour in these areas one requirement, in one capability. Other capabilities refer to it rather than restate it.
- State what the code does now, so a manual test against the spec checks the real product.
- List every place where the code looks wrong here, not inside a spec.
- Fix the one `envelope-attribution` scenario that implied only an Admin can change an item type's default envelope.

**Non-Goals:**
- Fixing the suspected bugs listed below. Each one needs its own change.
- Making the code meet the intended behaviour in `envelope-attribution`. The planned envelope-attribution implementation does that.
- Specifying implementation detail, such as locks, leases, cache keys, SQL triggers, check constraints, worker periods and client polling intervals.
- Fixing the doc and OpenAPI drift listed below.

## Decisions

### Specs state current behaviour
- **A requirement says what the code does, even where that looks wrong.** The doubt goes in the bugs table below. *Alternative:* write the intended behaviour. Rejected, because nobody has decided the intended behaviour for these cases yet, and a spec that guesses would make a correct manual test fail.
- **A 400 that carries only a `detail` is specced that way.** Several services build reason codes, such as `invalid_decision`, `invalid_model` and `input_too_large`, but the controllers send only `detail`. The specs say the code is not sent.
- **Timing values are not requirements unless a caller can rely on them.** Worker periods, client polling and debounce intervals, batch sizes and lease lengths stay in the drafting notes. A value stays in a spec only as an observable bound. Examples are "the resolver runs at least every 30 seconds", the 100-item chunk that approve and resume report, and the 5-minute `runner_busy_timeout`.

### YNAB boundaries
- **`ynab-connection` owns the connection.** That covers the token, the "YNAB is not configured" gate, budget selection, account mappings, stale mappings, cached reads, the rate-limit status, and the `/ynab` page frame.
- **`ynab-connection` owns retries and the circuit breaker.** `ynab-transaction-push` keeps only its "a 429 on send is not retried" scenario and refers to `ynab-connection` for the rest.
- **`ynab-connection` defines definite and uncertain failures once.** Push and memo sync refer to that definition and state only how each acts on each kind. Only a transaction create blocked by an open circuit is a definite rejection. A memo write blocked by an open circuit is uncertain.
- **`ynab-transaction-push` owns the push, sync status, the event feed and the page's Recent activity.** It does not own the Connection, Push activity or rate-limit cards, which `ynab-connection` specifies.
- **"Pushing never rewrites YNAB" stays in `envelope-attribution`.** That accepted spec already states it. `ynab-transaction-push` refers to it.
- **Budget choices are not YNAB budget selection.** The service that sets a receipt's paid-from envelope and an item's envelope or occasion belongs to `envelope-attribution` and `occasions-and-trips`, not `ynab-connection`.
- **Account merge, backup handling of budget IDs, and the realtime broadcasts of sync records belong elsewhere.** They go to the accounts, `portable-backup` and `realtime-updates` capabilities.
- **`ynab-transaction-push` has 38 requirements.** The count is high because strict validation rejects requirement text over 500 characters. It was kept as one capability because push, sync status and the event feed change together. A later change can split it if it becomes hard to read.

### Envelope boundaries
- **`envelope-catalog` owns envelopes, item-type defaults and the links from envelopes to YNAB categories.**
- **For defaults, `envelope-catalog` keeps only the ancestor walk and the rule that archived ancestors are skipped.** How a new item gets its envelope, and the rule that default changes never move history, belong to `envelope-attribution`.
- **Occasions belong to `occasions-and-trips`.** They share the Envelopes settings page and follow near-identical rules, but they are a separate concept.
- **Soft delete and purge belong to `trash`.** Stale links from a previous budget belong to `ynab-connection`.

### Normalization boundaries
- **`normalized-descriptions` owns identities.** That covers the product chooser at receipt entry, save-time review state, and merge, split, rename and status changes.
- **`normalization-catalog` owns the source list, labels, coverage and candidate retrieval.** It defines the candidate channels and the 20-candidate cap. `normalized-descriptions` refers to it and states only what differs at receipt entry: names admitted only by semantic similarity go last.
- **`normalization-catalog-operations` was split out of `normalization-catalog`.** It owns preview, approve, cancel, undo, resume and revoke, the operation worker, and the resolver that applies approved mappings to new purchases. The resolver lives here because it applies mappings and honours operation reservations. `normalized-descriptions` refers to it for what a revoke does to purchases.
- **`normalization-review-inbox` owns post-save admission.** That covers consent, the daily limit, attempt states and the inbox page. How review work is first registered at save belongs to `normalized-descriptions`.
- **`chatgpt-connection` was split out of `normalization-ai`.** It owns sign-in, credentials, connection status, the command-line login, logout, status and probe commands, and the fence that a connection change triggers. It also defines the owner rule. `normalization-ai` and `normalization-review-inbox` refer to that rule.
- **`normalization-ai` owns runs, source runs, what is sent to the model, and evaluations.** Approving a suggestion in the catalog belongs to `normalization-catalog`.
- **`embedding-runtime` owns the embedding coverage endpoint**, even though the route sits under `/api/normalized-descriptions`. It also owns how vectors are built and the model fingerprint is pinned.
- **How rejected or pending identities appear in spending reports is left to a reporting capability.**

### Capabilities that support category assistance
- **`organization-discovery` and `jev-connection` support category assistance, but they land here.** The accepted `category-assistance` spec does not mention the discovery read, the Jev status endpoint or the Jev connection check. No other existing spec covers them.
- **`organization-discovery` refers rather than restates.** It refers to `category-assistance` for the daily and pending limits. It refers to `purchase-classification` "Automation eligibility" for which purchases are protected. It states only its own suppressions, such as a recorded disposition.
- **`jev-connection` repeats only that a passing check is not consent.** `category-assistance` defines consent.

### envelope-attribution
- **The only edit to `envelope-attribution` is a wording fix.** The "Default changes never move history" scenario said "an Admin changes the default". Any signed-in user can change a default, so the scenario now says "a person". The requirement also notes who may change a default, by reference to `envelope-catalog`.
- **The other differences between `envelope-attribution` and the code are not "fixed" here.** That accepted spec deliberately states intended behaviour, and the planned envelope-attribution implementation will make the code meet it. The differences the drafting found are listed below for information.

#### envelope-attribution: intended vs current
- **A type change re-derives `default` envelopes.** Clearing an item's type can leave it with no envelope. A push of the receipt's remaining payments is then refused with "Some items have no envelope." The spec says clearing keeps the envelope and does not block a later push.
- **Classifying an item that has no envelope into a type with no default replaces its source with `default`.** The spec says the source is kept. Tests pin the current behaviour.
- **Returning an overridden item to Automatic, with no paid-from envelope and no default, records an unresolved envelope.** The spec says Automatic refuses with 409 and a `detail`.
- **There is no "Also move to X?" offer and there are no pushed-receipt warnings.** Both are client features the spec requires.
- **The split comparison still offers the current-hierarchy view.** The spec's decision record plans to remove it as a breaking API change.
- **Memo sync changes the memo of transactions that are already in YNAB.** This does not break "Pushing never rewrites YNAB": it is a separate action, and it leaves amounts and categories alone.

## Risks / Trade-offs

- **[A spec that states current behaviour can make a bug look intended.]** → Every suspected bug is listed in the table below. A reader who finds the spec odd should check the table before treating the behaviour as settled.
- **[Archiving moves these specs into `openspec/specs/` with the bugs described as requirements.]** → Fixing a bug means a change that modifies the requirement. Don't edit an archived spec silently.
- **[The second readers checked the most consequential claims, not every claim.]** → Unchecked claims carry file and line evidence in the drafting notes. A manual test failure in an unchecked claim is a spec error to fix, not a code bug.
- **[Leaving timing values out means a spec cannot catch a slower worker.]** → Where a caller depends on timing, the spec keeps a bound.

### Suspected bugs

| Capability | Behaviour the spec states | Why it looks wrong |
|---|---|---|
| ynab-connection | Any signed-in user or API key can switch the installation-wide budget and run `DELETE /api/ynab/stale-mappings`. | That delete permanently removes every other budget's account mappings and envelope links. No Admin policy guards it. |
| ynab-connection | Mapping an account that is already mapped in the selected budget returns 500. | Other services turn a unique violation into a 409 with a `detail`. |
| ynab-connection | A YNAB failure other than 401 on `/budgets`, `/accounts` or `/categories` returns a generic 500. | A deleted selected budget, a 429 after retries, a 5xx or an open circuit gets no reasoned problem. |
| ynab-connection | `/api/ynab/connection-status` reports `isConnected` true for up to 300 seconds after the token is revoked. | The check reads the cached budget list instead of asking YNAB. |
| ynab-connection | When the selected budget is no longer in the token's budget list, `/settings/ynab` shows empty account and envelope cards. | The budget selector shows a value that is not among its options, and nothing explains why. |
| ynab-connection | `GET /api/ynab/categories` with no budget selected returns 503. | `GET /api/ynab/accounts` returns 200 `[]` in the same state, and the 503 is documented as "not configured". |
| ynab-connection | The rate-limit status counts each completed call once and skips calls that end with no response. | Automatic retries and failed calls are real requests, so the estimate undercounts. |
| ynab-connection | Nothing throttles requests against the rate-limit estimate. | The tracker's "can make requests" check has no caller, so the tracker is display-only. |
| ynab-connection | When YNAB's own rate-limit header is in use, `windowResetAt` still comes from the local count. | It can be null or wrong while `requestsUsed` reflects YNAB's count, for example after a restart. |
| ynab-connection | `/ynab` and `/settings/ynab` always say YNAB allows 200 requests per hour. | The server can report a different limit from YNAB's header. |
| ynab-connection | Updating an account mapping that vanished after the existence check returns 204. | The API reports success for a mapping that no longer exists. This is a race only. |
| ynab-transaction-push | "Push All to YNAB", "Sync All Memos" and the palette's "Sync YNAB Now" send every receipt ID in one request. | Both bulk validators cap a request at 100, so a library of 101 or more receipts gets a 400 and nothing is sent. |
| ynab-transaction-push | A retry of a `failed` push re-sends the original request. | A fix to a wrong or deleted mapping never reaches YNAB, and no endpoint discards the saved request. |
| ynab-transaction-push | A push stays `unknown` when the lookup cannot find its memo reference. | No endpoint resolves it, memo sync cannot clear it, and the client polls every 10 seconds for as long as it shows. |
| ynab-transaction-push | A refused single push shows only "Failed to push transactions to YNAB. Please try again." | The 400 body lists the unmapped and missing envelopes, but the client never reads it. Unit tests mock the failure in a way that hides this. |
| ynab-transaction-push | The event feed shows every user's push events and errors to any signed-in caller. | The feed is not scoped to the caller. This may be intended for a single household. |
| ynab-transaction-push | "Receipt not found." on push is a 400 with a push-result body. | It is a missing resource, and none of the push 400s are problem documents. |
| ynab-transaction-push | An event's `httpStatus` and `requestId` come from the last YNAB response in the push. | That can be the reconcile lookup rather than the create, or a stale value when the create got no response. |
| ynab-transaction-push | A zero-amount payment with no categories left is sent with no category and no subtransactions. | The "could not be categorized" guard skips an amount of 0. |
| ynab-memo-sync | Resolve binds a payment to any YNAB transaction ID the caller chooses. | It checks neither account, date, amount, currency nor an existing binding, so two payments can share one transaction. A wrong binding keeps the payment out of every push. |
| ynab-memo-sync | Resolve replaces an existing binding without warning. | The automatic path refuses to move a binding. |
| ynab-memo-sync | A YNAB 5xx, network error or open circuit during resolve's first lookup returns 500. | Every other memo path records a `failed` entry instead. |
| ynab-memo-sync | A memo write blocked by an open circuit is recorded `unknown`. | The write was never sent. Push treats the same case as a definite failure. |
| ynab-memo-sync | A new memo record that the claim skips stays `pending` with no binding. | The receipt reads `pending` and the client polls every 10 seconds while it does. |
| ynab-memo-sync | The single-receipt memo summary has no currency-skipped badge. | The bulk card shows it. |
| envelope-catalog | The server lets a caller set a default on an unarchived item type whose ancestor is archived. | The client calls that type "Archived or unknown item type". Whether the state is reachable depends on `category-taxonomy`. |
| envelope-catalog | The delete dialog says an unused envelope "is removed for good". | The server only soft-deletes it, and the recycle bin cannot restore envelopes. |
| envelope-catalog | Envelope and default changes publish no realtime change. | Another open session does not refresh its envelope list. Only YNAB link changes publish. |
| normalized-descriptions | The server requires a nonblank reason to exclude a purchase. | The chooser's "Exclude from product grouping" sends no reason, so every such save fails with 400. |
| normalized-descriptions | Merge checks neither identity's status. | An Admin can merge into a rejected identity, merge a rejected one away, or point active mappings at a pending identity. The page allows only the first and third. |
| normalized-descriptions | Split ignores the identity in the route beyond rejecting an empty ID. | Items from any identity, or from none, can be split through any ID, even one that does not exist. |
| normalized-descriptions | Link-template runs the merge and the template link in separate transactions. | A failure between them leaves the merge done and the template not linked. The code accepts this on purpose. |
| normalized-descriptions | A save-time name collision sends `normalizedDescriptionStatus` "PendingReview". | Catalog and AI problems send camelCase `pendingReview`. The client copes by lower-casing. |
| normalized-descriptions | Split answers a missing item with a bodiless 404. | Merge, rename and link-template give a `detail` for the same case. |
| normalized-descriptions | Rename is allowed on a rejected identity. | It is harmless but surprising. |
| normalization-catalog | A source row's `protectedCount` counts blocked, mapped and excluded purchases. | The `protected` filter counts blocked only, so a fully mapped source shows its purchases as "protected". |
| normalization-catalog | Coverage's `pendingSources` counts sources with a blank description. | The source list skips them, so the two numbers can disagree. |
| normalization-catalog | `GET /sources` accepts a `q` of any length. | The inbox caps search at 200 characters, and so does the client input. |
| normalization-catalog-operations | Cancel and revoke publish no realtime change. | Both move mapping-verified purchases back to review. Approve, resume and undo do publish, so other clients go stale. |
| normalization-catalog, normalization-catalog-operations | A 400 carries only a `detail`. | The services build codes such as `invalid_decision`, `invalid_suggestion`, `invalid_source` and `invalid_page`, and none reach the client. |
| normalization-catalog-operations | A preview with `targetId` but no `targetRevision` returns 409 `target_changed`. | It is a validation failure, not a conflict. The client never sends it. |
| normalization-catalog-operations | Resume takes no expected revision. | It is the only mutating action that acts on an old view without a check. Each chunk is idempotent, so this may be intended. |
| normalization-review-inbox | When the ChatGPT owner loses the Admin role, the scheduler logs a warning every 30 seconds. | Consent stays on. An owner change does disable it. |
| normalization-review-inbox | The daily limit counts attempts created since UTC midnight, including attempts paused before any provider call. | The settings copy says the limit also covers category checks, which this service never counts. |
| normalization-review-inbox | `POST .../retry-admission` returns the assistance settings. | The response says nothing about the retried attempt. |
| normalization-review-inbox | The inbox list checks paging before the owner rule. | A locked-out Admin with a bad page size gets 400, not 403. |
| chatgpt-connection | A cancelled or failed sign-in still fences ready suggestions, turns off post-save consent and unbinds the existing credentials. | The UI implies the old connection may still work. |
| chatgpt-connection | Any connection change moves every unsettled catalog operation, previews included, to `restored`. | Catalog history work does not depend on ChatGPT. The stored detail and the panel copy blame a backup restore. |
| chatgpt-connection | Connection status reports `credentialsPresent` false while a run is busy. | Catalog then says "Connect ChatGPT in the ChatGPT tab" while a run is only queued. |
| chatgpt-connection | `--chatgpt-status` lists cached models when no credentials are bound. | The models cannot be used. |
| normalization-ai | A retry of items reserved by another run returns `source_changed`. | A new request in the same state returns `source_reserved`. |
| normalization-ai | An `invalid_output` rejection from the request path would be answered with 409. | It is a 502 case. Only the worker raises it today, and a test pins the 409. |
| normalization-ai | A 503 puts the runner's raw error code in the `code` extension. | The connection controller redacts it. |
| organization-discovery | Each settings revision, restore or taxonomy edit starts a new run that captures every purchase again. | Nothing deletes an old run's rows, so storage grows with every context change. |
| organization-discovery | Discovery captures purchases and sources, and only the aggregate progress read uses them. | No code reads the captured rows and no screen calls the endpoint, so the feature has no visible effect. |
| organization-discovery | Source groups use the raw source key. | "MILK" and "MILK " count as two groups, while the catalog treats them as one. |
| jev-connection | The Jev card always says "Classification assistance is not enabled." | The line ignores the real assistance state. |
| jev-connection | A non-JSON 200 returns reason `providerUnavailable`. | A JSON body without models returns `invalidResponse` for the same kind of failure. |
| jev-connection | An empty model list returns `connected`. | The card shows "Connected" over an empty "Available models" list. |
| jev-connection | Any refetch of the status, such as on window focus, resets "Connected" to "Not checked". | The docs accept the reset, but the flicker may be unintended. |
| embedding-runtime | An inference error other than a full queue fails an identity create or split with 500. | The catalog suggestion path falls back on every such error. |
| embedding-runtime | Coverage counts receipt items whose receipt is in the trash. | It checks only the item's own deletion. |
| embedding-runtime | The coverage warning is logged at most once per process. | A later drop, for example after a restore while running, logs nothing. |

### Left out on purpose
- **Implementation detail.** Locks and lock order, leases, cache keys, SQL triggers and guard functions, check constraints, chunk queries and query budgets, and the internal fences in discovery's records.
- **Timing internals.** Worker periods, client polling and debounce intervals, back-off steps, repair batch sizes and retry delays. The drafting notes keep the values as evidence.
- **Internal consistency checks that only bad data can reach.** These include duplicate import-identity guards, corrupt-snapshot hash checks and the envelope parity checks.
- **Findings with no caller-visible behaviour.** The push controller's 503 branch is dead code. Embedding generation has a `background` flag no caller sets. The push snapshot-change warning is reachable only in a narrow race. The unmapped envelope-link endpoint has no client caller but is specced because it is public API.
- **Operator material.** Benchmark numbers, model download scripts, runner deployment options, log-level rules and the migration notes in the YNAB destination-identity doc.
- **Behaviour owned by other capabilities.** Occasions, budget choices, account merge, backup formats and restore, realtime mechanics, the command palette framework, item-template hints at item creation, and how normalization states appear in spending reports.
- **Evaluation report metrics** for ChatGPT normalization.

### Open questions
- Should budget selection and stale-mapping deletion require the Admin role?
- Should a duplicate account mapping answer 409 with a `detail`?
- Should `GET /api/ynab/categories` with no budget selected answer 200 `[]`, like `/accounts`?
- Should a refused push answer with a problem document that carries the push result as extensions? That is a breaking API change.
- Should a `failed` push be retryable with a fresh request, and should a person be able to resolve an `unknown` one?
- Should the bulk YNAB actions send receipts in chunks of 100?
- Should duplicate IDs in a bulk push or a sync-status request produce one entry?
- Should memo resolve check the account, date and amount, or does a person's explicit choice override them?
- Should a memo write blocked by an open circuit count as a definite failure, as it does for push?
- Is the relative receipt link in a YNAB memo intended, rather than an absolute URL that YNAB can open?
- Is 200 characters still YNAB's memo limit?
- Should envelope names be unique regardless of case?
- Should an archived envelope be linkable to a YNAB category?
- Should merge refuse rejected identities and pending targets?
- Should the product chooser ask for an exclusion reason, or should the server supply one?
- Is a view of rejected identities with a Reinstate action wanted? The reject dialog promises reinstatement, but only the status endpoint offers it.
- Should any Admin be able to approve, cancel or undo another Admin's preview?
- Should the operation list stay capped at 50 with no paging?
- Should losing the Admin role turn off the owner's post-save consent?
- Is the inbox daily limit meant to cover category checks too?
- Should a cancelled ChatGPT sign-in keep the previous connection?
- Should a ChatGPT connection change touch catalog history operations at all?
- Is organization discovery meant to feed a future automatic-classification step? If not, it may be a candidate for deletion.
- Is the embedding "rejection is visible" metric scenario acceptable as a requirement? Code backs it, but no test does.

### Doc and OpenAPI drift
- **`openapi/spec.yaml`, `/api/ynab/rate-limit-status`.** It says YNAB sends no rate-limit headers. The code reads YNAB's `X-Rate-Limit` header and prefers it.
- **`openapi/spec.yaml`, `/api/ynab/categories`.** The 503 says "not configured", but no budget selected also returns it. The description says "grouped by category group", but the response is a flat list with group fields.
- **`openapi/spec.yaml`, YNAB reads and settings.** `/budgets` and `/accounts` document only 200 and 503, but 500 is possible. `PUT /settings/budget` does not list its 400.
- **`openapi/spec.yaml`, `DELETE /api/ynab/account-mappings/{id}`.** The 404 does not say it also covers another budget's mapping. The PUT does.
- **`openapi/spec.yaml`, envelope 409s.** `PUT /api/item-type-envelope-defaults/{categoryId}` and `PUT /api/ynab/envelope-mappings/{envelopeId}` can return 409 on a lost race. Neither declares it.
- **`openapi/spec.yaml`, unmapped envelope links.** The description says archived envelopes are listed when "live purchases" use them. Trashed purchases count too.
- **`openapi/spec.yaml`, link-template.** A merge-time 409 can come back, but the operation does not declare 409.
- **`openapi/spec.yaml`, `NormalizedDescriptionStatus` and the requeue endpoint.** Both say the resolver reuses active rows and rebuilds identities. The resolver only applies approved mappings and never creates identities.
- **`openapi/spec.yaml`, embedding coverage.** It declares only 200. 401 and 403 are possible.
- **`docs/ynab-memo-sync.md`.** It says claims, retries and uncertain write recovery are still future work. The memo path has all three now.
- **`docs/envelopes.md`.** Its "Admin UI" heading implies the Envelopes page is admin-only, which it is not. Its delete rule omits that trashed purchases block a delete and that links are removed.
- **`docs/normalization-ownership.md`.** It says changing a raw description clears a score, but the score columns were dropped. It calls review work "registration for the later inbox workflow", but the inbox now exists. It says the resolver's adapter records proof, which the code does not do; this last point was not verified end to end.
- **`docs/chatgpt-normalization.md`.** It says ready runs count toward the pending limit. A ready run counts only while it has a pending proposal.
- **`docs/jev-setup.md`.** "Configure local development with:" is followed by an unrelated paragraph. It also does not name the two reasons a malformed response can give.
- **`docs/embedding-inference.md`.** It says the resolver uses the background lane and skips a group on rejection. Neither is true now.
- **`docs/development.md`.** The default model folder it gives omits the model's subfolder, and the macOS path may differ.
- **Client copy.** The requeue toast says "awaiting re-resolution", but nothing rematches automatically. The ChatGPT tab still says to disconnect with `--chatgpt-logout`, though it has a Disconnect button. The envelope delete dialog overstates permanence (see the bugs table).
