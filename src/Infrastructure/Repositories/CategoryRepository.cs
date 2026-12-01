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

public class CategoryRepository(IDbContextFactory<ApplicationDbContext> contextFactory) : ICategoryRepository
{
	internal static readonly Dictionary<string, Expression<Func<CategoryEntity, object>>> AllowedSortColumns = new(StringComparer.OrdinalIgnoreCase)
	{
		["name"] = e => e.Name,
		["isActive"] = e => e.IsActive,
	};

	public async Task<CategoryEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Categories.FindAsync([id], cancellationToken);
	}

	public async Task<List<CategoryEntity>> GetAllAsync(int offset, int limit, SortParams sort, CancellationToken cancellationToken, bool? isActive = null, string? q = null)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		IQueryable<CategoryEntity> query = context.Categories.AsNoTracking();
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

	public async Task<List<CategoryEntity>> GetDeletedAsync(int offset, int limit, SortParams sort, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Categories
			.OnlyDeleted()
			.AsNoTracking()
			.ApplySort(sort, AllowedSortColumns, e => e.Name, e => e.Id)
			.Select(c => new CategoryEntity
			{
				Id = c.Id,
				Name = c.Name,
				Description = c.Description,
				IsActive = c.IsActive,
				DeletedAt = c.DeletedAt
			})
			.Skip(offset)
			.Take(limit)
			.ToListAsync(cancellationToken);
	}

	public async Task<int> GetDeletedCountAsync(CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Categories
			.OnlyDeleted()
			.CountAsync(cancellationToken);
	}

	public async Task<List<CategoryEntity>> CreateAsync(List<CategoryEntity> entities, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		context.Categories.AddRange(entities);
		await context.SaveChangesAsync(cancellationToken);
		return entities;
	}

	public async Task UpdateAsync(List<CategoryEntity> entities, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		IEnumerable<Guid> ids = entities.Select(e => e.Id);
		List<CategoryEntity> existingEntities = await context.Categories
			.Where(e => ids.Contains(e.Id))
			.ToListAsync(cancellationToken);

		foreach (CategoryEntity entity in entities)
		{
			CategoryEntity existingEntity = existingEntities.Single(e => e.Id == entity.Id);
			context.Entry(existingEntity).CurrentValues.SetValues(entity);
		}

		await context.SaveChangesAsync(cancellationToken);
	}

	public async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Categories.AnyAsync(e => e.Id == id, cancellationToken);
	}

	public async Task<int> GetCountAsync(CancellationToken cancellationToken, bool? isActive = null, string? q = null)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		IQueryable<CategoryEntity> query = context.Categories;
		if (isActive.HasValue)
		{
			query = query.Where(e => e.IsActive == isActive.Value);
		}
		query = ApplySearchFilter(query, q);

		return await query.CountAsync(cancellationToken);
	}

	private static IQueryable<CategoryEntity> ApplySearchFilter(IQueryable<CategoryEntity> query, string? q)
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
		// Lock before counting so a concurrent rename, restore or delete of these categories
		// waits, and the names counted below are the names being deleted. Receipt items refer
		// to a category by name only, so this lock does not hold back item writes.
		await CategoryLock.ForUpdateAsync(context, ids, cancellationToken);
		List<CategoryEntity> entities = await context.Categories
			.Where(e => ids.Contains(e.Id))
			.ToListAsync(cancellationToken);

		foreach (CategoryEntity entity in ids.Select(id => entities.Find(e => e.Id == id)).OfType<CategoryEntity>())
		{
			int receiptItemCount = await CountReceiptItemsAsync(context, entity.Name, cancellationToken);
			if (receiptItemCount > 0)
			{
				throw ResourceInUseException.CategoryHasReceiptItems(receiptItemCount);
			}
		}

		// Load owned children into the change tracker so cascade soft-delete fires
		await context.Subcategories.IgnoreAutoIncludes().Where(s => ids.Contains(s.CategoryId)).LoadAsync(cancellationToken);

		context.Categories.RemoveRange(entities);
		await context.SaveChangesAsync(cancellationToken);
		if (transaction != null) { await transaction.CommitAsync(cancellationToken); }
	}

	public async Task<bool> RestoreAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		await using IDbContextTransaction? transaction = context.Database.IsRelational()
			? await context.Database.BeginTransactionAsync(cancellationToken) : null;
		// Lock the category before touching its subcategories (the order Empty Trash and a delete
		// take them), then read it under that lock. A restore that arrives while Empty Trash holds
		// the row waits, and then finds it gone and reports not found, instead of updating a row
		// that no longer exists. One that gets the lock first commits before Empty Trash reads it.
		Dictionary<Guid, CategoryEntity> locked = await CategoryLock.ForUpdateAsync(context, [id], cancellationToken);
		if (!locked.TryGetValue(id, out CategoryEntity? current) || current.DeletedAt is null)
		{
			return false;
		}

		CategoryEntity entity = await context.Categories
			.IncludeDeleted()
			.SingleAsync(e => e.Id == id, cancellationToken);
		entity.DeletedAt = null;
		entity.DeletedByUserId = null;
		entity.DeletedByApiKeyId = null;
		entity.CascadeDeletedByParentId = null;

		await context.RestoreOwnedChildrenAsync<CategoryEntity>(id, cancellationToken);

		await context.SaveChangesAsync(cancellationToken);
		if (transaction != null) { await transaction.CommitAsync(cancellationToken); }
		return true;
	}

	public async Task<string?> GetRestoreConflictNameAsync(Guid id, CancellationToken cancellationToken)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();

		// The soft-deleted row the caller intends to restore.
		CategoryEntity? deleted = await context.Categories
			.IncludeDeleted()
			.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAt != null, cancellationToken);

		if (deleted is null)
		{
			// Nothing to restore (absent or already active) — no conflict to report.
			return null;
		}

		// context.Categories is filtered to active rows (DeletedAt == null). A match means an
		// active category already owns this name, so restoring would violate the filtered
		// unique index on Name. Return the colliding name so the caller can surface a 409.
		bool conflict = await context.Categories
			.AnyAsync(e => e.Name == deleted.Name, cancellationToken);

		return conflict ? deleted.Name : null;
	}

	// Receipt items keep category names as snapshots; trashed items count too.
	private static Task<int> CountReceiptItemsAsync(ApplicationDbContext context, string categoryName, CancellationToken cancellationToken) =>
		context.ReceiptItems
			.IgnoreQueryFilters()
			.CountAsync(ri => ri.Category == categoryName, cancellationToken);
}
