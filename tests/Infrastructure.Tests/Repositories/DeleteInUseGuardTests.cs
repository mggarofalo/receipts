using Application.Exceptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using SampleData.Entities;

namespace Infrastructure.Tests.Repositories;

/// <summary>
/// B9: each core delete checks its references inside the delete and rejects with the same
/// 409 detail and extensions the controllers used to build. PostgreSQL row locking is not
/// exercised here (the in-memory provider has no transactions).
/// </summary>
public class DeleteInUseGuardTests
{
	private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = DbContextHelpers.CreateInMemoryContextFactory();

	[Fact]
	public async Task AccountDelete_RejectsWhileCardsReferenceIt_AndKeepsTheAccount()
	{
		// Arrange
		AccountEntity account = AccountEntityGenerator.Generate();
		await SeedAsync(context =>
		{
			context.Accounts.Add(account);
			context.Cards.AddRange(
				new CardEntity { Id = Guid.NewGuid(), AccountId = account.Id, Name = "One", CardCode = "1" },
				new CardEntity { Id = Guid.NewGuid(), AccountId = account.Id, Name = "Two", CardCode = "2" });
		});

		// Act
		Func<Task> act = () => new AccountRepository(_contextFactory).DeleteAsync(account.Id, CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await act.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Status.Should().Be(409);
		rejection.Message.Should().Be("Cannot delete — 2 card(s) reference this account");
		rejection.Extensions.Should().Equal(new Dictionary<string, object?> { ["cardCount"] = 2 });
		(await ExistsAsync<AccountEntity>(account.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task AccountDelete_RejectsAnAccountWithTransactions_ThroughItsCardGuard()
	{
		// Arrange
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = new() { Id = Guid.NewGuid(), AccountId = account.Id, Name = "Card", CardCode = "1" };
		TransactionEntity trashed = TransactionEntityGenerator.Generate(cardId: card.Id);
		trashed.DeletedAt = DateTimeOffset.UnixEpoch;
		await SeedAsync(context =>
		{
			context.Accounts.Add(account);
			context.Cards.Add(card);
			context.Transactions.AddRange(TransactionEntityGenerator.Generate(cardId: card.Id), trashed);
		});

		// Act
		Func<Task> act = () => new AccountRepository(_contextFactory).DeleteAsync(account.Id, CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await act.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Message.Should().Be("Cannot delete — 1 card(s) reference this account");
		rejection.Extensions.Should().Equal(new Dictionary<string, object?> { ["cardCount"] = 1 });
		(await ExistsAsync<AccountEntity>(account.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task AccountDelete_RemovesAnUnreferencedAccount()
	{
		// Arrange
		AccountEntity account = AccountEntityGenerator.Generate();
		await SeedAsync(context => context.Accounts.Add(account));

		// Act
		await new AccountRepository(_contextFactory).DeleteAsync(account.Id, CancellationToken.None);

		// Assert
		(await ExistsAsync<AccountEntity>(account.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task CardDelete_RejectsWhileTransactionsIncludingTrashReferenceIt_AndKeepsTheCard()
	{
		// Arrange
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = new() { Id = Guid.NewGuid(), AccountId = account.Id, Name = "Card", CardCode = "1" };
		TransactionEntity trashed = TransactionEntityGenerator.Generate(cardId: card.Id);
		trashed.DeletedAt = DateTimeOffset.UnixEpoch;
		await SeedAsync(context =>
		{
			context.Accounts.Add(account);
			context.Cards.Add(card);
			context.Transactions.AddRange(TransactionEntityGenerator.Generate(cardId: card.Id), trashed);
		});

		// Act
		Func<Task> act = () => new CardRepository(_contextFactory).DeleteAsync(card.Id, CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await act.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Message.Should().Be("Cannot delete — 2 transaction(s) reference this card");
		rejection.Extensions.Should().Equal(new Dictionary<string, object?> { ["transactionCount"] = 2 });
		(await ExistsAsync<CardEntity>(card.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task CategoryDelete_RejectsWhileReceiptItemsIncludingTrashUseItsName_AndKeepsTheCategory()
	{
		// Arrange
		CategoryEntity category = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true };
		ReceiptItemEntity trashed = Item("Groceries", "Produce");
		trashed.DeletedAt = DateTimeOffset.UnixEpoch;
		await SeedAsync(context =>
		{
			context.Categories.Add(category);
			context.ReceiptItems.AddRange(Item("Groceries", "Produce"), trashed, Item("Other", "Produce"));
		});

		// Act
		Func<Task> act = () => new CategoryRepository(_contextFactory).DeleteAsync([category.Id], CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await act.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Message.Should().Be("Cannot delete — 2 receipt item(s) use this category");
		rejection.Extensions.Should().Equal(new Dictionary<string, object?> { ["receiptItemCount"] = 2 });
		(await ExistsAsync<CategoryEntity>(category.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task CategoryDelete_SoftDeletesAnUnusedCategory()
	{
		// Arrange
		CategoryEntity category = new() { Id = Guid.NewGuid(), Name = "Unused", IsActive = true };
		await SeedAsync(context =>
		{
			context.Categories.Add(category);
			context.ReceiptItems.Add(Item("Other", "Produce"));
		});

		// Act
		await new CategoryRepository(_contextFactory).DeleteAsync([category.Id], CancellationToken.None);

		// Assert
		(await ExistsAsync<CategoryEntity>(category.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task SubcategoryDelete_RejectsWithTheCountAndAffectedReceipts_AndKeepsTheSubcategory()
	{
		// Arrange
		CategoryEntity category = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true };
		SubcategoryEntity subcategory = new() { Id = Guid.NewGuid(), Name = "Produce", CategoryId = category.Id, IsActive = true };
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		receipt.Location = "Corner Store";
		receipt.Date = new DateOnly(2024, 3, 9);
		ReceiptItemEntity used = Item("Groceries", "Produce");
		used.ReceiptId = receipt.Id;
		await SeedAsync(context =>
		{
			context.Categories.Add(category);
			context.Subcategories.Add(subcategory);
			context.Receipts.Add(receipt);
			context.ReceiptItems.AddRange(used, Item("Groceries", "Dairy"));
		});

		// Act
		Func<Task> act = () => new SubcategoryRepository(_contextFactory).DeleteAsync([subcategory.Id], CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await act.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Message.Should().Be("Cannot delete — 1 receipt item(s) use this subcategory");
		rejection.Extensions["receiptItemCount"].Should().Be(1);
		System.Text.Json.JsonSerializer.Serialize(rejection.Extensions["affectedReceipts"]).Should().Be(
			$"[{{\"id\":\"{receipt.Id}\",\"date\":\"2024-03-09\",\"location\":\"Corner Store\",\"isDeleted\":false}}]");
		(await ExistsAsync<SubcategoryEntity>(subcategory.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task SubcategoryDelete_SoftDeletesAnUnusedSubcategory()
	{
		// Arrange
		CategoryEntity category = new() { Id = Guid.NewGuid(), Name = "Groceries", IsActive = true };
		SubcategoryEntity subcategory = new() { Id = Guid.NewGuid(), Name = "Produce", CategoryId = category.Id, IsActive = true };
		await SeedAsync(context =>
		{
			context.Categories.Add(category);
			context.Subcategories.Add(subcategory);
			context.ReceiptItems.Add(Item("Groceries", "Dairy"));
		});

		// Act
		await new SubcategoryRepository(_contextFactory).DeleteAsync([subcategory.Id], CancellationToken.None);

		// Assert
		(await ExistsAsync<SubcategoryEntity>(subcategory.Id)).Should().BeFalse();
	}

	private static ReceiptItemEntity Item(string category, string subcategory)
	{
		ReceiptItemEntity item = ReceiptItemEntityGenerator.Generate(subcategory: subcategory);
		item.Category = category;
		return item;
	}

	private async Task SeedAsync(Action<ApplicationDbContext> seed)
	{
		using ApplicationDbContext context = _contextFactory.CreateDbContext();
		seed(context);
		await context.SaveChangesAsync(CancellationToken.None);
	}

	// Default query filters apply, so a soft-deleted row reads as absent.
	private async Task<bool> ExistsAsync<TEntity>(Guid id) where TEntity : class
	{
		using ApplicationDbContext context = _contextFactory.CreateDbContext();
		return await context.Set<TEntity>().AnyAsync(entity => EF.Property<Guid>(entity, "Id") == id);
	}
}
