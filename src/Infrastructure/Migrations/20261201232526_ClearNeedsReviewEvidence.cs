using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <summary>
/// A purchase awaiting review carries no review evidence. The four SQL downgrade triggers now clear the same columns as
/// ReceiptItemEntity.RequireReview, existing NeedsReview rows lose their leftovers, and CK_ReceiptItems_ReviewEvidence
/// rejects a NeedsReview row with any evidence. See docs/migrations/20261201232526_ClearNeedsReviewEvidence.md.
/// </summary>
public partial class ClearNeedsReviewEvidence : Migration
{
	// Frozen copies of ReceiptItemEntityConfiguration.ReviewEvidenceCheckSql before and after this migration.
	private const string PreviousReviewEvidenceRule = "(\"NormalizationReviewState\" = 'NeedsReview' AND (\"NormalizationReviewReason\" IS NULL OR \"NormalizationReviewReason\" IN ('deferred', 'unknown_source', 'legacy_unknown', 'unavailable', 'source_changed', 'mapping_changed', 'target_changed')))\nOR (\"NormalizationReviewReason\" IS NOT NULL AND (\"NormalizationReviewDecisionId\" IS NOT NULL AND \"NormalizationReviewDecisionId\" <> '00000000-0000-0000-0000-000000000000') AND (\"ReviewedSourceHash\" IS NOT NULL AND btrim(\"ReviewedSourceHash\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '') AND (\"ReviewedBy\" IS NOT NULL AND btrim(\"ReviewedBy\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '') AND \"ReviewedAt\" IS NOT NULL\n	AND ((\"NormalizationReviewState\" = 'Verified' AND (\"ReviewedTargetId\" IS NOT NULL AND \"ReviewedTargetId\" <> '00000000-0000-0000-0000-000000000000') AND \"NormalizationExclusionReason\" IS NULL)\n		OR (\"NormalizationReviewState\" = 'Excluded' AND \"ReviewedTargetId\" IS NULL AND (\"NormalizationExclusionReason\" IS NOT NULL AND btrim(\"NormalizationExclusionReason\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '')))\n	AND ((\"NormalizationReviewReason\" = 'approved_mapping' AND (\"ReviewMappingRevision\" IS NOT NULL AND \"ReviewMappingRevision\" <> '00000000-0000-0000-0000-000000000000'))\n		OR (\"ReviewMappingRevision\" IS NULL AND \"NormalizationReviewReason\" = CASE \"NormalizationReviewState\"\n			WHEN 'Verified' THEN 'purchase_review' ELSE 'purchase_exclusion' END)))";

