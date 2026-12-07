using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <summary>
/// User-account change entries keep only the fields the change log records for <c>ApplicationUser</c>. Existing entries
/// lose every other field. <c>Update</c> entries left with none are deleted unless another signed-in user made them (an
/// Admin's role change or reset, kept as the record that the Admin acted). Data only; the schema is unchanged.
/// See docs/migrations/20261207120000_LimitUserChangeLogFields.md.
/// </summary>
public partial class LimitUserChangeLogFields : Migration
{
	// Frozen copy of ApplicationDbContext.AuditedUserFields when this migration was written.
	private const string RecordedFields = "'Id', 'UserName', 'Email', 'EmailConfirmed', 'PhoneNumber', 'PhoneNumberConfirmed', "
		+ "'TwoFactorEnabled', 'LockoutEnabled', 'LockoutEnd', 'FirstName', 'LastName', 'MustResetPassword', 'CreatedAt'";

	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// Rewrite only the entries that hold an unrecorded field. Kept elements stay byte-for-byte and in order, joined
		// the way System.Text.Json writes the array.
		migrationBuilder.Sql($"""
			WITH kept AS (
				SELECT a."Id",
					'[' || COALESCE(string_agg(e.value::text, ',' ORDER BY e.ordinality)
						FILTER (WHERE e.value->>'FieldName' IN ({RecordedFields})), '') || ']' AS "ChangesJson"
				FROM audit."AuditLogs" a
				CROSS JOIN LATERAL json_array_elements(a."ChangesJson"::json) WITH ORDINALITY AS e(value, ordinality)
				WHERE a."EntityType" = 'ApplicationUser' AND a."ChangesJson" LIKE '[%'
				GROUP BY a."Id"
				HAVING bool_or(e.value->>'FieldName' IS NULL OR e.value->>'FieldName' NOT IN ({RecordedFields}))
			)
			UPDATE audit."AuditLogs" a SET "ChangesJson" = kept."ChangesJson"
			FROM kept
			WHERE a."Id" = kept."Id";

			DELETE FROM audit."AuditLogs"
			WHERE "EntityType" = 'ApplicationUser' AND "Action" = 'Update' AND "ChangesJson" = '[]'
				AND ("ChangedByUserId" IS NULL OR "ChangedByUserId" = "EntityId");
			""");
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// The removed fields and entries are not restored.
	}
}
