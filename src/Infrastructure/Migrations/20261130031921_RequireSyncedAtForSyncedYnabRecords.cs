using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class RequireSyncedAtForSyncedYnabRecords : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// A Synced row without a completion time is an illegal state. Its last update is
		// the latest moment the sync can have completed, so backfill from it before the
		// constraint lands. Tombstoned rows are included because the constraint is too.
		migrationBuilder.Sql(
			"""
                UPDATE ynab."YnabSyncRecords"
                SET "SyncedAtUtc" = "UpdatedAt"
                WHERE "SyncStatus" = 'Synced' AND "SyncedAtUtc" IS NULL;
                """);

		migrationBuilder.AddCheckConstraint(
			name: "CK_YnabSyncRecords_SyncedAt",
			schema: "ynab",
			table: "YnabSyncRecords",
			sql: "\"SyncStatus\" <> 'Synced' OR \"SyncedAtUtc\" IS NOT NULL");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(
			name: "CK_YnabSyncRecords_SyncedAt",
			schema: "ynab",
			table: "YnabSyncRecords");
	}
}
