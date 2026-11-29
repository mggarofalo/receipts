using Application.Exceptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using SampleData.Entities;

namespace Infrastructure.Tests.Repositories;

public class RestoreTests
{
	[Fact]
	public async Task RestoreAsync_SoftDeletedEntity_ClearsDeletedAt()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		ItemTemplateEntity entity = ItemTemplateEntityGenerator.Generate();

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			await context.ItemTemplates.AddAsync(entity);
			await context.SaveChangesAsync();
		}

		// Soft delete the entity
		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			ItemTemplateEntity template = await context.ItemTemplates.FirstAsync();
			context.ItemTemplates.Remove(template);
			await context.SaveChangesAsync();
		}

		ItemTemplateRepository repository = new(contextFactory);

		// Act
		bool result = await repository.RestoreAsync(entity.Id, CancellationToken.None);

		// Assert
		Assert.True(result);

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			ItemTemplateEntity? restored = await context.ItemTemplates.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == entity.Id);
			restored.Should().NotBeNull();
			restored!.DeletedAt.Should().BeNull();
		}

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_SoftDeletedEntity_BecomesVisibleInNormalQueries()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		ItemTemplateEntity entity = ItemTemplateEntityGenerator.Generate();

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			await context.ItemTemplates.AddAsync(entity);
			await context.SaveChangesAsync();
		}

		// Soft delete the entity
		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			ItemTemplateEntity template = await context.ItemTemplates.FirstAsync();
			context.ItemTemplates.Remove(template);
			await context.SaveChangesAsync();
		}

		ItemTemplateRepository repository = new(contextFactory);

		// Act
		await repository.RestoreAsync(entity.Id, CancellationToken.None);

		// Assert
		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			List<ItemTemplateEntity> visibleTemplates = await context.ItemTemplates.ToListAsync();
			visibleTemplates.Should().HaveCount(1);
			visibleTemplates[0].Id.Should().Be(entity.Id);
		}

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_NonExistentEntity_ReturnsFalse()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		ItemTemplateRepository repository = new(contextFactory);

		// Act
		bool result = await repository.RestoreAsync(Guid.NewGuid(), CancellationToken.None);

		// Assert
		Assert.False(result);

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_NotDeletedEntity_ReturnsFalse()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		ItemTemplateEntity entity = ItemTemplateEntityGenerator.Generate();

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			await context.ItemTemplates.AddAsync(entity);
			await context.SaveChangesAsync();
		}

		ItemTemplateRepository repository = new(contextFactory);

		// Act - entity exists but is not deleted
		bool result = await repository.RestoreAsync(entity.Id, CancellationToken.None);

		// Assert
		Assert.False(result);

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_Receipt_CascadeRestoresReceiptItems()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			await context.Receipts.AddAsync(receipt);
			ReceiptItemEntity item1 = ReceiptItemEntityGenerator.Generate(receipt.Id);
			ReceiptItemEntity item2 = ReceiptItemEntityGenerator.Generate(receipt.Id);
			await context.ReceiptItems.AddRangeAsync(item1, item2);
			await context.SaveChangesAsync();
		}

		// Soft delete receipt and its items
		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			ReceiptEntity receiptToDelete = await context.Receipts.FirstAsync();
			await context.ReceiptItems.Where(i => i.ReceiptId == receiptToDelete.Id).LoadAsync();
			context.Receipts.Remove(receiptToDelete);
			await context.SaveChangesAsync();
		}

		ReceiptRepository repository = new(contextFactory);

		// Act
		CascadeMutationResult result = await repository.RestoreAsync(receipt.Id, CancellationToken.None);

		// Assert
		Assert.True(result.EntityChanged);

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			List<ReceiptItemEntity> items = await context.ReceiptItems.ToListAsync();
			items.Should().HaveCount(2);
			items.Should().AllSatisfy(i => i.DeletedAt.Should().BeNull());
		}

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_Receipt_CascadeRestoresTransactions()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		AccountEntity account = AccountEntityGenerator.Generate();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			await context.Accounts.AddAsync(account);
			CardEntity card = CardEntityGenerator.Generate();
			card.AccountId = account.Id;
			card.Id = account.Id;
			await context.Cards.AddAsync(card);
			await context.Receipts.AddAsync(receipt);
			TransactionEntity transaction1 = TransactionEntityGenerator.Generate(receiptId: receipt.Id, accountId: account.Id);
			TransactionEntity transaction2 = TransactionEntityGenerator.Generate(receiptId: receipt.Id, accountId: account.Id);
			await context.Transactions.AddRangeAsync(transaction1, transaction2);
			await context.SaveChangesAsync();
		}

		// Soft delete receipt and its transactions
		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			ReceiptEntity receiptToDelete = await context.Receipts.FirstAsync();
			await context.Transactions.Where(t => t.ReceiptId == receiptToDelete.Id).LoadAsync();
			context.Receipts.Remove(receiptToDelete);
			await context.SaveChangesAsync();
		}

		ReceiptRepository repository = new(contextFactory);

		// Act
		CascadeMutationResult result = await repository.RestoreAsync(receipt.Id, CancellationToken.None);

		// Assert
		Assert.True(result.EntityChanged);

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			List<TransactionEntity> transactions = await context.Transactions.IgnoreQueryFilters().Where(t => t.ReceiptId == receipt.Id).ToListAsync();
			transactions.Should().HaveCount(2);
			transactions.Should().AllSatisfy(t => t.DeletedAt.Should().BeNull());
		}

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_Receipt_CascadeRestoresAdjustments()
	{
		// Arrange
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			await context.Receipts.AddAsync(receipt);
			AdjustmentEntity adjustment1 = AdjustmentEntityGenerator.Generate();
			adjustment1.ReceiptId = receipt.Id;
			AdjustmentEntity adjustment2 = AdjustmentEntityGenerator.Generate();
			adjustment2.ReceiptId = receipt.Id;
			await context.Adjustments.AddRangeAsync(adjustment1, adjustment2);
			await context.SaveChangesAsync();
		}

		// Soft delete receipt and its adjustments
		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			ReceiptEntity receiptToDelete = await context.Receipts.FirstAsync();
			await context.Adjustments.Where(a => a.ReceiptId == receiptToDelete.Id).LoadAsync();
			context.Receipts.Remove(receiptToDelete);
			await context.SaveChangesAsync();
		}

		ReceiptRepository repository = new(contextFactory);

		// Act
		CascadeMutationResult result = await repository.RestoreAsync(receipt.Id, CancellationToken.None);

		// Assert
		Assert.True(result.EntityChanged);

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			List<AdjustmentEntity> adjustments = await context.Adjustments.IgnoreQueryFilters().Where(a => a.ReceiptId == receipt.Id).ToListAsync();
			adjustments.Should().HaveCount(2);
			adjustments.Should().AllSatisfy(a => a.DeletedAt.Should().BeNull());
		}

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_SubcategoryUnderDeletedCategory_ThrowsRestoreBlocked_AndStaysDeleted()
	{
		// Arrange — the subcategory and its parent category are both in the trash.
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		DateTimeOffset deletedAt = DateTimeOffset.UtcNow;
		CategoryEntity category = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true, DeletedAt = deletedAt };
		SubcategoryEntity subcategory = new() { Id = Guid.NewGuid(), Name = "Produce", CategoryId = category.Id, IsActive = true, DeletedAt = deletedAt };

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			context.Categories.Add(category);
			context.Subcategories.Add(subcategory);
			await context.SaveChangesAsync();
		}

		SubcategoryRepository repository = new(contextFactory);

		// Act
		Func<Task> act = () => repository.RestoreAsync(subcategory.Id, CancellationToken.None);

		// Assert
		RestoreBlockedException exception = (await act.Should().ThrowAsync<RestoreBlockedException>()).Which;
		exception.Status.Should().Be(409);
		exception.Message.Should().Be("Cannot restore — its category 'Groceries' is in the trash. Restore the category first.");
		exception.Extensions.Should().ContainKey("categoryId").WhoseValue.Should().Be(category.Id);

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			SubcategoryEntity stillDeleted = await context.Subcategories.IgnoreQueryFilters().SingleAsync(s => s.Id == subcategory.Id);
			stillDeleted.DeletedAt.Should().NotBeNull("a rejected restore must leave the subcategory in the trash");
		}

		contextFactory.ResetDatabase();
	}

	[Fact]
	public async Task RestoreAsync_SubcategoryUnderLiveCategory_ClearsDeletedAt()
	{
		// Arrange — only the subcategory is in the trash.
		IDbContextFactory<ApplicationDbContext> contextFactory = DbContextHelpers.CreateInMemoryContextFactory();
		CategoryEntity category = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true };
		SubcategoryEntity subcategory = new() { Id = Guid.NewGuid(), Name = "Produce", CategoryId = category.Id, IsActive = true, DeletedAt = DateTimeOffset.UtcNow };

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			context.Categories.Add(category);
			context.Subcategories.Add(subcategory);
			await context.SaveChangesAsync();
		}

		SubcategoryRepository repository = new(contextFactory);

		// Act
		bool result = await repository.RestoreAsync(subcategory.Id, CancellationToken.None);

		// Assert
		result.Should().BeTrue();

		using (ApplicationDbContext context = contextFactory.CreateDbContext())
		{
			SubcategoryEntity? restored = await context.Subcategories.SingleOrDefaultAsync(s => s.Id == subcategory.Id);
			restored.Should().NotBeNull("a restored subcategory under a live category is visible again");
			restored!.DeletedAt.Should().BeNull();
		}

		contextFactory.ResetDatabase();
	}
}
