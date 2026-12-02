using Application.Interfaces.Services;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

public class TrashService(ApplicationDbContext context) : ITrashService
{
	public async Task<PurgeTrashResult> PurgeAllDeletedAsync(CancellationToken cancellationToken)
	{
		await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);

		await Infrastructure.Utilities.NormalizationWriteGuard.AcquireWriteGateAsync(context, cancellationToken);
		// History protects the entire aggregate, including previously trashed siblings.
		Guid[] historyReceiptIds = await ExpandWithDuplicatePartnersAsync(await context.ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(item => context.Classifications.Any(assignment => assignment.ReceiptItemId == item.Id))
			.Select(item => item.ReceiptId).Distinct().ToArrayAsync(cancellationToken), cancellationToken);

		// Delete in FK dependency order (children first)
		// Sync records go with their transaction, so which transactions are trashed is decided from
		// rows read under their locks, taken before any sync record (the order a transaction restore
		// uses). A restore that waits for one of these locks finds the transaction purged; one that
		// commits first leaves it live and keeps its sync records. Without this, a restore committing
		// between the two deletes below brought a transaction back with its sync records gone, so a
		// YNAB push would treat it as never pushed.
		List<Guid> candidateTransactionIds = await context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(t => t.DeletedAt != null && !historyReceiptIds.Contains(t.ReceiptId))
			.Select(t => t.Id).ToListAsync(cancellationToken);
		await Infrastructure.Utilities.RowLock.ForUpdateAsync<Infrastructure.Entities.Core.TransactionEntity>(context, candidateTransactionIds, cancellationToken);
		var lockedTrashedTransactions = await context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(t => candidateTransactionIds.Contains(t.Id) && t.DeletedAt != null)
			.Select(t => new { t.Id, t.ReceiptId }).ToListAsync(cancellationToken);
		Guid[] lockedTrashedTransactionIds = [.. lockedTrashedTransactions.Select(t => t.Id)];

		// A trashed receipt still holding a transaction outside that set (one trashed after the
		// candidates were read, or a live one) stays in the trash whole: the Transactions -> Receipts
		// FK cascades, so purging it would take that transaction too, and the transaction's sync
		// records would then fail the YnabSyncRecords FK and abort the whole purge. Like a receipt kept
		// for history it keeps its trashed children and its duplicate partners, so restoring it later
		// brings it back complete.
		Guid[] linkedReceiptIds = [.. (await ExpandWithDuplicatePartnersAsync(await context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(t => !lockedTrashedTransactionIds.Contains(t.Id) && !historyReceiptIds.Contains(t.ReceiptId)
				&& context.Receipts.IgnoreQueryFilters().Any(r => r.Id == t.ReceiptId && r.DeletedAt != null))
			.Select(t => t.ReceiptId).Distinct().ToArrayAsync(cancellationToken), cancellationToken))
			.Except(historyReceiptIds)];
		Guid[] retainedReceiptIds = [.. historyReceiptIds, .. linkedReceiptIds];
		List<Guid> trashedTransactionIds = [.. lockedTrashedTransactions
			.Where(t => !linkedReceiptIds.Contains(t.ReceiptId)).Select(t => t.Id)];
		IQueryable<Guid> retainedTransactions = context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(row => retainedReceiptIds.Contains(row.ReceiptId)).Select(row => row.Id);

		RetainedCounts history = await CountRetainedAsync(historyReceiptIds, cancellationToken);
		RetainedCounts linked = await CountRetainedAsync(linkedReceiptIds, cancellationToken);

		// Every sync record of a purged transaction, active ones included: the YnabSyncRecords ->
		// Transactions FK is ClientCascade (DB-level NO ACTION), so one left behind would block the
		// Transactions delete below and break Empty Trash for every item (RECEIPTS-755). Otherwise
		// only soft-deleted ones of a transaction that is live as this statement sees it. A
		// transaction trashed after the candidates were read is neither locked nor purged, so its
		// sync records stay with it for a later restore or Empty Trash.
		await context.YnabSyncRecords
			.IgnoreQueryFilters()
			.Where(s => trashedTransactionIds.Contains(s.LocalTransactionId)
				|| (s.DeletedAt != null
					&& !retainedTransactions.Contains(s.LocalTransactionId)
					&& !context.Transactions.IgnoreQueryFilters().Any(t => t.Id == s.LocalTransactionId && t.DeletedAt != null)))
			.ExecuteDeleteAsync(cancellationToken);

