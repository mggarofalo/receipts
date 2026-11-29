using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class GuardCatalogOperationState : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddCheckConstraint(
			name: "CK_NormalizationCatalogOperation_State",
			schema: "matching",
			table: "NormalizationCatalogOperations",
			sql: "\"State\" IN ('preview', 'applying', 'paused', 'undoing', 'undo_paused', 'completed', 'cancelled', 'undone', 'restored')");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(
			name: "CK_NormalizationCatalogOperation_State",
			schema: "matching",
			table: "NormalizationCatalogOperations");
	}
}
