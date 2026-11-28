using System.Text.Json;
using Application.Exceptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SampleData.Entities;

namespace Infrastructure.IntegrationTests.Repositories;

// The account, card, category and subcategory deletes lock their target row, count references
// (trashed ones included) and delete inside one transaction. These run the guards on real
// PostgreSQL: the commit, the rollback on rejection, and the re-count after waiting for a lock.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class DeleteInUseGuardPostgresTests(PostgresFixture server) : IsolatedPostgresTest(server), IClassFixture<PostgresFixture>
{
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan StillBlocked = TimeSpan.FromMilliseconds(500);

	// ── Unreferenced: the delete commits ─────────────────────────────────

	[Fact]
	public async Task AccountDelete_Unreferenced_RemovesTheAccountAndCommits()
	{
		// Arrange
		AccountEntity account = AccountEntityGenerator.Generate();
		await SeedAsync(context => context.Accounts.Add(account));

		// Act
		await new AccountRepository(Factory()).DeleteAsync(account.Id, CancellationToken.None);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Accounts.AnyAsync(row => row.Id == account.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task CardDelete_Unreferenced_RemovesTheCardAndCommits()
	{
		// Arrange
		(_, CardEntity card) = await SeedCardAsync();

		// Act
		await new CardRepository(Factory()).DeleteAsync(card.Id, CancellationToken.None);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Cards.AnyAsync(row => row.Id == card.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task CategoryDelete_Unreferenced_SoftDeletesTheCategoryAndItsSubcategoriesAndCommits()
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTaxonomyAsync();

		// Act
		await new CategoryRepository(Factory()).DeleteAsync([category.Id], CancellationToken.None);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		CategoryEntity savedCategory = await verify.Categories.IgnoreQueryFilters().SingleAsync(row => row.Id == category.Id);
		savedCategory.DeletedAt.Should().NotBeNull();
		SubcategoryEntity savedSubcategory = await verify.Subcategories.IgnoreQueryFilters().SingleAsync(row => row.Id == subcategory.Id);
		savedSubcategory.DeletedAt.Should().NotBeNull("the category's subcategories are trashed with it");
		savedSubcategory.CascadeDeletedByParentId.Should().Be(category.Id);
	}

	[Fact]
	public async Task SubcategoryDelete_Unreferenced_SoftDeletesTheSubcategoryOnlyAndCommits()
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTaxonomyAsync();

		// Act
		await new SubcategoryRepository(Factory()).DeleteAsync([subcategory.Id], CancellationToken.None);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Subcategories.IgnoreQueryFilters().SingleAsync(row => row.Id == subcategory.Id)).DeletedAt.Should().NotBeNull();
		(await verify.Categories.SingleAsync(row => row.Id == category.Id)).DeletedAt.Should().BeNull();
	}

	// ── Referenced: the delete is rejected and rolled back ───────────────

	[Fact]
	public async Task AccountDelete_WithACard_ThrowsAccountHasCardsAndLeavesTheAccount()
	{
		// Arrange
		(AccountEntity account, _) = await SeedCardAsync();

		// Act
		Func<Task> delete = () => new AccountRepository(Factory()).DeleteAsync(account.Id, CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await delete.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Status.Should().Be(409);
		rejection.Message.Should().Be("Cannot delete — 1 card(s) reference this account");
		rejection.Extensions.Should().BeEquivalentTo(new Dictionary<string, object?> { ["cardCount"] = 1 });
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Accounts.AnyAsync(row => row.Id == account.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task AccountDelete_WithACardThatHasATrashedTransaction_ThrowsAccountHasCardsAndLeavesBoth()
	{
		// Arrange — account → card → transaction; the card guard answers first.
		(AccountEntity account, CardEntity card) = await SeedCardAsync();
		await SeedTransactionAsync(card.Id, trashed: true);

		// Act
		Func<Task> delete = () => new AccountRepository(Factory()).DeleteAsync(account.Id, CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await delete.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Extensions.Should().BeEquivalentTo(new Dictionary<string, object?> { ["cardCount"] = 1 });
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Accounts.AnyAsync(row => row.Id == account.Id)).Should().BeTrue();
		(await verify.Cards.AnyAsync(row => row.Id == card.Id)).Should().BeTrue();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CardDelete_WithATransaction_ThrowsCardHasTransactionsAndLeavesTheCard(bool trashed)
	{
		// Arrange
		(_, CardEntity card) = await SeedCardAsync();
		await SeedTransactionAsync(card.Id, trashed);
		await SeedTransactionAsync(card.Id, trashed: false);

		// Act
		Func<Task> delete = () => new CardRepository(Factory()).DeleteAsync(card.Id, CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await delete.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Status.Should().Be(409);
		rejection.Message.Should().Be("Cannot delete — 2 transaction(s) reference this card");
		rejection.Extensions.Should().BeEquivalentTo(new Dictionary<string, object?> { ["transactionCount"] = 2 });
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Cards.AnyAsync(row => row.Id == card.Id)).Should().BeTrue();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CategoryDelete_WithAReceiptItemUsingItsName_ThrowsCategoryHasReceiptItemsAndLeavesTheCategory(bool trashed)
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTaxonomyAsync();
		await SeedReceiptItemAsync(category.Name, subcategory: null, trashed);

		// Act
		Func<Task> delete = () => new CategoryRepository(Factory()).DeleteAsync([category.Id], CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await delete.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Status.Should().Be(409);
		rejection.Message.Should().Be("Cannot delete — 1 receipt item(s) use this category");
		rejection.Extensions.Should().BeEquivalentTo(new Dictionary<string, object?> { ["receiptItemCount"] = 1 });
		await AssertTaxonomyUntouchedAsync(category.Id, subcategory.Id);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SubcategoryDelete_WithAReceiptItemUsingIt_ThrowsSubcategoryHasReceiptItemsAndLeavesTheSubcategory(bool trashed)
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTaxonomyAsync();
		ReceiptEntity receipt = await SeedReceiptItemAsync(category.Name, subcategory.Name, trashed);

		// Act
		Func<Task> delete = () => new SubcategoryRepository(Factory()).DeleteAsync([subcategory.Id], CancellationToken.None);

		// Assert
		ResourceInUseException rejection = (await delete.Should().ThrowAsync<ResourceInUseException>()).Which;
		rejection.Status.Should().Be(409);
		rejection.Message.Should().Be("Cannot delete — 1 receipt item(s) use this subcategory");
		rejection.Extensions["receiptItemCount"].Should().Be(1);
		JsonElement affected = JsonSerializer.SerializeToElement(rejection.Extensions["affectedReceipts"]);
		affected.GetArrayLength().Should().Be(1);
		affected[0].GetProperty("id").GetGuid().Should().Be(receipt.Id);
		affected[0].GetProperty("date").GetString().Should().Be(receipt.Date.ToString("yyyy-MM-dd"));
		affected[0].GetProperty("location").GetString().Should().Be(receipt.Location);
		affected[0].GetProperty("isDeleted").GetBoolean().Should().Be(trashed);
		await AssertTaxonomyUntouchedAsync(category.Id, subcategory.Id);
	}

	// ── Concurrency: the guard re-counts after the lock is granted ───────

	[Fact]
	public async Task CardDelete_WaitsForAHeldCardRowLock_ThenSeesTheTransactionCommittedUnderIt()
	{
		// Arrange
		(_, CardEntity card) = await SeedCardAsync();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		await SeedAsync(context => context.Receipts.Add(receipt));
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? delete = null;
		try
		{
			await LockRowAsync(holder, "library", "Cards", card.Id, deadline.Token);

			// Act
			delete = new CardRepository(Factory()).DeleteAsync(card.Id, deadline.Token);
			await AssertBlockedByAsync(holder, delete, deadline.Token);

			holder.Transactions.Add(TransactionEntityGenerator.Generate(receipt.Id, cardId: card.Id));
			await holder.SaveChangesAsync(deadline.Token);
			await held.CommitAsync(deadline.Token);

			// Assert
			ResourceInUseException rejection = (await delete.Awaiting(task => task.WaitAsync(deadline.Token))
				.Should().ThrowAsync<ResourceInUseException>()).Which;
			rejection.Extensions.Should().BeEquivalentTo(new Dictionary<string, object?> { ["transactionCount"] = 1 });
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(delete);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Cards.AnyAsync(row => row.Id == card.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task CategoryDelete_WaitsForAHeldCategoryRowLock_ThenSeesTheReceiptItemCommittedUnderIt()
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTaxonomyAsync();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		await SeedAsync(context => context.Receipts.Add(receipt));
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? delete = null;
		try
		{
			await LockRowAsync(holder, "library", "Categories", category.Id, deadline.Token);

			// Act
			delete = new CategoryRepository(Factory()).DeleteAsync([category.Id], deadline.Token);
			await AssertBlockedByAsync(holder, delete, deadline.Token);

			holder.ReceiptItems.Add(ReceiptItem(receipt.Id, category.Name, subcategory: null));
			await holder.SaveChangesAsync(deadline.Token);
			await held.CommitAsync(deadline.Token);

			// Assert
			ResourceInUseException rejection = (await delete.Awaiting(task => task.WaitAsync(deadline.Token))
				.Should().ThrowAsync<ResourceInUseException>()).Which;
			rejection.Extensions.Should().BeEquivalentTo(new Dictionary<string, object?> { ["receiptItemCount"] = 1 });
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(delete);
		}

		await AssertTaxonomyUntouchedAsync(category.Id, subcategory.Id);
	}

	[Fact]
	public async Task SubcategoryDelete_WaitsForAHeldSubcategoryRowLock_ThenSeesTheReceiptItemCommittedUnderIt()
	{
		// Arrange
		(CategoryEntity category, SubcategoryEntity subcategory) = await SeedTaxonomyAsync();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		await SeedAsync(context => context.Receipts.Add(receipt));
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? delete = null;
		try
		{
			await LockRowAsync(holder, "library", "Subcategories", subcategory.Id, deadline.Token);

			// Act
			delete = new SubcategoryRepository(Factory()).DeleteAsync([subcategory.Id], deadline.Token);
			await AssertBlockedByAsync(holder, delete, deadline.Token);

			holder.ReceiptItems.Add(ReceiptItem(receipt.Id, category.Name, subcategory.Name));
			await holder.SaveChangesAsync(deadline.Token);
			await held.CommitAsync(deadline.Token);

			// Assert
			ResourceInUseException rejection = (await delete.Awaiting(task => task.WaitAsync(deadline.Token))
				.Should().ThrowAsync<ResourceInUseException>()).Which;
			rejection.Extensions["receiptItemCount"].Should().Be(1);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(delete);
		}

		await AssertTaxonomyUntouchedAsync(category.Id, subcategory.Id);
	}

	// ── Helpers ──────────────────────────────────────────────────────────

	private FixtureDbContextFactory Factory() => new(fixture);

	private async Task SeedAsync(Action<ApplicationDbContext> add)
	{
		await using ApplicationDbContext seed = fixture.CreateDbContext();
		add(seed);
		await seed.SaveChangesAsync();
	}

	private async Task<(AccountEntity Account, CardEntity Card)> SeedCardAsync()
	{
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.AccountId = account.Id;
		await SeedAsync(context =>
		{
			context.Accounts.Add(account);
			context.Cards.Add(card);
		});
		return (account, card);
	}

	private async Task SeedTransactionAsync(Guid cardId, bool trashed)
	{
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, cardId: cardId);
		await SeedAsync(context =>
		{
			context.Receipts.Add(receipt);
			context.Transactions.Add(transaction);
		});
		if (trashed)
		{
			await using ApplicationDbContext trash = fixture.CreateDbContext();
			trash.Transactions.Remove(await trash.Transactions.SingleAsync(row => row.Id == transaction.Id));
			await trash.SaveChangesAsync();
			(await trash.Transactions.IgnoreQueryFilters().SingleAsync(row => row.Id == transaction.Id))
				.DeletedAt.Should().NotBeNull("the reference must be trashed, not removed");
		}
	}

	private async Task<(CategoryEntity Category, SubcategoryEntity Subcategory)> SeedTaxonomyAsync()
	{
		CategoryEntity category = CategoryEntityGenerator.Generate();
		SubcategoryEntity subcategory = SubcategoryEntityGenerator.Generate();
		subcategory.CategoryId = category.Id;
		await SeedAsync(context =>
		{
			context.Categories.Add(category);
			context.Subcategories.Add(subcategory);
		});
		return (category, subcategory);
	}

	private async Task<ReceiptEntity> SeedReceiptItemAsync(string category, string? subcategory, bool trashed)
	{
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		ReceiptItemEntity item = ReceiptItem(receipt.Id, category, subcategory);
		await SeedAsync(context =>
		{
			context.Receipts.Add(receipt);
			context.ReceiptItems.Add(item);
		});
		if (trashed)
		{
			// Trash the whole receipt so the sample reports it as deleted.
			await using ApplicationDbContext trash = fixture.CreateDbContext();
			await trash.ReceiptItems.LoadAsync();
			trash.Receipts.Remove(await trash.Receipts.SingleAsync(row => row.Id == receipt.Id));
			await trash.SaveChangesAsync();
			(await trash.ReceiptItems.IgnoreQueryFilters().SingleAsync(row => row.Id == item.Id))
				.DeletedAt.Should().NotBeNull("the reference must be trashed, not removed");
		}
		return receipt;
	}

	private static ReceiptItemEntity ReceiptItem(Guid receiptId, string category, string? subcategory)
	{
		ReceiptItemEntity item = ReceiptItemEntityGenerator.Generate(receiptId, subcategory: subcategory);
		item.Category = category;
		return item;
	}

	private async Task AssertTaxonomyUntouchedAsync(Guid categoryId, Guid subcategoryId)
	{
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Categories.IgnoreQueryFilters().SingleAsync(row => row.Id == categoryId)).DeletedAt.Should().BeNull();
		(await verify.Subcategories.IgnoreQueryFilters().SingleAsync(row => row.Id == subcategoryId)).DeletedAt.Should().BeNull();
	}

	private static async Task LockRowAsync(ApplicationDbContext holder, string schema, string table, Guid id, CancellationToken cancellationToken)
	{
		NpgsqlConnection connection = (NpgsqlConnection)holder.Database.GetDbConnection();
		await using NpgsqlCommand rowLock = new($"SELECT 1 FROM {schema}.\"{table}\" WHERE \"Id\" = @id FOR UPDATE", connection,
			(NpgsqlTransaction)holder.Database.CurrentTransaction!.GetDbTransaction());
		rowLock.Parameters.AddWithValue("id", id);
		(await rowLock.ExecuteScalarAsync(cancellationToken)).Should().Be(1, "the held row must exist to be locked");
	}

	/// <summary>
	/// Polls until a session is blocked by the holder, failing fast if the operation finishes first,
	/// then checks the operation is still waiting a while later.
	/// </summary>
	private async Task AssertBlockedByAsync(ApplicationDbContext holder, Task operation, CancellationToken cancellationToken)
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
				throw new InvalidOperationException("The delete completed without waiting for the held row lock.");
			}
			await Task.Delay(20, cancellationToken);
		}

		await Task.Delay(StillBlocked, cancellationToken);
		operation.IsCompleted.Should().BeFalse("the delete waits for the held row lock");
	}

	/// <summary>Observes a delete left running when an assertion failed, so it cannot outlive the test.</summary>
	private static async Task DrainAsync(Task? operation)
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
