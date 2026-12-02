using Infrastructure.Extensions;
using Infrastructure.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Utilities;

/// <summary>
/// The start of a restore that Empty Trash could race. Empty Trash holds the write gate for its
/// whole transaction, so a restore takes it first: one that arrives mid-purge waits, then finds its
/// row gone and reports not found instead of updating a deleted row. The gate also comes before
/// any row lock, the order Empty Trash, receipt restore and every item writer use, so a restore
/// that then locks its row and, on save, its parent receipt cannot deadlock with them.
/// </summary>
internal static class TrashRestore
{
	/// <summary>
	/// Takes the write gate, locks the row and loads it (tracked) only if it is still in the trash.
	/// Requires an active transaction on PostgreSQL; returns <c>null</c> when there is nothing to restore.
	/// </summary>
	internal static async Task<TEntity?> LockTrashedAsync<TEntity>(ApplicationDbContext context, Guid id, CancellationToken cancellationToken)
		where TEntity : class, ISoftDeletable
	{
		await NormalizationWriteGuard.AcquireWriteGateAsync(context, cancellationToken);
		await RowLock.ForUpdateAsync<TEntity>(context, [id], cancellationToken);
		return await context.Set<TEntity>()
			.IncludeDeleted()
			.FirstOrDefaultAsync(e => EF.Property<Guid>(e, "Id") == id && e.DeletedAt != null, cancellationToken);
	}
}
