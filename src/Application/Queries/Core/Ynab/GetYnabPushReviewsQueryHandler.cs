using Application.Commands.Ynab.PushReviews;
using Application.Interfaces.Services;
using Application.Models.Ynab;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Application.Queries.Core.Ynab;

public class GetYnabPushReviewsQueryHandler(
	IYnabBudgetSelectionService budgetSelectionService,
	ITransactionService transactionService,
	IYnabSyncRecordService syncRecordService,
	IYnabAccountMappingService accountMappingService,
	IYnabApiClient ynabApiClient,
	ILogger<GetYnabPushReviewsQueryHandler> logger) : IRequestHandler<GetYnabPushReviewsQuery, List<YnabPushReview>>
{
	/// <summary>How far a YNAB transaction's date may be from the payment's and still be offered.</summary>
	public const int CandidateDateWindowDays = 3;

	public async ValueTask<List<YnabPushReview>> Handle(GetYnabPushReviewsQuery request, CancellationToken cancellationToken)
	{
		string? budgetId = await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return [];
		}

		List<YnabPushReviewTarget> targets = [];
		foreach (Domain.Aggregates.TransactionAccount pair in
			await transactionService.GetTransactionAccountsByReceiptIdAsync(request.ReceiptId, cancellationToken))
		{
			YnabPushReviewTarget? target = await YnabPushReviewTarget.LoadAsync(
				pair.Transaction, budgetId, syncRecordService, accountMappingService, cancellationToken);
			if (target is not null)
			{
				targets.Add(target);
			}
		}

		if (targets.Count == 0)
		{
			return [];
		}

		List<YnabTransaction>? ynabTransactions = null;
		try
		{
			DateOnly since = targets.Min(target => target.Date).AddDays(-CandidateDateWindowDays);
			ynabTransactions = (await ynabApiClient.GetTransactionsByDateAsync(budgetId, since, cancellationToken: cancellationToken)).Transactions;
		}
		// Any failure but an auth one (the controller answers 503) or the caller's own
		// cancellation leaves YNAB unreadable; the payments are still listed so a person can
		// settle them by typed ID or as not in YNAB.
		catch (Exception ex) when (ex is not Application.Exceptions.YnabAuthException && !cancellationToken.IsCancellationRequested)
		{
			logger.LogWarning(ex, "Could not read YNAB candidates for receipt {ReceiptId}", request.ReceiptId);
		}

		List<YnabPushReview> reviews = [];
		foreach (YnabPushReviewTarget target in targets)
		{
			List<YnabTransactionCandidate>? candidates = null;
			if (ynabTransactions is not null)
			{
				List<YnabTransaction> matching = ynabTransactions
					.Where(candidate => string.Equals(candidate.AccountId, target.YnabAccountId, StringComparison.Ordinal)
						&& candidate.Amount == target.Amount
						&& Math.Abs(candidate.Date.DayNumber - target.Date.DayNumber) <= CandidateDateWindowDays)
					.ToList();
				IReadOnlySet<string> bound = await syncRecordService.GetYnabTransactionIdsBoundToOthersAsync(
					budgetId, matching.Select(candidate => candidate.Id).ToList(), target.Record.LocalTransactionId, cancellationToken);
				candidates = matching
					.Where(candidate => !bound.Contains(candidate.Id))
					.Select(candidate => new YnabTransactionCandidate(
						candidate.Id, candidate.Date, candidate.Amount, candidate.Memo, candidate.PayeeName, candidate.AccountId))
					.ToList();
			}

			reviews.Add(new YnabPushReview(
				target.Record.LocalTransactionId, target.Date, target.Amount, target.YnabAccountId, target.Record.LastError, candidates));
		}

		return reviews;
	}
}
