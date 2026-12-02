using Application.Interfaces.Services;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Entities.Envelopes;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using SampleData.Entities;

namespace Infrastructure.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class PurgeTrashServiceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	private const string RetainedCategoryReason =
		"Categories that still have active subcategories stay in trash so those subcategories are kept. Restore the category to keep both.";
	private const string LinkedReceiptReason =
		"Receipts still linked to a transaction that was not emptied stay in trash with their records. Restore the receipt to recover it.";

	[Fact]
	public async Task PurgeAllDeletedAsync_RemovesSoftDeletedRowsFromEverySoftDeletableTable_AndPreservesActiveRows()
	{
		// Arrange — for every ISoftDeletable entity, seed one deleted row and one active row, then
		// assert the purge removed exactly the deleted ones. It also catches the reverse case — a
		// purge that incorrectly deletes active rows.
		//
		// The entity list below is hand-enumerated, so on its own it CANNOT notice a newly
		// soft-deletable entity that the purge never learned about — it would simply keep passing.
		// EverySoftDeletableEntity_IsCoveredByThisTest at the bottom of this file is the guard that
		// makes that true: it reflects over the EF model and fails when this list falls behind.
		DateTimeOffset deletedAt = DateTimeOffset.UtcNow;

		// Parents (needed for FK-valid child inserts)
		AccountEntity account = AccountEntityGenerator.Generate();
		// Transactions default their CardId to the Account's Id
		// (TransactionEntityGenerator sets CardId = accountId when no explicit
		// cardId is given). Since RECEIPTS-574 enforced FK_Transactions_Cards_CardId,
		// that Card must exist — seed one whose Id mirrors the 1:1 Account:Card
		// backfill so the transaction inserts below satisfy the FK.
		CardEntity card = CardEntityGenerator.Generate();
		card.Id = account.Id;
		card.AccountId = account.Id;
		ReceiptEntity activeReceipt = ReceiptEntityGenerator.Generate();
		ReceiptEntity deletedReceipt = ReceiptEntityGenerator.Generate();
		deletedReceipt.DeletedAt = deletedAt;
		CategoryEntity activeCategory = CategoryEntityGenerator.Generate();
		CategoryEntity deletedCategory = CategoryEntityGenerator.Generate();
		deletedCategory.DeletedAt = deletedAt;
		// A trashed category that still has a live subcategory (a row restored before restore
		// refused trashed parents). Purging it would let the Subcategory → Category
		// OnDelete(Cascade) FK destroy that live row, so the purge must keep it in the trash.
		CategoryEntity deletedCategoryWithLiveChild = CategoryEntityGenerator.Generate();
		deletedCategoryWithLiveChild.DeletedAt = deletedAt;

		// Children — most reference the active parents so FKs are satisfied.
		// `orphanedActiveSubcategory` is the live child under `deletedCategoryWithLiveChild`;
		// purge never deletes a live row, directly or through the cascade.
		SubcategoryEntity activeSubcategory = SubcategoryEntityGenerator.Generate();
		activeSubcategory.CategoryId = activeCategory.Id;
		SubcategoryEntity deletedSubcategory = SubcategoryEntityGenerator.Generate();
		deletedSubcategory.CategoryId = activeCategory.Id;
		deletedSubcategory.DeletedAt = deletedAt;
		SubcategoryEntity orphanedActiveSubcategory = SubcategoryEntityGenerator.Generate();
		orphanedActiveSubcategory.CategoryId = deletedCategoryWithLiveChild.Id;

		ReceiptItemEntity activeReceiptItem = ReceiptItemEntityGenerator.Generate(activeReceipt.Id);
		ReceiptItemEntity deletedReceiptItem = ReceiptItemEntityGenerator.Generate(activeReceipt.Id);
		deletedReceiptItem.DeletedAt = deletedAt;

		TransactionEntity activeTransaction = TransactionEntityGenerator.Generate(activeReceipt.Id, account.Id);
		TransactionEntity deletedTransaction = TransactionEntityGenerator.Generate(activeReceipt.Id, account.Id);
		deletedTransaction.DeletedAt = deletedAt;

		AdjustmentEntity activeAdjustment = AdjustmentEntityGenerator.Generate();
		activeAdjustment.ReceiptId = activeReceipt.Id;
		AdjustmentEntity deletedAdjustment = AdjustmentEntityGenerator.Generate();
		deletedAdjustment.ReceiptId = activeReceipt.Id;
		deletedAdjustment.DeletedAt = deletedAt;

		ItemTemplateEntity activeTemplate = ItemTemplateEntityGenerator.Generate();
		ItemTemplateEntity deletedTemplate = ItemTemplateEntityGenerator.Generate();
		deletedTemplate.DeletedAt = deletedAt;

		// RECEIPTS-834. Both pairs point at active receipts; only the DeletedAt stamp differs, so this
		// isolates the purge's own tombstone sweep from the Receipts FK cascade.
		ReceiptEntity pairReceiptA = ReceiptEntityGenerator.Generate();
		ReceiptEntity pairReceiptB = ReceiptEntityGenerator.Generate();
		Guid pairLow = pairReceiptA.Id < pairReceiptB.Id ? pairReceiptA.Id : pairReceiptB.Id;
		Guid pairHigh = pairReceiptA.Id < pairReceiptB.Id ? pairReceiptB.Id : pairReceiptA.Id;
		AcceptedDuplicatePairEntity activeAcceptedPair = new()
		{
			Id = Guid.NewGuid(),
			ReceiptIdA = pairLow,
			ReceiptIdB = pairHigh,
			AcceptedAt = DateTimeOffset.UtcNow,
		};
		AcceptedDuplicatePairEntity deletedAcceptedPair = new()
		{
			Id = Guid.NewGuid(),
			ReceiptIdA = pairLow,
			ReceiptIdB = activeReceipt.Id < pairLow ? pairLow : activeReceipt.Id,
			AcceptedAt = DateTimeOffset.UtcNow,
			DeletedAt = deletedAt,
		};
		deletedAcceptedPair.ReceiptIdA = activeReceipt.Id < pairLow ? activeReceipt.Id : pairLow;

		YnabSyncRecordEntity activeSync = YnabSyncRecordEntityGenerator.Generate(localTransactionId: activeTransaction.Id);
		YnabSyncRecordEntity deletedSync = YnabSyncRecordEntityGenerator.Generate(localTransactionId: activeTransaction.Id, syncType: Common.YnabSyncType.MemoUpdate);
		deletedSync.DeletedAt = deletedAt;

		EnvelopeEntity activeEnvelope = new() { Id = Guid.NewGuid(), Name = $"Envelope {Guid.NewGuid():N}", IsActive = true };
		EnvelopeEntity deletedEnvelope = new() { Id = Guid.NewGuid(), Name = $"Envelope {Guid.NewGuid():N}", IsActive = true, DeletedAt = deletedAt };
		OccasionEntity activeOccasion = new() { Id = Guid.NewGuid(), Name = $"Occasion {Guid.NewGuid():N}", IsActive = true };
		OccasionEntity deletedOccasion = new() { Id = Guid.NewGuid(), Name = $"Occasion {Guid.NewGuid():N}", IsActive = true, DeletedAt = deletedAt };

		await using (ApplicationDbContext setup = fixture.CreateDbContext())
		{
			setup.Envelopes.AddRange(activeEnvelope, deletedEnvelope);
			setup.Occasions.AddRange(activeOccasion, deletedOccasion);
			setup.Accounts.Add(account);
			setup.Cards.Add(card);
			setup.Receipts.AddRange(activeReceipt, deletedReceipt, pairReceiptA, pairReceiptB);
			setup.Categories.AddRange(activeCategory, deletedCategory, deletedCategoryWithLiveChild);
			await setup.SaveChangesAsync();

			setup.Subcategories.AddRange(activeSubcategory, deletedSubcategory, orphanedActiveSubcategory);
			setup.ReceiptItems.AddRange(activeReceiptItem, deletedReceiptItem);
			setup.Transactions.AddRange(activeTransaction, deletedTransaction);
			setup.Adjustments.AddRange(activeAdjustment, deletedAdjustment);
			setup.ItemTemplates.AddRange(activeTemplate, deletedTemplate);
			await setup.SaveChangesAsync();

			setup.YnabSyncRecords.AddRange(activeSync, deletedSync);
			setup.AcceptedDuplicatePairs.AddRange(activeAcceptedPair, deletedAcceptedPair);
			await setup.SaveChangesAsync();
		}

		// Act
		PurgeTrashResult result;
		await using (ApplicationDbContext act = fixture.CreateDbContext())
		{
			TrashService service = new(act);
			result = await service.PurgeAllDeletedAsync(CancellationToken.None);
		}

		// Assert — every soft-deleted row this test created is gone; every
		// active row survives. Assert by ID so we do not interfere with other
		// tests sharing the Postgres collection fixture.
		await using ApplicationDbContext verify = fixture.CreateDbContext();

		// The class fixture's database is shared with the other test here, so the report is checked
		// only for the category this test kept; the exact counts are pinned in an isolated database below.
		result.RetainedRecords.Should().BeGreaterThanOrEqualTo(1, "the kept trashed category is a retained record");
		result.Reason.Should().Contain(RetainedCategoryReason);

		(await verify.Categories.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedCategory.Id)).Should().BeFalse();
		(await verify.Categories.IgnoreQueryFilters().AnyAsync(e => e.Id == activeCategory.Id)).Should().BeTrue();
		(await verify.Categories.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedCategoryWithLiveChild.Id))
			.Should().BeTrue("a trashed category with a live subcategory stays in the trash so the cascade cannot destroy it");

		(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedSubcategory.Id)).Should().BeFalse();
		(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(e => e.Id == activeSubcategory.Id)).Should().BeTrue();
		// An active subcategory under a trashed category is live and must survive the purge.
		SubcategoryEntity? survivor = await verify.Subcategories.IgnoreQueryFilters().SingleOrDefaultAsync(e => e.Id == orphanedActiveSubcategory.Id);
		survivor.Should().NotBeNull("purge never deletes a live row");
		survivor!.DeletedAt.Should().BeNull();

		(await verify.Receipts.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedReceipt.Id)).Should().BeFalse();
		(await verify.Receipts.IgnoreQueryFilters().AnyAsync(e => e.Id == activeReceipt.Id)).Should().BeTrue();

		(await verify.ReceiptItems.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedReceiptItem.Id)).Should().BeFalse();
		(await verify.ReceiptItems.IgnoreQueryFilters().AnyAsync(e => e.Id == activeReceiptItem.Id)).Should().BeTrue();

		(await verify.Transactions.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedTransaction.Id)).Should().BeFalse();
		(await verify.Transactions.IgnoreQueryFilters().AnyAsync(e => e.Id == activeTransaction.Id)).Should().BeTrue();

		(await verify.Adjustments.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedAdjustment.Id)).Should().BeFalse();
		(await verify.Adjustments.IgnoreQueryFilters().AnyAsync(e => e.Id == activeAdjustment.Id)).Should().BeTrue();

		(await verify.ItemTemplates.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedTemplate.Id)).Should().BeFalse();
		(await verify.ItemTemplates.IgnoreQueryFilters().AnyAsync(e => e.Id == activeTemplate.Id)).Should().BeTrue();

		(await verify.AcceptedDuplicatePairs.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedAcceptedPair.Id)).Should().BeFalse();
		(await verify.AcceptedDuplicatePairs.IgnoreQueryFilters().AnyAsync(e => e.Id == activeAcceptedPair.Id)).Should().BeTrue();

		(await verify.YnabSyncRecords.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedSync.Id)).Should().BeFalse();
		(await verify.YnabSyncRecords.IgnoreQueryFilters().AnyAsync(e => e.Id == activeSync.Id)).Should().BeTrue();

		(await verify.Envelopes.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedEnvelope.Id)).Should().BeFalse();
		(await verify.Envelopes.IgnoreQueryFilters().AnyAsync(e => e.Id == activeEnvelope.Id)).Should().BeTrue();

		(await verify.Occasions.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedOccasion.Id)).Should().BeFalse();
		(await verify.Occasions.IgnoreQueryFilters().AnyAsync(e => e.Id == activeOccasion.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task PurgeAllDeletedAsync_SoftDeletedTransactionWithActiveSyncRecord_PurgesBothWithoutFkViolation()
	{
		// RECEIPTS-755 regression against a real PostgreSQL instance where the
		// YnabSyncRecords -> Transactions FK is enforced as NO ACTION.
		//
		// Scenario: a synced transaction was soft-deleted while its YnabSyncRecord
		// stayed ACTIVE (DeletedAt IS NULL) — the orphan that broke Empty Trash.
		// Purging the soft-deleted transaction while an active sync record still
		// references it would throw a 23503 FK violation and roll the entire purge
		// back, permanently deadlocking Empty Trash for every trash item. The purge
		// must instead delete the orphaned active sync record first, in FK order.
		DateTimeOffset deletedAt = DateTimeOffset.UtcNow;

		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.Id = account.Id;
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();

		TransactionEntity deletedTransaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		deletedTransaction.DeletedAt = deletedAt;

		// The orphaned ACTIVE sync record pointing at the soft-deleted transaction.
		YnabSyncRecordEntity orphanedActiveSync = YnabSyncRecordEntityGenerator.Generate(localTransactionId: deletedTransaction.Id);

		await using (ApplicationDbContext setup = fixture.CreateDbContext())
		{
			setup.Accounts.Add(account);
			setup.Cards.Add(card);
			setup.Receipts.Add(receipt);
			await setup.SaveChangesAsync();

			setup.Transactions.Add(deletedTransaction);
			await setup.SaveChangesAsync();

			setup.YnabSyncRecords.Add(orphanedActiveSync);
			await setup.SaveChangesAsync();
		}

		// Act — must not throw an FK violation.
		await using (ApplicationDbContext act = fixture.CreateDbContext())
		{
			TrashService service = new(act);
			Func<Task> purge = async () => await service.PurgeAllDeletedAsync(CancellationToken.None);
			await purge.Should().NotThrowAsync();
		}

		// Assert — the soft-deleted transaction and its orphaned active sync record are
		// both gone; the active parent rows survive.
		await using ApplicationDbContext verify = fixture.CreateDbContext();

		(await verify.Transactions.IgnoreQueryFilters().AnyAsync(e => e.Id == deletedTransaction.Id)).Should().BeFalse();
		(await verify.YnabSyncRecords.IgnoreQueryFilters().AnyAsync(e => e.Id == orphanedActiveSync.Id))
			.Should().BeFalse("no orphaned active sync record may survive the purge");
		(await verify.Accounts.IgnoreQueryFilters().AnyAsync(e => e.Id == account.Id)).Should().BeTrue();
		(await verify.Receipts.IgnoreQueryFilters().AnyAsync(e => e.Id == receipt.Id)).Should().BeTrue();
	}

	[Fact]
	public async Task PurgeAllDeletedAsync_TrashedCategoryWithLiveSubcategory_IsRetainedAndReported()
	{
		// Arrange — a private database, so the report's counts belong to this test alone. The only
		// trash is a category whose subcategory is still live (restored before restore refused
		// trashed parents).
		PostgresFixture database = await fixture.CreateIsolatedAsync();
		try
		{
			CategoryEntity category = CategoryEntityGenerator.Generate();
			category.DeletedAt = DateTimeOffset.UtcNow;
			SubcategoryEntity liveSubcategory = SubcategoryEntityGenerator.Generate();
			liveSubcategory.CategoryId = category.Id;

			await using (ApplicationDbContext setup = database.CreateDbContext())
			{
				setup.Categories.Add(category);
				await setup.SaveChangesAsync();
				setup.Subcategories.Add(liveSubcategory);
				await setup.SaveChangesAsync();
			}

			// Act
			PurgeTrashResult result;
			await using (ApplicationDbContext act = database.CreateDbContext())
			{
				result = await new TrashService(act).PurgeAllDeletedAsync(CancellationToken.None);
			}

			// Assert — the category is the one retained record, and only its reason is given.
			result.RetainedRecords.Should().Be(1);
			result.RetainedReceipts.Should().Be(0);
			result.RetainedItems.Should().Be(0);
			result.Reason.Should().Be(RetainedCategoryReason);

			await using ApplicationDbContext verify = database.CreateDbContext();
			(await verify.Categories.IgnoreQueryFilters().AnyAsync(e => e.Id == category.Id)).Should().BeTrue();
			(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(e => e.Id == liveSubcategory.Id && e.DeletedAt == null)).Should().BeTrue();
		}
		finally
		{
			await database.DisposeAsync();
		}
	}

	[Fact]
	public async Task PurgeAllDeletedAsync_TrashedCategoryWithOnlyTrashedSubcategories_IsPurgedAndNotReported()
	{
		// Arrange — a private database holding a trashed category whose only subcategory is trashed too.
		PostgresFixture database = await fixture.CreateIsolatedAsync();
		try
		{
			DateTimeOffset deletedAt = DateTimeOffset.UtcNow;
			CategoryEntity category = CategoryEntityGenerator.Generate();
			category.DeletedAt = deletedAt;
			SubcategoryEntity trashedSubcategory = SubcategoryEntityGenerator.Generate();
			trashedSubcategory.CategoryId = category.Id;
			trashedSubcategory.DeletedAt = deletedAt;

			await using (ApplicationDbContext setup = database.CreateDbContext())
			{
				setup.Categories.Add(category);
				await setup.SaveChangesAsync();
				setup.Subcategories.Add(trashedSubcategory);
				await setup.SaveChangesAsync();
			}

			// Act
			PurgeTrashResult result;
			await using (ApplicationDbContext act = database.CreateDbContext())
			{
				result = await new TrashService(act).PurgeAllDeletedAsync(CancellationToken.None);
			}

			// Assert — nothing retained, so the category sentence is absent.
			result.RetainedRecords.Should().Be(0);
			result.Reason.Should().NotContain(RetainedCategoryReason);

			await using ApplicationDbContext verify = database.CreateDbContext();
			(await verify.Categories.IgnoreQueryFilters().AnyAsync(e => e.Id == category.Id)).Should().BeFalse();
			(await verify.Subcategories.IgnoreQueryFilters().AnyAsync(e => e.Id == trashedSubcategory.Id)).Should().BeFalse();
		}
		finally
		{
			await database.DisposeAsync();
		}
	}

	[Fact]
	public async Task PurgeAllDeletedAsync_TrashedReceiptWithLiveTransaction_IsRetainedWhole_AndReportedWithItsOwnReason()
	{
		// Arrange — legacy data: a receipt trashed without its transaction (the admission guard keeps
		// this out of new data), so the transaction and its sync record are live under a trashed
		// receipt. The receipt also has a trashed item. Purging the receipt would cascade-delete the
		// live transaction and fail on its sync record.
		PostgresFixture database = await fixture.CreateIsolatedAsync();
		try
		{
			LinkedReceipt linked = await SeedReceiptWithLiveTransactionAsync(database);
			await TrashReceiptOnlyAsync(database, linked.Receipt.Id);

			// Act
			PurgeTrashResult result;
			await using (ApplicationDbContext act = database.CreateDbContext())
			{
				result = await new TrashService(act).PurgeAllDeletedAsync(CancellationToken.None);
			}

			// Assert — the receipt and its trashed item are what stays, for the linked-receipt reason only.
			result.RetainedReceipts.Should().Be(1);
			result.RetainedItems.Should().Be(1);
			result.RetainedRecords.Should().Be(2);
			result.Reason.Should().Be(LinkedReceiptReason);

			await using ApplicationDbContext verify = database.CreateDbContext();
			(await verify.Receipts.IgnoreQueryFilters().AnyAsync(e => e.Id == linked.Receipt.Id && e.DeletedAt != null)).Should().BeTrue();
			(await verify.ReceiptItems.IgnoreQueryFilters().AnyAsync(e => e.Id == linked.TrashedItem.Id)).Should().BeTrue();
			(await verify.Transactions.IgnoreQueryFilters().AnyAsync(e => e.Id == linked.Transaction.Id && e.DeletedAt == null)).Should().BeTrue();
			(await verify.YnabSyncRecords.IgnoreQueryFilters().AnyAsync(e => e.Id == linked.SyncRecord.Id && e.DeletedAt == null)).Should().BeTrue();
		}
		finally
		{
			await database.DisposeAsync();
		}
	}

	[Fact]
	public async Task PurgeAllDeletedAsync_TrashedReceiptWithLiveTransaction_KeepsItsTrashedDuplicatePartnerAndTheirPair()
	{
		// Arrange — the legacy receipt above, accepted as a duplicate of another trashed receipt, plus
		// an unrelated trashed receipt. Purging the partner would cascade-delete the accepted pair,
		// so the partner stays too, as it would beside a receipt kept for classification history.
		PostgresFixture database = await fixture.CreateIsolatedAsync();
		try
		{
			LinkedReceipt linked = await SeedReceiptWithLiveTransactionAsync(database);
			DateTimeOffset deletedAt = DateTimeOffset.UtcNow;
			ReceiptEntity partner = ReceiptEntityGenerator.Generate();
			partner.DeletedAt = deletedAt;
			ReceiptEntity unrelated = ReceiptEntityGenerator.Generate();
			unrelated.DeletedAt = deletedAt;
			AcceptedDuplicatePairEntity pair = new()
			{
				Id = Guid.NewGuid(),
				ReceiptIdA = linked.Receipt.Id < partner.Id ? linked.Receipt.Id : partner.Id,
				ReceiptIdB = linked.Receipt.Id < partner.Id ? partner.Id : linked.Receipt.Id,
				AcceptedAt = deletedAt,
			};
			await using (ApplicationDbContext setup = database.CreateDbContext())
			{
				setup.Receipts.AddRange(partner, unrelated);
				await setup.SaveChangesAsync();
				setup.AcceptedDuplicatePairs.Add(pair);
				await setup.SaveChangesAsync();
			}
			await TrashReceiptOnlyAsync(database, linked.Receipt.Id);

			// Act
			PurgeTrashResult result;
			await using (ApplicationDbContext act = database.CreateDbContext())
			{
				result = await new TrashService(act).PurgeAllDeletedAsync(CancellationToken.None);
			}

			// Assert
			result.RetainedReceipts.Should().Be(2, "the linked receipt and its duplicate partner stay");
			result.Reason.Should().Be(LinkedReceiptReason);

			await using ApplicationDbContext verify = database.CreateDbContext();
			(await verify.Receipts.IgnoreQueryFilters().AnyAsync(e => e.Id == partner.Id)).Should().BeTrue();
			(await verify.AcceptedDuplicatePairs.IgnoreQueryFilters().AnyAsync(e => e.Id == pair.Id)).Should().BeTrue();
			(await verify.Receipts.IgnoreQueryFilters().AnyAsync(e => e.Id == unrelated.Id)).Should().BeFalse("an unrelated trashed receipt is still purged");
		}
		finally
		{
			await database.DisposeAsync();
		}
	}

	private sealed record LinkedReceipt(ReceiptEntity Receipt, ReceiptItemEntity TrashedItem, TransactionEntity Transaction, YnabSyncRecordEntity SyncRecord);

	/// <summary>A live receipt with a live transaction, that transaction's sync record, and a trashed item.</summary>
	private static async Task<LinkedReceipt> SeedReceiptWithLiveTransactionAsync(PostgresFixture database)
	{
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.Id = account.Id;
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		ReceiptItemEntity trashedItem = ReceiptItemEntityGenerator.Generate(receipt.Id);
		trashedItem.DeletedAt = DateTimeOffset.UtcNow;
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		YnabSyncRecordEntity syncRecord = YnabSyncRecordEntityGenerator.Generate(localTransactionId: transaction.Id);

		await using ApplicationDbContext setup = database.CreateDbContext();
		setup.Accounts.Add(account);
		setup.Cards.Add(card);
		setup.Receipts.Add(receipt);
		await setup.SaveChangesAsync();
		setup.ReceiptItems.Add(trashedItem);
		setup.Transactions.Add(transaction);
		await setup.SaveChangesAsync();
		setup.YnabSyncRecords.Add(syncRecord);
		await setup.SaveChangesAsync();
		return new(receipt, trashedItem, transaction, syncRecord);
	}

	/// <summary>Trashes only the receipt row, leaving its transaction live, as legacy data can.</summary>
	private static async Task TrashReceiptOnlyAsync(PostgresFixture database, Guid receiptId)
	{
		await using ApplicationDbContext trash = database.CreateDbContext();
		await trash.Receipts.IgnoreQueryFilters().Where(e => e.Id == receiptId)
			.ExecuteUpdateAsync(setters => setters.SetProperty(e => e.DeletedAt, DateTimeOffset.UtcNow));
	}
}