	private const string ReviewEvidenceRule = "(\"NormalizationReviewState\" = 'NeedsReview' AND (\"NormalizationReviewReason\" IS NULL OR \"NormalizationReviewReason\" IN ('deferred', 'unknown_source', 'legacy_unknown', 'unavailable', 'source_changed', 'mapping_changed', 'target_changed'))\n	AND \"NormalizationExclusionReason\" IS NULL AND \"NormalizationReviewDecisionId\" IS NULL AND \"ReviewedTargetId\" IS NULL AND \"ReviewedSourceHash\" IS NULL AND \"ReviewedBy\" IS NULL AND \"ReviewedAt\" IS NULL AND \"ReviewMappingRevision\" IS NULL)\nOR (\"NormalizationReviewReason\" IS NOT NULL AND (\"NormalizationReviewDecisionId\" IS NOT NULL AND \"NormalizationReviewDecisionId\" <> '00000000-0000-0000-0000-000000000000') AND (\"ReviewedSourceHash\" IS NOT NULL AND btrim(\"ReviewedSourceHash\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '') AND (\"ReviewedBy\" IS NOT NULL AND btrim(\"ReviewedBy\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '') AND \"ReviewedAt\" IS NOT NULL\n	AND ((\"NormalizationReviewState\" = 'Verified' AND (\"ReviewedTargetId\" IS NOT NULL AND \"ReviewedTargetId\" <> '00000000-0000-0000-0000-000000000000') AND \"NormalizationExclusionReason\" IS NULL)\n		OR (\"NormalizationReviewState\" = 'Excluded' AND \"ReviewedTargetId\" IS NULL AND (\"NormalizationExclusionReason\" IS NOT NULL AND btrim(\"NormalizationExclusionReason\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '')))\n	AND ((\"NormalizationReviewReason\" = 'approved_mapping' AND (\"ReviewMappingRevision\" IS NOT NULL AND \"ReviewMappingRevision\" <> '00000000-0000-0000-0000-000000000000'))\n		OR (\"ReviewMappingRevision\" IS NULL AND \"NormalizationReviewReason\" = CASE \"NormalizationReviewState\"\n			WHEN 'Verified' THEN 'purchase_review' ELSE 'purchase_exclusion' END)))";

	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// 1. Every downgrade now clears all seven evidence columns. The guard also watches the exclusion reason, the one
		//    evidence column a direct write could change without it noticing.
		migrationBuilder.Sql("""
			CREATE OR REPLACE FUNCTION matching.guard_receipt_review_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
			  IF NOT matching.review_item_prepared(NEW."Id") AND (
			    TG_OP = 'INSERT' OR NEW."Description" IS DISTINCT FROM OLD."Description"
			    OR NEW."ReceiptItemCode" IS DISTINCT FROM OLD."ReceiptItemCode"
			    OR NEW."ReceiptId" IS DISTINCT FROM OLD."ReceiptId"
			    OR NEW."NormalizedDescriptionId" IS DISTINCT FROM OLD."NormalizedDescriptionId"
			    OR NEW."NormalizationAssignmentId" IS DISTINCT FROM OLD."NormalizationAssignmentId"
			    OR NEW."NormalizationMappingId" IS DISTINCT FROM OLD."NormalizationMappingId"
			    OR NEW."NormalizationReviewReason" IS DISTINCT FROM OLD."NormalizationReviewReason"
			    OR NEW."NormalizationExclusionReason" IS DISTINCT FROM OLD."NormalizationExclusionReason"
			    OR NEW."ReviewedBy" IS DISTINCT FROM OLD."ReviewedBy"
			    OR NEW."ReviewedAt" IS DISTINCT FROM OLD."ReviewedAt"
			    OR NEW."DeletedAt" IS DISTINCT FROM OLD."DeletedAt"
			    OR NEW."NormalizationReviewState" IS DISTINCT FROM OLD."NormalizationReviewState"
			    OR NEW."NormalizationReviewDecisionId" IS DISTINCT FROM OLD."NormalizationReviewDecisionId"
			    OR NEW."ReviewedTargetId" IS DISTINCT FROM OLD."ReviewedTargetId"
			    OR NEW."ReviewedSourceHash" IS DISTINCT FROM OLD."ReviewedSourceHash"
			    OR NEW."ReviewMappingRevision" IS DISTINCT FROM OLD."ReviewMappingRevision") THEN
			    NEW."NormalizationReviewState" := 'NeedsReview';
			    NEW."NormalizationReviewReason" := CASE WHEN NEW."DeletedAt" IS NULL THEN 'source_changed' ELSE 'unavailable' END;
			    NEW."NormalizationExclusionReason" := NULL;
			    NEW."NormalizationReviewDecisionId" := NULL;
			    NEW."ReviewedTargetId" := NULL;
			    NEW."ReviewedSourceHash" := NULL;
			    NEW."ReviewedBy" := NULL;
			    NEW."ReviewedAt" := NULL;
			    NEW."ReviewMappingRevision" := NULL;
			    NEW."NormalizationSourceHash" := NULL;
			  END IF;
			  RETURN NEW;
			END;
			$$;

			CREATE OR REPLACE FUNCTION matching.invalidate_catalog_location() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
			  IF NEW."Location" IS DISTINCT FROM OLD."Location" OR NEW."DeletedAt" IS DISTINCT FROM OLD."DeletedAt" THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = CASE WHEN NEW."DeletedAt" IS NULL THEN 'source_changed' ELSE 'unavailable' END,
			      "NormalizationExclusionReason" = NULL, "NormalizationReviewDecisionId" = NULL, "ReviewedSourceHash" = NULL,
			      "ReviewedTargetId" = NULL, "ReviewedBy" = NULL, "ReviewedAt" = NULL, "ReviewMappingRevision" = NULL,
			      "NormalizationSourceHash" = NULL
			    WHERE "ReceiptId" = NEW."Id" AND NOT matching.review_item_prepared("Id");
			  END IF;
			  RETURN NEW;
			END;
			$$;

			CREATE OR REPLACE FUNCTION matching.invalidate_mapping_review_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
			DECLARE authority_changed boolean;
			BEGIN
			  IF TG_OP = 'DELETE' THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = 'mapping_changed', "NormalizationExclusionReason" = NULL,
			      "NormalizationReviewDecisionId" = NULL, "ReviewedSourceHash" = NULL, "ReviewedTargetId" = NULL,
			      "ReviewedBy" = NULL, "ReviewedAt" = NULL, "ReviewMappingRevision" = NULL
			    WHERE "NormalizationMappingId" = OLD."Id" AND "NormalizationReviewReason" = 'approved_mapping';
			    RETURN OLD;
			  END IF;
			  authority_changed := NEW."SourceHash" IS DISTINCT FROM OLD."SourceHash"
			    OR NEW."Location" IS DISTINCT FROM OLD."Location" OR NEW."Description" IS DISTINCT FROM OLD."Description"
			    OR NEW."ItemCode" IS DISTINCT FROM OLD."ItemCode" OR NEW."Exclude" IS DISTINCT FROM OLD."Exclude"
			    OR NEW."ExclusionReason" IS DISTINCT FROM OLD."ExclusionReason"
			    OR NEW."ApprovedBy" IS DISTINCT FROM OLD."ApprovedBy" OR NEW."ApprovedAt" IS DISTINCT FROM OLD."ApprovedAt";
			  IF authority_changed OR NEW."State" IS DISTINCT FROM OLD."State" OR NEW."Revision" IS DISTINCT FROM OLD."Revision"
			    OR NEW."TargetId" IS DISTINCT FROM OLD."TargetId" THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = 'mapping_changed', "NormalizationExclusionReason" = NULL,
			      "NormalizationReviewDecisionId" = NULL, "ReviewedSourceHash" = NULL, "ReviewedTargetId" = NULL,
			      "ReviewedBy" = NULL, "ReviewedAt" = NULL, "ReviewMappingRevision" = NULL
			    WHERE "NormalizationMappingId" = NEW."Id" AND "NormalizationReviewReason" = 'approved_mapping'
			      AND (authority_changed OR NEW."State" <> 'active' OR "ReviewMappingRevision" IS DISTINCT FROM NEW."Revision"
			        OR "ReviewedTargetId" IS DISTINCT FROM NEW."TargetId");
			  END IF;
			  RETURN NEW;
			END;
			$$;

			CREATE OR REPLACE FUNCTION matching.invalidate_target_review_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
			  IF NEW."Status" <> 'Active' AND NEW."Status" IS DISTINCT FROM OLD."Status" THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = 'target_changed', "NormalizationExclusionReason" = NULL,
			      "NormalizationReviewDecisionId" = NULL, "ReviewedSourceHash" = NULL, "ReviewedTargetId" = NULL,
			      "ReviewedBy" = NULL, "ReviewedAt" = NULL, "ReviewMappingRevision" = NULL
			    WHERE "NormalizedDescriptionId" = NEW."Id" AND "NormalizationReviewState" = 'Verified';
			  END IF;
			  RETURN NEW;
			END;
			$$;
			""");

