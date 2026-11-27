using Application.Models;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Tests.Repositories;

// Category and Subcategory accepted sortBy=isActive at the API but their repositories had no
// isActive selector, so the list silently came back in the default name order. Each fixture puts
// the inactive row last by name, so only a real isActive sort lists it first.
public class IsActiveSortRepositoryTests
{
	private static readonly SortParams IsActiveAscending = new("isActive", "asc");

	private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = DbContextHelpers.CreateInMemoryContextFactory();

	[Fact]
	public async Task Categories_SortByIsActive_ListsInactiveFirstAscending()
	{
		// Arrange
		await using ApplicationDbContext context = await _contextFactory.CreateDbContextAsync();
		CategoryEntity active = new() { Id = Guid.NewGuid(), Name = "Alpha", IsActive = true };
		CategoryEntity inactive = new() { Id = Guid.NewGuid(), Name = "Zulu", IsActive = false };
		context.Categories.AddRange(active, inactive);
		await context.SaveChangesAsync();
		CategoryRepository repository = new(_contextFactory);
		Guid[] expected = [inactive.Id, active.Id];

		// Act
		List<CategoryEntity> actual = await repository.GetAllAsync(0, 50, IsActiveAscending, CancellationToken.None, isActive: null, q: null);

		// Assert
		actual.Select(category => category.Id).Should().Equal(expected);
	}

	[Fact]
	public async Task Subcategories_SortByIsActive_ListsInactiveFirstAscending()
	{
		// Arrange
		Guid categoryId = Guid.NewGuid();
		await using ApplicationDbContext context = await _contextFactory.CreateDbContextAsync();
		context.Categories.Add(new CategoryEntity { Id = categoryId, Name = "Food", IsActive = true });
		SubcategoryEntity active = new() { Id = Guid.NewGuid(), CategoryId = categoryId, Name = "Alpha", IsActive = true };
		SubcategoryEntity inactive = new() { Id = Guid.NewGuid(), CategoryId = categoryId, Name = "Zulu", IsActive = false };
		context.Subcategories.AddRange(active, inactive);
		await context.SaveChangesAsync();
		SubcategoryRepository repository = new(_contextFactory);
		Guid[] expected = [inactive.Id, active.Id];

		// Act
		List<SubcategoryEntity> actual = await repository.GetAllAsync(0, 50, IsActiveAscending, CancellationToken.None, isActive: null, q: null);

		// Assert
		actual.Select(subcategory => subcategory.Id).Should().Equal(expected);
	}
}
