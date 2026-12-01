using Application.Exceptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Infrastructure.IntegrationTests.Repositories;

// RECEIPTS-1185: a subcategory may be created under, or moved to, only a live category. On real
// PostgreSQL the create and update lock the target categories inside a transaction, so these run
// the commit, the rollback on rejection, and the re-read after waiting for a held category lock.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class SubcategoryParentGuardPostgresTests(PostgresFixture server) : IsolatedPostgresTest(server), IClassFixture<PostgresFixture>
{
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan StillBlocked = TimeSpan.FromMilliseconds(500);

	[Fact]
	public async Task Create_UnderLiveCategory_InsertsAndCommits()
	{
		// Arrange
		CategoryEntity live = NewCategory("Groceries");
		await SeedAsync(context => context.Categories.Add(live));
		SubcategoryEntity subcategory = NewSubcategory(live.Id, "Produce");

		// Act
		await new SubcategoryRepository(Factory()).CreateAsync([subcategory], CancellationToken.None);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Subcategories.SingleAsync(row => row.Id == subcategory.Id)).CategoryId.Should().Be(live.Id);
	}

	[Fact]
	public async Task Create_UnderTrashedCategory_ThrowsConflict_AndInsertsNothing()
	{
		// Arrange — the batch's first row is valid, so the rejection must roll it back too.
		CategoryEntity live = NewCategory("Household");
		CategoryEntity trashed = NewCategory("Groceries", DateTimeOffset.UtcNow);
		await SeedAsync(context => context.Categories.AddRange(live, trashed));
		SubcategoryEntity valid = NewSubcategory(live.Id, "Cleaning");
		SubcategoryEntity rejected = NewSubcategory(trashed.Id, "Produce");

		// Act
		Func<Task> create = () => new SubcategoryRepository(Factory()).CreateAsync([valid, rejected], CancellationToken.None);

		// Assert
		ParentCategoryUnavailableException exception = (await create.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which;
		exception.Status.Should().Be(409);
		exception.Message.Should().Be($"Category '{trashed.Name}' is in the trash. Restore it first, or choose another category.");
		exception.Extensions.Should().ContainKey("categoryId").WhoseValue.Should().Be(trashed.Id);

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(row => row.Id == valid.Id || row.Id == rejected.Id))
			.Should().BeFalse("a rejected batch create inserts nothing");
	}

	[Fact]
	public async Task Update_MoveToTrashedCategory_ThrowsConflict_AndLeavesTheRowUnchanged()
	{
		// Arrange
		CategoryEntity origin = NewCategory("Household");
		CategoryEntity trashed = NewCategory("Groceries", DateTimeOffset.UtcNow);
		SubcategoryEntity existing = NewSubcategory(origin.Id, "Produce");
		await SeedAsync(context =>
		{
			context.Categories.AddRange(origin, trashed);
			context.Subcategories.Add(existing);
		});
		SubcategoryEntity move = new() { Id = existing.Id, Name = "Fruit", CategoryId = trashed.Id, IsActive = true };

		// Act
		Func<Task> update = () => new SubcategoryRepository(Factory()).UpdateAsync([move], CancellationToken.None);

		// Assert
		ParentCategoryUnavailableException exception = (await update.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which;
		exception.Status.Should().Be(409);
		exception.Extensions.Should().ContainKey("categoryId").WhoseValue.Should().Be(trashed.Id);

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		SubcategoryEntity stored = await verify.Subcategories.IgnoreQueryFilters().SingleAsync(row => row.Id == existing.Id);
		stored.CategoryId.Should().Be(origin.Id, "a rejected move leaves the row where it was");
		stored.Name.Should().Be("Produce");
	}

	[Fact]
	public async Task Create_WaitsForAHeldCategoryRowLock_ThenSeesTheCategoryTrashedUnderIt()
	{
		// Arrange — another session holds the category's row lock and trashes it before committing.
		CategoryEntity category = NewCategory("Groceries");
		await SeedAsync(context => context.Categories.Add(category));
		SubcategoryEntity subcategory = NewSubcategory(category.Id, "Produce");
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? create = null;
		try
		{
			await LockCategoryAsync(holder, category.Id, deadline.Token);

			// Act
			create = new SubcategoryRepository(Factory()).CreateAsync([subcategory], deadline.Token);
			await AssertBlockedByAsync(holder, create, deadline.Token);

			CategoryEntity toTrash = await holder.Categories.SingleAsync(row => row.Id == category.Id, deadline.Token);
			toTrash.DeletedAt = DateTimeOffset.UtcNow;
			await holder.SaveChangesAsync(deadline.Token);
			await held.CommitAsync(deadline.Token);

			// Assert
			(await create.Awaiting(task => task.WaitAsync(deadline.Token))
				.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which.Status.Should().Be(409);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(create);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(row => row.Id == subcategory.Id))
			.Should().BeFalse("the create must not slip a live row under a category trashed while it waited");
	}

	// ── Helpers ──────────────────────────────────────────────────────────

	private FixtureDbContextFactory Factory() => new(fixture);

	private static CategoryEntity NewCategory(string name, DateTimeOffset? deletedAt = null) =>
		new() { Id = Guid.NewGuid(), Name = $"{name}-{Guid.NewGuid()}", Description = "parent", IsActive = true, DeletedAt = deletedAt };

	private static SubcategoryEntity NewSubcategory(Guid categoryId, string name) =>
		new() { Id = Guid.NewGuid(), Name = name, CategoryId = categoryId, IsActive = true };

	private async Task SeedAsync(Action<ApplicationDbContext> add)
	{
		await using ApplicationDbContext seed = fixture.CreateDbContext();
		add(seed);
		await seed.SaveChangesAsync();
	}

	private static async Task LockCategoryAsync(ApplicationDbContext holder, Guid id, CancellationToken cancellationToken)
	{
		NpgsqlConnection connection = (NpgsqlConnection)holder.Database.GetDbConnection();
		await using NpgsqlCommand rowLock = new("SELECT 1 FROM library.\"Categories\" WHERE \"Id\" = @id FOR UPDATE", connection,
			(NpgsqlTransaction)holder.Database.CurrentTransaction!.GetDbTransaction());
		rowLock.Parameters.AddWithValue("id", id);
		(await rowLock.ExecuteScalarAsync(cancellationToken)).Should().Be(1, "the held row must exist to be locked");
	}

	/// <summary>
	/// Polls until a session is blocked by the holder, failing fast if the operation finishes first,
	/// then checks the operation is still waiting a while later.
	/// </summary>
	private async Task AssertBlockedByAsync(ApplicationDbContext holder, Task operation, CancellationToken cancellationToken)
	{
		int holderPid = ((NpgsqlConnection)holder.Database.GetDbConnection()).ProcessID;
		await using NpgsqlConnection monitor = new(fixture.ConnectionString);
		await monitor.OpenAsync(cancellationToken);
		while (true)
		{
			await using NpgsqlCommand blocked = new(
				"SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE @holder = ANY(pg_blocking_pids(pid)))", monitor);
			blocked.Parameters.AddWithValue("holder", holderPid);
			if ((bool)(await blocked.ExecuteScalarAsync(cancellationToken))!)
			{
				break;
			}
			if (operation.IsCompleted)
			{
				await operation;
				throw new InvalidOperationException("The create completed without waiting for the held category lock.");
			}
			await Task.Delay(20, cancellationToken);
		}

		await Task.Delay(StillBlocked, cancellationToken);
		operation.IsCompleted.Should().BeFalse("the create waits for the held category lock");
	}

	/// <summary>Observes a create left running when an assertion failed, so it cannot outlive the test.</summary>
	private static async Task DrainAsync(Task? operation)
	{
		if (operation is null)
		{
			return;
		}
		try
		{
			await operation.WaitAsync(Deadline);
		}
		catch (Exception)
		{
			// The outcome was asserted above, or the test has already failed.
		}
	}

	private sealed class FixtureDbContextFactory(PostgresFixture fixture) : IDbContextFactory<ApplicationDbContext>
	{
		public ApplicationDbContext CreateDbContext() => fixture.CreateDbContext();
	}
}
