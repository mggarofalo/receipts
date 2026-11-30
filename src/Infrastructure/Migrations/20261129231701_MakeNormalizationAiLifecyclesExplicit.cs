using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class MakeNormalizationAiLifecyclesExplicit : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<DateTimeOffset>(
			name: "NotBefore",
			schema: "matching",
			table: "NormalizationAiRuns",
			type: "timestamptz",
			nullable: true);

		// A queued run's LeaseExpiresAt was its dispatch back-off; it moves to NotBefore. A claim or lease on any
		// other non-running row is left over and meaningless, so it is cleared. A running row missing either one
		// could never be recovered (recovery needs a lapsed lease); it gets a lapsed lease and a claim no worker
		// holds, so the next sweep records it as unknown, exactly as for a worker that stopped.
		migrationBuilder.Sql("""
                UPDATE matching."NormalizationAiRuns"
                SET "NotBefore" = "LeaseExpiresAt", "LeaseExpiresAt" = NULL, "ClaimToken" = NULL
                WHERE "State" = 'queued';

                UPDATE matching."NormalizationAiRuns"
                SET "LeaseExpiresAt" = NULL, "ClaimToken" = NULL
                WHERE "State" <> 'running' AND ("LeaseExpiresAt" IS NOT NULL OR "ClaimToken" IS NOT NULL);

                UPDATE matching."NormalizationAiRuns"
                SET "LeaseExpiresAt" = COALESCE("LeaseExpiresAt", now()), "ClaimToken" = COALESCE("ClaimToken", gen_random_uuid())
                WHERE "State" = 'running' AND ("LeaseExpiresAt" IS NULL OR "ClaimToken" IS NULL);

                UPDATE matching."NormalizationAssistanceAttempts"
                SET "LeaseExpiresAt" = NULL
                WHERE "State" <> 'admitting' AND "LeaseExpiresAt" IS NOT NULL;
                """);

		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationAssistanceAttempts_Lease",
			schema: "matching",
			table: "NormalizationAssistanceAttempts",
			sql: "\"LeaseExpiresAt\" IS NULL OR \"State\" = 'admitting'");

		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationAssistanceAttempts_State",
			schema: "matching",
			table: "NormalizationAssistanceAttempts",
			sql: "\"State\" IN ('pending', 'admitting', 'admitted', 'paused', 'auth_required')");

		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationAiRuns_Lease",
			schema: "matching",
			table: "NormalizationAiRuns",
			sql: "(\"State\" = 'running') = (\"ClaimToken\" IS NOT NULL) AND (\"State\" = 'running') = (\"LeaseExpiresAt\" IS NOT NULL)");

		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationAiRuns_NotBefore",
			schema: "matching",
			table: "NormalizationAiRuns",
			sql: "\"NotBefore\" IS NULL OR \"State\" = 'queued'");

		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationAiRuns_State",
			schema: "matching",
			table: "NormalizationAiRuns",
			sql: "\"State\" IN ('queued', 'running', 'ready', 'unknown', 'failed', 'cancelled', 'applied', 'expired')");

		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationAiProposals_State",
			schema: "matching",
			table: "NormalizationAiProposals",
			sql: "\"State\" IN ('pending', 'applied', 'overridden', 'abstained', 'no_change', 'discarded')");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationAssistanceAttempts_Lease",
			schema: "matching",
			table: "NormalizationAssistanceAttempts");

		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationAssistanceAttempts_State",
			schema: "matching",
			table: "NormalizationAssistanceAttempts");

		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationAiRuns_Lease",
			schema: "matching",
			table: "NormalizationAiRuns");

		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationAiRuns_NotBefore",
			schema: "matching",
			table: "NormalizationAiRuns");

		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationAiRuns_State",
			schema: "matching",
			table: "NormalizationAiRuns");

		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationAiProposals_State",
			schema: "matching",
			table: "NormalizationAiProposals");

		// The previous model read a queued run's LeaseExpiresAt as its dispatch back-off.
		migrationBuilder.Sql("""
                UPDATE matching."NormalizationAiRuns"
                SET "LeaseExpiresAt" = "NotBefore"
                WHERE "State" = 'queued' AND "NotBefore" IS NOT NULL;
                """);

		migrationBuilder.DropColumn(
			name: "NotBefore",
			schema: "matching",
			table: "NormalizationAiRuns");
	}
}
