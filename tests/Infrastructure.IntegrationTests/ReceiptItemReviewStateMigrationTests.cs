using FluentAssertions;
using Infrastructure.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Infrastructure.IntegrationTests;

// RECEIPTS-1171. The review state becomes one value type and the database enforces the same rules. Rows older code
// could leave behind are repaired before the check constraints are added.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class ReceiptItemReviewStateMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	private const string Previous = "20261130034507_MakeHistoricalOperationTransitionsExplicit";
	private const string Migration = "20261130041109_ConstrainReceiptItemReviewState";
	private static readonly DateTimeOffset ReviewedAt = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

	private sealed record ReviewRow(string State, string? Reason, string? ExclusionReason, Guid? DecisionId, Guid? TargetId,
		string? SourceHash, string? ReviewedBy, DateTimeOffset? ReviewedAt, Guid? MappingRevision);

	private static ReviewRow Verified(Guid decision, Guid target, string? exclusionReason = null, string? reviewedBy = "reviewer")
		=> new("Verified", "purchase_review", exclusionReason, decision, target, "hash", reviewedBy, ReviewedAt, null);

	[Fact]
	public async Task UpRepairsLegacyReviewRowsAndKeepsCoherentOnes()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid decision = Guid.NewGuid(), target = Guid.NewGuid();
		ReviewRow verifiedWithExclusion = Verified(decision, target, exclusionReason: "Coupon");
		ReviewRow verifiedWithoutReviewer = Verified(Guid.NewGuid(), Guid.NewGuid(), reviewedBy: null);
		ReviewRow needsReviewWithAuthority = new("NeedsReview", "approved_mapping", null, null, null, null, null, null, null);
		ReviewRow coherentVerified = new("Verified", "approved_mapping", null, Guid.NewGuid(), Guid.NewGuid(), "hash", "reviewer", ReviewedAt, Guid.NewGuid());
		ReviewRow coherentExcluded = new("Excluded", "purchase_exclusion", "Bag fee", Guid.NewGuid(), null, "hash", "reviewer", ReviewedAt, null);
		ReviewRow verifiedWithoutReason = Verified(Guid.NewGuid(), Guid.NewGuid()) with { Reason = null };
		ReviewRow verifiedWithBlankReviewer = Verified(Guid.NewGuid(), Guid.NewGuid(), reviewedBy: "  ");
		// What the guard leaves after a downgrade: it does not clear the exclusion reason, reviewer or review time.
		ReviewRow downgradedWithLeftovers = new("NeedsReview", "source_changed", "Coupon", null, null, null, "reviewer", ReviewedAt, null);
		ReviewRow coherentUserVerified = Verified(Guid.NewGuid(), Guid.NewGuid());
		ReviewRow coherentMappedExcluded = new("Excluded", "approved_mapping", "Bag fee", Guid.NewGuid(), null, "hash", "reviewer", ReviewedAt, Guid.NewGuid());
		Dictionary<string, Guid> ids = await SeedAsync(connection, new()
		{
			["a"] = verifiedWithExclusion,
			["b"] = verifiedWithoutReviewer,
			["c"] = needsReviewWithAuthority,
			["e"] = verifiedWithoutReason,
			["f"] = verifiedWithBlankReviewer,
			["downgraded"] = downgradedWithLeftovers,
			["userVerified"] = coherentUserVerified,
			["mappedExcluded"] = coherentMappedExcluded,
			["verified"] = coherentVerified,
			["excluded"] = coherentExcluded,
		});
		(await ReadAsync(connection, ids["a"])).Should().Be(verifiedWithExclusion, "the seed bypasses the guard as a prepared save would");

		// Act
		await migrator.MigrateAsync(Migration);

		// Assert
		(await ReadAsync(connection, ids["a"])).Should().Be(verifiedWithExclusion with { ExclusionReason = null }, "only the leftover exclusion reason is cleared");
		ReviewRow incomplete = await ReadAsync(connection, ids["b"]);
		incomplete.State.Should().Be("NeedsReview");
		incomplete.Reason.Should().Be("source_changed", "the review-evidence guard downgrades the repaired row");
		incomplete.DecisionId.Should().BeNull();
		incomplete.TargetId.Should().BeNull();
		ReviewRow authority = await ReadAsync(connection, ids["c"]);
		authority.State.Should().Be("NeedsReview");
		authority.Reason.Should().Be("source_changed", "a decision authority is never a pending reason");
		ReviewRow reasonless = await ReadAsync(connection, ids["e"]);
		reasonless.State.Should().Be("NeedsReview", "a decided row must name its authority");
		reasonless.Reason.Should().Be("source_changed");
		reasonless.DecisionId.Should().BeNull();
		ReviewRow blankReviewer = await ReadAsync(connection, ids["f"]);
		blankReviewer.State.Should().Be("NeedsReview", "a blank reviewer is no reviewer");
		blankReviewer.Reason.Should().Be("source_changed");
		blankReviewer.DecisionId.Should().BeNull();
		(await ReadAsync(connection, ids["verified"])).Should().Be(coherentVerified);
		(await ReadAsync(connection, ids["excluded"])).Should().Be(coherentExcluded);
		(await ReadAsync(connection, ids["downgraded"])).Should().Be(downgradedWithLeftovers, "NeedsReview may keep leftover evidence");
		(await ReadAsync(connection, ids["userVerified"])).Should().Be(coherentUserVerified);
		(await ReadAsync(connection, ids["mappedExcluded"])).Should().Be(coherentMappedExcluded);
		(await ReviewWorkCountAsync(connection, [ids["b"], ids["c"], ids["e"], ids["f"]])).Should().Be(4, "downgraded purchases are registered for review");
	}

	[Fact]
	public async Task UpAddsTheConstraintsAndDownThenUpReplaysThem()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		string[] expected = ["CK_NormalizationCatalogMembers_PreviousOrigin", "CK_ReceiptItems_NormalizationOrigin",
			"CK_ReceiptItems_NormalizationReviewReason", "CK_ReceiptItems_NormalizationReviewState", "CK_ReceiptItems_ReviewEvidence"];

		// Act / Assert
		await migrator.MigrateAsync(Migration);
		(await ConstraintsAsync(connection)).Should().Equal(expected);

		await migrator.MigrateAsync(Previous);
		(await ConstraintsAsync(connection)).Should().BeEmpty();
		Dictionary<string, Guid> ids = await SeedAsync(connection, new() { ["a"] = Verified(Guid.NewGuid(), Guid.NewGuid(), exclusionReason: "Coupon") });

		await migrator.MigrateAsync(Migration);
		(await ConstraintsAsync(connection)).Should().Equal(expected);
		(await ReadAsync(connection, ids["a"])).ExclusionReason.Should().BeNull();
	}

	[Theory]
	[InlineData("""UPDATE receipts."ReceiptItems" SET "NormalizationExclusionReason" = 'Coupon'""", "CK_ReceiptItems_ReviewEvidence")]
	[InlineData("""UPDATE receipts."ReceiptItems" SET "NormalizationReviewReason" = 'future_reason'""", "CK_ReceiptItems_NormalizationReviewReason")]
	[InlineData("""UPDATE receipts."ReceiptItems" SET "NormalizationOrigin" = 'future_origin'""", "CK_ReceiptItems_NormalizationOrigin")]
	[InlineData("""UPDATE receipts."ReceiptItems" SET "NormalizationReviewReason" = NULL""", "CK_ReceiptItems_ReviewEvidence")]
	public async Task ConstraintsRejectStatesTheApplicationCannotRepresent(string update, string constraint)
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid id = (await SeedAsync(connection, new() { ["verified"] = Verified(Guid.NewGuid(), Guid.NewGuid()) }))["verified"];
		await migrator.MigrateAsync(Migration);

		// Act: as a prepared save, so the review-evidence guard does not rewrite the row first.
		await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
		await using (NpgsqlCommand prepare = new(PrepareSql, connection, transaction))
		{
			prepare.Parameters.AddWithValue("ids", new[] { id });
			await prepare.ExecuteNonQueryAsync();
		}
		await using NpgsqlCommand command = new(update, connection, transaction);
		Func<Task> act = () => command.ExecuteNonQueryAsync();

		// Assert
		(await act.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be(constraint);
	}

	[Theory]
	[InlineData("verified", """UPDATE receipts."ReceiptItems" SET "ReviewedBy" = '  '""")]
	[InlineData("verified", """UPDATE receipts."ReceiptItems" SET "ReviewedSourceHash" = E'\t'""")]
	[InlineData("excluded", """UPDATE receipts."ReceiptItems" SET "NormalizationExclusionReason" = ' '""")]
	[InlineData("verified", """UPDATE receipts."ReceiptItems" SET "NormalizationReviewDecisionId" = '00000000-0000-0000-0000-000000000000'""")]
	[InlineData("verified", """UPDATE receipts."ReceiptItems" SET "ReviewedTargetId" = '00000000-0000-0000-0000-000000000000'""")]
	[InlineData("mapped", """UPDATE receipts."ReceiptItems" SET "ReviewMappingRevision" = '00000000-0000-0000-0000-000000000000'""")]
	public async Task ReviewEvidenceRejectsBlankTextAndZeroIds(string seed, string update)
	{
		// Arrange
		ReviewRow row = seed switch
		{
			"verified" => Verified(Guid.NewGuid(), Guid.NewGuid()),
			"excluded" => new("Excluded", "purchase_exclusion", "Bag fee", Guid.NewGuid(), null, "hash", "reviewer", ReviewedAt, null),
			_ => new("Verified", "approved_mapping", null, Guid.NewGuid(), Guid.NewGuid(), "hash", "reviewer", ReviewedAt, Guid.NewGuid()),
		};
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid id = (await SeedAsync(connection, new() { [seed] = row }))[seed];
		await migrator.MigrateAsync(Migration);

		// Act: as a prepared save, so only the constraint stands in the way.
		await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
		await using (NpgsqlCommand prepare = new(PrepareSql, connection, transaction))
		{
			prepare.Parameters.AddWithValue("ids", new[] { id });
			await prepare.ExecuteNonQueryAsync();
		}
		await using NpgsqlCommand command = new(update, connection, transaction);
		Func<Task> act = () => command.ExecuteNonQueryAsync();

		// Assert
		PostgresException failure = (await act.Should().ThrowAsync<PostgresException>()).Which;
		failure.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
		failure.ConstraintName.Should().Be("CK_ReceiptItems_ReviewEvidence");
	}

	// What ApplicationDbContext.PrepareReviewEvidenceAsync runs: the guard trusts these ids for this transaction.
	private const string PrepareSql = """
		CREATE TEMP TABLE IF NOT EXISTS review_prepared ("Id" uuid PRIMARY KEY);
		TRUNCATE pg_temp.review_prepared;
		INSERT INTO pg_temp.review_prepared SELECT unnest(@ids);
		SELECT set_config('receipts.review_prepared', 'on', true);
		""";

	// Seeds raw rows as a prepared save writes them, so the review-evidence guard keeps their evidence.
	private static async Task<Dictionary<string, Guid>> SeedAsync(NpgsqlConnection connection, Dictionary<string, ReviewRow> rows)
	{
		Guid receipt = Guid.NewGuid();
		Dictionary<string, Guid> ids = rows.Keys.ToDictionary(key => key, _ => Guid.NewGuid());
		await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
		await using (NpgsqlCommand prepare = new("""
			INSERT INTO receipts."Receipts" ("Id", "Location", "Date", "TaxAmount", "TaxAmountCurrency")
			VALUES (@receipt, 'Store', DATE '2025-01-01', 0, 'USD');
			""" + PrepareSql, connection, transaction))
		{
			prepare.Parameters.AddWithValue("receipt", receipt);
			prepare.Parameters.AddWithValue("ids", ids.Values.ToArray());
			await prepare.ExecuteNonQueryAsync();
		}
		foreach ((string key, ReviewRow row) in rows)
		{
			await using NpgsqlCommand insert = new("""
				INSERT INTO receipts."ReceiptItems" ("Id", "ReceiptId", "Description", "Quantity", "UnitPrice", "UnitPriceCurrency",
					"TotalAmount", "TotalAmountCurrency", "Category", "NormalizedDescriptionId", "NormalizationReviewState", "NormalizationReviewReason",
					"NormalizationExclusionReason", "NormalizationReviewDecisionId", "ReviewedTargetId", "ReviewedSourceHash", "ReviewedBy",
					"ReviewedAt", "ReviewMappingRevision")
				VALUES (@id, @receipt, 'MILK', 1, 3, 'USD', 3, 'USD', 'Food', NULL, @state, @reason, @exclusion, @decision, @target, @hash,
					@reviewer, @at, @mapping)
				""", connection, transaction);
			insert.Parameters.AddWithValue("id", ids[key]);
			insert.Parameters.AddWithValue("receipt", receipt);
			insert.Parameters.AddWithValue("state", row.State);
			insert.Parameters.AddWithValue("reason", (object?)row.Reason ?? DBNull.Value);
			insert.Parameters.AddWithValue("exclusion", (object?)row.ExclusionReason ?? DBNull.Value);
			insert.Parameters.AddWithValue("decision", (object?)row.DecisionId ?? DBNull.Value);
			insert.Parameters.AddWithValue("target", (object?)row.TargetId ?? DBNull.Value);
			insert.Parameters.AddWithValue("hash", (object?)row.SourceHash ?? DBNull.Value);
			insert.Parameters.AddWithValue("reviewer", (object?)row.ReviewedBy ?? DBNull.Value);
			insert.Parameters.AddWithValue("at", (object?)row.ReviewedAt ?? DBNull.Value);
			insert.Parameters.AddWithValue("mapping", (object?)row.MappingRevision ?? DBNull.Value);
			await insert.ExecuteNonQueryAsync();
		}
		await transaction.CommitAsync();
		return ids;
	}

	private static async Task<ReviewRow> ReadAsync(NpgsqlConnection connection, Guid id)
	{
		await using NpgsqlCommand command = new("""
			SELECT "NormalizationReviewState", "NormalizationReviewReason", "NormalizationExclusionReason", "NormalizationReviewDecisionId",
				"ReviewedTargetId", "ReviewedSourceHash", "ReviewedBy", "ReviewedAt", "ReviewMappingRevision"
			FROM receipts."ReceiptItems" WHERE "Id" = @id
			""", connection);
		command.Parameters.AddWithValue("id", id);
		await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
		(await reader.ReadAsync()).Should().BeTrue();
		T? Nullable<T>(int ordinal) where T : class => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<T>(ordinal);
		TValue? Value<TValue>(int ordinal) where TValue : struct => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<TValue>(ordinal);
		return new(reader.GetString(0), Nullable<string>(1), Nullable<string>(2), Value<Guid>(3), Value<Guid>(4), Nullable<string>(5),
			Nullable<string>(6), Value<DateTimeOffset>(7), Value<Guid>(8));
	}

	private static async Task<long> ReviewWorkCountAsync(NpgsqlConnection connection, Guid[] items)
	{
		await using NpgsqlCommand command = new("""SELECT count(DISTINCT "ItemId") FROM matching."NormalizationReviewWork" WHERE "ItemId" = ANY(@items)""", connection);
		command.Parameters.AddWithValue("items", items);
		return (long)(await command.ExecuteScalarAsync())!;
	}

	private static async Task<List<string>> ConstraintsAsync(NpgsqlConnection connection)
	{
		await using NpgsqlCommand command = new("""
			SELECT conname FROM pg_constraint
			WHERE conname IN ('CK_ReceiptItems_NormalizationOrigin', 'CK_ReceiptItems_NormalizationReviewReason', 'CK_ReceiptItems_NormalizationReviewState',
				'CK_ReceiptItems_ReviewEvidence', 'CK_NormalizationCatalogMembers_PreviousOrigin')
			ORDER BY conname
			""", connection);
		List<string> names = [];
		await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
		while (await reader.ReadAsync()) { names.Add(reader.GetString(0)); }
		return names;
	}
}