		// 2. Clear leftovers on existing NeedsReview rows. The rows are marked prepared for this transaction, so the guard
		//    keeps their pending reason and source hash instead of treating the clear as a fresh downgrade.
		migrationBuilder.Sql("""
			CREATE TEMP TABLE IF NOT EXISTS review_prepared ("Id" uuid PRIMARY KEY);
			TRUNCATE pg_temp.review_prepared;
			INSERT INTO pg_temp.review_prepared
			SELECT "Id" FROM receipts."ReceiptItems"
			WHERE "NormalizationReviewState" = 'NeedsReview'
				AND ("NormalizationExclusionReason" IS NOT NULL OR "NormalizationReviewDecisionId" IS NOT NULL OR "ReviewedTargetId" IS NOT NULL
					OR "ReviewedSourceHash" IS NOT NULL OR "ReviewedBy" IS NOT NULL OR "ReviewedAt" IS NOT NULL OR "ReviewMappingRevision" IS NOT NULL);
			SELECT set_config('receipts.review_prepared', 'on', true);
			UPDATE receipts."ReceiptItems" SET "NormalizationExclusionReason" = NULL, "NormalizationReviewDecisionId" = NULL,
				"ReviewedTargetId" = NULL, "ReviewedSourceHash" = NULL, "ReviewedBy" = NULL, "ReviewedAt" = NULL, "ReviewMappingRevision" = NULL
			WHERE "Id" IN (SELECT "Id" FROM pg_temp.review_prepared);
			SELECT set_config('receipts.review_prepared', '', true);
			TRUNCATE pg_temp.review_prepared;
			""");

