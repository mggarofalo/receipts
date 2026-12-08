using Application.Interfaces.Services;
using Application.Models.Ynab;
using Mediator;

namespace Application.Commands.Ynab.MemoSync;

public class SyncYnabMemosBulkCommandHandler(IYnabMemoSyncService memoSyncService, IYnabRateLimitTracker rateLimitTracker) : IRequestHandler<SyncYnabMemosBulkCommand, List<YnabMemoSyncResult>>
{
	// Each receipt memo sync may involve: 1 GetTransactionsByDate + N UpdateTransactionMemo calls
	// Conservative estimate: ~3 API calls per receipt
	private const int EstimatedRequestsPerReceipt = 3;

	public async ValueTask<List<YnabMemoSyncResult>> Handle(SyncYnabMemosBulkCommand request, CancellationToken cancellationToken)
	{
		// Admit what the remaining budget covers instead of refusing the whole list, so a large
		// history syncs over several presses; already-synced receipts cost nothing.
		YnabRateLimitStatus status = rateLimitTracker.GetStatus();
		YnabMemoBulkBudget budget = new(
			status.RemainingRequests / EstimatedRequestsPerReceipt,
			YnabRateLimitMessage.WouldBeExceeded(status));
		return await memoSyncService.SyncMemosBulkAsync(request.ReceiptIds, budget, cancellationToken);
	}
}
