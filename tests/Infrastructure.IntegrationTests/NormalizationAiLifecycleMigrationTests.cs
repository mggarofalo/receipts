using FluentAssertions;
using Infrastructure.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Infrastructure.IntegrationTests;

// RECEIPTS-1167. A queued run's back-off moves from LeaseExpiresAt to NotBefore, and check constraints pin each
// lifecycle's states and leases. Rows saved before the constraints must be repaired before they are added.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class NormalizationAiLifecycleMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	private const string Previous = "20261101121424_MakeReviewItemPreparedLinear";
	private const string Migration = "20261129231701_MakeNormalizationAiLifecyclesExplicit";
	private static readonly DateTimeOffset BackOff = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset StaleLease = new(2026, 11, 28, 9, 30, 0, TimeSpan.Zero);

	private sealed record RunRow(string State, Guid? ClaimToken, DateTimeOffset? LeaseExpiresAt, DateTimeOffset? NotBefore);

	[Fact]
	public async Task UpRepairsLegacyLeasesThenDownRestoresTheQueuedBackOff()
	{
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		Guid queued = await InsertRunAsync(connection, "queued", claim: null, lease: BackOff);
		Guid cancelled = await InsertRunAsync(connection, "cancelled", claim: Guid.NewGuid(), lease: StaleLease);
		Guid claim = Guid.NewGuid();
		Guid runningWithoutLease = await InsertRunAsync(connection, "running", claim, lease: null);
		Guid runningWithoutClaim = await InsertRunAsync(connection, "running", claim: null, lease: StaleLease);
		Guid paused = await InsertAttemptAsync(connection, "paused", StaleLease);
		Guid admitting = await InsertAttemptAsync(connection, "admitting", StaleLease);

		await migrator.MigrateAsync(Migration);

		(await ReadRunAsync(connection, queued)).Should().Be(new RunRow("queued", null, null, BackOff));
		(await ReadRunAsync(connection, cancelled)).Should().Be(new RunRow("cancelled", null, null, null));
		RunRow lapsed = await ReadRunAsync(connection, runningWithoutLease);
		lapsed.ClaimToken.Should().Be(claim, "an existing claim is kept");
		lapsed.LeaseExpiresAt.Should().NotBeNull().And.BeOnOrBefore(DateTimeOffset.UtcNow.AddMinutes(1), "the lease is lapsed so recovery can record it");
		RunRow unclaimed = await ReadRunAsync(connection, runningWithoutClaim);
		unclaimed.ClaimToken.Should().NotBeNull();
		unclaimed.LeaseExpiresAt.Should().Be(StaleLease, "an existing lease is kept");
		(await ReadAttemptLeaseAsync(connection, paused)).Should().BeNull();
		(await ReadAttemptLeaseAsync(connection, admitting)).Should().Be(StaleLease);

		await migrator.MigrateAsync(Previous);

		(await ReadLegacyLeaseAsync(connection, queued)).Should().Be(BackOff);
		(await NotBeforeColumnCountAsync(connection)).Should().Be(0);
	}

	[Fact]
	public async Task UpAddsTheLifecycleConstraints()
	{
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();

		await migrator.MigrateAsync(Migration);

		await using NpgsqlConnection connection = await database.OpenConnectionAsync();
		await using NpgsqlCommand command = new("""
			SELECT conname FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace
			WHERE n.nspname = 'matching' AND c.contype = 'c' AND conname LIKE 'CK_Normalization%'
			ORDER BY conname
			""", connection);
		List<string> names = [];
		await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync())
		{
			while (await reader.ReadAsync()) { names.Add(reader.GetString(0)); }
		}
		names.Should().Equal("CK_NormalizationAiProposals_State", "CK_NormalizationAiRuns_Lease", "CK_NormalizationAiRuns_NotBefore",
			"CK_NormalizationAiRuns_State", "CK_NormalizationAssistanceAttempts_Lease", "CK_NormalizationAssistanceAttempts_State");
	}

	private static async Task<Guid> InsertRunAsync(NpgsqlConnection connection, string state, Guid? claim, DateTimeOffset? lease)
	{
		Guid id = Guid.NewGuid();
		await using NpgsqlCommand command = new("""
			INSERT INTO matching."NormalizationAiRuns" ("Id", "Revision", "ClientRequestId", "OwnerUserId", "ConnectionGeneration",
				"RequestHash", "Model", "State", "PromptVersion", "CreatedAt", "ClaimToken", "LeaseExpiresAt")
			VALUES (@id, gen_random_uuid(), gen_random_uuid(), 'owner', gen_random_uuid(), 'legacy', 'test-model', @state,
				'legacy', now(), @claim, @lease)
			""", connection);
		command.Parameters.AddWithValue("id", id);
		command.Parameters.AddWithValue("state", state);
		command.Parameters.Add(new NpgsqlParameter<Guid?>("claim", claim));
		command.Parameters.Add(new NpgsqlParameter<DateTimeOffset?>("lease", lease));
		await command.ExecuteNonQueryAsync();
		return id;
	}

	private static async Task<Guid> InsertAttemptAsync(NpgsqlConnection connection, string state, DateTimeOffset? lease)
	{
		Guid id = Guid.NewGuid();
		await using NpgsqlCommand command = new("""
			INSERT INTO matching."NormalizationAssistanceAttempts" ("Id", "OwnerUserId", "SourceHash", "Location", "Description",
				"Revision", "ClientRequestId", "PreferenceRevision", "Model", "State", "AdmissionAttempts", "CreatedAt", "NextAttemptAt", "LeaseExpiresAt")
			VALUES (@id, 'owner', @hash, 'Synthetic store', 'Milk', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(),
				'test-model', @state, 1, now(), now(), @lease)
			""", connection);
		command.Parameters.AddWithValue("id", id);
		command.Parameters.AddWithValue("hash", id.ToString("N"));
		command.Parameters.AddWithValue("state", state);
		command.Parameters.Add(new NpgsqlParameter<DateTimeOffset?>("lease", lease));
		await command.ExecuteNonQueryAsync();
		return id;
	}

	private static async Task<RunRow> ReadRunAsync(NpgsqlConnection connection, Guid id)
	{
		await using NpgsqlCommand command = new("""
			SELECT "State", "ClaimToken", "LeaseExpiresAt", "NotBefore" FROM matching."NormalizationAiRuns" WHERE "Id" = @id
			""", connection);
		command.Parameters.AddWithValue("id", id);
		await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
		(await reader.ReadAsync()).Should().BeTrue();
		return new(reader.GetString(0),
			reader.IsDBNull(1) ? null : reader.GetGuid(1),
			reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
			reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3));
	}

	private static async Task<DateTimeOffset?> ReadLegacyLeaseAsync(NpgsqlConnection connection, Guid id)
	{
		await using NpgsqlCommand command = new("""SELECT "LeaseExpiresAt" FROM matching."NormalizationAiRuns" WHERE "Id" = @id""", connection);
		command.Parameters.AddWithValue("id", id);
		object? value = await command.ExecuteScalarAsync();
		return value is DBNull or null ? null : new DateTimeOffset((DateTime)value, TimeSpan.Zero);
	}

	private static async Task<DateTimeOffset?> ReadAttemptLeaseAsync(NpgsqlConnection connection, Guid id)
	{
		await using NpgsqlCommand command = new("""SELECT "LeaseExpiresAt" FROM matching."NormalizationAssistanceAttempts" WHERE "Id" = @id""", connection);
		command.Parameters.AddWithValue("id", id);
		object? value = await command.ExecuteScalarAsync();
		return value is DBNull or null ? null : new DateTimeOffset((DateTime)value, TimeSpan.Zero);
	}

	private static async Task<long> NotBeforeColumnCountAsync(NpgsqlConnection connection)
	{
		await using NpgsqlCommand command = new("""
			SELECT count(*) FROM information_schema.columns
			WHERE table_schema = 'matching' AND table_name = 'NormalizationAiRuns' AND column_name = 'NotBefore'
			""", connection);
		return (long)(await command.ExecuteScalarAsync())!;
	}
}
