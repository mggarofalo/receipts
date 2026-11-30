using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class MakeCategoryAssistanceAttemptLifecycleExplicit : Migration
{
	private const string StagedPrefix = "selected-baseline-v1:";

	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(
			name: "CK_CategoryAssistance_AttemptState",
			schema: "category_assistance",
			table: "Attempts");

		migrationBuilder.AddColumn<string>(
			name: "StagedBaselineJson",
			schema: "category_assistance",
			table: "Attempts",
			type: "text",
			nullable: true);

		// A staged second stage kept its first-stage baseline behind a prefix in ResultJson. It moves to its own
		// column. Only a queued attempt is still staged; on any other row the baseline is dead and is dropped.
		migrationBuilder.Sql($"""
                UPDATE category_assistance."Attempts"
                SET "StagedBaselineJson" = CASE WHEN "State" = 'queued'
                        THEN substring("ResultJson" from {StagedPrefix.Length + 1}) END,
                    "ResultJson" = NULL
                WHERE starts_with("ResultJson", '{StagedPrefix}');
                """);

		// Restores used to retire queued and suggested attempts but not abstentions, which kept holding pending
		// slots. Retire whatever of the retire set an earlier restore generation left behind, as a restore does now:
		// an abstention keeps its result, so its reason stays in the uncategorized-items report.
		migrationBuilder.Sql("""
                UPDATE category_assistance."Attempts" AS a
                SET "State" = 'stale', "ResultJson" = CASE WHEN a."State" = 'abstained' THEN a."ResultJson" END, "ClaimToken" = NULL, "LeaseExpiresAt" = NULL,
                    "NextEligibleAt" = NULL, "StagedBaselineJson" = NULL, "CompletedAt" = COALESCE(a."CompletedAt", now())
                FROM category_assistance."Settings" AS s
                WHERE s."Id" = 1 AND a."RestoreGeneration" <> s."RestoreGeneration"
                    AND a."State" IN ('queued', 'suggested', 'abstained');
                """);

		migrationBuilder.AddCheckConstraint(
			name: "CK_CategoryAssistance_AttemptStagedBaseline",
			schema: "category_assistance",
			table: "Attempts",
			sql: "\"StagedBaselineJson\" IS NULL OR \"State\" = 'queued'");

		migrationBuilder.AddCheckConstraint(
			name: "CK_CategoryAssistance_AttemptState",
			schema: "category_assistance",
			table: "Attempts",
			sql: "\"State\" IN ('queued', 'dispatching', 'suggested', 'abstained', 'failed', 'stale', 'indeterminate', 'applied', 'accepted', 'dismissed')");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(
			name: "CK_CategoryAssistance_AttemptStagedBaseline",
			schema: "category_assistance",
			table: "Attempts");

		migrationBuilder.DropCheckConstraint(
			name: "CK_CategoryAssistance_AttemptState",
			schema: "category_assistance",
			table: "Attempts");

		// Put staged baselines back behind the prefix the previous code reads. Retired attempts stay retired.
		migrationBuilder.Sql($"""
                UPDATE category_assistance."Attempts"
                SET "ResultJson" = '{StagedPrefix}' || "StagedBaselineJson"
                WHERE "StagedBaselineJson" IS NOT NULL;
                """);

		migrationBuilder.DropColumn(
			name: "StagedBaselineJson",
			schema: "category_assistance",
			table: "Attempts");

		migrationBuilder.AddCheckConstraint(
			name: "CK_CategoryAssistance_AttemptState",
			schema: "category_assistance",
			table: "Attempts",
			sql: "\"State\" IN ('queued','dispatching','suggested','abstained','failed','stale','indeterminate','accepted','dismissed','applied')");
	}
}
