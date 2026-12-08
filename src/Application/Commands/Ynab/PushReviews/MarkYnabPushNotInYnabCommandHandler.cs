using Application.Interfaces.Services;
using Application.Models.Ynab;
using Common;
using Mediator;

namespace Application.Commands.Ynab.PushReviews;

public class MarkYnabPushNotInYnabCommandHandler(
	IYnabBudgetSelectionService budgetSelectionService,
	ITransactionService transactionService,
	IYnabSyncRecordService syncRecordService,
	IYnabAccountMappingService accountMappingService) : IRequestHandler<MarkYnabPushNotInYnabCommand, YnabPushReviewResult>
{
	public const string MarkedNotInYnab = "Marked as not in YNAB.";

	public async ValueTask<YnabPushReviewResult> Handle(MarkYnabPushNotInYnabCommand request, CancellationToken cancellationToken)
	{
		string? budgetId = await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return new(request.LocalTransactionId, false, "No YNAB budget selected.");
		}

		Domain.Core.Transaction? transaction = await transactionService.GetByIdAsync(request.LocalTransactionId, cancellationToken);
		YnabPushReviewTarget? target = transaction is null
			? null
			: await YnabPushReviewTarget.LoadAsync(transaction, budgetId, syncRecordService, accountMappingService, cancellationToken);
		if (target is null)
		{
			return new(request.LocalTransactionId, false, YnabPushReviewTarget.NothingToReview);
		}

		// A failed record is rebuilt by the next push, which still looks the earlier send up
		// first. A record from before operation tracking cannot be retried, so it is removed
		// and the next push starts a new one.
		bool settled = target.HasSavedRequest
			? await syncRecordService.SettleUnknownPushAsync(target.Record.Id, YnabSyncStatus.Failed, null, MarkedNotInYnab, cancellationToken)
			: await syncRecordService.RemoveUnknownLegacyPushAsync(target.Record.Id, cancellationToken);
		return settled
			? new(request.LocalTransactionId, true)
			: new(request.LocalTransactionId, false, YnabPushReviewTarget.NothingToReview);
	}
}
