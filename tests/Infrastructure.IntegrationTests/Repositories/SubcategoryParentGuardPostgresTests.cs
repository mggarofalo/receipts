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
		Func<Task<bool>> update = () => new SubcategoryRepository(Factory()).UpdateAsync([move], CancellationToken.None);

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

	[Fact]
	public async Task Update_WaitsForAHeldLockOnTheCurrentCategory_ThenReturnsFalseWhenItsDeleteTookTheRow()
	{
		// Arrange — another session holds the subcategory's current category row lock, as a
		// category delete does, then deletes the category and cascades to the subcategory before
		// committing. The move must wait for that delete rather than run alongside it.
		CategoryEntity origin = NewCategory("Household");
		CategoryEntity target = NewCategory("Groceries");
		SubcategoryEntity existing = NewSubcategory(origin.Id, "Produce");
		await SeedAsync(context =>
		{
			context.Categories.AddRange(origin, target);
			context.Subcategories.Add(existing);
		});
		SubcategoryEntity move = new() { Id = existing.Id, Name = "Fruit", CategoryId = target.Id, IsActive = true };
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task<bool>? update = null;
		try
		{
			await LockCategoryAsync(holder, origin.Id, deadline.Token);

			// Act
			update = new SubcategoryRepository(Factory()).UpdateAsync([move], deadline.Token);
			await AssertBlockedByAsync(holder, update, deadline.Token);

			await holder.Subcategories.IgnoreAutoIncludes().Where(row => row.CategoryId == origin.Id).LoadAsync(deadline.Token);
			holder.Categories.Remove(await holder.Categories.SingleAsync(row => row.Id == origin.Id, deadline.Token));
			await holder.SaveChangesAsync(deadline.Token);
			await held.CommitAsync(deadline.Token);

			// Assert
			(await update.WaitAsync(deadline.Token)).Should().BeFalse("the subcategory was deleted while the move waited");
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(update);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		SubcategoryEntity stored = await verify.Subcategories.IgnoreQueryFilters().SingleAsync(row => row.Id == existing.Id);
		stored.DeletedAt.Should().NotBeNull("the move must not revive a row the delete took");
		stored.CategoryId.Should().Be(origin.Id, "the deleted row stays under the category it was deleted with");
		stored.Name.Should().Be("Produce");
	}

	[Fact]
	public async Task Update_HoldsTheCurrentCategory_SoADeleteOfItWaitsAndLeavesTheMovedRowLive()
	{
		// Arrange — a helper session holds a SHARE lock on the audit table, so the move parks
		// inside its save: after it has locked its rows and written the move, before it commits.
		// A delete of the category the row is leaving then starts. Locking only the new category,
		// the move let that delete load the row as a child before the move committed and
		// soft-delete it afterwards, under the new category: the move was silently lost.
		CategoryEntity origin = NewCategory("Household");
		CategoryEntity target = NewCategory("Groceries");
		SubcategoryEntity existing = NewSubcategory(origin.Id, "Produce");
		await SeedAsync(context =>
		{
			context.Categories.AddRange(origin, target);
			context.Subcategories.Add(existing);
		});
		SubcategoryEntity move = new() { Id = existing.Id, Name = "Fruit", CategoryId = target.Id, IsActive = true };
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task<bool>? update = null;
		Task? delete = null;
		try
		{
			await LockAuditTableAsync(holder, deadline.Token);
			update = new SubcategoryRepository(Factory()).UpdateAsync([move], deadline.Token);
			await AssertBlockedByAsync(holder, update, deadline.Token);

			// Act
			delete = new CategoryRepository(Factory()).DeleteAsync([origin.Id], deadline.Token);
			await AssertSessionsBlockedAsync(2, delete, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert
			(await update.WaitAsync(deadline.Token)).Should().BeTrue();
			await delete.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(update);
			await DrainAsync(delete);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		SubcategoryEntity stored = await verify.Subcategories.IgnoreQueryFilters().SingleAsync(row => row.Id == existing.Id);
		stored.DeletedAt.Should().BeNull("a delete of the category the row left must not take the moved row");
		stored.CategoryId.Should().Be(target.Id);
		stored.Name.Should().Be("Fruit");
		(await verify.Categories.IgnoreQueryFilters().SingleAsync(row => row.Id == origin.Id)).DeletedAt
			.Should().NotBeNull("the delete still trashes the category once the move has left it");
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
	/// Holds a SHARE lock on the audit table, which conflicts with the insert every audited save
	/// makes. A repository write then parks inside its save, after taking its row locks and before
	/// it commits.
	/// </summary>
	private static async Task LockAuditTableAsync(ApplicationDbContext holder, CancellationToken cancellationToken)
	{
		NpgsqlConnection connection = (NpgsqlConnection)holder.Database.GetDbConnection();
		await using NpgsqlCommand tableLock = new("LOCK TABLE audit.\"AuditLogs\" IN SHARE MODE", connection,
			(NpgsqlTransaction)holder.Database.CurrentTransaction!.GetDbTransaction());
		await tableLock.ExecuteNonQueryAsync(cancellationToken);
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
				throw new InvalidOperationException("The operation completed without waiting for the held lock.");
			}
			await Task.Delay(20, cancellationToken);
		}

		await Task.Delay(StillBlocked, cancellationToken);
		operation.IsCompleted.Should().BeFalse("the operation waits for the held lock");
	}

	/// <summary>
	/// Polls until <paramref name="count"/> sessions in this test's database are waiting on a lock,
	/// failing fast if the operation finishes first, then checks it is still waiting a while later.
	/// Use when the operation waits on a session the test does not own.
	/// </summary>
	private async Task AssertSessionsBlockedAsync(int count, Task operation, CancellationToken cancellationToken)
	{
		await using NpgsqlConnection monitor = new(fixture.ConnectionString);
		await monitor.OpenAsync(cancellationToken);
		while (true)
		{
			await using NpgsqlCommand blocked = new(
				"SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND cardinality(pg_blocking_pids(pid)) > 0",
				monitor);
			if ((long)(await blocked.ExecuteScalarAsync(cancellationToken))! >= count)
			{
				break;
			}
			if (operation.IsCompleted)
			{
				await operation;
				throw new InvalidOperationException("The operation completed without waiting for a held lock.");
			}
			await Task.Delay(20, cancellationToken);
		}

		await Task.Delay(StillBlocked, cancellationToken);
		operation.IsCompleted.Should().BeFalse("the operation waits for a held lock");
	}

	/// <summary>Observes an operation left running when an assertion failed, so it cannot outlive the test.</summary>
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
