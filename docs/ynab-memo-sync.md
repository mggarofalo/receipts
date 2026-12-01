# YNAB memo matching

`YnabMemoSyncService` owns automatic receipt-link matching. A single receipt and a bulk request use the same operation: capture the selected budget and account mappings, load local payments and existing bindings, fetch remote candidates once per date, plan assignments, then update permitted memos. Date-filtered responses do not advance the complete-budget server-knowledge cursor.

## Automatic identity

A local payment's account comes from `Transaction.Card.AccountId`. Exactly one mapping must connect that account to a nonempty remote account ID in the captured budget. Cards sharing a local account share its mapping. Missing card data, absent mappings and contradictory mappings fail closed.

Candidates must match that remote account, the payment date and the negated milliunit amount. Reconciled candidates are excluded. Automatic assignment also requires exactly one candidate passing the existing payee comparison (normalized equality, containment or trigram similarity at the existing 0.3 threshold). Blank payees and a sole date/amount match without sufficient payee identity require explicit confirmation. Fuzzy payee comparison remains a heuristic, so a successful match is not proof of merchant identity.

The existing USD-only and already-synced guards remain, but they apply only to the captured budget. A record for another budget is preserved as history and is not evidence that the payment is synced to the selected budget. The selected destination can create its own record for the same payment and operation type.

## Ownership within an operation

Before choosing any target, the service reserves all nonempty same-budget target IDs in participating payments' memo-update and transaction-push records, including pending and failed records. A later already-synced input therefore protects its target from an earlier unsynced input. Repeated receipt and payment IDs are processed once.

All confident assignments are planned before the first write. If two unbound local payments select the same remote transaction, both require explicit confirmation; input order does not choose a winner. A payment cannot automatically replace its existing target binding. Removing a reserved candidate does not promote a previously ambiguous alternative into an automatic match.

Reservations are established before both the remote PATCH and the existing-receipt-link shortcut, which can create a local binding without a PATCH. They remain reserved through failures and uncertain acknowledgements for the rest of that operation.

## Explicit confirmation and recovery boundary

The existing resolution flow lets the user choose a remote transaction explicitly and retains the reconciled-transaction guard. The dialog supports one candidate as well as several. Automatic account/payee matching does not silently override that deliberate selection. Neither path overwrites another budget's historical record.

These reservations are in memory and cover participating payments in one request. They do not establish exclusive ownership across concurrent requests or all historical payments. Destination-scoped records are enforced by the database and service lookups; durable claims, retries and uncertain remote-write recovery remain tracked in RECEIPTS-962. This matching flow does not claim exactly-once delivery.

Tests use controlled services and fake HTTP responses, with no real YNAB writes. They assert outcomes and outbound target IDs for account mismatches, insufficient payee identity, competing payments, retained bindings and legitimate matches.

## Completion and cancellation

An existing receipt link on the selected remote transaction is completion evidence.
The service repairs a missing, pending or failed local memo record to `Synced`,
records the selected remote ID and clears any old error without sending another
PATCH. A correct completed record remains unchanged. This also reconciles an
explicitly selected target with the local tracking record.

Requested cancellation propagates from a memo PATCH without recording a definite
failure: the remote write may already have completed. Retrying reads the remote
memo and uses the receipt-link check to reconcile local state. This is separate
from the durable claim and immutable payload protocol for transaction creation;
memo synchronization does not acquire that protocol's guarantees.

Bulk transaction push stops dispatching further receipts when cancellation is
requested, including when an individual push first records an uncertain outcome
and returns it. Completed remote writes and their durable state remain intact.
Similarity search likewise propagates requested embedding cancellation instead
of starting a trigram fallback; ordinary embedding failures retain that fallback.

## Recorded outcomes and stale bindings

Each memo attempt holds a claim on the payment's memo record and reads the remote
transaction while holding it, so the outcome it records is what YNAB holds now:

- `Synced` when YNAB holds the receipt link, after a PATCH or because it was already there.
- `Failed` when the read fails, or when YNAB definitely rejects the PATCH (a 4xx other
  than 408, or a request that was never sent). The record keeps its binding: the
  transaction is still in YNAB.
- `Unknown` when the PATCH fails in a way YNAB may have applied: a timeout, a server
  error or a dropped connection. The binding stays, and the next attempt reads the
  remote memo and settles it.
- `Failed` when the target is not found. The record keeps whatever binding it had and
  gains none. The claim path never drops a binding itself (see below).

A recorded outcome replaces any earlier one, `Synced` included. An attempt whose claim
lapsed and was taken over no longer matches the claim token and records nothing.

### When YNAB proves a transaction gone

YNAB answers 404 `resource_not_found` both for a missing transaction and for a missing
budget, and the error body does not say which. A not-found lookup therefore counts as
proof only in two cases:

- YNAB serves the transaction flagged `deleted: true`.
- YNAB answers 404 for the transaction and then answers a budget-scoped request
  (`budgets/{id}/settings`) for the same budget.

Any other not-found is unconfirmed, and the payment keeps its binding.

A memo record's binding keeps the payment out of every push, so a binding to a transaction
that is gone must be dropped. That only happens in one place: the stale-binding check that
a sync runs before matching. For each acting payment whose bound transaction is missing from
that date's fetch, it looks the transaction up by id. If YNAB proves it gone, the record
becomes `Failed` and drops that binding; a binding to any other transaction is left alone.
Matching then runs with every reservation in place. A payment YNAB still holds under a new
id is matched and bound to it. Only a payment with no match is left free to push, and a
`Synced` push record still keeps it out of a push.

Resolving a payment against a transaction YNAB proves gone, when the payment's record is
bound to it, re-plans that payment the same way. The re-plan is a receipt sync that reserves
the receipt's other payments but acts on that payment alone. If a bulk sync finds its
candidate gone under the claim, it records `Failed`, keeps the binding and does not re-plan
inline, because that would skip the operation's reservations; the next sync handles it.

Recording an outcome is retried briefly. A PATCH that YNAB accepted is therefore
recorded through a short database outage without anyone syncing again. If recording
still fails, the claim is released, and the next attempt finds the link and repairs the
record.
