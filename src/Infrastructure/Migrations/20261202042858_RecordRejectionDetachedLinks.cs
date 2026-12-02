using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <summary>
/// Records the receipt items and templates a rejection unlinks, so reinstating the normalized description can link them
/// back. Two new tables, no change to existing rows. See docs/migrations/20261202042858_RecordRejectionDetachedLinks.md.
/// </summary>
public partial class RecordRejectionDetachedLinks : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "RejectionDetachedItems",
			schema: "matching",
			columns: table => new
			{
				NormalizedDescriptionId = table.Column<Guid>(type: "uuid", nullable: false),
				ReceiptItemId = table.Column<Guid>(type: "uuid", nullable: false),
				SourceHash = table.Column<string>(type: "text", maxLength: 64, nullable: true),
				Origin = table.Column<string>(type: "text", maxLength: 32, nullable: false),
				AssignmentId = table.Column<Guid>(type: "uuid", nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_RejectionDetachedItems", x => new { x.NormalizedDescriptionId, x.ReceiptItemId });
				table.CheckConstraint("CK_RejectionDetachedItems_Origin", "\"Origin\" IN ('unassigned', 'legacy_unknown', 'automatic', 'manual', 'template', 'reviewed', 'mapped', 'excluded', 'purchase_excluded')");
				table.ForeignKey(
					name: "FK_RejectionDetachedItems_NormalizedDescriptions_NormalizedDes~",
					column: x => x.NormalizedDescriptionId,
					principalSchema: "matching",
					principalTable: "NormalizedDescriptions",
					principalColumn: "Id",
					onDelete: ReferentialAction.Cascade);
				table.ForeignKey(
					name: "FK_RejectionDetachedItems_ReceiptItems_ReceiptItemId",
					column: x => x.ReceiptItemId,
					principalSchema: "receipts",
					principalTable: "ReceiptItems",
					principalColumn: "Id",
					onDelete: ReferentialAction.Cascade);
			});

		migrationBuilder.CreateTable(
			name: "RejectionDetachedTemplates",
			schema: "matching",
			columns: table => new
			{
				NormalizedDescriptionId = table.Column<Guid>(type: "uuid", nullable: false),
				ItemTemplateId = table.Column<Guid>(type: "uuid", nullable: false),
				Name = table.Column<string>(type: "text", nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_RejectionDetachedTemplates", x => new { x.NormalizedDescriptionId, x.ItemTemplateId });
				table.ForeignKey(
					name: "FK_RejectionDetachedTemplates_ItemTemplates_ItemTemplateId",
					column: x => x.ItemTemplateId,
					principalSchema: "library",
					principalTable: "ItemTemplates",
					principalColumn: "Id",
					onDelete: ReferentialAction.Cascade);
				table.ForeignKey(
					name: "FK_RejectionDetachedTemplates_NormalizedDescriptions_Normalize~",
					column: x => x.NormalizedDescriptionId,
					principalSchema: "matching",
					principalTable: "NormalizedDescriptions",
					principalColumn: "Id",
					onDelete: ReferentialAction.Cascade);
			});

		migrationBuilder.CreateIndex(
			name: "IX_RejectionDetachedItems_ReceiptItemId",
			schema: "matching",
			table: "RejectionDetachedItems",
			column: "ReceiptItemId");

		migrationBuilder.CreateIndex(
			name: "IX_RejectionDetachedTemplates_ItemTemplateId",
			schema: "matching",
			table: "RejectionDetachedTemplates",
			column: "ItemTemplateId");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable(
			name: "RejectionDetachedItems",
			schema: "matching");

		migrationBuilder.DropTable(
			name: "RejectionDetachedTemplates",
			schema: "matching");
	}
}
