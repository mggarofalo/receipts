using Application.Exceptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Tests.Repositories;

// RECEIPTS-1185: a subcategory may be created under, or moved to, only a live category. The
// in-memory provider has no foreign keys, so a missing category is rejected by the guard alone.
public class SubcategoryParentGuardTests
{
	// ── CreateAsync ──────────────────────────────────────────────────────

	[Fact]
	public async Task CreateAsync_UnderTrashedCategory_ThrowsConflict_AndInsertsNothing()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity trashed = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true, DeletedAt = DateTimeOffset.UtcNow };
		await SeedAsync(contextFactory, context => context.Categories.Add(trashed));
		SubcategoryEntity subcategory = NewSubcategory(trashed.Id, "Produce");
		SubcategoryRepository repository = new(contextFactory);

		// Act
		Func<Task> act = () => repository.CreateAsync([subcategory], CancellationToken.None);

		// Assert
		ParentCategoryUnavailableException exception = (await act.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which;
		exception.Status.Should().Be(409);
		exception.Message.Should().Be("Category 'Groceries' is in the trash. Restore it first, or choose another category.");
		exception.Extensions.Should().ContainKey("categoryId").WhoseValue.Should().Be(trashed.Id);
		(await CountSubcategoriesAsync(contextFactory)).Should().Be(0, "a rejected create must insert nothing");

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task CreateAsync_UnderMissingCategory_ThrowsBadRequest_AndInsertsNothing()
	{
		// Arrange — no category row at all.
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		Guid missingId = Guid.NewGuid();
		SubcategoryEntity subcategory = NewSubcategory(missingId, "Produce");
		SubcategoryRepository repository = new(contextFactory);

		// Act
		Func<Task> act = () => repository.CreateAsync([subcategory], CancellationToken.None);

		// Assert
		ParentCategoryUnavailableException exception = (await act.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which;
		exception.Status.Should().Be(400);
		exception.Message.Should().Be($"Category {missingId} does not exist.");
		exception.Extensions.Should().ContainKey("categoryId").WhoseValue.Should().Be(missingId);
		(await CountSubcategoriesAsync(contextFactory)).Should().Be(0, "a rejected create must insert nothing");

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task CreateAsync_BatchWithOneTrashedCategory_InsertsNone()
	{
		// Arrange — the first row targets a live category, the second a trashed one.
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity live = new() { Id = Guid.NewGuid(), Name = "Household", IsActive = true };
		CategoryEntity trashed = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true, DeletedAt = DateTimeOffset.UtcNow };
		await SeedAsync(contextFactory, context => context.Categories.AddRange(live, trashed));
		SubcategoryRepository repository = new(contextFactory);

		// Act
		Func<Task> act = () => repository.CreateAsync(
			[NewSubcategory(live.Id, "Cleaning"), NewSubcategory(trashed.Id, "Produce")],
			CancellationToken.None);

		// Assert
		(await act.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which.Status.Should().Be(409);
		(await CountSubcategoriesAsync(contextFactory)).Should().Be(0, "a batch create is all-or-nothing");

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task CreateAsync_UnderLiveCategory_InsertsTheRow()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity live = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true };
		await SeedAsync(contextFactory, context => context.Categories.Add(live));
		SubcategoryEntity subcategory = NewSubcategory(live.Id, "Produce");
		SubcategoryRepository repository = new(contextFactory);

		// Act
		List<SubcategoryEntity> created = await repository.CreateAsync([subcategory], CancellationToken.None);

		// Assert
		created.Should().ContainSingle().Which.Id.Should().Be(subcategory.Id);
		using ApplicationDbContext verify = contextFactory.CreateDbContext();
		SubcategoryEntity stored = await verify.Subcategories.SingleAsync(s => s.Id == subcategory.Id);
		stored.CategoryId.Should().Be(live.Id);

		contextFactory.ResetDatabase();
	}

	// ── UpdateAsync ──────────────────────────────────────────────────────

	[Fact]
	public async Task UpdateAsync_MoveToTrashedCategory_ThrowsConflict_AndLeavesRowUnchanged()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity origin = new() { Id = Guid.NewGuid(), Name = "Household", IsActive = true };
		CategoryEntity trashed = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true, DeletedAt = DateTimeOffset.UtcNow };
		SubcategoryEntity existing = NewSubcategory(origin.Id, "Produce");
		await SeedAsync(contextFactory, context =>
		{
			context.Categories.AddRange(origin, trashed);
			context.Subcategories.Add(existing);
		});
		SubcategoryRepository repository = new(contextFactory);

		// Act
		Func<Task> act = () => repository.UpdateAsync([Moved(existing, trashed.Id, "Fruit")], CancellationToken.None);

		// Assert
		ParentCategoryUnavailableException exception = (await act.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which;
		exception.Status.Should().Be(409);
		exception.Message.Should().Be("Category 'Groceries' is in the trash. Restore it first, or choose another category.");
		exception.Extensions.Should().ContainKey("categoryId").WhoseValue.Should().Be(trashed.Id);
		await ShouldBeUnchangedAsync(contextFactory, existing);

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task UpdateAsync_MoveToMissingCategory_ThrowsBadRequest_AndLeavesRowUnchanged()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity origin = new() { Id = Guid.NewGuid(), Name = "Household", IsActive = true };
		SubcategoryEntity existing = NewSubcategory(origin.Id, "Produce");
		await SeedAsync(contextFactory, context =>
		{
			context.Categories.Add(origin);
			context.Subcategories.Add(existing);
		});
		Guid missingId = Guid.NewGuid();
		SubcategoryRepository repository = new(contextFactory);

		// Act
		Func<Task> act = () => repository.UpdateAsync([Moved(existing, missingId, "Fruit")], CancellationToken.None);

		// Assert
		ParentCategoryUnavailableException exception = (await act.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which;
		exception.Status.Should().Be(400);
		exception.Message.Should().Be($"Category {missingId} does not exist.");
		exception.Extensions.Should().ContainKey("categoryId").WhoseValue.Should().Be(missingId);
		await ShouldBeUnchangedAsync(contextFactory, existing);

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task UpdateAsync_BatchWithOneMoveToTrashedCategory_UpdatesNone()
	{
		// Arrange — one row is only renamed, the other is moved under a trashed category.
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity origin = new() { Id = Guid.NewGuid(), Name = "Household", IsActive = true };
		CategoryEntity trashed = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true, DeletedAt = DateTimeOffset.UtcNow };
		SubcategoryEntity renamed = NewSubcategory(origin.Id, "Cleaning");
		SubcategoryEntity moved = NewSubcategory(origin.Id, "Produce");
		await SeedAsync(contextFactory, context =>
		{
			context.Categories.AddRange(origin, trashed);
			context.Subcategories.AddRange(renamed, moved);
		});
		SubcategoryRepository repository = new(contextFactory);

		// Act
		Func<Task> act = () => repository.UpdateAsync(
			[Moved(renamed, origin.Id, "Laundry"), Moved(moved, trashed.Id, "Fruit")],
			CancellationToken.None);

		// Assert
		(await act.Should().ThrowAsync<ParentCategoryUnavailableException>()).Which.Status.Should().Be(409);
		await ShouldBeUnchangedAsync(contextFactory, renamed);
		await ShouldBeUnchangedAsync(contextFactory, moved);

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task UpdateAsync_MoveToLiveCategory_Succeeds()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity origin = new() { Id = Guid.NewGuid(), Name = "Household", IsActive = true };
		CategoryEntity target = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true };
		SubcategoryEntity existing = NewSubcategory(origin.Id, "Produce");
		await SeedAsync(contextFactory, context =>
		{
			context.Categories.AddRange(origin, target);
			context.Subcategories.Add(existing);
		});
		SubcategoryRepository repository = new(contextFactory);

		// Act
		bool updated = await repository.UpdateAsync([Moved(existing, target.Id, "Fruit")], CancellationToken.None);

		// Assert
		updated.Should().BeTrue();
		using ApplicationDbContext verify = contextFactory.CreateDbContext();
		SubcategoryEntity stored = await verify.Subcategories.SingleAsync(s => s.Id == existing.Id);
		stored.CategoryId.Should().Be(target.Id);
		stored.Name.Should().Be("Fruit");

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task UpdateAsync_SoftDeletedSubcategory_ReturnsFalse_AndChangesNothing()
	{
		// Arrange — the row was deleted (as a category delete's cascade leaves it) before the
		// update read it, so the update must report it gone rather than throw.
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity origin = new() { Id = Guid.NewGuid(), Name = "Household", IsActive = true };
		CategoryEntity target = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true };
		SubcategoryEntity deleted = NewSubcategory(origin.Id, "Produce");
		deleted.DeletedAt = DateTimeOffset.UtcNow;
		await SeedAsync(contextFactory, context =>
		{
			context.Categories.AddRange(origin, target);
			context.Subcategories.Add(deleted);
		});
		SubcategoryRepository repository = new(contextFactory);

		// Act
		bool updated = await repository.UpdateAsync([Moved(deleted, target.Id, "Fruit")], CancellationToken.None);

		// Assert
		updated.Should().BeFalse("a subcategory that is no longer active cannot be updated");
		await ShouldBeUnchangedAsync(contextFactory, deleted);
		using ApplicationDbContext verify = contextFactory.CreateDbContext();
		(await verify.Subcategories.IgnoreQueryFilters().SingleAsync(s => s.Id == deleted.Id)).DeletedAt
			.Should().NotBeNull("the update must not revive the deleted row");

		contextFactory.ResetDatabase();
	}

	// ── Helpers ──────────────────────────────────────────────────────────

	private static SubcategoryEntity NewSubcategory(Guid categoryId, string name) =>
		new() { Id = Guid.NewGuid(), Name = name, CategoryId = categoryId, IsActive = true };

	private static SubcategoryEntity Moved(SubcategoryEntity existing, Guid categoryId, string name) =>
		new() { Id = existing.Id, Name = name, CategoryId = categoryId, Description = existing.Description, IsActive = existing.IsActive };

	private static async Task SeedAsync(IDbContextFactory<ApplicationDbContext> contextFactory, Action<ApplicationDbContext> add)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		add(context);
		await context.SaveChangesAsync();
	}

	private static async Task<int> CountSubcategoriesAsync(IDbContextFactory<ApplicationDbContext> contextFactory)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		return await context.Subcategories.IgnoreQueryFilters().CountAsync();
	}

	private static async Task ShouldBeUnchangedAsync(IDbContextFactory<ApplicationDbContext> contextFactory, SubcategoryEntity original)
	{
		using ApplicationDbContext context = contextFactory.CreateDbContext();
		SubcategoryEntity stored = await context.Subcategories.IgnoreQueryFilters().SingleAsync(s => s.Id == original.Id);
		stored.CategoryId.Should().Be(original.CategoryId, "a rejected update must not move the row");
		stored.Name.Should().Be(original.Name, "a rejected update must not change the row");
	}
}
