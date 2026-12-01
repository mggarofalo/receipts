using FluentAssertions;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Infrastructure.IntegrationTests.Fixtures;

/// <summary>
/// Interleaves Empty Trash with another write on a private database. A holder session takes a row
/// lock first; PostgreSQL queues tuple-lock waiters in arrival order, so the operations are started
/// one at a time and each is seen blocked before the next starts. Releasing the holder then lets
/// them run in that order.
/// </summary>
public abstract class TrashRacePostgresTest(PostgresFixture server) : IsolatedPostgresTest(server)
{
	protected static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan StillBlocked = TimeSpan.FromMilliseconds(500);

	protected IDbContextFactory<ApplicationDbContext> Factory() => new FixtureDbContextFactory(fixture);

	protected async Task PurgeAsync(CancellationToken cancellationToken)
	{
		await using ApplicationDbContext context = fixture.CreateDbContext();
		await new TrashService(context).PurgeAllDeletedAsync(cancellationToken);
	}

	/// <summary>Takes <c>FOR UPDATE</c> on one row of the entity's table in the holder's open transaction.</summary>
	protected static async Task LockRowAsync<TEntity>(ApplicationDbContext holder, Guid id, CancellationToken cancellationToken)
		where TEntity : class
	{
		IEntityType entityType = holder.Model.FindEntityType(typeof(TEntity))!;
		string table = "\"" + entityType.GetSchema() + "\".\"" + entityType.GetTableName() + "\"";
		NpgsqlConnection connection = (NpgsqlConnection)holder.Database.GetDbConnection();
		await using NpgsqlCommand rowLock = new("SELECT 1 FROM " + table + " WHERE \"Id\" = @id FOR UPDATE", connection,
			(NpgsqlTransaction)holder.Database.CurrentTransaction!.GetDbTransaction());
		rowLock.Parameters.AddWithValue("id", id);
		(await rowLock.ExecuteScalarAsync(cancellationToken)).Should().Be(1, "the held row must exist to be locked");
	}

	/// <summary>
	/// Polls until a session is blocked by the holder, failing fast if the operation finishes first,
	/// then checks the operation is still waiting a while later.
	/// </summary>
	protected async Task AssertBlockedByAsync(ApplicationDbContext holder, Task operation, CancellationToken cancellationToken)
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
	protected async Task AssertSessionsBlockedAsync(int count, Task operation, CancellationToken cancellationToken)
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
	protected static async Task DrainAsync(Task? operation)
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
