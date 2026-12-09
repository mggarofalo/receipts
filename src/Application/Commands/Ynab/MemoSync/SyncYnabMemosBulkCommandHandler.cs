using Application.Interfaces.Services;
using Application.Models.Ynab;
using Mediator;

namespace Application.Commands.Ynab.MemoSync;

public class SyncYnabMemosBulkCommandHandler(IYnabMemoSyncService memoSyncService, IYnabRateLimitTracker rateLimitTracker) : IRequestHandler<SyncYnabMemosBulkCommand, List<YnabMemoSyncResult>>
{
	public async ValueTask<List<YnabMemoSyncResult>> Handle(SyncYnabMemosBulkCommand request, CancellationToken cancellationToken)
	{
		// Every YNAB call is checked against the remaining budget as it is made, instead of
		// refusing the whole list up front, so a large history syncs over several presses;
		// already-synced receipts and payments that match nothing cost no call of their own.
		YnabMemoBulkBudget budget = new(
			rateLimitTracker.CanMakeRequests,
			() => YnabRateLimitMessage.WouldBeExceeded(rateLimitTracker.GetStatus()));
		return await memoSyncService.SyncMemosBulkAsync(request.ReceiptIds, budget, cancellationToken);
	}
}
