# Migration: RecordRejectionDetachedLinks

**Migration id:** `20261202042858_RecordRejectionDetachedLinks`
**Date:** 2026-12-02

## What it does

Rejecting a normalized description unlinks its receipt items and item templates. Until now the rejection's audit entry
kept only counts, so reinstating the row (Rejected → Active, from the status endpoint or from a template that names it)
could not link anything back.

This migration adds two tables in the `matching` schema. Nothing else changes, and no existing row is touched.

| Table | Key | Other columns |
|---|---|---|
| `RejectionDetachedItems` | `NormalizedDescriptionId`, `ReceiptItemId` | `SourceHash` (the item's normalization source hash at rejection: receipt location, description and item code), `Origin` (its `NormalizationOrigin` before rejection, checked by `CK_RejectionDetachedItems_Origin`), `AssignmentId` (the `NormalizationAssignmentId` the rejection gave the item) |
| `RejectionDetachedTemplates` | `NormalizedDescriptionId`, `ItemTemplateId` | `Name` (the template's name at rejection) |

Every foreign key cascades on delete. Hard-deleting the normalized description, the receipt item or the template removes
the record, because there is then nothing to relink or nowhere to relink it to.

## Behaviour that ships with it

`NormalizedDescriptionStatusWriter` writes a record for each item (trashed ones included) and template a rejection
unlinks. A rejection also drops records other rows hold for the items and templates it unlinks, because it is now the
latest decision about them.

Only an admin's explicit reinstatement (the status endpoint) links anything back. A template that names a rejected row
reinstates it and links only itself; the row's other records stay. An admin's reinstatement links back:

- each item that is exactly as the rejection left it: still unlinked, origin `Unassigned`, state NeedsReview, the
  assignment id the rejection gave it, and the same source hash. A link, review or exclusion since gives the item a new
  assignment id or another state, and an edit of its description, item code or receipt location changes its source hash;
- each template that is still unlinked and still has the same name. Any save that leaves a template linked drops its
  records, so a template linked and later unlinked again by another path (a failed relink, its row deleted) is not
  brought back.

The records are then deleted, and a `RestoreRejectedLinks` audit entry gives the relinked and kept counts.

A relinked item awaits review again, through the ordinary save path. The rejection cleared its review evidence, and
reinstatement does not create new evidence. A live item ends NeedsReview with reason `legacy_unknown` (linked, no reviewed
evidence); a trashed one ends NeedsReview with reason `unavailable`. Its origin is restored when it was `Automatic` or `Template` and becomes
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
