using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class MakeHistoricalOperationTransitionsExplicit : Migration
{
	/// <inheritdoc />
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// A purchase's apply and undo outcomes were free text the service happened to fill in order. Constrain the
		// values, keep an undo outcome to purchases the apply moved, and make each outcome final once it leaves Pending,
		// matching HistoricalReclassificationPolicy.ApplyOutcome and UndoOutcome. Every writer and the portable archive
		// already keep these rules, so no existing row is rewritten.
		migrationBuilder.AddCheckConstraint(
			name: "CK_HistoricalOperationItems_State",
			schema: "taxonomy",
			table: "HistoricalOperationItems",
			sql: "\"State\" IN ('Pending', 'Applied', 'Conflicted', 'Skipped')");

		migrationBuilder.AddCheckConstraint(
			name: "CK_HistoricalOperationItems_UndoRequiresApplied",
			schema: "taxonomy",
			table: "HistoricalOperationItems",
			sql: "\"UndoState\" = 'Pending' OR \"State\" = 'Applied'");

		migrationBuilder.AddCheckConstraint(
			name: "CK_HistoricalOperationItems_UndoState",
			schema: "taxonomy",
			table: "HistoricalOperationItems",
			sql: "\"UndoState\" IN ('Pending', 'Applied', 'Conflicted', 'Skipped')");

		migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION taxonomy.guard_historical_operation_item() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'Historical manifest evidence is retained' USING ERRCODE = '23514';
                    END IF;
                    IF ROW(NEW."OperationId", NEW."ItemId", NEW."ReceiptId", NEW."Store" COLLATE "C",
                           NEW."RawDescription" COLLATE "C", NEW."ItemCode" COLLATE "C", NEW."ItemRevision",
                           NEW."ReceiptRevision", NEW."ExpectedAssignmentId", NEW."PreviousCategoryId",
                           NEW."TargetCategoryId", NEW."ApplyOperationId", NEW."UndoOperationId")
                       IS DISTINCT FROM
                       ROW(OLD."OperationId", OLD."ItemId", OLD."ReceiptId", OLD."Store" COLLATE "C",
                           OLD."RawDescription" COLLATE "C", OLD."ItemCode" COLLATE "C", OLD."ItemRevision",
                           OLD."ReceiptRevision", OLD."ExpectedAssignmentId", OLD."PreviousCategoryId",
                           OLD."TargetCategoryId", OLD."ApplyOperationId", OLD."UndoOperationId") THEN
                        RAISE EXCEPTION 'Historical manifest evidence is immutable' USING ERRCODE = '23514';
                    END IF;
                    IF OLD."State" <> 'Pending' AND NEW."State" IS DISTINCT FROM OLD."State" THEN
                        RAISE EXCEPTION 'Historical apply outcome is final' USING ERRCODE = '23514';
                    END IF;
                    IF OLD."UndoState" <> 'Pending' AND NEW."UndoState" IS DISTINCT FROM OLD."UndoState" THEN
                        RAISE EXCEPTION 'Historical undo outcome is final' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $$;
                """);
	}

	/// <inheritdoc />
	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION taxonomy.guard_historical_operation_item() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'Historical manifest evidence is retained' USING ERRCODE = '23514';
                    END IF;
                    IF ROW(NEW."OperationId", NEW."ItemId", NEW."ReceiptId", NEW."Store" COLLATE "C",
                           NEW."RawDescription" COLLATE "C", NEW."ItemCode" COLLATE "C", NEW."ItemRevision",
                           NEW."ReceiptRevision", NEW."ExpectedAssignmentId", NEW."PreviousCategoryId",
                           NEW."TargetCategoryId", NEW."ApplyOperationId", NEW."UndoOperationId")
                       IS DISTINCT FROM
                       ROW(OLD."OperationId", OLD."ItemId", OLD."ReceiptId", OLD."Store" COLLATE "C",
                           OLD."RawDescription" COLLATE "C", OLD."ItemCode" COLLATE "C", OLD."ItemRevision",
                           OLD."ReceiptRevision", OLD."ExpectedAssignmentId", OLD."PreviousCategoryId",
                           OLD."TargetCategoryId", OLD."ApplyOperationId", OLD."UndoOperationId") THEN
                        RAISE EXCEPTION 'Historical manifest evidence is immutable' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $$;
                """);

		migrationBuilder.DropCheckConstraint(
			name: "CK_HistoricalOperationItems_State",
			schema: "taxonomy",
			table: "HistoricalOperationItems");

		migrationBuilder.DropCheckConstraint(
			name: "CK_HistoricalOperationItems_UndoRequiresApplied",
			schema: "taxonomy",
			table: "HistoricalOperationItems");

		migrationBuilder.DropCheckConstraint(
			name: "CK_HistoricalOperationItems_UndoState",
			schema: "taxonomy",
			table: "HistoricalOperationItems");
	}
}
