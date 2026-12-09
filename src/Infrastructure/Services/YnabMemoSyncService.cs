using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Utilities;
using Common;
using Infrastructure.Entities.Core;
using Infrastructure.Interfaces.Repositories;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

public class YnabMemoSyncService(
	IYnabApiClient ynabClient,
	IYnabBudgetSelectionService budgetSelectionService,
	IYnabAccountMappingService accountMappingService,
	IYnabSyncRecordService syncRecordService,
	ITransactionRepository transactionRepository,
	IReceiptRepository receiptRepository,
	ILogger<YnabMemoSyncService> logger) : IYnabMemoSyncService
{
	internal const int YnabMemoMaxLength = 200;
	internal const string MemoSeparator = " | ";
	internal const string ReceiptLinkPrefix = "Receipt: /receipts/";
	internal const double FuzzyMatchThreshold = 0.3;
	internal const string ReconciledClearedStatus = "reconciled";
	internal const string MemoSyncInProgressError = "Another memo sync for this payment is in progress. Try again shortly.";
	internal const string YnabTransactionNotFoundError = "YNAB transaction not found.";
	internal const string UnmappedAccountError = "Map this payment's account to exactly one account in the selected YNAB budget before syncing.";
	internal const string YnabTransactionUnconfirmedError = "YNAB transaction not found, and YNAB did not confirm the budget exists. The payment keeps its YNAB link.";

	/// <summary>
	/// Waits between attempts to record an outcome. A PATCH that YNAB accepted is recorded
	/// even through a brief database outage, without anyone syncing again.
	/// </summary>
	internal IReadOnlyList<TimeSpan> CompletionRetryDelays { get; init; } = [TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)];

	public Task<List<YnabMemoSyncResult>> SyncMemosByReceiptAsync(Guid receiptId, CancellationToken cancellationToken)
		=> SyncOperationAsync([receiptId], null, null, cancellationToken);

	public Task<List<YnabMemoSyncResult>> SyncMemosBulkAsync(List<Guid> receiptIds, YnabMemoBulkBudget budget, CancellationToken cancellationToken)
		=> SyncOperationAsync(receiptIds, null, budget, cancellationToken);

	/// <summary>
	/// Whether syncing this payment needs YNAB: a synced or non-USD payment is answered
	/// from local state alone.
	/// </summary>
	private static bool NeedsYnab(MemoWork item)
		=> item.Transaction.AmountCurrency == Currency.USD && item.MemoRecord is not { SyncStatus: YnabSyncStatus.Synced };

	private sealed record MemoWork(TransactionEntity Transaction, ReceiptEntity Receipt,
		YnabSyncRecordDto? MemoRecord, YnabSyncRecordDto? PushRecord);

	private sealed record MemoPlan(MemoWork Work, YnabMemoSyncResult Result, YnabTransaction? AutomaticCandidate = null);

	/// <summary>One memo attempt's result, and whether YNAB proved its target transaction gone.</summary>
	private sealed record MemoAttempt(YnabMemoSyncResult Result, bool TargetGone = false);

	/// <summary>
	/// Syncs the payments on <paramref name="receiptIds"/>. With <paramref name="onlyTransactionId"/>,
	/// every payment on the receipts still reserves its bindings, but only that payment is
	/// repaired, written and reported. With a <paramref name="bulkBudget"/>, payments that do not
	/// need YNAB are answered without a YNAB call (so an already-synced payment is not re-checked
	/// for a vanished YNAB transaction), and receipts past the budget are refused.
	/// </summary>
	private async Task<List<YnabMemoSyncResult>> SyncOperationAsync(List<Guid> receiptIds, Guid? onlyTransactionId,
		YnabMemoBulkBudget? bulkBudget, CancellationToken cancellationToken)
	{
		bool Acts(MemoWork item) => onlyTransactionId is not Guid only || item.Transaction.Id == only;

		List<Guid> uniqueReceiptIds = receiptIds.Distinct().ToList();
		if (uniqueReceiptIds.Count == 0)
		{
			return [];
		}

		string? budgetId = await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return uniqueReceiptIds.Select(id => new YnabMemoSyncResult(Guid.Empty, id,
				YnabMemoSyncOutcome.Failed, null, "No YNAB budget selected.", null)).ToList();
		}

		// Capture account identity once for the entire operation, including bulk requests.
		ILookup<Guid, YnabAccountMappingDto> mappings = (await accountMappingService.GetByBudgetIdAsync(budgetId, cancellationToken))
			.ToLookup(mapping => mapping.ReceiptsAccountId);
		List<YnabMemoSyncResult> results = [];
		List<MemoWork> work = [];
		HashSet<Guid> localIds = [];
		Dictionary<string, HashSet<Guid>> owners = new(StringComparer.Ordinal);
		foreach (Guid receiptId in uniqueReceiptIds)
		{
			ReceiptEntity? receipt = await receiptRepository.GetByIdAsync(receiptId, cancellationToken);
			if (receipt is null)
			{
				results.Add(new(Guid.Empty, receiptId, YnabMemoSyncOutcome.Failed, null, "Receipt not found.", null));
				continue;
			}

			foreach (TransactionEntity transaction in await transactionRepository.GetWithAccountByReceiptIdAsync(receiptId, cancellationToken))
			{
				if (!localIds.Add(transaction.Id))
				{
					continue;
				}

				YnabSyncRecordDto? memo = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
					transaction.Id, YnabSyncType.MemoUpdate, budgetId, cancellationToken);
				YnabSyncRecordDto? push = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
					transaction.Id, YnabSyncType.TransactionPush, budgetId, cancellationToken);
				work.Add(new(transaction, receipt, memo, push));
				// Preload even later AlreadySynced/Pending/Failed bindings before choosing any target.
				foreach (YnabSyncRecordDto? record in new[] { memo, push })
				{
					if (record is not null && !string.IsNullOrWhiteSpace(record.YnabTransactionId))
					{
						Reserve(owners, record.YnabTransactionId, transaction.Id);
					}
				}
			}
		}

		bool UsesYnab(MemoWork item) => bulkBudget is null || NeedsYnab(item);
		YnabMemoSyncResult Deferred(MemoWork item) =>
			new(item.Transaction.Id, item.Receipt.Id, YnabMemoSyncOutcome.Failed, null, bulkBudget!.DeferredError(), null);

		List<DateOnly> dates = work.Where(UsesYnab).Select(item => item.Transaction.Date).Distinct().ToList();
		if (bulkBudget is not null && dates.Count > 0 && !bulkBudget.CanSpend(1))
		{
			// Nothing can be fetched, so nothing can be matched. Existing bindings stay reserved.
			results.AddRange(work.Where(UsesYnab).Select(Deferred));
			work.RemoveAll(item => UsesYnab(item));
			dates = [];
		}

		Dictionary<DateOnly, (List<YnabTransaction>? Transactions, string? Error)> byDate = bulkBudget is null
			? await FetchPerDateAsync(budgetId, dates, cancellationToken)
			: await FetchOnceAsync(budgetId, dates, cancellationToken);

		// A YNAB transaction bound to any payment in the budget is reserved, not only those of
		// participating payments: a bulk sync spans several requests, and a match found in one
		// must not be taken again by a payment in another.
		HashSet<string> fetchedIds = byDate.Values
			.SelectMany(fetched => fetched.Transactions ?? [])
			.Where(candidate => dates.Contains(candidate.Date))
			.Select(candidate => candidate.Id)
			.ToHashSet(StringComparer.Ordinal);
		foreach (YnabTransactionBinding binding in await syncRecordService.GetBindingsAsync(budgetId, fetchedIds, cancellationToken))
		{
			Reserve(owners, binding.YnabTransactionId, binding.LocalTransactionId);
		}

		Func<int, bool> canSpend = bulkBudget?.CanSpend ?? (_ => true);
		for (int index = 0; index < work.Count; index++)
		{
			if (Acts(work[index]) && UsesYnab(work[index]))
			{
				work[index] = await UnbindIfMissingFromYnabAsync(work[index], budgetId, byDate, canSpend, cancellationToken);
			}
		}

		List<MemoPlan> plans = work.Select(item => PlanMemo(item, mappings, byDate, owners)).ToList();
		// Reserve every confident choice before any outbound write. Equally competing choices
		// remain unresolved; neither receipt order nor failure of an earlier PATCH breaks a tie.
		foreach (MemoPlan plan in plans.Where(plan => plan.AutomaticCandidate is not null))
		{
			Reserve(owners, plan.AutomaticCandidate!.Id, plan.Work.Transaction.Id);
		}

		foreach (MemoPlan plan in plans.Where(plan => Acts(plan.Work)))
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (plan.AutomaticCandidate is not { } candidate)
			{
				results.Add(plan.Result);
			}
			else if (owners[candidate.Id].Count > 1)
			{
				results.Add(Unresolved(plan.Work, [candidate], "Multiple local payments match this YNAB transaction. Confirm the intended payment."));
			}
			else if (!canSpend(1))
			{
				// Planned and reserved like the rest, but the write waits for the next press.
				results.Add(Deferred(plan.Work));
			}
			else
			{
				// A target that vanished since the date fetch keeps its binding here; the next
				// sync's stale-binding check drops it and matches with every reservation in place.
				results.Add((await UpdateMemoAndTrackAsync(plan.Work.Transaction, plan.Work.Receipt, budgetId, candidate, cancellationToken)).Result);
			}
		}

		return results;
	}

	/// <summary>One fetch per distinct payment date, for a single sync.</summary>
	private async Task<Dictionary<DateOnly, (List<YnabTransaction>? Transactions, string? Error)>> FetchPerDateAsync(
		string budgetId, List<DateOnly> dates, CancellationToken cancellationToken)
	{
		Dictionary<DateOnly, (List<YnabTransaction>? Transactions, string? Error)> byDate = [];
		foreach (DateOnly date in dates)
		{
			byDate[date] = await FetchSinceAsync(budgetId, date, cancellationToken);
		}

		return byDate;
	}

	/// <summary>
	/// One fetch from the earliest payment date, for a bulk sync: everything since that date
	/// covers every later date, so the rate-limit cost no longer grows with the number of dates.
	/// </summary>
	private async Task<Dictionary<DateOnly, (List<YnabTransaction>? Transactions, string? Error)>> FetchOnceAsync(
		string budgetId, List<DateOnly> dates, CancellationToken cancellationToken)
	{
		if (dates.Count == 0)
		{
			return [];
		}

		(List<YnabTransaction>? Transactions, string? Error) fetched = await FetchSinceAsync(budgetId, dates.Min(), cancellationToken);
		return dates.ToDictionary(date => date, _ => fetched);
	}

	private async Task<(List<YnabTransaction>? Transactions, string? Error)> FetchSinceAsync(
		string budgetId, DateOnly since, CancellationToken cancellationToken)
	{
		try
		{
			// Date-filtered knowledge is not a complete budget snapshot (RECEIPTS-523).
			return ((await ynabClient.GetTransactionsByDateAsync(budgetId, since, cancellationToken: cancellationToken)).Transactions, null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to fetch YNAB transactions for date {Date}", since);
			return (null, ex.Message);
		}
	}

	/// <summary>
	/// A memo record stays bound to the YNAB transaction it matched, and the binding keeps the
	/// payment out of every push. When that transaction no longer appears in YNAB, look it up by
	/// id; if YNAB no longer holds it, unbind the record so the payment can be matched or pushed
	/// again. A transaction merely moved to another date is still found by id and left alone.
	/// </summary>
	private async Task<MemoWork> UnbindIfMissingFromYnabAsync(MemoWork item, string budgetId,
		Dictionary<DateOnly, (List<YnabTransaction>? Transactions, string? Error)> byDate, Func<int, bool> canSpend,
		CancellationToken cancellationToken)
	{
		string? boundId = item.MemoRecord?.YnabTransactionId;
		if (string.IsNullOrWhiteSpace(boundId)
			|| !byDate.TryGetValue(item.Transaction.Date, out var fetched)
			|| fetched.Transactions is null
			|| fetched.Transactions.Any(candidate => string.Equals(candidate.Id, boundId, StringComparison.Ordinal))
			// Out of budget, the lookup is skipped like a failed one: the binding stays.
			|| !canSpend(1))
		{
			return item;
		}

		// The repair is best effort: a failed lookup or local write keeps the binding and
		// never stops the rest of the operation.
		try
		{
			// Only proof that YNAB no longer holds the transaction drops the binding; an
			// unconfirmed not-found could be a missing budget.
			if (await ynabClient.LookUpTransactionAsync(budgetId, boundId, cancellationToken) is not YnabTransactionLookup.Gone)
			{
				return item;
			}

			return item with { MemoRecord = await UnbindMissingAsync(item.Transaction.Id, budgetId, boundId, cancellationToken) };
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Failed to check or clear the binding to YNAB transaction {YnabTransactionId}; keeping it", boundId);
			return item;
		}
	}

	/// <summary>
	/// Records that <paramref name="missingYnabTransactionId"/> is gone from YNAB on the
	/// payment's memo record, if the record is bound to it, and returns the record as stored.
	/// </summary>
	private async Task<YnabSyncRecordDto?> UnbindMissingAsync(Guid localTransactionId, string budgetId,
		string missingYnabTransactionId, CancellationToken cancellationToken)
	{
		YnabSyncRecordDto? record = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
			localTransactionId, YnabSyncType.MemoUpdate, budgetId, cancellationToken);
		if (record is null || !string.Equals(record.YnabTransactionId, missingYnabTransactionId, StringComparison.Ordinal))
		{
			return record;
		}

		// A held claim means another attempt is writing this record; it reads YNAB under its
		// claim and observes the same absence.
		if (await syncRecordService.TryClaimMemoUpdateAsync(record.Id, cancellationToken) is not Guid claimToken)
		{
			return record;
		}

		await CompleteUnderClaimAsync(record.Id, claimToken, async claim =>
		{
			await claim.CompleteNotFoundAsync(missingYnabTransactionId, YnabTransactionNotFoundError);
			return true;
		});
		return await syncRecordService.GetByTransactionTypeAndBudgetAsync(
			localTransactionId, YnabSyncType.MemoUpdate, budgetId, cancellationToken);
	}

	private static void Reserve(Dictionary<string, HashSet<Guid>> owners, string remoteId, Guid localId)
	{
		if (!owners.TryGetValue(remoteId, out HashSet<Guid>? localOwners))
		{
			localOwners = [];
			owners.Add(remoteId, localOwners);
		}
		localOwners.Add(localId);
	}

	private static YnabMemoSyncResult Unresolved(MemoWork work, List<YnabTransaction> candidates, string? error = null)
		=> new(work.Transaction.Id, work.Receipt.Id, YnabMemoSyncOutcome.Ambiguous, null, error,
			candidates.Select(candidate => new YnabTransactionCandidate(candidate.Id, candidate.Date, candidate.Amount,
				candidate.Memo, candidate.PayeeName, candidate.AccountId)).ToList());

	private static MemoPlan PlanMemo(MemoWork work, ILookup<Guid, YnabAccountMappingDto> mappings,
		Dictionary<DateOnly, (List<YnabTransaction>? Transactions, string? Error)> byDate,
		Dictionary<string, HashSet<Guid>> owners)
	{
		TransactionEntity transaction = work.Transaction;
		MemoPlan Outcome(YnabMemoSyncOutcome outcome, string? error = null, string? remoteId = null)
			=> new(work, new(transaction.Id, work.Receipt.Id, outcome, remoteId, error, null));

		if (transaction.AmountCurrency != Currency.USD)
		{
			return Outcome(YnabMemoSyncOutcome.CurrencySkipped, $"Non-USD currency: {transaction.AmountCurrency}");
		}

		YnabSyncRecordDto?[] records = [work.MemoRecord, work.PushRecord];
		if (work.MemoRecord is { SyncStatus: YnabSyncStatus.Synced } synced)
		{
			return Outcome(YnabMemoSyncOutcome.AlreadySynced, remoteId: synced.YnabTransactionId);
		}

		List<YnabAccountMappingDto> accountMappings = transaction.Card is null ? [] : mappings[transaction.Card.AccountId].ToList();
		if (accountMappings.Count != 1 || string.IsNullOrWhiteSpace(accountMappings[0].YnabAccountId))
		{
			return Outcome(YnabMemoSyncOutcome.Failed, UnmappedAccountError);
		}
		if (!byDate.TryGetValue(transaction.Date, out var fetched) || fetched.Transactions is null)
		{
			return Outcome(YnabMemoSyncOutcome.Failed, fetched.Error is null
				? "Failed to fetch YNAB transactions for this date." : $"Failed to fetch YNAB transactions: {fetched.Error}");
		}

		long amount = -YnabConvert.ToMilliunits(transaction.Amount);
		List<YnabTransaction> candidates = fetched.Transactions.Where(candidate =>
			string.Equals(candidate.AccountId, accountMappings[0].YnabAccountId, StringComparison.Ordinal)
			&& candidate.Date == transaction.Date && candidate.Amount == amount).DistinctBy(candidate => candidate.Id).ToList();
		if (candidates.Count == 0)
		{
			return Outcome(YnabMemoSyncOutcome.NoMatch);
		}
		candidates = candidates.Where(candidate => !string.Equals(candidate.ClearedStatus, ReconciledClearedStatus, StringComparison.OrdinalIgnoreCase)).ToList();
		if (candidates.Count == 0)
		{
			return Outcome(YnabMemoSyncOutcome.ReconciledSkipped, "All matching YNAB transactions are reconciled.");
		}

		List<YnabTransaction> payeeMatches = candidates.Where(candidate => IsPayeeMatch(work.Receipt.Location, candidate.PayeeName)).ToList();
		if (payeeMatches.Count != 1)
		{
			return new(work, Unresolved(work, payeeMatches.Count > 0 ? payeeMatches : candidates));
		}

		YnabTransaction selected = payeeMatches[0];
		if (records.Any(record => !string.IsNullOrWhiteSpace(record?.YnabTransactionId) && record.YnabTransactionId != selected.Id))
		{
			return Outcome(YnabMemoSyncOutcome.Failed, "This payment is already bound to another YNAB transaction. Resolve that binding before syncing.");
		}
		if (owners.TryGetValue(selected.Id, out HashSet<Guid>? existingOwners) && existingOwners.Any(id => id != transaction.Id))
		{
			return new(work, Unresolved(work, [selected], "This YNAB transaction is already bound to another participating local payment."));
		}

		return new(work, Unresolved(work, [selected]), selected);
	}

	public async Task<YnabMemoSyncResult> ResolveMemoSyncAsync(Guid localTransactionId, string ynabTransactionId, CancellationToken cancellationToken)
	{
		string? budgetId = await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return new YnabMemoSyncResult(localTransactionId, Guid.Empty, YnabMemoSyncOutcome.Failed, null, "No YNAB budget selected.", null);
		}

		TransactionEntity? transaction = await transactionRepository.GetByIdAsync(localTransactionId, cancellationToken);
		if (transaction is null)
		{
			return new YnabMemoSyncResult(localTransactionId, Guid.Empty, YnabMemoSyncOutcome.Failed, null, "Local transaction not found.", null);
		}

		ReceiptEntity? receipt = await receiptRepository.GetByIdAsync(transaction.ReceiptId, cancellationToken);
		if (receipt is null)
		{
			return new YnabMemoSyncResult(localTransactionId, transaction.ReceiptId, YnabMemoSyncOutcome.Failed, null, "Receipt not found.", null);
		}

		// The same account mapping the automatic path matches against: a chosen transaction is
		// checked against it before anything is written.
		List<YnabAccountMappingDto> accountMappings = transaction.Card is null ? [] :
			(await accountMappingService.GetByBudgetIdAsync(budgetId, cancellationToken))
				.Where(mapping => mapping.ReceiptsAccountId == transaction.Card.AccountId).ToList();
		if (accountMappings.Count != 1 || string.IsNullOrWhiteSpace(accountMappings[0].YnabAccountId))
		{
			return new YnabMemoSyncResult(localTransactionId, transaction.ReceiptId, YnabMemoSyncOutcome.Failed, null, UnmappedAccountError, null);
		}

		YnabMemoSyncResult notFound = new(localTransactionId, transaction.ReceiptId, YnabMemoSyncOutcome.Failed, null, YnabTransactionNotFoundError, null);
		switch (await ynabClient.LookUpTransactionAsync(budgetId, ynabTransactionId, cancellationToken))
		{
			case YnabTransactionLookup.Gone:
				return await ReplanIfBoundToGoneAsync(transaction, budgetId, ynabTransactionId, notFound, cancellationToken);
			case YnabTransactionLookup.Found { Transaction: var ynabTx }:
				if (string.Equals(ynabTx.ClearedStatus, ReconciledClearedStatus, StringComparison.OrdinalIgnoreCase))
				{
					return new YnabMemoSyncResult(localTransactionId, transaction.ReceiptId, YnabMemoSyncOutcome.ReconciledSkipped, ynabTransactionId, "YNAB transaction is reconciled.", null);
				}

				// A binding keeps the payment out of every push, so a choice in another account,
				// with another amount or bound to another payment is refused. There is no override.
				IReadOnlySet<string> boundToOthers = await syncRecordService.GetYnabTransactionIdsBoundToOthersAsync(
					budgetId, [ynabTx.Id], transaction.Id, cancellationToken);
				string? refusal = YnabBindingCheck.Refusal(ynabTx, accountMappings[0].YnabAccountId,
					-YnabConvert.ToMilliunits(transaction.Amount), boundToOthers.Contains(ynabTx.Id));
				if (refusal is not null)
				{
					return new YnabMemoSyncResult(localTransactionId, transaction.ReceiptId, YnabMemoSyncOutcome.Failed, null, refusal, null);
				}

				MemoAttempt attempt = await UpdateMemoAndTrackAsync(transaction, receipt, budgetId, ynabTx, cancellationToken);
				return attempt.TargetGone
					? await ReplanIfBoundToGoneAsync(transaction, budgetId, ynabTransactionId, attempt.Result, cancellationToken)
					: attempt.Result;
			default:
				return notFound with { Error = YnabTransactionUnconfirmedError };
		}
	}

	/// <summary>
	/// The chosen YNAB transaction is gone. If the payment's memo record is bound to it, the
	/// binding would keep the payment out of every push, so re-plan the payment the way a
	/// receipt sync does: its stale binding is checked and dropped, then it is matched afresh,
	/// with the receipt's other payments reserved. A payment YNAB still holds under a new id
	/// is bound to it; only a payment with no match is left free to push.
	/// </summary>
	private async Task<YnabMemoSyncResult> ReplanIfBoundToGoneAsync(TransactionEntity transaction, string budgetId,
		string goneYnabTransactionId, YnabMemoSyncResult notFound, CancellationToken cancellationToken)
	{
		YnabSyncRecordDto? record = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
			transaction.Id, YnabSyncType.MemoUpdate, budgetId, cancellationToken);
		if (!string.Equals(record?.YnabTransactionId, goneYnabTransactionId, StringComparison.Ordinal))
		{
			return notFound;
		}

		List<YnabMemoSyncResult> replanned = await SyncOperationAsync([transaction.ReceiptId], transaction.Id, null, cancellationToken);
		return replanned.SingleOrDefault(result => result.LocalTransactionId == transaction.Id) ?? notFound;
	}

	private async Task<MemoAttempt> UpdateMemoAndTrackAsync(
		TransactionEntity transaction, ReceiptEntity receipt, string budgetId,
		YnabTransaction ynabTransaction, CancellationToken cancellationToken)
	{
		YnabSyncRecordDto? syncRecord = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
			transaction.Id, YnabSyncType.MemoUpdate, budgetId, cancellationToken);

		string receiptLink = $"/receipts/{receipt.Id}";

		// Remote state is authoritative after an interrupted PATCH or local status write.
		// Every local status write below goes through a claim, so two attempts for the
		// same payment cannot overwrite each other's outcome.
		syncRecord ??= await syncRecordService.CreateAsync(transaction.Id, budgetId, YnabSyncType.MemoUpdate, cancellationToken);

		if (ynabTransaction.Memo is not null && ynabTransaction.Memo.Contains(receiptLink))
		{
			if (syncRecord.SyncStatus != YnabSyncStatus.Synced
				|| syncRecord.YnabTransactionId != ynabTransaction.Id
				|| syncRecord.LastError is not null)
			{
				// A held claim means another attempt is writing this record; it will
				// observe the same link and record it.
				Guid? repairClaim = await syncRecordService.TryClaimMemoUpdateAsync(syncRecord.Id, cancellationToken);
				if (repairClaim is Guid repairToken)
				{
					await CompleteUnderClaimAsync(syncRecord.Id, repairToken, async claim =>
					{
						await claim.CompleteAsync(YnabSyncStatus.Synced, ynabTransaction.Id, null);
						return true;
					});
				}
			}

			return new(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.AlreadySynced, ynabTransaction.Id, null, null));
		}

		Guid? claim = await syncRecordService.TryClaimMemoUpdateAsync(syncRecord.Id, cancellationToken);
		if (claim is not Guid claimToken)
		{
			return new(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.Failed, null, MemoSyncInProgressError, null));
		}

		return await CompleteUnderClaimAsync(syncRecord.Id, claimToken, claim =>
			WriteMemoUnderClaimAsync(transaction, receipt, budgetId, ynabTransaction.Id, receiptLink, claim, cancellationToken));
	}

	private async Task<MemoAttempt> WriteMemoUnderClaimAsync(
		TransactionEntity transaction, ReceiptEntity receipt, string budgetId, string ynabTransactionId,
		string receiptLink, MemoClaim claim, CancellationToken cancellationToken)
	{
		// Read the destination under the claim. A snapshot taken before the claim can
		// predate another attempt's PATCH or an edit made in YNAB, and writing a memo
		// computed from it would overwrite them.
		YnabTransactionLookup lookup;
		try
		{
			lookup = await ynabClient.LookUpTransactionAsync(budgetId, ynabTransactionId, cancellationToken);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to read YNAB transaction {YnabTransactionId} before updating its memo", ynabTransactionId);
			// The match stands even though the memo was not written: keep the binding so a
			// push never sends this payment to YNAB a second time.
			await claim.CompleteAsync(YnabSyncStatus.Failed, ynabTransactionId, ex.Message);
			return new(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.Failed, null, ex.Message, null));
		}

		if (lookup is not YnabTransactionLookup.Found { Transaction: var current })
		{
			// The target is not there. The record keeps whatever binding it already had (none
			// is added): only the stale-binding check before matching drops a binding, so the
			// payment is re-matched before it can become free to push.
			bool gone = lookup is YnabTransactionLookup.Gone;
			string error = gone ? YnabTransactionNotFoundError : YnabTransactionUnconfirmedError;
			await claim.CompleteAsync(YnabSyncStatus.Failed, null, error);
			return new(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.Failed, null, error, null), TargetGone: gone);
		}

		if (current.Memo is not null && current.Memo.Contains(receiptLink))
		{
			await claim.CompleteAsync(YnabSyncStatus.Synced, current.Id, null);
			return new MemoAttempt(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.AlreadySynced, current.Id, null, null));
		}

		if (string.Equals(current.ClearedStatus, ReconciledClearedStatus, StringComparison.OrdinalIgnoreCase))
		{
			// Nothing was attempted, so the claim is released without recording an outcome.
			return new MemoAttempt(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.ReconciledSkipped, current.Id, "YNAB transaction is reconciled.", null));
		}

		string newMemo = FormatMemo(current.Memo, receiptLink);
		try
		{
			await ynabClient.UpdateTransactionMemoAsync(budgetId, current.Id, newMemo, cancellationToken);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			// The remote PATCH may have completed. The claim is released without an
			// outcome; the next attempt reads the destination under its claim and records the link.
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to update YNAB memo for transaction {YnabTransactionId}", current.Id);
			// The transaction exists in YNAB either way. Keep the binding so a push never
			// sends this payment to YNAB a second time.
			if (YnabWriteFailure.IsDefiniteRejection(ex))
			{
				await claim.CompleteAsync(YnabSyncStatus.Failed, current.Id, ex.Message);
				return new MemoAttempt(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.Failed, null, ex.Message, null));
			}

			// A timeout, server error or dropped connection may follow a PATCH that YNAB
			// applied. The next attempt reads YNAB under its claim and settles the outcome.
			string unknown = $"YNAB may have applied the memo: {ex.Message}. Sync again to confirm.";
			await claim.CompleteAsync(YnabSyncStatus.Unknown, current.Id, unknown);
			return new MemoAttempt(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.Failed, null, unknown, null));
		}

		// YNAB already holds the link, so the sync succeeded even if recording it fails.
		// Recording is retried; if it still fails, the next attempt finds the link and
		// repairs the local record.
		await claim.CompleteAsync(YnabSyncStatus.Synced, current.Id, null);
		return new MemoAttempt(new YnabMemoSyncResult(transaction.Id, receipt.Id, YnabMemoSyncOutcome.Synced, current.Id, null, null));
	}

	/// <summary>
	/// Runs <paramref name="work"/> while holding a memo claim. Completing the record releases
	/// the claim; if the work ends without completing (an early return, a throw, or a failed
	/// completion write), the claim is released here so it does not block retries for the
	/// lease. A failed completion or release write is logged and never replaces the attempt's
	/// own outcome: the remote state is authoritative and the next attempt repairs the record.
	/// </summary>
	private async Task<T> CompleteUnderClaimAsync<T>(Guid syncRecordId, Guid claimToken, Func<MemoClaim, Task<T>> work)
	{
		MemoClaim claim = new(syncRecordService, logger, syncRecordId, claimToken, CompletionRetryDelays);
		try
		{
			return await work(claim);
		}
		finally
		{
			await claim.ReleaseIfUnsettledAsync();
		}
	}

	/// <summary>
	/// One attempt's claim on a memo record. Recording an outcome releases the claim. A failed
	/// recording is retried, so an outcome YNAB already holds does not wait for another sync.
	/// </summary>
	private sealed class MemoClaim(IYnabSyncRecordService syncRecordService, ILogger logger, Guid syncRecordId,
		Guid claimToken, IReadOnlyList<TimeSpan> retryDelays)
	{
		private bool _settled;

		public Task CompleteAsync(YnabSyncStatus status, string? ynabTransactionId, string? lastError) =>
			RecordAsync(status, () => syncRecordService.CompleteMemoUpdateAsync(
				syncRecordId, claimToken, status, ynabTransactionId, lastError, CancellationToken.None));

		public Task CompleteNotFoundAsync(string missingYnabTransactionId, string lastError) =>
			RecordAsync(YnabSyncStatus.Failed, () => syncRecordService.CompleteMemoUpdateNotFoundAsync(
				syncRecordId, claimToken, missingYnabTransactionId, lastError, CancellationToken.None));

		// A false result means the claim was taken over; the new holder records the outcome.
		private async Task RecordAsync(YnabSyncStatus status, Func<Task<bool>> write)
		{
			for (int attempt = 0; ; attempt++)
			{
				try
				{
					await write();
					_settled = true;
					return;
				}
				catch (Exception ex) when (attempt < retryDelays.Count)
				{
					logger.LogWarning(ex, "Failed to record memo sync outcome {Status} on record {SyncRecordId}; retrying", status, syncRecordId);
					await Task.Delay(retryDelays[attempt]);
				}
				catch (Exception ex)
				{
					logger.LogWarning(ex, "Failed to record memo sync outcome {Status} on record {SyncRecordId}", status, syncRecordId);
					return;
				}
			}
		}

		public async Task ReleaseIfUnsettledAsync()
		{
			if (_settled)
			{
				return;
			}

			try
			{
				await syncRecordService.ReleaseMemoUpdateClaimAsync(syncRecordId, claimToken);
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to release memo sync claim on record {SyncRecordId}; it lapses with its lease", syncRecordId);
			}
		}
	}

	internal static string FormatMemo(string? existingMemo, string receiptLink)
	{
		// Memo sync must not erase a push's recovery identity while adding a link.
		if (existingMemo?.StartsWith("[Receipts push:", StringComparison.Ordinal) == true)
		{
			int markerEnd = existingMemo.IndexOf(']');
			if (markerEnd >= 0 && markerEnd < YnabMemoMaxLength - 1)
			{
				string marker = existingMemo[..(markerEnd + 1)];
				return marker + " " + FormatMemoCore(existingMemo[(markerEnd + 1)..].TrimStart(),
					receiptLink, YnabMemoMaxLength - marker.Length - 1);
			}
		}
		return FormatMemoCore(existingMemo, receiptLink, YnabMemoMaxLength);
	}

	private static string FormatMemoCore(string? existingMemo, string receiptLink, int maxLength)
	{
		string receiptTag = $"Receipt: {receiptLink}";

		if (string.IsNullOrWhiteSpace(existingMemo))
		{
			return receiptTag.Length > maxLength
				? receiptTag[..maxLength]
				: receiptTag;
		}

		string combined = $"{existingMemo}{MemoSeparator}{receiptTag}";
		if (combined.Length <= maxLength)
		{
			return combined;
		}

		// Truncate existing memo to fit the receipt tag
		int receiptTagWithSeparatorLength = MemoSeparator.Length + receiptTag.Length;
		int availableForExisting = maxLength - receiptTagWithSeparatorLength;

		if (availableForExisting <= 0)
		{
			// Receipt tag alone exceeds limit — just use the tag truncated
			return receiptTag[..maxLength];
		}

		string truncatedExisting = existingMemo[..availableForExisting];
		return $"{truncatedExisting}{MemoSeparator}{receiptTag}";
	}

	internal static bool IsPayeeMatch(string receiptLocation, string? ynabPayeeName)
	{
		if (string.IsNullOrWhiteSpace(receiptLocation) || string.IsNullOrWhiteSpace(ynabPayeeName))
		{
			return false;
		}

		string normalizedReceipt = receiptLocation.Trim().ToUpperInvariant();
		string normalizedYnab = ynabPayeeName.Trim().ToUpperInvariant();

		// Exact match
		if (normalizedReceipt == normalizedYnab)
		{
			return true;
		}

		// Contains check (one contains the other)
		if (normalizedReceipt.Contains(normalizedYnab) || normalizedYnab.Contains(normalizedReceipt))
		{
			return true;
		}

		// Trigram similarity
		double similarity = TrigramSimilarity(normalizedReceipt, normalizedYnab);
		return similarity >= FuzzyMatchThreshold;
	}

	internal static double TrigramSimilarity(string a, string b)
	{
		if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
		{
			return 0.0;
		}

		HashSet<string> trigramsA = GetTrigrams(a);
		HashSet<string> trigramsB = GetTrigrams(b);

		if (trigramsA.Count == 0 && trigramsB.Count == 0)
		{
			return 1.0; // Both empty after padding = identical
		}

		int intersection = trigramsA.Count(t => trigramsB.Contains(t));
		int union = trigramsA.Count + trigramsB.Count - intersection;

		return union == 0 ? 0.0 : (double)intersection / union;
	}

	private static HashSet<string> GetTrigrams(string s)
	{
		// Pad with spaces like pg_trgm does
		string padded = $"  {s} ";
		HashSet<string> trigrams = [];
		for (int i = 0; i <= padded.Length - 3; i++)
		{
			trigrams.Add(padded.Substring(i, 3));
		}

		return trigrams;
	}
}
