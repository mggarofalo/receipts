using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Infrastructure.Utilities;

/// <summary>
/// Row locks held until the current transaction ends. Delete guards lock the target first so
/// the reference counts they read and the delete they then perform see the same rows.
/// </summary>
internal static class RowLock
{
	/// <summary>
	/// <c>SELECT … FOR UPDATE</c> on the entity's rows, in id order. PostgreSQL only: other
	/// providers are unit-test fixtures with no concurrent writers.
	/// </summary>
	internal static async Task ForUpdateAsync<TEntity>(ApplicationDbContext context, IEnumerable<Guid> ids, CancellationToken cancellationToken)
		where TEntity : class
	{
		Guid[] ordered = [.. ids.Distinct().Order()];
		if (!context.Database.IsNpgsql() || ordered.Length == 0)
		{
			return;
		}
		if (context.Database.CurrentTransaction is null)
		{
			throw new InvalidOperationException("Row locks require an active transaction.");
		}

		// The table name comes from the EF model, never from input.
		IEntityType entityType = context.Model.FindEntityType(typeof(TEntity))
			?? throw new InvalidOperationException($"{typeof(TEntity).Name} is not part of the model.");
		string table = "\"" + entityType.GetSchema() + "\".\"" + entityType.GetTableName() + "\"";
		FormattableString sql = FormattableStringFactory.Create(
			"SELECT \"Id\" AS \"Value\" FROM " + table + " WHERE \"Id\" = ANY({0}) ORDER BY \"Id\" FOR UPDATE", ordered);
		await context.Database.SqlQuery<Guid>(sql).ToListAsync(cancellationToken);
	}
}
