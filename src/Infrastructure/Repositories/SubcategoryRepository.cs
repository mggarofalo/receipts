using System.Linq.Expressions;
using Application.Exceptions;
using Application.Models;
using Infrastructure.Entities.Core;
using Infrastructure.Extensions;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure.Repositories;

public class SubcategoryRepository(IDbContextFactory<ApplicationDbContext> contextFactory) : ISubcategoryRepository
{
	/// <summary>How many affected receipts a delete-in-use rejection lists.</summary>
	internal const int InUseReceiptSample = 20;

	internal static readonly Dictionary<string, Expression<Func<SubcategoryEntity, object>>> AllowedSortColumns = new(StringComparer.OrdinalIgnoreCase)
	{
		["name"] = e => e.Name,
		["isActive"] = e => e.IsActive,
	};

	public async Task<SubcategoryEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Subcategories.FindAsync([id], cancellationToken);
	}

	public async Task<List<SubcategoryEntity>> GetAllAsync(int offset, int limit, SortParams sort, CancellationToken cancellationToken, bool? isActive = null, string? q = null)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		IQueryable<SubcategoryEntity> query = context.Subcategories.AsNoTracking();
		if (isActive.HasValue)
		{
			query = query.Where(e => e.IsActive == isActive.Value);
		}
		query = ApplySearchFilter(query, q);

		return await query
			.ApplySort(sort, AllowedSortColumns, e => e.Name, e => e.Id)
			.Skip(offset)
			.Take(limit)
			.ToListAsync(cancellationToken);
	}

	public async Task<List<SubcategoryEntity>> GetDeletedAsync(int offset, int limit, SortParams sort, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Subcategories
			.OnlyDeleted()
			.AsNoTracking()
			.ApplySort(sort, AllowedSortColumns, e => e.Name, e => e.Id)
			.Select(s => new SubcategoryEntity
			{
				Id = s.Id,
				Name = s.Name,
				CategoryId = s.CategoryId,
				Description = s.Description,
				IsActive = s.IsActive,
				DeletedAt = s.DeletedAt
			})
			.Skip(offset)
			.Take(limit)
			.ToListAsync(cancellationToken);
	}

	public async Task<int> GetDeletedCountAsync(CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Subcategories
			.OnlyDeleted()
			.CountAsync(cancellationToken);
	}

	public async Task<List<SubcategoryEntity>> GetByCategoryIdAsync(Guid categoryId, int offset, int limit, SortParams sort, CancellationToken cancellationToken, bool? isActive = null, string? q = null)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		IQueryable<SubcategoryEntity> query = context.Subcategories
			.Where(s => s.CategoryId == categoryId);
		if (isActive.HasValue)
		{
			query = query.Where(e => e.IsActive == isActive.Value);
		}
		query = ApplySearchFilter(query, q);

		return await query
			.AsNoTracking()
			.ApplySort(sort, AllowedSortColumns, e => e.Name, e => e.Id)
			.Skip(offset)
			.Take(limit)
			.ToListAsync(cancellationToken);
	}

	public async Task<int> GetByCategoryIdCountAsync(Guid categoryId, CancellationToken cancellationToken, bool? isActive = null, string? q = null)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		IQueryable<SubcategoryEntity> query = context.Subcategories
			.Where(s => s.CategoryId == categoryId);
		if (isActive.HasValue)
		{
			query = query.Where(e => e.IsActive == isActive.Value);
		}
		query = ApplySearchFilter(query, q);

		return await query.CountAsync(cancellationToken);
	}

	public async Task<List<SubcategoryEntity>> CreateAsync(List<SubcategoryEntity> entities, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		await using IDbContextTransaction? transaction = context.Database.IsRelational()
			? await context.Database.BeginTransactionAsync(cancellationToken) : null;
		// Hold each parent's lock until commit, so a category delete cannot trash it between
		// the check and the insert (it waits, then cascades to the new rows).
		Dictionary<Guid, CategoryEntity> parents = await LockCategoriesAsync(context, entities.Select(e => e.CategoryId), cancellationToken);
		foreach (SubcategoryEntity entity in entities)
		{
			RequireLiveParent(parents, entity.CategoryId);
		}

		context.Subcategories.AddRange(entities);
		await context.SaveChangesAsync(cancellationToken);
		if (transaction != null) { await transaction.CommitAsync(cancellationToken); }
		return entities;
	}

	public async Task<bool> UpdateAsync(List<SubcategoryEntity> entities, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		await using IDbContextTransaction? transaction = context.Database.IsRelational()
			? await context.Database.BeginTransactionAsync(cancellationToken) : null;
		// Lock the current parents and the requested ones together, then the subcategories (the
		// order a category delete takes them). Locking the current parent makes a concurrent
		// delete of it wait for the move, or the move wait for the delete, so neither overwrites
		// the other; locking the requested parent keeps the state checked below until commit.
		List<Guid> ids = [.. entities.Select(e => e.Id)];
		List<Guid> currentParentIds = await context.Subcategories
			.Where(e => ids.Contains(e.Id))
			.Select(e => e.CategoryId)
			.ToListAsync(cancellationToken);
		Dictionary<Guid, CategoryEntity> parents = await LockCategoriesAsync(
			context, currentParentIds.Concat(entities.Select(e => e.CategoryId)), cancellationToken);
		await RowLock.ForUpdateAsync<SubcategoryEntity>(context, ids, cancellationToken);
		List<SubcategoryEntity> existingEntities = await context.Subcategories
			.Where(e => ids.Contains(e.Id))
			.ToListAsync(cancellationToken);

		// A delete that committed while this waited leaves the row out of the filtered read.
		if (ids.Any(id => !existingEntities.Exists(e => e.Id == id)))
		{
			return false;
		}
		// Another move between the unlocked parent read and the locks: the current parent is
		// not one this holds, so a delete of it could still race. Refuse rather than guess.
		if (existingEntities.Any(e => !parents.ContainsKey(e.CategoryId)))
		{
			throw new ConcurrencyConflictException("A subcategory changed while it was being updated. Reload it and try again.");
		}

		foreach (SubcategoryEntity entity in entities)
		{
			SubcategoryEntity existingEntity = existingEntities.Single(e => e.Id == entity.Id);
			// Only a move is checked: an edit that keeps the parent leaves the invariant as it was.
			if (existingEntity.CategoryId != entity.CategoryId)
			{
				RequireLiveParent(parents, entity.CategoryId);
			}
			context.Entry(existingEntity).CurrentValues.SetValues(entity);
		}

		await context.SaveChangesAsync(cancellationToken);
		if (transaction != null) { await transaction.CommitAsync(cancellationToken); }
		return true;
	}

	/// <summary>
	/// A subcategory is live only under a live category: placing one under a category that is
	/// missing or in the trash is rejected. Call with <paramref name="parents"/> from
	/// <see cref="LockCategoriesAsync"/>, inside the same transaction.
	/// </summary>
	private static void RequireLiveParent(Dictionary<Guid, CategoryEntity> parents, Guid categoryId)
	{
		if (!parents.TryGetValue(categoryId, out CategoryEntity? parent))
		{
			throw ParentCategoryUnavailableException.Missing(categoryId);
		}
		if (parent.DeletedAt is not null)
		{
			throw ParentCategoryUnavailableException.Trashed(parent.Id, parent.Name);
		}
	}

	public async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Subcategories.AnyAsync(e => e.Id == id, cancellationToken);
	}

	public async Task<int> GetCountAsync(CancellationToken cancellationToken, bool? isActive = null, string? q = null)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		IQueryable<SubcategoryEntity> query = context.Subcategories;
		if (isActive.HasValue)
		{
			query = query.Where(e => e.IsActive == isActive.Value);
		}
		query = ApplySearchFilter(query, q);

		return await query.CountAsync(cancellationToken);
	}

	private static IQueryable<SubcategoryEntity> ApplySearchFilter(IQueryable<SubcategoryEntity> query, string? q)
	{
		if (string.IsNullOrWhiteSpace(q))
		{
			return query;
		}
		string search = q.Trim().ToLower();
		return query.Where(e => e.Name.ToLower().Contains(search));
	}

	public async Task DeleteAsync(List<Guid> ids, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		await using IDbContextTransaction? transaction = context.Database.IsRelational()
			? await context.Database.BeginTransactionAsync(cancellationToken) : null;
		// Lock parents, then the subcategories (the order a category delete takes them), before
		// counting, so a concurrent rename, restore or delete waits and the names counted below
		// are the names being deleted. Receipt items refer to names only, so these locks do not
		// hold back item writes.
		List<Guid> parentIds = await context.Subcategories
			.Where(e => ids.Contains(e.Id))
			.Select(e => e.CategoryId)
			.ToListAsync(cancellationToken);
		await RowLock.ForUpdateAsync<CategoryEntity>(context, parentIds, cancellationToken);
		await RowLock.ForUpdateAsync<SubcategoryEntity>(context, ids, cancellationToken);
		List<SubcategoryEntity> entities = await context.Subcategories
			.Where(e => ids.Contains(e.Id))
			.ToListAsync(cancellationToken);

		foreach (SubcategoryEntity entity in ids.Select(id => entities.Find(e => e.Id == id)).OfType<SubcategoryEntity>())
		{
			SubcategoryUsage usage = await GetUsageAsync(context, entity.CategoryId, entity.Name, InUseReceiptSample, cancellationToken);
			if (usage.ReceiptItemCount > 0)
			{
				throw ResourceInUseException.SubcategoryHasReceiptItems(usage);
			}
		}

		context.Subcategories.RemoveRange(entities);
		await context.SaveChangesAsync(cancellationToken);
		if (transaction != null) { await transaction.CommitAsync(cancellationToken); }
	}

	public async Task<bool> RestoreAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		await using IDbContextTransaction? transaction = context.Database.IsRelational()
			? await context.Database.BeginTransactionAsync(cancellationToken) : null;
		// Lock the parent, then the subcategory (the order a delete takes them), so a concurrent
		// category delete waits and the parent state read below is the state we restore under.
		Guid? parentId = await context.Subcategories
			.IncludeDeleted()
			.Where(e => e.Id == id)
			.Select(e => (Guid?)e.CategoryId)
			.FirstOrDefaultAsync(cancellationToken);
		if (parentId is null)
		{
			return false;
		}
		Dictionary<Guid, CategoryEntity> parents = await LockCategoriesAsync(context, [parentId.Value], cancellationToken);
		await RowLock.ForUpdateAsync<SubcategoryEntity>(context, [id], cancellationToken);

		SubcategoryEntity? entity = await context.Subcategories
			.IncludeDeleted()
			.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt != null, cancellationToken);

		if (entity is null)
		{
			return false;
		}

		// A subcategory is live only under a live category. Restoring one beneath a trashed
		// parent would leave a row that Empty Trash must either destroy or strand.
		CategoryEntity parent = parents[entity.CategoryId];
		if (parent.DeletedAt is not null)
		{
			throw RestoreBlockedException.SubcategoryParentDeleted(parent.Id, parent.Name);
		}

		entity.DeletedAt = null;
		entity.DeletedByUserId = null;
		entity.DeletedByApiKeyId = null;
		entity.CascadeDeletedByParentId = null;
		await context.SaveChangesAsync(cancellationToken);
		if (transaction != null) { await transaction.CommitAsync(cancellationToken); }
		return true;
	}

	/// <summary>
	/// Locks the given categories (<c>FOR UPDATE</c>, before any subcategory lock — the order a
	/// category delete takes them) and loads them, trashed ones included. A category delete that
	/// starts after this waits, so the parent state read here holds until the caller commits.
	/// Ids with no row at all are absent from the result.
	/// </summary>
	private static async Task<Dictionary<Guid, CategoryEntity>> LockCategoriesAsync(ApplicationDbContext context, IEnumerable<Guid> categoryIds, CancellationToken cancellationToken)
	{
		Guid[] ids = [.. categoryIds.Distinct()];
		await RowLock.ForUpdateAsync<CategoryEntity>(context, ids, cancellationToken);
		return await context.Categories
			.IncludeDeleted()
			.AsNoTracking()
			.Where(c => ids.Contains(c.Id))
			.ToDictionaryAsync(c => c.Id, cancellationToken);
	}

	public async Task<string?> GetRestoreConflictNameAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();

		// The soft-deleted row the caller intends to restore.
		SubcategoryEntity? deleted = await context.Subcategories
			.IncludeDeleted()
			.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt != null, cancellationToken);

		if (deleted is null)
		{
			// Nothing to restore (absent or already active) — no conflict to report.
			return null;
		}

		// context.Subcategories is filtered to active rows (DeletedAt == null). A match on the
		// natural key (CategoryId, Name) means an active subcategory already occupies it, so
		// restoring would violate the filtered unique index. Return the colliding name.
		bool conflict = await context.Subcategories
			.AnyAsync(e => e.CategoryId == deleted.CategoryId && e.Name == deleted.Name, cancellationToken);

		return conflict ? deleted.Name : null;
	}

	public async Task<SubcategoryUsage> GetUsageAsync(Guid categoryId, string subcategoryName, int receiptLimit, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await GetUsageAsync(context, categoryId, subcategoryName, receiptLimit, cancellationToken);
	}

	private static async Task<SubcategoryUsage> GetUsageAsync(ApplicationDbContext context, Guid categoryId, string subcategoryName, int receiptLimit, CancellationToken cancellationToken)
	{
		// Resolve this parent by identity, even when hidden by soft deletion. Names on
		// receipt items remain historical snapshots and are never rewritten here.
		string categoryName = await context.Categories
			.IgnoreQueryFilters()
			.Where(category => category.Id == categoryId)
			.Select(category => category.Name)
			.SingleAsync(cancellationToken);

		IQueryable<ReceiptItemEntity> matchingItems = context.ReceiptItems
			.IgnoreQueryFilters()
			.Where(item => item.Category == categoryName && item.Subcategory == subcategoryName);
		int receiptItemCount = await matchingItems.CountAsync(cancellationToken);
		List<SubcategoryAffectedReceipt> affectedReceipts = await context.Receipts
			.IgnoreQueryFilters()
			.Where(receipt => matchingItems.Any(item => item.ReceiptId == receipt.Id))
			.OrderByDescending(receipt => receipt.Date)
			.ThenBy(receipt => receipt.Id)
			.Take(receiptLimit)
			.Select(receipt => new SubcategoryAffectedReceipt(receipt.Id, receipt.Date, receipt.Location, receipt.DeletedAt != null))
			.ToListAsync(cancellationToken);

		return new SubcategoryUsage(receiptItemCount, affectedReceipts);
	}
}
