using Application.Interfaces.Services;
using Application.Models.Ynab;
using Mediator;

namespace Application.Commands.Ynab.PushTransactions;

public class BulkPushYnabTransactionsCommandHandler(
	IMediator mediator,
	IYnabRateLimitTracker rateLimitTracker,
	IYnabBudgetSelectionService budgetSelectionService) : IRequestHandler<BulkPushYnabTransactionsCommand, BulkPushYnabTransactionsResult>
{
	// Conservative estimate: each receipt push uses ~2 YNAB API calls
	private const int EstimatedRequestsPerReceipt = 2;

	public async ValueTask<BulkPushYnabTransactionsResult> Handle(BulkPushYnabTransactionsCommand request, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		// A bulk submission is one user operation. Capture its destination once so a
		// concurrent settings change cannot split receipts across YNAB budgets.
		string? budgetId = await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return new BulkPushYnabTransactionsResult(
				[.. request.ReceiptIds.Select(id => new ReceiptPushResult(
					id,
					PushYnabTransactionsResult.Failure("No YNAB budget selected.")))]);
		}

		List<ReceiptPushResult> results = [];

		string? rateLimitError = null;
		foreach (Guid receiptId in request.ReceiptIds)
		{
			cancellationToken.ThrowIfCancellationRequested();
			// Checked per receipt, not for the whole list up front, so a list larger than the
			// remaining budget pushes what fits; pushing again later continues, since receipts
			// already in YNAB cost no request. Once short, every later receipt is refused too.
			if (rateLimitError is null && !rateLimitTracker.CanMakeRequests(EstimatedRequestsPerReceipt))
			{
				rateLimitError = YnabRateLimitMessage.WouldBeExceeded(rateLimitTracker.GetStatus());
			}
			if (rateLimitError is not null)
			{
				results.Add(new ReceiptPushResult(receiptId, PushYnabTransactionsResult.Failure(rateLimitError)));
				continue;
			}

			try
			{
				PushYnabTransactionsResult result = await mediator.Send(
					new PushYnabTransactionsCommand(receiptId, budgetId), cancellationToken);
				results.Add(new ReceiptPushResult(receiptId, result));
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				PushYnabTransactionsResult failureResult = new(false, [], Error: $"Unexpected error: {ex.Message}");
				results.Add(new ReceiptPushResult(receiptId, failureResult));
			}
		}

		// A push can record an uncertain remote outcome before returning after cancellation.
		cancellationToken.ThrowIfCancellationRequested();
		return new BulkPushYnabTransactionsResult(results);
	}
}
