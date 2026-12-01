using System.Text.Json;
using Application.Classification;
using Application.Models.Reports;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Infrastructure.IntegrationTests;

// RECEIPTS-1169. A staged second stage's baseline moves out of ResultJson (behind a prefix) into its own column, and
// attempts of the retire set left behind by an earlier restore generation are retired, as a restore now does.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class CategoryAssistanceAttemptLifecycleMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	private const string Previous = "20261130034507_MakeHistoricalOperationTransitionsExplicit";
	private const string Migration = "20261130050220_MakeCategoryAssistanceAttemptLifecycleExplicit";
	private const string Prefix = "selected-baseline-v1:";
	private const string Baseline = "{\"categoryId\":\"baseline\"}";
	private static readonly DateTimeOffset Earlier = new(2026, 11, 28, 9, 30, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset Later = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

	private sealed record AttemptRow(string State, string? ResultJson, string? StagedBaselineJson, Guid? ClaimToken,
		DateTimeOffset? LeaseExpiresAt, DateTimeOffset? NextEligibleAt, DateTimeOffset? CompletedAt);

	private sealed record Seeded(Guid Id, string State, Guid Generation, string? ResultJson = null, Guid? Claim = null,
		DateTimeOffset? Lease = null, DateTimeOffset? NextEligible = null, DateTimeOffset? Completed = null, Guid? ItemId = null);

	[Fact]
	public async Task UpMovesTheStagedBaselineToItsColumnThenDownPutsItBackBehindThePrefix()
	{
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid current = await CurrentGenerationAsync(connection);
		Guid staged = await InsertAsync(connection, new(Guid.NewGuid(), "queued", current, Prefix + Baseline, NextEligible: Later));
		Guid unstaged = await InsertAsync(connection, new(Guid.NewGuid(), "queued", current, NextEligible: Later));
		// A prefix on a row that is no longer queued is a dead baseline: nothing reads it, so it is dropped.
		Guid dispatching = await InsertAsync(connection, new(Guid.NewGuid(), "dispatching", current, Prefix + Baseline,
			Claim: Guid.NewGuid(), Lease: Later));
		Guid suggested = await InsertAsync(connection, new(Guid.NewGuid(), "suggested", current, "{\"Outcome\":0}", Completed: Earlier));

		await migrator.MigrateAsync(Migration);

		(await ReadAsync(connection, staged)).Should().Be(new AttemptRow("queued", null, Baseline, null, null, Later, null));
		(await ReadAsync(connection, unstaged)).Should().Be(new AttemptRow("queued", null, null, null, null, Later, null));
		AttemptRow inFlight = await ReadAsync(connection, dispatching);
		inFlight.State.Should().Be("dispatching");
		inFlight.ResultJson.Should().BeNull();
		inFlight.StagedBaselineJson.Should().BeNull();
		inFlight.ClaimToken.Should().NotBeNull("a started dispatch keeps its claim");
		(await ReadAsync(connection, suggested)).Should()
			.Be(new AttemptRow("suggested", "{\"Outcome\":0}", null, null, null, null, Earlier));

		await migrator.MigrateAsync(Previous);

		(await ReadLegacyResultAsync(connection, staged)).Should().Be(Prefix + Baseline);
		(await ReadLegacyResultAsync(connection, unstaged)).Should().BeNull();
		(await ReadLegacyResultAsync(connection, suggested)).Should().Be("{\"Outcome\":0}");
		(await StagedColumnCountAsync(connection)).Should().Be(0);
	}

	[Fact]
	public async Task UpRetiresTheRetireSetOfAnEarlierRestoreGenerationAndLeavesTheRestAlone()
	{
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid current = await CurrentGenerationAsync(connection);
		Guid old = Guid.NewGuid();
		Guid oldAbstained = await InsertAsync(connection, new(Guid.NewGuid(), "abstained", old, "{\"Outcome\":1}", Completed: Earlier));
		Guid oldSuggested = await InsertAsync(connection, new(Guid.NewGuid(), "suggested", old, "{\"Outcome\":0}", Completed: Earlier));
		Guid oldStaged = await InsertAsync(connection, new(Guid.NewGuid(), "queued", old, Prefix + Baseline,
			Claim: Guid.NewGuid(), Lease: Later, NextEligible: Later));
		Guid oldDispatching = await InsertAsync(connection, new(Guid.NewGuid(), "dispatching", old, Claim: Guid.NewGuid(), Lease: Later));
		Guid oldAccepted = await InsertAsync(connection, new(Guid.NewGuid(), "accepted", old, "keep", Completed: Earlier));
		Guid currentAbstained = await InsertAsync(connection, new(Guid.NewGuid(), "abstained", current, "{\"Outcome\":1}", Completed: Earlier));
		DateTimeOffset beforeUp = await DatabaseNowAsync(connection);

		await migrator.MigrateAsync(Migration);

		(await ReadAsync(connection, oldAbstained)).Should().Be(new AttemptRow("stale", "{\"Outcome\":1}", null, null, null, null, Earlier),
			"an abstention from a replaced deployment no longer holds a pending slot, but keeps its answer and when it completed");
		(await ReadAsync(connection, oldSuggested)).Should().Be(new AttemptRow("stale", null, null, null, null, null, Earlier));
		AttemptRow retired = await ReadAsync(connection, oldStaged);
		retired.Should().BeEquivalentTo(new
		{
			State = "stale",
			ResultJson = (string?)null,
			StagedBaselineJson = (string?)null,
			ClaimToken = (Guid?)null,
			LeaseExpiresAt = (DateTimeOffset?)null,
			NextEligibleAt = (DateTimeOffset?)null
		});
		retired.CompletedAt.Should().NotBeNull().And.BeOnOrAfter(beforeUp, "a retired queued attempt is completed when it is retired");
		AttemptRow inFlight = await ReadAsync(connection, oldDispatching);
		inFlight.State.Should().Be("dispatching", "a started dispatch is not in the retire set");
		inFlight.ClaimToken.Should().NotBeNull();
		(await ReadAsync(connection, oldAccepted)).Should().Be(new AttemptRow("accepted", "keep", null, null, null, null, Earlier));
		(await ReadAsync(connection, currentAbstained)).Should()
			.Be(new AttemptRow("abstained", "{\"Outcome\":1}", null, null, null, null, Earlier));
	}

	[Fact]
	public async Task AnAbstentionRetiredByUpStillAnswersItsItemInTheUncategorizedReport()
	{
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid itemId = Guid.NewGuid();
		string abstention = JsonSerializer.Serialize(new CategoryAssistanceCompletion(CategoryAssistanceAttemptOutcome.Abstained,
			new CategorySuggestion(null, [], "no_fit", 0.2, 0, 0.2,
				new SuggestionProvenance("jev", CategorySuggestionPolicy.Model, CategorySuggestionPolicy.Version, Guid.NewGuid().ToString(), 1, 1))));
		Guid attempt = await InsertAsync(connection, new(Guid.NewGuid(), "abstained", Guid.NewGuid(), abstention, Completed: Earlier, ItemId: itemId));

		await migrator.MigrateAsync(Migration);
		Guid receiptId = Guid.NewGuid();
		db.Receipts.Add(new ReceiptEntity { Id = receiptId, Location = "Migrated store", Date = new DateOnly(2026, 9, 1), TaxAmount = 0m });
		db.ReceiptItems.Add(new ReceiptItemEntity
		{
			Id = itemId,
			ReceiptId = receiptId,
			Description = "Mystery",
			Quantity = 1,
			UnitPrice = 1m,
			TotalAmount = 1m,
			Category = "Uncategorized"
		});
		await db.SaveChangesAsync();
		UncategorizedItemsResult report = await new ReportService(new DatabaseFactory(database))
			.GetUncategorizedItemsAsync("description", "asc", 1, 50, "with", true, CancellationToken.None);

		(await ReadAsync(connection, attempt)).State.Should().Be("stale");
		UncategorizedItemSuggestion suggestion = report.Items.Should().ContainSingle(x => x.Id == itemId).Subject.Suggestion!;
		suggestion.AttemptId.Should().Be(attempt);
		suggestion.State.Should().Be("stale");
		suggestion.CategoryId.Should().BeNull();
		suggestion.AbstentionReason.Should().Be("no_fit");
	}

	[Fact]
	public async Task UpConstrainsTheStateAndKeepsAStagedBaselineOnlyOnAQueuedAttempt()
	{
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await migrator.MigrateAsync(Migration);
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid current = await CurrentGenerationAsync(connection);
		Guid staged = await InsertAsync(connection, new(Guid.NewGuid(), "queued", current));
		Guid suggested = await InsertAsync(connection, new(Guid.NewGuid(), "suggested", current));

		await SetStagedBaselineAsync(connection, staged, Baseline);
		Func<Task> stagedSuggestion = () => SetStagedBaselineAsync(connection, suggested, Baseline);
		Func<Task> unknownState = () => InsertAsync(connection, new(Guid.NewGuid(), "pending", current));

		(await stagedSuggestion.Should().ThrowAsync<PostgresException>()).Which.ConstraintName
			.Should().Be("CK_CategoryAssistance_AttemptStagedBaseline");
		(await unknownState.Should().ThrowAsync<PostgresException>()).Which.ConstraintName
			.Should().Be("CK_CategoryAssistance_AttemptState");
		(await ReadAsync(connection, staged)).StagedBaselineJson.Should().Be(Baseline);
	}

	private sealed class DatabaseFactory(MigrationDatabase database) : IDbContextFactory<ApplicationDbContext>
	{
		public ApplicationDbContext CreateDbContext() => database.CreateDbContext();
	}

	private static async Task<Guid> CurrentGenerationAsync(NpgsqlConnection connection)
	{
		await using NpgsqlCommand command = new("""SELECT "RestoreGeneration" FROM category_assistance."Settings" WHERE "Id" = 1""", connection);
		return (Guid)(await command.ExecuteScalarAsync())!;
	}

	private static async Task<DateTimeOffset> DatabaseNowAsync(NpgsqlConnection connection)
	{
		await using NpgsqlCommand command = new("SELECT now()", connection);
		return new DateTimeOffset((DateTime)(await command.ExecuteScalarAsync())!, TimeSpan.Zero);
	}

	// Only columns both schemas have, so the same insert works before and after the migration.
	private static async Task<Guid> InsertAsync(NpgsqlConnection connection, Seeded row)
	{
		await using NpgsqlCommand command = new("""
			INSERT INTO category_assistance."Attempts"
				("Id", "RequestId", "RequestScope", "RestoreGeneration", "SourceHash", "Location", "Description", "ItemCodeKey",
				 "SourceRevision", "TaxonomyRevision", "Provider", "Model", "QuestionPolicyVersion", "SettingsRevision",
				 "ConnectionGeneration", "ReceiptId", "ReceiptRevision", "ItemId", "ItemRevision", "RequestJson", "State",
				 "Deferrals", "CreatedAt", "ResultJson", "ClaimToken", "LeaseExpiresAt", "NextEligibleAt", "CompletedAt")
			VALUES (@id, gen_random_uuid(), gen_random_uuid(), @generation, md5(@id::text), 'Store', 'Item', '',
				gen_random_uuid(), gen_random_uuid(), 'jev', 'jev-1.14.0', 'test', gen_random_uuid(),
				gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), COALESCE(@item, gen_random_uuid()), gen_random_uuid(), '{}', @state,
				0, now(), @result, @claim, @lease, @next, @completed)
			""", connection);
		command.Parameters.AddWithValue("id", row.Id);
		command.Parameters.AddWithValue("generation", row.Generation);
		command.Parameters.AddWithValue("state", row.State);
		command.Parameters.AddWithValue("result", (object?)row.ResultJson ?? DBNull.Value);
		command.Parameters.AddWithValue("claim", (object?)row.Claim ?? DBNull.Value);
		command.Parameters.AddWithValue("lease", (object?)row.Lease ?? DBNull.Value);
		command.Parameters.AddWithValue("next", (object?)row.NextEligible ?? DBNull.Value);
		command.Parameters.AddWithValue("completed", (object?)row.Completed ?? DBNull.Value);
		command.Parameters.Add(new NpgsqlParameter("item", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)row.ItemId ?? DBNull.Value });
		await command.ExecuteNonQueryAsync();
		return row.Id;
	}

	private static async Task SetStagedBaselineAsync(NpgsqlConnection connection, Guid id, string baseline)
	{
		await using NpgsqlCommand command = new("""
			UPDATE category_assistance."Attempts" SET "StagedBaselineJson" = @baseline WHERE "Id" = @id
			""", connection);
		command.Parameters.AddWithValue("id", id);
		command.Parameters.AddWithValue("baseline", baseline);
		await command.ExecuteNonQueryAsync();
	}

	private static async Task<AttemptRow> ReadAsync(NpgsqlConnection connection, Guid id)
	{
		await using NpgsqlCommand command = new("""
			SELECT "State", "ResultJson", "StagedBaselineJson", "ClaimToken", "LeaseExpiresAt", "NextEligibleAt", "CompletedAt"
			FROM category_assistance."Attempts" WHERE "Id" = @id
			""", connection);
		command.Parameters.AddWithValue("id", id);
		await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
		(await reader.ReadAsync()).Should().BeTrue();
		return new AttemptRow(reader.GetString(0),
			reader.IsDBNull(1) ? null : reader.GetString(1),
			reader.IsDBNull(2) ? null : reader.GetString(2),
			reader.IsDBNull(3) ? null : reader.GetGuid(3),
			reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
			reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
			reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6));
	}

	private static async Task<string?> ReadLegacyResultAsync(NpgsqlConnection connection, Guid id)
	{
		await using NpgsqlCommand command = new("""SELECT "ResultJson" FROM category_assistance."Attempts" WHERE "Id" = @id""", connection);
		command.Parameters.AddWithValue("id", id);
		object? value = await command.ExecuteScalarAsync();
		return value is DBNull ? null : (string?)value;
	}

	private static async Task<long> StagedColumnCountAsync(NpgsqlConnection connection)
	{
		await using NpgsqlCommand command = new("""
			SELECT count(*) FROM information_schema.columns
			WHERE table_schema = 'category_assistance' AND table_name = 'Attempts' AND column_name = 'StagedBaselineJson'
			""", connection);
		return (long)(await command.ExecuteScalarAsync())!;
	}
}