		// Un-accepted duplicate pairs (RECEIPTS-834). These are soft-deleted so the un-accept shows up
		// in the audit log, but they are pure annotations — nothing surfaces them in the recycle bin,
		// so without this step the tombstones would accumulate forever. Purged before Receipts because
		// the pair rows are FK children of Receipts.
		await context.AcceptedDuplicatePairs
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.ReceiptIdA) && !retainedReceiptIds.Contains(e.ReceiptIdB))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Adjustments
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.ReceiptId))
			.ExecuteDeleteAsync(cancellationToken);

		await context.ReceiptItems
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.ReceiptId))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Transactions
			.IgnoreQueryFilters()
			.Where(e => trashedTransactionIds.Contains(e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		// The transaction check backs up linkedReceiptIds against a transaction that appeared under a
		// trashed receipt after that list was read, which the receipt admission guard normally refuses.
		await context.Receipts
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null && !retainedReceiptIds.Contains(e.Id)
				&& !context.Transactions.IgnoreQueryFilters().Any(t => t.ReceiptId == e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		await context.ItemTemplates
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null)
			.ExecuteDeleteAsync(cancellationToken);

		// Envelopes and occasions are only soft-deleted while unreferenced; the reference guards keep
		// the Restrict FKs from failing the whole purge should a reference appear after deletion.
		await context.Envelopes
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null
				&& !context.ReceiptItems.IgnoreQueryFilters().Any(item => item.EnvelopeId == e.Id)
				&& !context.Receipts.IgnoreQueryFilters().Any(receipt => receipt.PaidFromEnvelopeId == e.Id)
				&& !context.ItemTypeEnvelopeDefaults.Any(row => row.EnvelopeId == e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Occasions
			.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null
				&& !context.ReceiptItems.IgnoreQueryFilters().Any(item => item.OccasionId == e.Id)
				&& !context.Receipts.IgnoreQueryFilters().Any(receipt => receipt.OccasionId == e.Id))
			.ExecuteDeleteAsync(cancellationToken);

		// Purge never deletes a live row. Restore refuses a subcategory whose category is
		// trashed, but a live subcategory can still sit under a trashed parent (one restored
		// before that guard). The Subcategory → Category FK is OnDelete(Cascade), so purging
		// such a category would destroy it; it stays in the trash instead, where restoring it
		// makes the pair whole again.
		//
		// Lock the trashed categories before touching any subcategory, through the shared helper
		// every category-tree write uses, so Empty Trash takes the same parent-then-child order as a
		// restore or delete: one that arrives mid-purge waits instead of deadlocking. Which ones are
		// still trashed is decided from the rows read under the lock: a category restored while this
		// waited for it is live again and must not be purged.
		List<Guid> candidateCategoryIds = await context.Categories.IgnoreQueryFilters()
			.Where(e => e.DeletedAt != null).Select(e => e.Id).ToListAsync(cancellationToken);
		Dictionary<Guid, Infrastructure.Entities.Core.CategoryEntity> lockedCategories =
			await Infrastructure.Utilities.CategoryLock.ForUpdateAsync(context, candidateCategoryIds, cancellationToken);
		List<Guid> trashedCategoryIds = [.. lockedCategories.Values.Where(e => e.DeletedAt != null).Select(e => e.Id)];
		int retainedCategories = await context.Categories.IgnoreQueryFilters()
			.CountAsync(e => trashedCategoryIds.Contains(e.Id)
				&& context.Subcategories.IgnoreQueryFilters().Any(s => s.CategoryId == e.Id && s.DeletedAt == null), cancellationToken);

		// Only subcategories whose category is live, or is one locked above as trashed. A category
		// trashed by a delete that committed after the candidates were read is not locked and not
		// purged, so its cascade-trashed subcategories stay with it for the next Empty Trash.
		await context.Subcategories
			.IgnoreQueryFilters()
			.Where(s => s.DeletedAt != null
				&& (trashedCategoryIds.Contains(s.CategoryId)
					|| !context.Categories.IgnoreQueryFilters().Any(c => c.Id == s.CategoryId && c.DeletedAt != null)))
			.ExecuteDeleteAsync(cancellationToken);

		await context.Categories
			.IgnoreQueryFilters()
			.Where(e => trashedCategoryIds.Contains(e.Id)
				&& !context.Subcategories.IgnoreQueryFilters().Any(s => s.CategoryId == e.Id && s.DeletedAt == null))
			.ExecuteDeleteAsync(cancellationToken);

		await transaction.CommitAsync(cancellationToken);
		List<string> reasons = [];
		if (history.Records > 0 || (linked.Records == 0 && retainedCategories == 0))
		{
			reasons.Add("Receipts with classification history and their linked records stay in trash to preserve history. They can still be restored.");
		}
		if (linked.Records > 0)
		{
			reasons.Add("Receipts still linked to a transaction that was not emptied stay in trash with their records. Restore the receipt to recover it.");
		}
		if (retainedCategories > 0)
		{
			reasons.Add("Categories that still have active subcategories stay in trash so those subcategories are kept. Restore the category to keep both.");
		}
		return new(history.Receipts + linked.Receipts, history.Items + linked.Items, string.Join(" ", reasons),
			history.Records + linked.Records + retainedCategories);
	}

	// Preserve both ends of duplicate annotations to avoid cascade-erasing retained records.
	private async Task<Guid[]> ExpandWithDuplicatePartnersAsync(Guid[] receiptIds, CancellationToken cancellationToken)
	{
		while (true)
		{
			var pairs = await context.AcceptedDuplicatePairs.IgnoreQueryFilters()
				.Where(pair => receiptIds.Contains(pair.ReceiptIdA) || receiptIds.Contains(pair.ReceiptIdB))
				.Select(pair => new { pair.ReceiptIdA, pair.ReceiptIdB }).ToListAsync(cancellationToken);
			Guid[] expanded = receiptIds.Concat(pairs.SelectMany(pair => new[] { pair.ReceiptIdA, pair.ReceiptIdB })).Distinct().ToArray();
			if (expanded.Length == receiptIds.Length) { return receiptIds; }
			receiptIds = expanded;
		}
	}

	private sealed record RetainedCounts(int Receipts, int Items, int Records);

	/// <summary>Counts the trashed rows Empty Trash leaves behind with the given receipts.</summary>
	private async Task<RetainedCounts> CountRetainedAsync(Guid[] receiptIds, CancellationToken cancellationToken)
	{
		if (receiptIds.Length == 0)
		{
			return new(0, 0, 0);
		}
		IQueryable<Guid> transactions = context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(row => receiptIds.Contains(row.ReceiptId)).Select(row => row.Id);
		int receipts = await context.Receipts.IgnoreQueryFilters()
			.CountAsync(row => row.DeletedAt != null && receiptIds.Contains(row.Id), cancellationToken);
		int items = await context.ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes()
			.CountAsync(row => row.DeletedAt != null && receiptIds.Contains(row.ReceiptId), cancellationToken);
		int records = receipts + items
			+ await context.Adjustments.IgnoreQueryFilters().CountAsync(row => row.DeletedAt != null && receiptIds.Contains(row.ReceiptId), cancellationToken)
			+ await context.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes().CountAsync(row => row.DeletedAt != null && receiptIds.Contains(row.ReceiptId), cancellationToken)
			+ await context.YnabSyncRecords.IgnoreQueryFilters().CountAsync(row => row.DeletedAt != null && transactions.Contains(row.LocalTransactionId), cancellationToken)
			+ await context.AcceptedDuplicatePairs.IgnoreQueryFilters().CountAsync(row => row.DeletedAt != null && (receiptIds.Contains(row.ReceiptIdA) || receiptIds.Contains(row.ReceiptIdB)), cancellationToken);
		return new(receipts, items, records);
	}
}
