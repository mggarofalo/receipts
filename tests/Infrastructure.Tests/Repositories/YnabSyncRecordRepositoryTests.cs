using Common;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using SampleData.Entities;

namespace Infrastructure.Tests.Repositories;

public class YnabSyncRecordRepositoryTests
{
	private const string SelectedBudgetId = "budget-selected";
	private const string OtherBudgetId = "budget-other";

	private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = DbContextHelpers.CreateInMemoryContextFactory();

	[Fact]
	public async Task GetTransactionSyncRecordsByReceiptIdsAsync_TransactionWithoutRecords_IsListedWithEmptyRecords()
	{
		// Arrange
		(ReceiptEntity receipt, AccountEntity account) = await CreateParentEntitiesAsync();
		TransactionEntity synced = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		TransactionEntity unsynced = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		YnabSyncRecordEntity record = YnabSyncRecordEntityGenerator.Generate(synced.Id, SelectedBudgetId);
		await SeedAsync([synced, unsynced], [record]);

		YnabSyncRecordRepository repository = new(_contextFactory);

		// Act
		List<ReceiptTransactionSyncRecords> result = await repository.GetTransactionSyncRecordsByReceiptIdsAsync(
			[receipt.Id], SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().HaveCount(2);
		result.Should().AllSatisfy(t => t.ReceiptId.Should().Be(receipt.Id));
		result.Single(t => t.TransactionId == synced.Id).Records.Should().ContainSingle().Which.Id.Should().Be(record.Id);
		result.Single(t => t.TransactionId == unsynced.Id).Records.Should().BeEmpty();
	}

	[Fact]
	public async Task GetTransactionSyncRecordsByReceiptIdsAsync_RecordsFromAnotherBudget_AreExcluded()
	{
		// Arrange
		(ReceiptEntity receipt, AccountEntity account) = await CreateParentEntitiesAsync();
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		YnabSyncRecordEntity selectedRecord = YnabSyncRecordEntityGenerator.Generate(transaction.Id, SelectedBudgetId);
		YnabSyncRecordEntity otherRecord = YnabSyncRecordEntityGenerator.Generate(transaction.Id, OtherBudgetId, YnabSyncType.MemoUpdate);
		await SeedAsync([transaction], [selectedRecord, otherRecord]);

		YnabSyncRecordRepository repository = new(_contextFactory);

		// Act
		List<ReceiptTransactionSyncRecords> result = await repository.GetTransactionSyncRecordsByReceiptIdsAsync(
			[receipt.Id], SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.Records.Should().ContainSingle().Which.Id.Should().Be(selectedRecord.Id);
	}

	[Fact]
	public async Task GetTransactionSyncRecordsByReceiptIdsAsync_OnlyRecordsFromAnotherBudget_ListsTransactionWithEmptyRecords()
	{
		// Arrange
		(ReceiptEntity receipt, AccountEntity account) = await CreateParentEntitiesAsync();
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		YnabSyncRecordEntity otherRecord = YnabSyncRecordEntityGenerator.Generate(transaction.Id, OtherBudgetId);
		await SeedAsync([transaction], [otherRecord]);

		YnabSyncRecordRepository repository = new(_contextFactory);

		// Act
		List<ReceiptTransactionSyncRecords> result = await repository.GetTransactionSyncRecordsByReceiptIdsAsync(
			[receipt.Id], SelectedBudgetId, CancellationToken.None);

		// Assert
		ReceiptTransactionSyncRecords listed = result.Should().ContainSingle().Subject;
		listed.TransactionId.Should().Be(transaction.Id);
		listed.Records.Should().BeEmpty();
	}

	[Fact]
	public async Task GetTransactionSyncRecordsByReceiptIdsAsync_TransactionsOfUnrequestedReceipts_AreExcluded()
	{
		// Arrange
		(ReceiptEntity requested, AccountEntity account) = await CreateParentEntitiesAsync();
		ReceiptEntity unrequested = await CreateReceiptAsync();
		TransactionEntity requestedTransaction = TransactionEntityGenerator.Generate(requested.Id, account.Id);
		TransactionEntity unrequestedTransaction = TransactionEntityGenerator.Generate(unrequested.Id, account.Id);
		await SeedAsync(
			[requestedTransaction, unrequestedTransaction],
			[YnabSyncRecordEntityGenerator.Generate(unrequestedTransaction.Id, SelectedBudgetId)]);

		YnabSyncRecordRepository repository = new(_contextFactory);

		// Act
		List<ReceiptTransactionSyncRecords> result = await repository.GetTransactionSyncRecordsByReceiptIdsAsync(
			[requested.Id], SelectedBudgetId, CancellationToken.None);

		// Assert
		ReceiptTransactionSyncRecords listed = result.Should().ContainSingle().Subject;
		listed.ReceiptId.Should().Be(requested.Id);
		listed.TransactionId.Should().Be(requestedTransaction.Id);
		listed.Records.Should().BeEmpty();
	}

	[Fact]
	public async Task GetTransactionSyncRecordsByReceiptIdsAsync_SoftDeletedTransaction_IsExcluded()
	{
		// Arrange
		(ReceiptEntity receipt, AccountEntity account) = await CreateParentEntitiesAsync();
		TransactionEntity live = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		TransactionEntity deleted = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		deleted.DeletedAt = DateTimeOffset.UtcNow;
		await SeedAsync([live, deleted], []);

		YnabSyncRecordRepository repository = new(_contextFactory);

		// Act
		List<ReceiptTransactionSyncRecords> result = await repository.GetTransactionSyncRecordsByReceiptIdsAsync(
			[receipt.Id], SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.TransactionId.Should().Be(live.Id);
	}

	[Fact]
	public async Task GetTransactionSyncRecordsByReceiptIdsAsync_ReceiptWithoutTransactions_ReturnsEmpty()
	{
		// Arrange
		ReceiptEntity receipt = await CreateReceiptAsync();
		YnabSyncRecordRepository repository = new(_contextFactory);

		// Act
		List<ReceiptTransactionSyncRecords> result = await repository.GetTransactionSyncRecordsByReceiptIdsAsync(
			[receipt.Id], SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().BeEmpty();
	}

	private async Task<(ReceiptEntity receipt, AccountEntity account)> CreateParentEntitiesAsync()
	{
		ReceiptEntity receipt = await CreateReceiptAsync();

		using ApplicationDbContext context = _contextFactory.CreateDbContext();
		AccountEntity account = AccountEntityGenerator.Generate();
		await context.Accounts.AddAsync(account);

		CardEntity card = CardEntityGenerator.Generate();
		card.AccountId = account.Id;
		card.Id = account.Id;
		await context.Cards.AddAsync(card);

		await context.SaveChangesAsync(CancellationToken.None);
		return (receipt, account);
	}

	private async Task<ReceiptEntity> CreateReceiptAsync()
	{
		using ApplicationDbContext context = _contextFactory.CreateDbContext();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		await context.Receipts.AddAsync(receipt);
		await context.SaveChangesAsync(CancellationToken.None);
		return receipt;
	}

	private async Task SeedAsync(List<TransactionEntity> transactions, List<YnabSyncRecordEntity> records)
	{
		using ApplicationDbContext context = _contextFactory.CreateDbContext();
		await context.Transactions.AddRangeAsync(transactions);
		await context.YnabSyncRecords.AddRangeAsync(records);
		await context.SaveChangesAsync(CancellationToken.None);
	}
}
