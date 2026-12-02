using FluentAssertions;
using Infrastructure.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Infrastructure.IntegrationTests;

// RECEIPTS-1188. A purchase awaiting review carries no review evidence: the SQL downgrade triggers clear all seven
// evidence columns, existing leftovers are cleared, and CK_ReceiptItems_ReviewEvidence rejects them.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class NeedsReviewEvidenceMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	private const string Previous = "20261130050220_MakeCategoryAssistanceAttemptLifecycleExplicit";
	private const string Migration = "20261201232526_ClearNeedsReviewEvidence";
	private static readonly DateTimeOffset ReviewedAt = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

	private sealed record Item(string State, string? Reason, string? ExclusionReason = null, Guid? DecisionId = null, Guid? TargetId = null,
		string? ReviewedSourceHash = null, string? ReviewedBy = null, DateTimeOffset? ReviewedAt = null, Guid? MappingRevision = null,
		string? SourceHash = null, bool Trashed = false, Guid? NormalizedDescriptionId = null, Guid? MappingId = null)
	{
		public bool HasNoEvidence => ExclusionReason is null && DecisionId is null && TargetId is null && ReviewedSourceHash is null
			&& ReviewedBy is null && this.ReviewedAt is null && MappingRevision is null;
	}

	private static Item Excluded(string reason = "purchase_exclusion", Guid? mappingRevision = null, Guid? mappingId = null) =>
		new("Excluded", reason, "Bag fee", Guid.NewGuid(), null, "reviewed-hash", "reviewer", ReviewedAt, mappingRevision,
			SourceHash: "source-hash", MappingId: mappingId);

	private static Item Verified(Guid target) =>
		new("Verified", "purchase_review", null, Guid.NewGuid(), target, "reviewed-hash", "reviewer", ReviewedAt, null,
			SourceHash: "source-hash", NormalizedDescriptionId: target);

	[Fact]
	public async Task UpClearsLeftoverEvidenceOnNeedsReviewRowsAndKeepsTheirReasonAndSourceHash()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Item deferred = new("NeedsReview", "deferred", "Coupon", null, null, null, "reviewer", ReviewedAt, null, SourceHash: "hash-deferred");
		Item mappingChanged = new("NeedsReview", "mapping_changed", "Bag fee", Guid.NewGuid(), Guid.NewGuid(), "reviewed-hash", "reviewer",
			ReviewedAt, Guid.NewGuid(), SourceHash: "hash-mapping");
		Item sourceChanged = new("NeedsReview", "source_changed", null, null, null, null, null, ReviewedAt, null, SourceHash: "hash-source");
		Item trashed = new("NeedsReview", "unavailable", "Coupon", null, null, null, "reviewer", ReviewedAt, null, SourceHash: "hash-trashed", Trashed: true);
		Item verified = Verified(Guid.NewGuid()) with { NormalizedDescriptionId = null };
		Item excluded = Excluded();
		(Guid _, Dictionary<string, Guid> ids) = await SeedAsync(connection, new()
		{
			["deferred"] = deferred,
			["mappingChanged"] = mappingChanged,
			["sourceChanged"] = sourceChanged,
			["trashed"] = trashed,
			["verified"] = verified,
			["excluded"] = excluded,
		});
		(await ReadAsync(connection, ids["deferred"])).Should().Be(deferred, "the seed bypasses the guard as a prepared save would");

		// Act
		await migrator.MigrateAsync(Migration);

		// Assert
		foreach ((string key, Item seeded) in new[] { ("deferred", deferred), ("mappingChanged", mappingChanged), ("sourceChanged", sourceChanged), ("trashed", trashed) })
		{
			(await ReadAsync(connection, ids[key])).Should().Be(seeded with
			{
				ExclusionReason = null,
				DecisionId = null,
				TargetId = null,
				ReviewedSourceHash = null,
				ReviewedBy = null,
				ReviewedAt = null,
				MappingRevision = null,
			}, $"{key} loses its leftovers but keeps its pending reason and source hash");
		}
		(await ReadAsync(connection, ids["verified"])).Should().Be(verified);
		(await ReadAsync(connection, ids["excluded"])).Should().Be(excluded);
	}

	[Fact]
	public async Task GuardClearsAllEvidenceWhenAnUnpreparedWriteChangesTheSource()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Migration);
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		(Guid _, Dictionary<string, Guid> ids) = await SeedAsync(connection, new() { ["excluded"] = Excluded() });

		// Act
		await ExecuteAsync(connection, """UPDATE receipts."ReceiptItems" SET "Description" = 'CHANGED' WHERE "Id" = @id""", ("id", ids["excluded"]));

		// Assert
		Item item = await ReadAsync(connection, ids["excluded"]);
		item.State.Should().Be("NeedsReview");
		item.Reason.Should().Be("source_changed");
		item.HasNoEvidence.Should().BeTrue("a downgrade clears every evidence column, got {0}", item);
	}

	[Fact]
	public async Task CatalogLocationTriggerClearsAllEvidenceWhenTheReceiptMoves()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Migration);
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		(Guid receipt, Dictionary<string, Guid> ids) = await SeedAsync(connection, new() { ["excluded"] = Excluded() });

		// Act
		await ExecuteAsync(connection, """UPDATE receipts."Receipts" SET "Location" = 'Other store' WHERE "Id" = @id""", ("id", receipt));

		// Assert
		Item item = await ReadAsync(connection, ids["excluded"]);
		item.State.Should().Be("NeedsReview");
		item.Reason.Should().Be("source_changed");
		item.SourceHash.Should().BeNull();
		item.HasNoEvidence.Should().BeTrue("a downgrade clears every evidence column, got {0}", item);
	}

	[Fact]
	public async Task MappingTriggerClearsAllEvidenceWhenTheApprovedMappingIsRevised()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Migration);
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid mapping = Guid.NewGuid(), revision = Guid.NewGuid();
		await ExecuteAsync(connection, """
			INSERT INTO matching."NormalizationSourceMappings" ("Id", "SourceHash", "Location", "Description", "ItemCode", "Exclude",
				"ExclusionReason", "TargetId", "ApprovedBy", "ApprovedAt", "Revision", "State")
			VALUES (@id, 'mapping-hash', 'Store', 'MILK', NULL, true, 'Bag fee', NULL, 'reviewer', now(), @revision, 'active')
			""", ("id", mapping), ("revision", revision));
		(Guid _, Dictionary<string, Guid> ids) = await SeedAsync(connection, new()
		{
			["mapped"] = Excluded("approved_mapping", revision, mapping),
		});

		// Act
		await ExecuteAsync(connection, """UPDATE matching."NormalizationSourceMappings" SET "Revision" = gen_random_uuid() WHERE "Id" = @id""", ("id", mapping));

		// Assert
		Item item = await ReadAsync(connection, ids["mapped"]);
		item.State.Should().Be("NeedsReview");
		item.HasNoEvidence.Should().BeTrue("a downgrade clears every evidence column, got {0}", item);
	}

	[Fact]
	public async Task TargetTriggerClearsAllEvidenceWhenTheProductIsRejected()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Migration);
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid target = Guid.NewGuid();
		await ExecuteAsync(connection, """
			INSERT INTO matching."NormalizedDescriptions" ("Id", "CanonicalName", "Status", "CreatedAt") VALUES (@id, 'Milk', 'Active', now())
			""", ("id", target));
		(Guid _, Dictionary<string, Guid> ids) = await SeedAsync(connection, new() { ["verified"] = Verified(target) });

		// Act
		await ExecuteAsync(connection, """UPDATE matching."NormalizedDescriptions" SET "Status" = 'Rejected' WHERE "Id" = @id""", ("id", target));

		// Assert
		Item item = await ReadAsync(connection, ids["verified"]);
		item.State.Should().Be("NeedsReview");
		item.HasNoEvidence.Should().BeTrue("a downgrade clears every evidence column, got {0}", item);
	}

	[Fact]
	public async Task ConstraintRejectsANeedsReviewRowWithAReviewer()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Migration);
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		(Guid _, Dictionary<string, Guid> ids) = await SeedAsync(connection, new() { ["pending"] = new("NeedsReview", "deferred") });

		// Act: as a prepared save, so the review-evidence guard does not rewrite the row first.
		await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
		await PrepareAsync(connection, transaction, ids["pending"]);
		await using NpgsqlCommand command = new("""UPDATE receipts."ReceiptItems" SET "ReviewedBy" = 'reviewer' WHERE "Id" = @id""", connection, transaction);
		command.Parameters.AddWithValue("id", ids["pending"]);
		Func<Task> act = () => command.ExecuteNonQueryAsync();

		// Assert
		PostgresException failure = (await act.Should().ThrowAsync<PostgresException>()).Which;
		failure.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
		failure.ConstraintName.Should().Be("CK_ReceiptItems_ReviewEvidence");
	}

	[Fact]
	public async Task DownRestoresTheOldGuardAndConstraintAndUpClearsAgain()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Migration);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();

		// Act / Assert
		await migrator.MigrateAsync(Previous);
		(Guid _, Dictionary<string, Guid> ids) = await SeedAsync(connection, new()
		{
			["pending"] = new("NeedsReview", "deferred", ReviewedBy: "reviewer", SourceHash: "pending-hash"),
			["excluded"] = Excluded(),
		});
		(await ReadAsync(connection, ids["pending"])).ReviewedBy.Should().Be("reviewer", "the old constraint allows NeedsReview leftovers");
		await ExecuteAsync(connection, """UPDATE receipts."ReceiptItems" SET "Description" = 'CHANGED' WHERE "Id" = @id""", ("id", ids["excluded"]));
		Item downgraded = await ReadAsync(connection, ids["excluded"]);
		downgraded.State.Should().Be("NeedsReview");
		downgraded.ReviewedBy.Should().Be("reviewer", "the old guard leaves the reviewer behind");
		downgraded.ExclusionReason.Should().Be("Bag fee", "the old guard leaves the exclusion reason behind");

		await migrator.MigrateAsync(Migration);
		Item pending = await ReadAsync(connection, ids["pending"]);
		pending.HasNoEvidence.Should().BeTrue("Up clears leftovers again, got {0}", pending);
		pending.Reason.Should().Be("deferred");
		pending.SourceHash.Should().Be("pending-hash");
		Item cleared = await ReadAsync(connection, ids["excluded"]);
		cleared.HasNoEvidence.Should().BeTrue("Up clears leftovers again, got {0}", cleared);
		cleared.Reason.Should().Be("source_changed");
	}

	// What ApplicationDbContext.PrepareReviewEvidenceAsync runs: the guard trusts these ids for this transaction.
	private const string PrepareSql = """
		CREATE TEMP TABLE IF NOT EXISTS review_prepared ("Id" uuid PRIMARY KEY);
		TRUNCATE pg_temp.review_prepared;
		INSERT INTO pg_temp.review_prepared SELECT unnest(@ids);
		SELECT set_config('receipts.review_prepared', 'on', true);
		""";

	private static async Task PrepareAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, params Guid[] ids)
	{
		await using NpgsqlCommand prepare = new(PrepareSql, connection, transaction);
		prepare.Parameters.AddWithValue("ids", ids);
		await prepare.ExecuteNonQueryAsync();
	}

	private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
	{
		await using NpgsqlCommand command = new(sql, connection);
		foreach ((string name, object value) in parameters) { command.Parameters.AddWithValue(name, value); }
		await command.ExecuteNonQueryAsync();
	}

	// Seeds raw rows on one receipt as a prepared save writes them, so the review-evidence guard keeps their evidence.
	private static async Task<(Guid Receipt, Dictionary<string, Guid> Ids)> SeedAsync(NpgsqlConnection connection, Dictionary<string, Item> rows)
	{
		Guid receipt = Guid.NewGuid();
		Dictionary<string, Guid> ids = rows.Keys.ToDictionary(key => key, _ => Guid.NewGuid());
		await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
		await using (NpgsqlCommand insertReceipt = new("""
			INSERT INTO receipts."Receipts" ("Id", "Location", "Date", "TaxAmount", "TaxAmountCurrency")
			VALUES (@receipt, 'Store', DATE '2025-01-01', 0, 'USD');
			""", connection, transaction))
		{
			insertReceipt.Parameters.AddWithValue("receipt", receipt);
			await insertReceipt.ExecuteNonQueryAsync();
		}
		await PrepareAsync(connection, transaction, [.. ids.Values]);
		foreach ((string key, Item row) in rows)
		{
			await using NpgsqlCommand insert = new("""
				INSERT INTO receipts."ReceiptItems" ("Id", "ReceiptId", "Description", "Quantity", "UnitPrice", "UnitPriceCurrency",
					"TotalAmount", "TotalAmountCurrency", "Category", "NormalizedDescriptionId", "NormalizationMappingId", "NormalizationReviewState",
					"NormalizationReviewReason", "NormalizationExclusionReason", "NormalizationReviewDecisionId", "ReviewedTargetId", "ReviewedSourceHash",
					"ReviewedBy", "ReviewedAt", "ReviewMappingRevision", "NormalizationSourceHash", "DeletedAt")
				VALUES (@id, @receipt, 'MILK', 1, 3, 'USD', 3, 'USD', 'Food', @description, @mappingId, @state, @reason, @exclusion, @decision, @target,
					@reviewedHash, @reviewer, @at, @mapping, @sourceHash, @deletedAt)
				""", connection, transaction);
			insert.Parameters.AddWithValue("id", ids[key]);
			insert.Parameters.AddWithValue("receipt", receipt);
			insert.Parameters.AddWithValue("description", (object?)row.NormalizedDescriptionId ?? DBNull.Value);
			insert.Parameters.AddWithValue("mappingId", (object?)row.MappingId ?? DBNull.Value);
			insert.Parameters.AddWithValue("state", row.State);
			insert.Parameters.AddWithValue("reason", (object?)row.Reason ?? DBNull.Value);
			insert.Parameters.AddWithValue("exclusion", (object?)row.ExclusionReason ?? DBNull.Value);
			insert.Parameters.AddWithValue("decision", (object?)row.DecisionId ?? DBNull.Value);
			insert.Parameters.AddWithValue("target", (object?)row.TargetId ?? DBNull.Value);
			insert.Parameters.AddWithValue("reviewedHash", (object?)row.ReviewedSourceHash ?? DBNull.Value);
			insert.Parameters.AddWithValue("reviewer", (object?)row.ReviewedBy ?? DBNull.Value);
			insert.Parameters.AddWithValue("at", (object?)row.ReviewedAt ?? DBNull.Value);
			insert.Parameters.AddWithValue("mapping", (object?)row.MappingRevision ?? DBNull.Value);
			insert.Parameters.AddWithValue("sourceHash", (object?)row.SourceHash ?? DBNull.Value);
			insert.Parameters.AddWithValue("deletedAt", row.Trashed ? ReviewedAt : (object)DBNull.Value);
			await insert.ExecuteNonQueryAsync();
		}
		await transaction.CommitAsync();
		return (receipt, ids);
	}

	private static async Task<Item> ReadAsync(NpgsqlConnection connection, Guid id)
	{
		await using NpgsqlCommand command = new("""
			SELECT "NormalizationReviewState", "NormalizationReviewReason", "NormalizationExclusionReason", "NormalizationReviewDecisionId",
				"ReviewedTargetId", "ReviewedSourceHash", "ReviewedBy", "ReviewedAt", "ReviewMappingRevision", "NormalizationSourceHash",
				"DeletedAt" IS NOT NULL, "NormalizedDescriptionId", "NormalizationMappingId"
			FROM receipts."ReceiptItems" WHERE "Id" = @id
			""", connection);
		command.Parameters.AddWithValue("id", id);
		await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
		(await reader.ReadAsync()).Should().BeTrue();
		T? Nullable<T>(int ordinal) where T : class => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<T>(ordinal);
		TValue? Value<TValue>(int ordinal) where TValue : struct => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<TValue>(ordinal);
		return new(reader.GetString(0), Nullable<string>(1), Nullable<string>(2), Value<Guid>(3), Value<Guid>(4), Nullable<string>(5),
			Nullable<string>(6), Value<DateTimeOffset>(7), Value<Guid>(8), Nullable<string>(9), reader.GetBoolean(10), Value<Guid>(11), Value<Guid>(12));
	}
}
