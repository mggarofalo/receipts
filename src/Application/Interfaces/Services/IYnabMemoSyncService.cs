using Application.Models.Ynab;

namespace Application.Interfaces.Services;

public interface IYnabMemoSyncService
{
	/// <summary>
	/// Sync YNAB memos for all transactions belonging to a single receipt.
	/// </summary>
	Task<List<YnabMemoSyncResult>> SyncMemosByReceiptAsync(Guid receiptId, CancellationToken cancellationToken);

	/// <summary>
	/// Sync YNAB memos for all transactions across multiple receipts. Receipts whose payments
	/// are all already synced or not in USD are answered without a YNAB call; of the others,
	/// only the first <see cref="YnabMemoBulkBudget.MaxReceiptsNeedingYnab"/> are synced and
	/// each later one gets one failed entry with <see cref="YnabMemoBulkBudget.DeferredError"/>.
	/// </summary>
	Task<List<YnabMemoSyncResult>> SyncMemosBulkAsync(List<Guid> receiptIds, YnabMemoBulkBudget budget, CancellationToken cancellationToken);

	/// <summary>
	/// Resolve an ambiguous match by directly linking a local transaction to a chosen YNAB transaction.
	/// </summary>
	Task<YnabMemoSyncResult> ResolveMemoSyncAsync(Guid localTransactionId, string ynabTransactionId, CancellationToken cancellationToken);
}
