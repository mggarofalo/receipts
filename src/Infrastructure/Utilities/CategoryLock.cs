using Infrastructure.Entities.Core;
using Infrastructure.Extensions;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Utilities;

/// <summary>
/// The one lock order for the category tree: categories first, then subcategories. Every write
/// that touches both — category delete and restore, subcategory create, move, delete and restore,
/// and Empty Trash — takes its category locks through here before any subcategory row lock, so
/// two of them can only ever wait on each other, never deadlock.
/// </summary>
internal static class CategoryLock
{
	/// <summary>
	/// Locks the given categories (<c>FOR UPDATE</c>, in id order) and loads them as they stand
	/// once the locks are held, trashed ones included. A write that starts after this waits, so
	/// the state returned holds until the caller commits. Ids with no row at all — never created,
	/// or purged while this waited — are absent from the result.
	/// </summary>
	internal static async Task<Dictionary<Guid, CategoryEntity>> ForUpdateAsync(ApplicationDbContext context, IEnumerable<Guid> categoryIds, CancellationToken cancellationToken)
	{
		Guid[] ids = [.. categoryIds.Distinct()];
		await RowLock.ForUpdateAsync<CategoryEntity>(context, ids, cancellationToken);
		return await context.Categories
			.IncludeDeleted()
			.AsNoTracking()
			.Where(c => ids.Contains(c.Id))
			.ToDictionaryAsync(c => c.Id, cancellationToken);
	}
}
