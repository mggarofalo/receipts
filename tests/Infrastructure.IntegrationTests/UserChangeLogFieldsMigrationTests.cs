using System.Text.Json;
using FluentAssertions;
using Infrastructure.Entities.Audit;
using Infrastructure.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Infrastructure.IntegrationTests;

// User-account change entries keep only the fields the change log records; Update entries left with none are deleted.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class UserChangeLogFieldsMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	private const string Previous = "20261202042858_RecordRejectionDetachedLinks";
	private const string Migration = "20261207120000_LimitUserChangeLogFields";

	private static FieldChange Field(string name, string? oldValue, string? newValue) =>
		new() { FieldName = name, OldValue = oldValue, NewValue = newValue };

	private static string Json(params FieldChange[] changes) => JsonSerializer.Serialize(changes.ToList());

	[Fact]
	public async Task UpKeepsOnlyRecordedUserFieldsAndDeletesEmptiedUpdates()
	{
		// Arrange
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, Previous);
		await using ApplicationDbContext db = database.CreateDbContext();
		IMigrator migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
		await using NpgsqlConnection connection = await database.OpenConnectionAsync();

		FieldChange id = Field("Id", null, "user-1");
		FieldChange firstName = Field("FirstName", "Ada", "Grace \"G\" ü");
		FieldChange lockoutEnd = Field("LockoutEnd", null, "9999-12-31T23:59:59.9999999+00:00");
		Dictionary<string, (string EntityType, string Action, string Json)> rows = new()
		{
			["create"] = ("ApplicationUser", "Create", Json(id, Field("PasswordHash", null, "AQAAAAIAAYagAAAAE..."), firstName,
				Field("SecurityStamp", null, "STAMP"), Field("ConcurrencyStamp", null, "c1"))),
			["signIn"] = ("ApplicationUser", "Update", Json(Field("LastLoginAt", null, "2026-12-01T00:00:00.0000000+00:00"),
				Field("RefreshToken", "old-hash", "new-hash"), Field("RefreshTokenExpiresAt", null, "2026-12-08T00:00:00.0000000+00:00"))),
			["rename"] = ("ApplicationUser", "Update", Json(firstName, Field("ConcurrencyStamp", "c1", "c2"))),
			["disable"] = ("ApplicationUser", "Update", Json(lockoutEnd)),
			["delete"] = ("ApplicationUser", "Delete", "[]"),
			["adminRoleChange"] = ("ApplicationUser", "Update", Json(Field("SecurityStamp", "s1", "s2"), Field("ConcurrencyStamp", "c2", "c3"))),
			["receipt"] = ("Receipt", "Update", Json(Field("PasswordHash", "a", "b"))),
		};
		Dictionary<string, Guid> ids = await SeedAsync(connection, rows);

		// Act
		await migrator.MigrateAsync(Migration);

		// Assert
		Dictionary<Guid, string> after = await ReadAsync(connection);
		after[ids["create"]].Should().Be(Json(id, firstName), "unrecorded fields go and the rest keep their text and order");
		after.Should().NotContainKey(ids["signIn"], "an Update with no recorded field is deleted");
		after[ids["rename"]].Should().Be(Json(firstName));
		after[ids["disable"]].Should().Be(rows["disable"].Json, "an entry with only recorded fields is untouched");
		after[ids["delete"]].Should().Be("[]", "only Update entries are deleted when empty");
		after[ids["adminRoleChange"]].Should().Be("[]", "an emptied Update another user made is kept as the record that they acted");
		after[ids["receipt"]].Should().Be(rows["receipt"].Json, "other entity types are untouched");
		after.Values.Should().AllSatisfy(json => json.Should().NotContain("SecurityStamp").And.NotContain("RefreshToken"));
	}

	private static async Task<Dictionary<string, Guid>> SeedAsync(NpgsqlConnection connection,
		Dictionary<string, (string EntityType, string Action, string Json)> rows)
	{
		Dictionary<string, Guid> ids = [];
		foreach ((string key, (string entityType, string action, string json)) in rows)
		{
			Guid rowId = Guid.NewGuid();
			ids[key] = rowId;
			await using NpgsqlCommand insert = new("""
				INSERT INTO audit."AuditLogs" ("Id", "EntityType", "EntityId", "Action", "ChangesJson", "ChangedAt", "ChangedByUserId")
				VALUES (@id, @entityType, 'user-1', @action, @json, now(), @changedBy)
				""", connection);
			insert.Parameters.AddWithValue("id", rowId);
			insert.Parameters.AddWithValue("entityType", entityType);
			insert.Parameters.AddWithValue("action", action);
			insert.Parameters.AddWithValue("json", json);
			// A sign-in or refresh is made by the user themself or by no one; the role change by an Admin.
			insert.Parameters.AddWithValue("changedBy", key switch { "adminRoleChange" => "admin-1", "rename" => "user-1", _ => DBNull.Value });
			await insert.ExecuteNonQueryAsync();
		}
		return ids;
	}

	private static async Task<Dictionary<Guid, string>> ReadAsync(NpgsqlConnection connection)
	{
		await using NpgsqlCommand command = new("""SELECT "Id", "ChangesJson" FROM audit."AuditLogs" """, connection);
		await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
		Dictionary<Guid, string> rows = [];
		while (await reader.ReadAsync())
		{
			rows[reader.GetGuid(0)] = reader.GetString(1);
		}
		return rows;
	}
}
