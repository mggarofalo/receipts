using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Utilities;
using Common;
using Mediator;

namespace Application.Commands.Ynab.PushReviews;

public class MarkYnabPushInYnabCommandHandler(
	IYnabBudgetSelectionService budgetSelectionService,
	ITransactionService transactionService,
	IYnabSyncRecordService syncRecordService,
	IYnabAccountMappingService accountMappingService,
	IYnabApiClient ynabApiClient) : IRequestHandler<MarkYnabPushInYnabCommand, YnabPushReviewResult>
{
	public const string NotInYnab = "YNAB has no transaction with that ID.";
	public const string Unconfirmed = "YNAB could not confirm that transaction. Try again.";

	public async ValueTask<YnabPushReviewResult> Handle(MarkYnabPushInYnabCommand request, CancellationToken cancellationToken)
	{
		YnabPushReviewResult Refused(string error) => new(request.LocalTransactionId, false, error);

		string? budgetId = await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return Refused("No YNAB budget selected.");
		}

		Domain.Core.Transaction? transaction = await transactionService.GetByIdAsync(request.LocalTransactionId, cancellationToken);
		YnabPushReviewTarget? target = transaction is null
			? null
			: await YnabPushReviewTarget.LoadAsync(transaction, budgetId, syncRecordService, accountMappingService, cancellationToken);
		if (target is null)
		{
			return Refused(YnabPushReviewTarget.NothingToReview);
		}

		YnabTransactionLookup lookup;
		try
		{
			lookup = await ynabApiClient.LookUpTransactionAsync(budgetId, request.YnabTransactionId, cancellationToken);
		}
		catch (Exception ex) when (ex is not Application.Exceptions.YnabAuthException && !cancellationToken.IsCancellationRequested)
		{
			return Refused(Unconfirmed);
		}

		YnabTransaction ynabTransaction;
		switch (lookup)
		{
			case YnabTransactionLookup.Found found:
				ynabTransaction = found.Transaction;
				break;
			case YnabTransactionLookup.Gone:
				return Refused(NotInYnab);
			default:
				return Refused(Unconfirmed);
		}

		IReadOnlySet<string> bound = await syncRecordService.GetYnabTransactionIdsBoundToOthersAsync(
			budgetId, [ynabTransaction.Id], request.LocalTransactionId, cancellationToken);
		if (YnabBindingCheck.Refusal(ynabTransaction, target.YnabAccountId, target.Amount, bound.Count > 0) is string refusal)
		{
			return Refused(refusal);
		}

		bool settled = await syncRecordService.SettleUnknownPushAsync(
			target.Record.Id, YnabSyncStatus.Synced, ynabTransaction.Id, null, cancellationToken);
		return settled
			? new YnabPushReviewResult(request.LocalTransactionId, true)
			: Refused(YnabPushReviewTarget.NothingToReview);
	}
}
