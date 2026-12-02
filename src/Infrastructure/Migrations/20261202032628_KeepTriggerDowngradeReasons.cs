using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <summary>
/// The review-evidence guard no longer rewrites the mapping and product triggers' downgrades to source_changed. A row whose
/// update is exactly such a downgrade keeps its mapping_changed or target_changed reason and its source hash.
/// See docs/migrations/20261202032628_KeepTriggerDowngradeReasons.md.
/// </summary>
public partial class KeepTriggerDowngradeReasons : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// A trigger downgrade changes only the review state, the reason and the evidence. It moves a decided, live item to
		// NeedsReview with no evidence and a reason that matches where it came from: mapping_changed from approved_mapping,
		// target_changed from Verified. That is the shape invalidate_mapping_review_evidence and
		// invalidate_target_review_evidence write. Anything else still goes through the guard as before.
		migrationBuilder.Sql("""
			CREATE OR REPLACE FUNCTION matching.guard_receipt_review_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
			  IF TG_OP = 'UPDATE' AND NEW."DeletedAt" IS NULL AND OLD."DeletedAt" IS NULL
			    AND NEW."NormalizationReviewState" = 'NeedsReview'
			    AND ((NEW."NormalizationReviewReason" = 'mapping_changed' AND OLD."NormalizationReviewReason" = 'approved_mapping')
			      OR (NEW."NormalizationReviewReason" = 'target_changed' AND OLD."NormalizationReviewState" = 'Verified'))
			    AND NEW."NormalizationExclusionReason" IS NULL AND NEW."NormalizationReviewDecisionId" IS NULL
			    AND NEW."ReviewedTargetId" IS NULL AND NEW."ReviewedSourceHash" IS NULL AND NEW."ReviewedBy" IS NULL
			    AND NEW."ReviewedAt" IS NULL AND NEW."ReviewMappingRevision" IS NULL
			    AND NEW."Description" IS NOT DISTINCT FROM OLD."Description"
			    AND NEW."ReceiptItemCode" IS NOT DISTINCT FROM OLD."ReceiptItemCode"
			    AND NEW."ReceiptId" IS NOT DISTINCT FROM OLD."ReceiptId"
			    AND NEW."NormalizedDescriptionId" IS NOT DISTINCT FROM OLD."NormalizedDescriptionId"
			    AND NEW."NormalizationAssignmentId" IS NOT DISTINCT FROM OLD."NormalizationAssignmentId"
			    AND NEW."NormalizationMappingId" IS NOT DISTINCT FROM OLD."NormalizationMappingId" THEN
			    RETURN NEW;
			  END IF;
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
			""");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// The guard body from 20261201232526_ClearNeedsReviewEvidence.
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
			""");
	}
}
