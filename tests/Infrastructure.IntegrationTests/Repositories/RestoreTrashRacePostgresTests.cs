using Common;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Interfaces;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SampleData.Entities;

namespace Infrastructure.IntegrationTests.Repositories;

// Restores of transactions, adjustments, receipt items and item templates racing Empty Trash.
// Each restore takes the write gate Empty Trash holds, then locks and re-reads its row: one queued
// behind Empty Trash reports not found instead of failing on a purged row, and Empty Trash queued
// behind a transaction restore keeps the transaction and its YNAB sync records. Empty Trash also
// meets writers that skip the gate and write while it waits for a transaction's lock.
[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class RestoreTrashRacePostgresTests(PostgresFixture server) : TrashRacePostgresTest(server), IClassFixture<PostgresFixture>
{
	[Fact]
	public async Task TransactionRestore_QueuedBehindEmptyTrash_ReturnsFalse_AndTheTransactionAndItsSyncRecordsArePurged()
	{
		// Arrange
		(TransactionEntity transaction, YnabSyncRecordEntity cascaded, YnabSyncRecordEntity active) = await SeedTrashedTransactionAsync();
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? purge = null;
		Task<CascadeMutationResult>? restore = null;
		try
		{
			await LockRowAsync<TransactionEntity>(holder, transaction.Id, deadline.Token);

			// Act
			purge = PurgeAsync(deadline.Token);
			await AssertBlockedByAsync(holder, purge, deadline.Token);
			restore = RestoreTransactionAsync(transaction.Id, deadline.Token);
			await AssertSessionsBlockedAsync(2, restore, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert
			await purge.WaitAsync(deadline.Token);
			(await restore.WaitAsync(deadline.Token)).EntityChanged.Should().BeFalse("Empty Trash purged the transaction while the restore waited");
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(purge);
			await DrainAsync(restore);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Transactions.IgnoreQueryFilters().AnyAsync(row => row.Id == transaction.Id)).Should().BeFalse();
		(await verify.YnabSyncRecords.IgnoreQueryFilters().AnyAsync(row => row.Id == cascaded.Id || row.Id == active.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task EmptyTrash_QueuedBehindTransactionRestore_KeepsTheTransactionLiveWithItsSyncRecords()
	{
		// Arrange — the transaction carries a sync record trashed with it and an active one. Before
		// the fix Empty Trash deleted both, then lost the transaction itself to the restore, leaving
		// a live transaction a YNAB push would treat as never pushed.
		(TransactionEntity transaction, YnabSyncRecordEntity cascaded, YnabSyncRecordEntity active) = await SeedTrashedTransactionAsync();
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task<CascadeMutationResult>? restore = null;
		Task? purge = null;
		try
		{
			await LockRowAsync<TransactionEntity>(holder, transaction.Id, deadline.Token);

			// Act
			restore = RestoreTransactionAsync(transaction.Id, deadline.Token);
			await AssertBlockedByAsync(holder, restore, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertSessionsBlockedAsync(2, purge, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert
			(await restore.WaitAsync(deadline.Token)).EntityChanged.Should().BeTrue();
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(restore);
			await DrainAsync(purge);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		TransactionEntity? stored = await verify.Transactions.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == transaction.Id);
		stored.Should().NotBeNull("Empty Trash must not purge a transaction restored while it waited");
		stored!.DeletedAt.Should().BeNull();
		List<YnabSyncRecordEntity> syncRecords = await verify.YnabSyncRecords.IgnoreQueryFilters()
			.Where(row => row.LocalTransactionId == transaction.Id).ToListAsync();
		syncRecords.Select(row => row.Id).Should().BeEquivalentTo([cascaded.Id, active.Id], "a live transaction keeps its YNAB sync history");
		syncRecords.Should().OnlyContain(row => row.DeletedAt == null, "the restore revived the sync record trashed with the transaction");
	}

	[Fact]
	public async Task EmptyTrash_WhenATransactionIsTrashedWhileItWaits_KeepsThatTransactionsSyncRecords()
	{
		// Arrange — Empty Trash reads its candidates, then waits for a lock on one of them. A
		// transaction trashed meanwhile is not a candidate, so it stays in the trash; its sync
		// records must stay with it, or restoring it later brings back a transaction with no history.
		(TransactionEntity waitedFor, _, _) = await SeedTrashedTransactionAsync();
		(TransactionEntity live, YnabSyncRecordEntity liveSync) = await SeedLiveTransactionAsync(waitedFor.ReceiptId, waitedFor.CardId);
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? purge = null;
		try
		{
			await LockRowAsync<TransactionEntity>(holder, waitedFor.Id, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertBlockedByAsync(holder, purge, deadline.Token);

			// Act
			await new TransactionRepository(Factory()).DeleteAsync([live.Id], deadline.Token).WaitAsync(deadline.Token);
			await held.RollbackAsync(deadline.Token);
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(purge);
		}

		// Assert
		await using (ApplicationDbContext verify = fixture.CreateDbContext())
		{
			(await verify.Transactions.IgnoreQueryFilters().AnyAsync(row => row.Id == waitedFor.Id)).Should().BeFalse();
			YnabSyncRecordEntity? kept = await verify.YnabSyncRecords.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == liveSync.Id);
			kept.Should().NotBeNull("the transaction trashed mid-purge was not purged, so its sync record stays with it");
			kept!.CascadeDeletedByParentId.Should().Be(live.Id);
		}

		CascadeMutationResult restored = await RestoreTransactionAsync(live.Id, CancellationToken.None);
		restored.EntityChanged.Should().BeTrue();
		restored.YnabSyncRecordsChanged.Should().Be(1, "restoring the transaction revives its sync record");
	}

	[Fact]
	public async Task EmptyTrash_WhenAnUngatedWriterHoldingTheLockRevivesTheTransaction_KeepsItAndItsSyncRecords()
	{
		// Arrange — the session holding the transaction's row lock never takes the write gate, so
		// unlike a restore it is not held back by Empty Trash: it revives the transaction and its
		// trashed sync record and commits while Empty Trash waits for that lock. Empty Trash decides
		// from the row it re-reads under the lock, so it finds the transaction live and leaves it whole.
		(TransactionEntity transaction, YnabSyncRecordEntity cascaded, YnabSyncRecordEntity active) = await SeedTrashedTransactionAsync();
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? purge = null;
		try
		{
			await LockRowAsync<TransactionEntity>(holder, transaction.Id, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertBlockedByAsync(holder, purge, deadline.Token);

			// Act
			TransactionEntity revived = await holder.Transactions.IgnoreQueryFilters()
				.SingleAsync(row => row.Id == transaction.Id, deadline.Token);
			YnabSyncRecordEntity revivedSync = await holder.YnabSyncRecords.IgnoreQueryFilters()
				.SingleAsync(row => row.Id == cascaded.Id, deadline.Token);
			ClearSoftDelete(revived);
			ClearSoftDelete(revivedSync);
			await holder.SaveChangesAsync(deadline.Token);
			await held.CommitAsync(deadline.Token);
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(purge);
		}

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		TransactionEntity? stored = await verify.Transactions.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == transaction.Id);
		stored.Should().NotBeNull("Empty Trash must not purge a transaction revived while it waited for its lock");
		stored!.DeletedAt.Should().BeNull();
		List<YnabSyncRecordEntity> syncRecords = await verify.YnabSyncRecords.IgnoreQueryFilters()
			.Where(row => row.LocalTransactionId == transaction.Id).ToListAsync();
		syncRecords.Select(row => row.Id).Should().BeEquivalentTo([cascaded.Id, active.Id], "a live transaction keeps its YNAB sync history");
		syncRecords.Should().OnlyContain(row => row.DeletedAt == null);
	}

	[Fact]
	public async Task EmptyTrash_WhenATrashedReceiptsTransactionIsTrashedWhileItWaits_KeepsThatReceiptAndPurgesTheRest()
	{
		// Arrange — a trashed receipt still holding a live transaction with a sync record (the
		// admission guard keeps this out of new data). The transaction is trashed after Empty Trash
		// read its candidates, so it is not purged. Before the fix the receipt was purged anyway: its
		// FK cascade took the transaction, the sync record failed the YnabSyncRecords FK, and the
		// whole Empty Trash rolled back.
		(TransactionEntity waitedFor, _, _) = await SeedTrashedTransactionAsync();
		ReceiptEntity receipt = await SeedReceiptAsync();
		(TransactionEntity late, YnabSyncRecordEntity lateSync) = await SeedLiveTransactionAsync(receipt.Id, waitedFor.CardId);
		ReceiptItemEntity item = ReceiptItemEntityGenerator.Generate(receipt.Id);
		AdjustmentEntity adjustment = AdjustmentEntityGenerator.Generate();
		adjustment.ReceiptId = receipt.Id;
		await SeedAsync(context =>
		{
			context.ReceiptItems.Add(item);
			context.Adjustments.Add(adjustment);
		});
		await using (ApplicationDbContext trash = fixture.CreateDbContext())
		{
			DateTimeOffset trashedAt = DateTimeOffset.UtcNow;
			await trash.Receipts.IgnoreQueryFilters().Where(row => row.Id == receipt.Id)
				.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletedAt, trashedAt));
			await trash.ReceiptItems.IgnoreQueryFilters().Where(row => row.Id == item.Id)
				.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletedAt, trashedAt));
			await trash.Adjustments.IgnoreQueryFilters().Where(row => row.Id == adjustment.Id)
				.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletedAt, trashedAt));
		}
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? purge = null;
		try
		{
			await LockRowAsync<TransactionEntity>(holder, waitedFor.Id, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertBlockedByAsync(holder, purge, deadline.Token);

			// Act
			await new TransactionRepository(Factory()).DeleteAsync([late.Id], deadline.Token).WaitAsync(deadline.Token);
			await held.RollbackAsync(deadline.Token);
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(purge);
		}

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Transactions.IgnoreQueryFilters().AnyAsync(row => row.Id == waitedFor.Id)).Should().BeFalse("the locked candidate is purged");
		ReceiptEntity? keptReceipt = await verify.Receipts.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == receipt.Id);
		keptReceipt.Should().NotBeNull("a receipt whose transaction was not purged stays in the trash");
		keptReceipt!.DeletedAt.Should().NotBeNull();
		TransactionEntity? keptTransaction = await verify.Transactions.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == late.Id);
		keptTransaction.Should().NotBeNull();
		keptTransaction!.DeletedAt.Should().NotBeNull();
		(await verify.YnabSyncRecords.IgnoreQueryFilters().AnyAsync(row => row.Id == lateSync.Id)).Should().BeTrue();
		(await verify.ReceiptItems.IgnoreQueryFilters().AnyAsync(row => row.Id == item.Id)).Should().BeTrue(
			"a receipt kept in the trash keeps its trashed items, so restoring it brings them back");
		(await verify.Adjustments.IgnoreQueryFilters().AnyAsync(row => row.Id == adjustment.Id)).Should().BeTrue(
			"a receipt kept in the trash keeps its trashed adjustments");
	}

	[Fact]
	public async Task AdjustmentRestore_QueuedBehindEmptyTrash_ReturnsFalse()
	{
		// Arrange
		ReceiptEntity receipt = await SeedReceiptAsync();
		AdjustmentEntity adjustment = AdjustmentEntityGenerator.Generate();
		adjustment.ReceiptId = receipt.Id;
		adjustment.DeletedAt = DateTimeOffset.UtcNow;
		await SeedAsync(context => context.Adjustments.Add(adjustment));

		// Act + Assert
		await AssertRestoreQueuedBehindEmptyTrashReturnsFalseAsync<AdjustmentEntity>(adjustment.Id,
			cancellationToken => new AdjustmentRepository(Factory()).RestoreAsync(adjustment.Id, cancellationToken));
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.Adjustments.IgnoreQueryFilters().AnyAsync(row => row.Id == adjustment.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task ReceiptItemRestore_QueuedBehindEmptyTrash_ReturnsFalse()
	{
		// Arrange
		ReceiptEntity receipt = await SeedReceiptAsync();
		ReceiptItemEntity item = ReceiptItemEntityGenerator.Generate(receipt.Id);
		item.DeletedAt = DateTimeOffset.UtcNow;
		await SeedAsync(context => context.ReceiptItems.Add(item));

		// Act + Assert
		await AssertRestoreQueuedBehindEmptyTrashReturnsFalseAsync<ReceiptItemEntity>(item.Id,
			cancellationToken => new ReceiptItemRepository(Factory()).RestoreAsync(item.Id, cancellationToken));
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.ReceiptItems.IgnoreQueryFilters().AnyAsync(row => row.Id == item.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task ItemTemplateRestore_QueuedBehindEmptyTrash_ReturnsFalse()
	{
		// Arrange
		ItemTemplateEntity template = ItemTemplateEntityGenerator.Generate();
		template.DeletedAt = DateTimeOffset.UtcNow;
		await SeedAsync(context => context.ItemTemplates.Add(template));

		// Act + Assert
		await AssertRestoreQueuedBehindEmptyTrashReturnsFalseAsync<ItemTemplateEntity>(template.Id,
			cancellationToken => new ItemTemplateRepository(Factory()).RestoreAsync(template.Id, cancellationToken));
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.ItemTemplates.IgnoreQueryFilters().AnyAsync(row => row.Id == template.Id)).Should().BeFalse();
	}

	[Fact]
	public async Task AdjustmentRestore_AheadOfEmptyTrash_KeepsTheAdjustmentLive()
	{
		// Arrange
		ReceiptEntity receipt = await SeedReceiptAsync();
		AdjustmentEntity adjustment = AdjustmentEntityGenerator.Generate();
		adjustment.ReceiptId = receipt.Id;
		adjustment.DeletedAt = DateTimeOffset.UtcNow;
		await SeedAsync(context => context.Adjustments.Add(adjustment));
		using CancellationTokenSource deadline = new(Deadline);

		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task<bool>? restore = null;
		Task? purge = null;
		try
		{
			await LockRowAsync<AdjustmentEntity>(holder, adjustment.Id, deadline.Token);

			// Act
			restore = new AdjustmentRepository(Factory()).RestoreAsync(adjustment.Id, deadline.Token);
			await AssertBlockedByAsync(holder, restore, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertSessionsBlockedAsync(2, purge, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			// Assert
			(await restore.WaitAsync(deadline.Token)).Should().BeTrue();
			await purge.WaitAsync(deadline.Token);
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(restore);
			await DrainAsync(purge);
		}

		await using ApplicationDbContext verify = fixture.CreateDbContext();
		AdjustmentEntity? stored = await verify.Adjustments.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == adjustment.Id);
		stored.Should().NotBeNull();
		stored!.DeletedAt.Should().BeNull();
	}

	// ── Helpers ──────────────────────────────────────────────────────────

	private Task<CascadeMutationResult> RestoreTransactionAsync(Guid id, CancellationToken cancellationToken)
		=> new TransactionRepository(Factory()).RestoreAsync(id, cancellationToken);

	/// <summary>
	/// Holds the row, lets Empty Trash reach it, queues the restore behind Empty Trash, then
	/// releases: the restore must report not found rather than fail on the purged row.
	/// </summary>
	private async Task AssertRestoreQueuedBehindEmptyTrashReturnsFalseAsync<TEntity>(Guid id, Func<CancellationToken, Task<bool>> restoreAsync)
		where TEntity : class
	{
		using CancellationTokenSource deadline = new(Deadline);
		await using ApplicationDbContext holder = fixture.CreateDbContext();
		IDbContextTransaction held = await holder.Database.BeginTransactionAsync(deadline.Token);
		Task? purge = null;
		Task<bool>? restore = null;
		try
		{
			await LockRowAsync<TEntity>(holder, id, deadline.Token);
			purge = PurgeAsync(deadline.Token);
			await AssertBlockedByAsync(holder, purge, deadline.Token);
			restore = restoreAsync(deadline.Token);
			await AssertSessionsBlockedAsync(2, restore, deadline.Token);
			await held.RollbackAsync(deadline.Token);

			await purge.WaitAsync(deadline.Token);
			(await restore.WaitAsync(deadline.Token)).Should().BeFalse("Empty Trash purged the row while the restore waited");
		}
		finally
		{
			await held.DisposeAsync();
			await DrainAsync(purge);
			await DrainAsync(restore);
		}
	}

	/// <summary>Revives a row the way a backup import's upsert does, without a restore's write gate.</summary>
	private static void ClearSoftDelete(ISoftDeletable row)
	{
		row.DeletedAt = null;
		row.DeletedByUserId = null;
		row.DeletedByApiKeyId = null;
		row.CascadeDeletedByParentId = null;
	}

	private async Task SeedAsync(Action<ApplicationDbContext> add)
	{
		await using ApplicationDbContext seed = fixture.CreateDbContext();
		add(seed);
		await seed.SaveChangesAsync();
	}

	private async Task<ReceiptEntity> SeedReceiptAsync()
	{
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		await SeedAsync(context => context.Receipts.Add(receipt));
		return receipt;
	}

	/// <summary>
	/// A live receipt holding a trashed transaction with two sync records: one trashed with the
	/// transaction (tagged with its id, so a restore revives it) and one still active.
	/// </summary>
	private async Task<(TransactionEntity Transaction, YnabSyncRecordEntity Cascaded, YnabSyncRecordEntity Active)> SeedTrashedTransactionAsync()
	{
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.Id = account.Id;
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		DateTimeOffset deletedAt = DateTimeOffset.UtcNow;
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		transaction.DeletedAt = deletedAt;
		YnabSyncRecordEntity cascaded = YnabSyncRecordEntityGenerator.Generate(localTransactionId: transaction.Id);
		cascaded.DeletedAt = deletedAt;
		cascaded.CascadeDeletedByParentId = transaction.Id;
		YnabSyncRecordEntity active = YnabSyncRecordEntityGenerator.Generate(localTransactionId: transaction.Id, syncType: YnabSyncType.MemoUpdate);

		await using ApplicationDbContext seed = fixture.CreateDbContext();
		seed.Accounts.Add(account);
		seed.Cards.Add(card);
		seed.Receipts.Add(receipt);
		await seed.SaveChangesAsync();
		seed.Transactions.Add(transaction);
		await seed.SaveChangesAsync();
		seed.YnabSyncRecords.AddRange(cascaded, active);
		await seed.SaveChangesAsync();
		return (transaction, cascaded, active);
	}

	private async Task<(TransactionEntity Transaction, YnabSyncRecordEntity SyncRecord)> SeedLiveTransactionAsync(Guid receiptId, Guid cardId)
	{
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receiptId, cardId: cardId);
		YnabSyncRecordEntity syncRecord = YnabSyncRecordEntityGenerator.Generate(localTransactionId: transaction.Id);
		await using ApplicationDbContext seed = fixture.CreateDbContext();
		seed.Transactions.Add(transaction);
		await seed.SaveChangesAsync();
		seed.YnabSyncRecords.Add(syncRecord);
		await seed.SaveChangesAsync();
		return (transaction, syncRecord);
	}
}
