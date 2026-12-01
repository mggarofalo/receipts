using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class ConstrainReceiptItemReviewState : Migration
{
	// Frozen copy of ReceiptItemEntityConfiguration.ReviewEvidenceCheckSql as of this migration.
	private const string ReviewEvidenceRule = "(\"NormalizationReviewState\" = 'NeedsReview' AND (\"NormalizationReviewReason\" IS NULL OR \"NormalizationReviewReason\" IN ('deferred', 'unknown_source', 'legacy_unknown', 'unavailable', 'source_changed', 'mapping_changed', 'target_changed')))\nOR (\"NormalizationReviewReason\" IS NOT NULL AND (\"NormalizationReviewDecisionId\" IS NOT NULL AND \"NormalizationReviewDecisionId\" <> '00000000-0000-0000-0000-000000000000') AND (\"ReviewedSourceHash\" IS NOT NULL AND btrim(\"ReviewedSourceHash\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '') AND (\"ReviewedBy\" IS NOT NULL AND btrim(\"ReviewedBy\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '') AND \"ReviewedAt\" IS NOT NULL\n	AND ((\"NormalizationReviewState\" = 'Verified' AND (\"ReviewedTargetId\" IS NOT NULL AND \"ReviewedTargetId\" <> '00000000-0000-0000-0000-000000000000') AND \"NormalizationExclusionReason\" IS NULL)\n		OR (\"NormalizationReviewState\" = 'Excluded' AND \"ReviewedTargetId\" IS NULL AND (\"NormalizationExclusionReason\" IS NOT NULL AND btrim(\"NormalizationExclusionReason\", chr(32) || chr(9) || chr(10) || chr(13) || chr(11) || chr(12)) <> '')))\n	AND ((\"NormalizationReviewReason\" = 'approved_mapping' AND (\"ReviewMappingRevision\" IS NOT NULL AND \"ReviewMappingRevision\" <> '00000000-0000-0000-0000-000000000000'))\n		OR (\"ReviewMappingRevision\" IS NULL AND \"NormalizationReviewReason\" = CASE \"NormalizationReviewState\"\n			WHEN 'Verified' THEN 'purchase_review' ELSE 'purchase_exclusion' END)))";

	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// Repair rows older code could leave behind, so the constraints below can be added. The last two
		// updates change guarded columns outside a prepared save, so the review-evidence guard downgrades them
		// in its usual way (reason source_changed or unavailable) and the review-work trigger registers them.
		// See docs/migrations/20261130041109_ConstrainReceiptItemReviewState.md.
		migrationBuilder.Sql("""
			UPDATE receipts."ReceiptItems" SET "NormalizationExclusionReason" = NULL
			WHERE "NormalizationReviewState" = 'Verified' AND "NormalizationExclusionReason" IS NOT NULL;
			""");
		migrationBuilder.Sql($"""
			UPDATE receipts."ReceiptItems" SET "NormalizationReviewState" = 'NeedsReview', "NormalizationReviewReason" = NULL,
				"NormalizationExclusionReason" = NULL, "ReviewedBy" = NULL, "ReviewedAt" = NULL
			WHERE "NormalizationReviewState" <> 'NeedsReview' AND NOT ({ReviewEvidenceRule});
			""");
		migrationBuilder.Sql("""
			UPDATE receipts."ReceiptItems" SET "NormalizationReviewReason" = NULL
			WHERE "NormalizationReviewState" = 'NeedsReview'
				AND "NormalizationReviewReason" IN ('purchase_review', 'purchase_exclusion', 'approved_mapping');
			""");

		migrationBuilder.AddCheckConstraint(
			name: "CK_ReceiptItems_NormalizationOrigin",
			schema: "receipts",
			table: "ReceiptItems",
			sql: "\"NormalizationOrigin\" IN ('unassigned', 'legacy_unknown', 'automatic', 'manual', 'template', 'reviewed', 'mapped', 'excluded', 'purchase_excluded')");

		migrationBuilder.AddCheckConstraint(
			name: "CK_ReceiptItems_NormalizationReviewReason",
			schema: "receipts",
			table: "ReceiptItems",
			sql: "\"NormalizationReviewReason\" IN ('purchase_review', 'purchase_exclusion', 'approved_mapping', 'deferred', 'unknown_source', 'legacy_unknown', 'unavailable', 'source_changed', 'mapping_changed', 'target_changed')");

		migrationBuilder.AddCheckConstraint(
			name: "CK_ReceiptItems_NormalizationReviewState",
			schema: "receipts",
			table: "ReceiptItems",
			sql: "\"NormalizationReviewState\" IN ('NeedsReview', 'Verified', 'Excluded')");

		migrationBuilder.AddCheckConstraint(
			name: "CK_ReceiptItems_ReviewEvidence",
			schema: "receipts",
			table: "ReceiptItems",
			sql: ReviewEvidenceRule);

		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationCatalogMembers_PreviousOrigin",
			schema: "matching",
			table: "NormalizationCatalogMembers",
			sql: "\"PreviousOrigin\" IN ('unassigned', 'legacy_unknown', 'automatic', 'manual', 'template', 'reviewed', 'mapped', 'excluded', 'purchase_excluded')");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// The repairs are not undone: the cleared values were never trusted evidence.
		migrationBuilder.DropCheckConstraint(
			name: "CK_ReceiptItems_NormalizationOrigin",
			schema: "receipts",
			table: "ReceiptItems");

		migrationBuilder.DropCheckConstraint(
			name: "CK_ReceiptItems_NormalizationReviewReason",
			schema: "receipts",
			table: "ReceiptItems");

		migrationBuilder.DropCheckConstraint(
			name: "CK_ReceiptItems_NormalizationReviewState",
			schema: "receipts",
			table: "ReceiptItems");

		migrationBuilder.DropCheckConstraint(
			name: "CK_ReceiptItems_ReviewEvidence",
			schema: "receipts",
			table: "ReceiptItems");

		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationCatalogMembers_PreviousOrigin",
			schema: "matching",
			table: "NormalizationCatalogMembers");
	}
}