		// 3. The database now rejects a NeedsReview row with evidence.
		migrationBuilder.DropCheckConstraint(
			name: "CK_ReceiptItems_ReviewEvidence",
			schema: "receipts",
			table: "ReceiptItems");

		migrationBuilder.AddCheckConstraint(
			name: "CK_ReceiptItems_ReviewEvidence",
			schema: "receipts",
			table: "ReceiptItems",
			sql: ReviewEvidenceRule);
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// The cleared leftovers are not restored: NeedsReview evidence was never trusted.
		migrationBuilder.DropCheckConstraint(
			name: "CK_ReceiptItems_ReviewEvidence",
			schema: "receipts",
			table: "ReceiptItems");

		migrationBuilder.AddCheckConstraint(
			name: "CK_ReceiptItems_ReviewEvidence",
			schema: "receipts",
			table: "ReceiptItems",
			sql: PreviousReviewEvidenceRule);

		// The function bodies from 20261020210822_GuardReceiptNormalizationEvidence.
		migrationBuilder.Sql("""
			CREATE OR REPLACE FUNCTION matching.guard_receipt_review_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
			  IF NOT matching.review_item_prepared(NEW."Id") AND (
			    TG_OP = 'INSERT' OR NEW."Description" IS DISTINCT FROM OLD."Description"
			    OR NEW."ReceiptItemCode" IS DISTINCT FROM OLD."ReceiptItemCode"
			    OR NEW."ReceiptId" IS DISTINCT FROM OLD."ReceiptId"
			    OR NEW."NormalizedDescriptionId" IS DISTINCT FROM OLD."NormalizedDescriptionId"
			    OR NEW."NormalizationAssignmentId" IS DISTINCT FROM OLD."NormalizationAssignmentId"
			    OR NEW."NormalizationMappingId" IS DISTINCT FROM OLD."NormalizationMappingId"
			    OR NEW."NormalizationReviewReason" IS DISTINCT FROM OLD."NormalizationReviewReason"
			    OR NEW."ReviewedBy" IS DISTINCT FROM OLD."ReviewedBy"
			    OR NEW."ReviewedAt" IS DISTINCT FROM OLD."ReviewedAt"
			    OR NEW."DeletedAt" IS DISTINCT FROM OLD."DeletedAt"
			    OR NEW."NormalizationReviewState" IS DISTINCT FROM OLD."NormalizationReviewState"
			    OR NEW."NormalizationReviewDecisionId" IS DISTINCT FROM OLD."NormalizationReviewDecisionId"
			    OR NEW."ReviewedTargetId" IS DISTINCT FROM OLD."ReviewedTargetId"
			    OR NEW."ReviewedSourceHash" IS DISTINCT FROM OLD."ReviewedSourceHash"
			    OR NEW."ReviewMappingRevision" IS DISTINCT FROM OLD."ReviewMappingRevision") THEN
			    NEW."NormalizationReviewState" := 'NeedsReview';
			    NEW."NormalizationReviewReason" := CASE WHEN NEW."DeletedAt" IS NULL THEN 'source_changed' ELSE 'unavailable' END;
			    NEW."NormalizationReviewDecisionId" := NULL;
			    NEW."ReviewedTargetId" := NULL;
			    NEW."ReviewedSourceHash" := NULL;
			    NEW."ReviewMappingRevision" := NULL;
			    NEW."NormalizationSourceHash" := NULL;
			  END IF;
			  RETURN NEW;
			END;
			$$;

			CREATE OR REPLACE FUNCTION matching.invalidate_catalog_location() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
			  IF NEW."Location" IS DISTINCT FROM OLD."Location" OR NEW."DeletedAt" IS DISTINCT FROM OLD."DeletedAt" THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = CASE WHEN NEW."DeletedAt" IS NULL THEN 'source_changed' ELSE 'unavailable' END,
			      "NormalizationReviewDecisionId" = NULL, "ReviewedSourceHash" = NULL, "ReviewedTargetId" = NULL,
			      "ReviewMappingRevision" = NULL, "NormalizationSourceHash" = NULL
			    WHERE "ReceiptId" = NEW."Id" AND NOT matching.review_item_prepared("Id");
			  END IF;
			  RETURN NEW;
			END;
			$$;

			CREATE OR REPLACE FUNCTION matching.invalidate_mapping_review_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
			DECLARE authority_changed boolean;
			BEGIN
			  IF TG_OP = 'DELETE' THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = 'mapping_changed', "NormalizationReviewDecisionId" = NULL,
			      "ReviewedSourceHash" = NULL, "ReviewedTargetId" = NULL, "ReviewMappingRevision" = NULL
			    WHERE "NormalizationMappingId" = OLD."Id" AND "NormalizationReviewReason" = 'approved_mapping';
			    RETURN OLD;
			  END IF;
			  authority_changed := NEW."SourceHash" IS DISTINCT FROM OLD."SourceHash"
			    OR NEW."Location" IS DISTINCT FROM OLD."Location" OR NEW."Description" IS DISTINCT FROM OLD."Description"
			    OR NEW."ItemCode" IS DISTINCT FROM OLD."ItemCode" OR NEW."Exclude" IS DISTINCT FROM OLD."Exclude"
			    OR NEW."ExclusionReason" IS DISTINCT FROM OLD."ExclusionReason"
			    OR NEW."ApprovedBy" IS DISTINCT FROM OLD."ApprovedBy" OR NEW."ApprovedAt" IS DISTINCT FROM OLD."ApprovedAt";
			  IF authority_changed OR NEW."State" IS DISTINCT FROM OLD."State" OR NEW."Revision" IS DISTINCT FROM OLD."Revision"
			    OR NEW."TargetId" IS DISTINCT FROM OLD."TargetId" THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = 'mapping_changed', "NormalizationReviewDecisionId" = NULL,
			      "ReviewedSourceHash" = NULL, "ReviewedTargetId" = NULL, "ReviewMappingRevision" = NULL
			    WHERE "NormalizationMappingId" = NEW."Id" AND "NormalizationReviewReason" = 'approved_mapping'
			      AND (authority_changed OR NEW."State" <> 'active' OR "ReviewMappingRevision" IS DISTINCT FROM NEW."Revision"
			        OR "ReviewedTargetId" IS DISTINCT FROM NEW."TargetId");
			  END IF;
			  RETURN NEW;
			END;
			$$;

			CREATE OR REPLACE FUNCTION matching.invalidate_target_review_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
			  IF NEW."Status" <> 'Active' AND NEW."Status" IS DISTINCT FROM OLD."Status" THEN
			    UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview',
			      "NormalizationReviewReason" = 'target_changed', "NormalizationReviewDecisionId" = NULL,
			      "ReviewedSourceHash" = NULL, "ReviewedTargetId" = NULL, "ReviewMappingRevision" = NULL
			    WHERE "NormalizedDescriptionId" = NEW."Id" AND "NormalizationReviewState" = 'Verified';
			  END IF;
			  RETURN NEW;
			END;
			$$;
			""");
	}
}
