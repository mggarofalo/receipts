# Category restructure plans (RECEIPTS-1084)

A restructure plan changes the category tree and moves past purchases onto the new tree in one
reviewed step. Use it when the tree itself is wrong, for example when top-level categories were
used as budget envelopes rather than item types. For one-off fixes, use the category editor and
[historical reclassification](historical-reclassification.md) instead.

A plan is a JSON file generated outside the app from a backup. An administrator uploads it under
**Admin → Restructure Categories**. The server checks it and shows a dry run. Nothing changes
until the administrator applies it, and the whole application can be undone.

## What a plan contains

```json
{
  "format": "receipts-restructure-plan",
  "version": 1,
  "planId": "…",
  "reason": "Item types, not envelopes",
  "baseTaxonomyRevisionId": "…",
  "snapshotAt": "2026-10-29T18:54:28Z",
  "taxonomyChanges": [{ "kind": "rename", "categoryId": "…", "name": "Medical" }],
  "nodeMappings": [{ "categoryId": "…", "targetCategoryId": "…", "occasion": "Easter" }],
  "items": [{ "itemId": "…", "targetCategoryId": "…", "rule": "d", "evidence": { } }],
  "occasions": ["Easter"],
  "envelopeDefaults": [{ "categoryId": "…", "envelope": { "name": "Groceries" } }],
  "envelopeMerges": [{ "source": { "name": "Medical (2)" }, "target": { "name": "Medical" } }]
}
```

- **`taxonomyChanges`** are the same edits the category editor makes: `create`, `rename`,
  `move`, `define`, `archive` and `restore`. A merge is an archive plus a node mapping onto the
  surviving category. Surviving categories keep their IDs, so approved mappings and reports keep
  working.
- **`nodeMappings`** say where purchases on an old category go: to a new category, or cleared
  (`"clear": true`). Every category the plan archives needs one. An optional `occasion` tags the
  moved purchases, so an occasion category such as "Easter" can become a tag.
- **`items`** override the node mapping for single purchases. Each carries the rule that decided it
  and that rule's inputs as `evidence`. The evidence is stored on the new assignment.
- **`envelopeDefaults`** set or remove an item type's default envelope. Envelopes are named, not
  referenced by ID, because IDs differ per deployment. Add `ynabCategoryId` when two envelopes
  share a name.
- **`envelopeMerges`** move every purchase, receipt and default from one envelope to another, then
  archive the source.

## What the server checks

The dry run (`POST /api/restructure-plans/preview`) runs the same planner as apply and reports
every error at once. A plan is refused when:

- the format or version is unknown;
- the category tree no longer matches the plan's base tree. Trees are compared by content, and
  archived categories the base lacks are ignored, so a plan that was undone can be applied again:
  a category it created comes back by restore;
- an active category has no definition, or the tree is deeper than two levels;
- an archived category has no node mapping, or a mapping or item names a category that is not
  active after the plan;
- a node mapping or a listed purchase would move purchases off a category that is already
  archived, because undo could not put them back there;
- an envelope reference matches no envelope, or more than one;
- a merge chains into another merge or targets an archived envelope, or a default names an
  archived envelope;
- categories merged into another bring a default envelope that differs from the one it has or
  inherits, and the plan does not say which wins.

A plan never overwrites a person's later decision. A purchase classified after `snapshotAt` by
hand, by Jev or by an approved mapping is left as it is and reported as a conflict. An occasion
tag is written only while the purchase still has the occasion it had when the plan was applied.

Purchases in the recycle bin are not reassigned. If one is restored later, it keeps its old
category, which may now be archived, and shows up in classification cleanup like any other
purchase on an archived category. Envelope merges do move purchases and receipts in the recycle
bin, and the dry run counts them.

## Budget parity

A restructure describes what a purchase is, not who paid for it. Purchases keep the envelope they
have, so their YNAB category does not change. The one exception is an explicit envelope merge,
which the dry run reports as a count of purchases changing envelope and YNAB category.

To verify it on a database, write a baseline before applying and compare after (read-only,
ids and counts only, never names or amounts):

```sh
export RECEIPTS_MIGRATION_CONNECTION='Host=…;Database=…;Username=…;Password=…'
dotnet run --project tools/Receipts.EnvelopeParity -- --write-baseline before.tsv
# apply the plan
dotnet run --project tools/Receipts.EnvelopeParity -- --compare-baseline before.tsv
```

The comparison prints items, unchanged, changed (any budget's YNAB category differs), added
(purchases created since) and removed, and exits 2 when anything changed or was removed. After
an apply, `changed` should equal the dry run's envelope-merge count. The tool's no-argument
check compares against the retired node mappings and is only meaningful before a restructure. Only budgets
with at least one envelope link are compared; with no links the tool refuses to write a baseline.

## Apply and undo

`POST /api/restructure-plans` with an `applicationId` and the plan changes the tree, defaults,
mappings, occasions and envelope merges in one transaction, and captures every purchase to move.
The purchases then move in chunks of at most 100 through `POST /api/restructure-plans/{id}/apply`.
The page repeats that call until nothing is pending. An interrupted run keeps every committed chunk
and resumes from the list.

Each moved purchase gets a `restructure` assignment whose reason is the rule's evidence. Its
envelope is not touched.

`POST /api/restructure-plans/{id}/undo` puts everything back: the tree, defaults, mappings,
envelope merges and each purchase. Undo skips anything someone changed since, and reports it. It
is refused while the category tree differs from the one the apply left (by content, ignoring
categories a later, undone restructure left archived), because that change would be lost. Put the
change back, or undo the later restructure, first. Undoing an application that was still running
cancels it first.

Category edits are refused while a restructure is being applied or undone, because the purchases
still to move are pinned to one category revision. Nothing moves them in the background, so an
apply nobody has advanced for 30 minutes (`RestructureLease.IdleLimit`, counted from the capture or
the last purchase it moved) counts as walked away from: the next category edit cancels it and goes
ahead. The purchases it already moved stay moved, and it can still be undone. An unfinished undo
never expires, because its categories are already back and it can always be finished; resume it
from the list. A lease cancel leaves no row of its own in the audit log (taxonomy-namespace
state is excluded there, like a manual cancel); it is attributable through the category edit that
triggered it, whose revision records the actor, reason and time and commits in the same transaction.

A plan ID can be applied again only after its previous application is undone, and only one
application can be unfinished (being applied or undone) at a time. A cancelled application is
finished: it does not stop another plan from being applied, so one whose undo is refused because
the categories changed since can simply be kept. Undo is refused while another application is unfinished;
unlike a category edit, it does not cancel that application when it is idle, so finish or cancel
it first. Every endpoint requires the admin role. A restructure
belongs to the deployment, not to the administrator who started it: any enabled administrator can
resume, cancel or undo it.

## Backups

Restructure assignments are ordinary classification history and are in portable backups. The
application records, their ledger and the `RestructureV1` operation are local to the deployment
and are not exported, so a restored deployment cannot undo a restructure applied before the
backup. Restoring cancels an unfinished apply, because the purchases and categories it
captured are replaced, and is refused while an undo is unfinished; finish the undo first.
