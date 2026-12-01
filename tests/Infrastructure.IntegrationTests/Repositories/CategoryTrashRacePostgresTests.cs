using Application.Exceptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Infrastructure.IntegrationTests.Repositories;

// RECEIPTS-1189: a category restore and Empty Trash both lock the category before its
// subcategories. A holder session takes the category row lock first; PostgreSQL queues tuple-lock
// waiters in arrival order, so the operations are started one at a time and each is seen blocked
// before the next starts. Releasing the holder then lets them run in that order.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class CategoryTrashRacePostgresTests(PostgresFixture server) : IsolatedPostgresTest(server), IClassFixture<PostgresFixture>
{
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan StillBlocked = TimeSpan.FromMilliseconds(500);

	[Fact]
	public async Task Restore_QueuedBehindEmptyTrash_ReturnsFalse_AndTheCategoryIsPurged()
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTrashedCategoryAsync(cascadeTrashed: true);
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? purge = null;
		Task<bool>? restore = null;
		try
		{
			await LockCategoryAsync(holder, category.Id, deadline.Token);

			// Act
			purge = PurgeAsync(deadline.Token);
			await AssertBlockedByAsync(holder, purge, deadline.Token);
			restore = new CategoryRepository(Factory()).RestoreAsync(category.Id, deadline.Token);
			await AssertSessionsBlockedAsync(2, restore, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert
			await purge.WaitAsync(deadline.Token);
			(await restore.WaitAsync(deadline.Token)).Should().BeFalse("Empty Trash purged the category while the restore waited");
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(purge);
			await DrainAsync(restore);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Categories.IgnoreQueryFilters().AnyAsync(row => row.Id == category.Id)).Should().BeFalse();
		(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(row => row.Id == subcategory.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task EmptyTrash_QueuedBehindRestore_LeavesTheRestoredCategoryAndItsSubcategoryLive()
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTrashedCategoryAsync(cascadeTrashed: true);
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task<bool>? restore = null;
		Task? purge = null;
		try
		{
			await LockCategoryAsync(holder, category.Id, deadline.Token);

			// Act
			restore = new CategoryRepository(Factory()).RestoreAsync(category.Id, deadline.Token);
			await AssertBlockedByAsync(holder, restore, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertSessionsBlockedAsync(2, purge, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert
			(await restore.WaitAsync(deadline.Token)).Should().BeTrue();
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(restore);
			await DrainAsync(purge);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		CategoryEntity? storedCategory = await verify.Categories.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == category.Id);
		storedCategory.Should().NotBeNull("Empty Trash must not purge a category restored while it waited for the lock");
		storedCategory!.DeletedAt.Should().BeNull();
		SubcategoryEntity? storedSubcategory = await verify.Subcategories.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == subcategory.Id);
		storedSubcategory.Should().NotBeNull("the restore brought the cascade-trashed subcategory back with its category");
		storedSubcategory!.DeletedAt.Should().BeNull();
	}

	[Fact]
	public async Task EmptyTrash_QueuedBehindRestoreOfACategoryWithNoSubcategories_DoesNotPurgeIt()
	{
		// Arrange — with no subcategory, nothing but the state read under the lock keeps Empty
		// Trash from deleting a category restored while it waited (the live-subcategory guard
		// covers the case above).
		CategoryEntity category = new()
		{
			Id = Guid.NewGuid(),
			Name = $"Groceries-{Guid.NewGuid()}",
			Description = "parent",
			IsActive = true,
			DeletedAt = DateTimeOffset.UtcNow,
		};
		await using (ApplicationDbContext seed = fixture.CreateDbContext())
		{
			seed.Categories.Add(category);
			await seed.SaveChangesAsync();
		}
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task<bool>? restore = null;
		Task? purge = null;
		try
		{
			await LockCategoryAsync(holder, category.Id, deadline.Token);

			// Act
			restore = new CategoryRepository(Factory()).RestoreAsync(category.Id, deadline.Token);
			await AssertBlockedByAsync(holder, restore, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertSessionsBlockedAsync(2, purge, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert
			(await restore.WaitAsync(deadline.Token)).Should().BeTrue();
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(restore);
			await DrainAsync(purge);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		CategoryEntity? stored = await verify.Categories.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == category.Id);
		stored.Should().NotBeNull("Empty Trash must not purge a category restored while it waited for the lock");
		stored!.DeletedAt.Should().BeNull();
	}

	[Fact]
	public async Task SubcategoryRestore_RacingEmptyTrash_IsRejectedCleanly_AndBothRowsArePurged()
	{
		// Arrange — the subcategory was trashed on its own, then its category.
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTrashedCategoryAsync(cascadeTrashed: false);
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task<bool>? restore = null;
		Task? purge = null;
		try
		{
			await LockCategoryAsync(holder, category.Id, deadline.Token);

			// Act
			restore = new SubcategoryRepository(Factory()).RestoreAsync(subcategory.Id, deadline.Token);
			await AssertBlockedByAsync(holder, restore, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertSessionsBlockedAsync(2, purge, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert — a 409, not a deadlock (40P01) or a concurrency failure.
			(await restore.Awaiting(task => task.WaitAsync(deadline.Token))
				.Should().ThrowExactlyAsync<RestoreBlockedException>()).Which.Status.Should().Be(409);
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(restore);
			await DrainAsync(purge);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Categories.IgnoreQueryFilters().AnyAsync(row => row.Id == category.Id)).Should().BeFalse();
		(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(row => row.Id == subcategory.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task EmptyTrash_LeavesSubcategoriesOfACategoryTrashedAfterItsCandidateRead()
	{
		// Arrange — Empty Trash reads its candidates (only the trashed category) and waits on the
		// holder's lock; meanwhile a delete trashes a live category and cascades to its subcategory.
		CategoryEntity trashed = new()
		{
			Id = Guid.NewGuid(),
			Name = $"Groceries-{Guid.NewGuid()}",
			Description = "already trashed",
			IsActive = true,
			DeletedAt = DateTimeOffset.UtcNow,
		};
		CategoryEntity live = new()
		{
			Id = Guid.NewGuid(),
			Name = $"Household-{Guid.NewGuid()}",
			Description = "trashed mid-purge",
			IsActive = true,
		};
		SubcategoryEntity subcategory = new()
		{
			Id = Guid.NewGuid(),
			Name = "Cleaning",
			CategoryId = live.Id,
			IsActive = true,
		};
		await using (ApplicationDbContext seed = fixture.CreateDbContext())
		{
			seed.Categories.AddRange(trashed, live);
			seed.Subcategories.Add(subcategory);
			await seed.SaveChangesAsync();
		}
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? purge = null;
		try
		{
			await LockCategoryAsync(holder, trashed.Id, deadline.Token);

			// Act
			purge = PurgeAsync(deadline.Token);
			await AssertBlockedByAsync(holder, purge, deadline.Token);
			await new CategoryRepository(Factory()).DeleteAsync([live.Id], deadline.Token);
			await held.RollbackAsync(deadline.Token);
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(purge);
		}

		// Assert
		await using (ApplicationDbContext verify = fixture.CreateDbContext())
		{
			(await verify.Categories.IgnoreQueryFilters().AnyAsync(row => row.Id == trashed.Id)).Should().BeFalse();
			CategoryEntity? storedCategory = await verify.Categories.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == live.Id);
			storedCategory.Should().NotBeNull("Empty Trash never locked the category trashed after its candidate read");
			storedCategory!.DeletedAt.Should().NotBeNull();
			SubcategoryEntity? storedSubcategory = await verify.Subcategories.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == subcategory.Id);
			storedSubcategory.Should().NotBeNull("the cascade-trashed subcategory stays in the trash with its category");
			storedSubcategory!.DeletedAt.Should().NotBeNull();
			storedSubcategory.CascadeDeletedByParentId.Should().Be(live.Id);
		}

		(await new CategoryRepository(Factory()).RestoreAsync(live.Id, CancellationToken.None)).Should().BeTrue();
		await using ApplicationDbContext restored = fixture.CreateDbContext();
		(await restored.Subcategories.IgnoreQueryFilters().SingleAsync(row => row.Id == subcategory.Id)).DeletedAt.Should().BeNull();
	}

	[Fact]
	public async Task Restore_AfterEmptyTrashPurgedTheCategory_ReturnsFalse()
	{
		// Arrange
		(CategoryEntity category, _) = await SeedTrashedCategoryAsync(cascadeTrashed: true);
		await PurgeAsync(CancellationToken.None);

		// Act
		bool restored = await new CategoryRepository(Factory()).RestoreAsync(category.Id, CancellationToken.None);

		// Assert
		restored.Should().BeFalse();
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Categories.IgnoreQueryFilters().AnyAsync(row => row.Id == category.Id)).Should().BeFalse();
	}

	// ── Helpers ──────────────────────────────────────────────────────────

	private FixtureDbContextFactory Factory() => new(fixture);

	private async Task PurgeAsync(CancellationToken cancellationToken)
	{
		await using ApplicationDbContext context = fixture.CreateDbContext();
		await new TrashService(context).PurgeAllDeletedAsync(cancellationToken);
	}

	/// <summary>
	/// Seeds a trashed category with one trashed subcategory: trashed with the category
	/// (<paramref name="cascadeTrashed"/>) or on its own before it.
	/// </summary>
	private async Task<(CategoryEntity Category, SubcategoryEntity Subcategory)> SeedTrashedCategoryAsync(bool cascadeTrashed)
	{
		DateTimeOffset deletedAt = DateTimeOffset.UtcNow;
		CategoryEntity category = new()
		{
			Id = Guid.NewGuid(),
			Name = $"Groceries-{Guid.NewGuid()}",
			Description = "parent",
			IsActive = true,
			DeletedAt = deletedAt,
		};
		SubcategoryEntity subcategory = new()
		{
			Id = Guid.NewGuid(),
			Name = "Produce",
			CategoryId = category.Id,
			IsActive = true,
			DeletedAt = deletedAt,
			CascadeDeletedByParentId = cascadeTrashed ? category.Id : null,
		};
		await using ApplicationDbContext seed = fixture.CreateDbContext();
		seed.Categories.Add(category);
		seed.Subcategories.Add(subcategory);
		await seed.SaveChangesAsync();
		return (category, subcategory);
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
