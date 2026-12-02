# Migration: RecordRejectionDetachedLinks

**Migration id:** `20261202035515_RecordRejectionDetachedLinks`
**Date:** 2026-12-02

## What it does

Rejecting a normalized description unlinks its receipt items and item templates. Until now the rejection's audit entry
kept only counts, so reinstating the row (Rejected → Active, from the status endpoint or from a template that names it)
could not link anything back.

This migration adds two tables in the `matching` schema. Nothing else changes, and no existing row is touched.

| Table | Key | Other columns |
|---|---|---|
| `RejectionDetachedItems` | `NormalizedDescriptionId`, `ReceiptItemId` | `Description` (the item's text at rejection), `Origin` (its `NormalizationOrigin` before rejection, checked by `CK_RejectionDetachedItems_Origin`), `AssignmentId` (the `NormalizationAssignmentId` the rejection gave the item) |
| `RejectionDetachedTemplates` | `NormalizedDescriptionId`, `ItemTemplateId` | `Name` (the template's name at rejection) |

Every foreign key cascades on delete. Hard-deleting the normalized description, the receipt item or the template removes
the record, because there is then nothing to relink or nowhere to relink it to.

## Behaviour that ships with it

`NormalizedDescriptionStatusWriter` writes a record for each item (trashed ones included) and template a rejection
unlinks. Reinstating the row links back each item that is still unlinked, still carries the assignment id the rejection
gave it and still has the same description, and each template that is still unlinked and still has the same name. Any
later link change, by hand or by review, gives an item a new assignment id, so anything changed since keeps its newer
state. A rejection also drops records other rows hold for the items and templates it unlinks, because it is now the
latest decision about them. The records are then deleted, and a `RestoreRejectedLinks` audit entry gives the relinked and kept counts.

A relinked item awaits review again, through the ordinary save path. The rejection cleared its review evidence, and
reinstatement does not create new evidence. Its origin is restored when it was `Automatic` or `Template` and becomes
`Manual` otherwise.

Rows rejected before this migration have no records, so reinstating them links nothing back, as before. The old audit
entries hold counts only, so there is nothing to backfill from.

Portable backups do not include the new tables (see the exclusion list in `BackupService`). A row restored as Rejected
reinstates without relinking.

## Rolling back

`Down` drops both tables. The records are undo history only, so dropping them loses no receipt data; rows rejected before
the rollback just reinstate without relinking.

The previous release ignores the tables, so `scripts/rollback.cs` alone (which does not run `Down`) is safe: the older
application never reads or writes them, and the cascades keep them consistent when it deletes items, templates or
normalized descriptions. A row the older release reinstates keeps its records; if this release later rejects it again,
that rejection replaces them.
