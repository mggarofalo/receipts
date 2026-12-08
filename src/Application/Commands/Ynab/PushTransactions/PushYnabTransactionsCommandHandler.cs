using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Interfaces.Services;
using Application.Models;
using Application.Models.Ynab;
using Application.Taxonomy;
using Application.Utilities;
using Common;
using Domain.Aggregates;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Application.Commands.Ynab.PushTransactions;

public class PushYnabTransactionsCommandHandler(
	IReceiptService receiptService,
	IReceiptItemService receiptItemService,
	IAdjustmentService adjustmentService,
	ITransactionService transactionService,
	IYnabEnvelopeMappingService envelopeMappingService,
	IEnvelopeService envelopeService,
	IYnabAccountMappingService accountMappingService,
	IYnabBudgetSelectionService budgetSelectionService,
	IYnabSyncRecordService syncRecordService,
	IYnabApiClient ynabApiClient,
	IYnabSplitCalculator splitCalculator,
	IYnabSyncEventService ynabSyncEventService,
	IYnabResponseContext ynabResponseContext,
	ILogger<PushYnabTransactionsCommandHandler> logger) : IRequestHandler<PushYnabTransactionsCommand, PushYnabTransactionsResult>
{
	public async ValueTask<PushYnabTransactionsResult> Handle(PushYnabTransactionsCommand request, CancellationToken cancellationToken)
	{
		// 1. Load the receipt and related data
		Domain.Core.Receipt? receipt = await receiptService.GetByIdAsync(request.ReceiptId, cancellationToken);
		if (receipt is null)
		{
			return new PushYnabTransactionsResult(false, [], Error: "Receipt not found.");
		}

		// Currency guard: USD only (V1)
		if (receipt.TaxAmount.Currency != Currency.USD)
		{
			return new PushYnabTransactionsResult(false, [], Error: "Only USD receipts are supported for YNAB sync.");
		}

		PagedResult<Domain.Core.ReceiptItem> itemsResult = await receiptItemService.GetByReceiptIdAsync(
			request.ReceiptId, 0, 10000, new SortParams("Description", "asc"), cancellationToken);
		List<Domain.Core.ReceiptItem> items = itemsResult.Data.ToList();

		if (items.Count == 0)
		{
			return new PushYnabTransactionsResult(false, [], Error: "Receipt has no items.");
		}

		// Currency guard on items
		if (items.Any(i => i.TotalAmount.Currency != Currency.USD))
		{
			return new PushYnabTransactionsResult(false, [], Error: "Only USD receipts are supported for YNAB sync.");
		}

		PagedResult<Domain.Core.Adjustment> adjResult = await adjustmentService.GetByReceiptIdAsync(
			request.ReceiptId, 0, 10000, new SortParams("Type", "asc"), cancellationToken);
		List<Domain.Core.Adjustment> adjustments = adjResult.Data.ToList();

		List<TransactionAccount> transactionAccounts = await transactionService.GetTransactionAccountsByReceiptIdAsync(
			request.ReceiptId, cancellationToken);
		List<Domain.Core.Transaction> transactions = transactionAccounts.Select(ta => ta.Transaction).ToList();

		if (transactions.Count == 0)
		{
			return new PushYnabTransactionsResult(false, [], Error: "Receipt has no transactions.");
		}

		// 2. Resolve the destination before loading any destination-owned state.
		string? budgetId = request.CapturedYnabBudgetId
			?? await budgetSelectionService.GetSelectedBudgetIdAsync(cancellationToken);
		if (string.IsNullOrEmpty(budgetId))
		{
			return new PushYnabTransactionsResult(false, [], Error: "No YNAB budget selected.");
		}

		// 3. Read durable operations before resolving mutable classifications or mappings.
		Dictionary<Guid, YnabSyncRecordDto> existingSyncRecords = [];
		Dictionary<Guid, YnabPushOperation> capturedOperations = [];
		Dictionary<Guid, YnabSyncRecordDto> memoRecords = [];
		foreach (Domain.Core.Transaction tx in transactions)
		{
			YnabSyncRecordDto? memoRecord = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
				tx.Id, YnabSyncType.MemoUpdate, budgetId, cancellationToken);
			if (memoRecord is not null)
			{
				memoRecords[tx.Id] = memoRecord;
			}

			YnabSyncRecordDto? existingSync = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
				tx.Id, YnabSyncType.TransactionPush, budgetId, cancellationToken);
			if (existingSync is not null)
			{
				existingSyncRecords[tx.Id] = existingSync;
				if (existingSync.SyncStatus != YnabSyncStatus.Synced)
				{
					YnabPushOperation? captured = await syncRecordService.GetCapturedPushOperationAsync(
							tx.Id, budgetId, cancellationToken);
					if (captured is not null)
					{
						capturedOperations[tx.Id] = captured;
					}
				}
			}
		}

		// A transaction already in YNAB, whether pushed or matched by memo sync, is never
		// sent again: sending it would duplicate it in YNAB.
		HashSet<Guid> alreadyInYnab = transactions
				.Where(tx => YnabTransactionPresence.IsAlreadyInYnab(
					existingSyncRecords.GetValueOrDefault(tx.Id)?.SyncStatus,
					existingSyncRecords.GetValueOrDefault(tx.Id)?.AttemptCount ?? 0,
					memoRecords.GetValueOrDefault(tx.Id)?.SyncStatus,
					memoRecords.GetValueOrDefault(tx.Id)?.YnabTransactionId))
				.Select(tx => tx.Id)
				.ToHashSet();

		// A failed send never reached YNAB, so its retry is rebuilt from current mappings.
		// Only when nothing of the receipt is in YNAB or holds a saved request: a fresh
		// waterfall cannot complement category amounts a sibling payment already sent.
		if (alreadyInYnab.Count == 0 &&
			capturedOperations.Values.All(operation => operation.SyncStatus == YnabSyncStatus.Failed))
		{
			capturedOperations.Clear();
		}

		bool allTransactionsDurable = transactions.All(tx =>
				alreadyInYnab.Contains(tx.Id) || capturedOperations.ContainsKey(tx.Id));

		Dictionary<Guid, string> accountToYnabId = [];
		Dictionary<string, string> categoryToYnabId = [];
		if (!allTransactionsDurable)
		{
			// A new send still requires current classification and destination preflight.
			List<YnabEnvelopeMappingDto> allMappings = await envelopeMappingService.GetByBudgetIdAsync(budgetId, cancellationToken);
			Dictionary<Guid, string> envelopeNames = (await envelopeService.GetAllAsync(null, cancellationToken))
					.ToDictionary(envelope => envelope.Id, envelope => envelope.Name);
			(categoryToYnabId, List<string> unmapped, List<string> itemsWithoutEnvelope) =
					YnabReceiptMappingResolver.Resolve(items, budgetId, allMappings, envelopeNames);
			if (YnabReceiptMappingResolver.Reason(unmapped, itemsWithoutEnvelope) is string reason)
			{
				return new PushYnabTransactionsResult(false, [], UnmappedCategories: unmapped, Error: reason,
					ItemsWithoutEnvelope: itemsWithoutEnvelope);
			}

			List<YnabAccountMappingDto> accountMappingsList = await accountMappingService.GetByBudgetIdAsync(budgetId, cancellationToken);
			accountToYnabId = accountMappingsList.ToDictionary(m => m.ReceiptsAccountId, m => m.YnabAccountId);
			if (transactions.Any(tx =>
					!alreadyInYnab.Contains(tx.Id) &&
					!capturedOperations.ContainsKey(tx.Id) &&
					!accountToYnabId.ContainsKey(tx.AccountId)))
			{
				return new PushYnabTransactionsResult(false, [], Error: "Some transaction accounts are not mapped to YNAB accounts.");
			}
		}

		// 6. Build ReceiptWithItems aggregate
		ReceiptWithItems receiptWithItems = new()
		{
			Receipt = receipt,
			Items = items,
			Adjustments = adjustments,
		};

		// 7. Captured operations carry their own immutable amount and category allocation.
		YnabSplitResult splitResult;
		if (allTransactionsDurable)
		{
			splitResult = new YnabSplitResult(transactions
					.Where(tx => capturedOperations.ContainsKey(tx.Id))
					.Select(tx => new YnabTransactionSplit(tx.Id,
							capturedOperations[tx.Id].Request!.Amount, []))
					.ToList());
		}
		else
		{
			try
			{
				splitResult = splitCalculator.ComputeWaterfallSplits(
					receiptWithItems, transactions, categoryToYnabId);
			}
			catch (InvalidOperationException ex)
			{
				return new PushYnabTransactionsResult(false, [], Error: ex.Message);
			}
		}

		// 8. Preserve every immutable operation identity for this receipt. A receipt edit can
		// insert or reorder equal amount/date splits after an ambiguous send; assigning occurrence
		// numbers from the edited order could otherwise give a new split an unsynced sibling's
		// already-persisted import ID. Existing operation IDs therefore remain authoritative and
		// new splits allocate around the complete reserved set.
		IReadOnlyList<YnabPushOperationIdentity> operationIdentities =
			await syncRecordService.GetPushOperationIdentitiesByReceiptAsync(request.ReceiptId, budgetId, cancellationToken);
		IGrouping<Guid, YnabPushOperationIdentity>? conflictingLocalIdentity = operationIdentities
			.GroupBy(identity => identity.LocalTransactionId)
			.FirstOrDefault(group => group.Select(identity => identity.ImportId).Distinct(StringComparer.Ordinal).Count() > 1);
		if (conflictingLocalIdentity is not null)
		{
			return new PushYnabTransactionsResult(false, [],
				Error: $"Local transaction {conflictingLocalIdentity.Key} has multiple immutable YNAB import IDs. Review its sync records before retrying.",
				OperationStatus: YnabSyncStatus.Unknown);
		}

		IGrouping<string, YnabPushOperationIdentity>? duplicateIdentity = operationIdentities
			.GroupBy(identity => identity.ImportId, StringComparer.Ordinal)
			.FirstOrDefault(group => group.Select(identity => identity.LocalTransactionId).Distinct().Count() > 1);
		if (duplicateIdentity is not null)
		{
			return new PushYnabTransactionsResult(false, [],
				Error: $"Multiple local transactions have the same immutable YNAB import ID '{duplicateIdentity.Key}'. Review their sync records before retrying.",
				OperationStatus: YnabSyncStatus.Unknown);
		}

		Dictionary<Guid, string> importIdByTransactionId = operationIdentities
			.GroupBy(identity => identity.LocalTransactionId)
			.ToDictionary(group => group.Key, group => group.First().ImportId);
		foreach ((Guid transactionId, YnabPushOperation captured) in capturedOperations)
		{
			if (captured.Request?.ImportId is not null)
			{
				importIdByTransactionId[transactionId] = captured.Request.ImportId;
			}
		}
		HashSet<string> reservedImportIds = operationIdentities
			.Select(identity => identity.ImportId)
			.ToHashSet(StringComparer.Ordinal);
		foreach (YnabTransactionSplit txSplit in splitResult.TransactionSplits)
		{
			if (importIdByTransactionId.ContainsKey(txSplit.LocalTransactionId))
			{
				continue;
			}

			string candidate = YnabImportId.Generate(txSplit.LocalTransactionId);
			if (!reservedImportIds.Add(candidate))
			{
				return new PushYnabTransactionsResult(false, [],
					Error: $"The stable YNAB import ID for local transaction {txSplit.LocalTransactionId} is already reserved by another operation.",
					OperationStatus: YnabSyncStatus.Unknown);
			}
			importIdByTransactionId[txSplit.LocalTransactionId] = candidate;
		}

		// Track YNAB transaction ids already bound to a sync record for this receipt so recovery
		// can never double-bind two local transactions to one YNAB transaction (RECEIPTS-752).
		// Seed with the ids of already-synced siblings preserved from a prior push.
		HashSet<string> boundYnabTransactionIds = existingSyncRecords.Values
			.Where(r => r.SyncStatus == YnabSyncStatus.Synced && r.YnabTransactionId is not null)
			.Select(r => r.YnabTransactionId!)
			.ToHashSet();

		// 9. Create YNAB transactions and track sync
		List<PushedTransactionInfo> pushedTransactions = [];
		string? snapshotWarning = null;

		foreach (YnabTransactionSplit txSplit in splitResult.TransactionSplits)
		{
			Domain.Core.Transaction localTx = transactions.First(t => t.Id == txSplit.LocalTransactionId);

			// Skip transactions already in YNAB (allows retry after partial push)
			if (alreadyInYnab.Contains(localTx.Id))
			{
				continue;
			}

			string ynabAccountId = capturedOperations.TryGetValue(localTx.Id, out YnabPushOperation? capturedOperation)
					? capturedOperation.Request!.AccountId
					: accountToYnabId[localTx.AccountId];

			// import_id was assigned deterministically in the first pass above so occurrence
			// numbering stays stable across retries.
			string importId = importIdByTransactionId[txSplit.LocalTransactionId];

			// Materialize the complete remote request before acquiring a send claim. The
			// persisted snapshot, not mutable receipt state, is authoritative on retries.
			List<YnabSubTransaction>? subTransactions = null;
			string? categoryId = null;
			if (txSplit.SubTransactions.Count == 1)
			{
				categoryId = txSplit.SubTransactions[0].YnabCategoryId;
			}
			else if (txSplit.SubTransactions.Count > 1)
			{
				subTransactions = txSplit.SubTransactions
					.Select(st => new YnabSubTransaction(st.Milliunits, st.YnabCategoryId, null))
					.ToList();
			}

			YnabCreateTransactionRequest proposedRequest = capturedOperation?.Request ?? new(
	AccountId: ynabAccountId,
	Date: localTx.Date,
	Amount: txSplit.TotalMilliunits,
	Memo: $"Receipt: {receipt.Location} ({receipt.Date:yyyy-MM-dd})",
	PayeeName: receipt.Location,
	CategoryId: categoryId,
	Approved: false,
	SubTransactions: subTransactions,
	ImportId: importId);

			YnabPushOperation operation;
			string proposedSourceVersion = capturedOperation?.SourceVersion ??
					ComputeSourceVersion(request.ReceiptId, localTx.Id, proposedRequest);
			bool createDefinitelyRejected = false;
			try
			{
				operation = await syncRecordService.PreparePushOperationAsync(
					localTx.Id,
					budgetId,
					proposedRequest,
					proposedSourceVersion,
					cancellationToken);
			}
			catch (Exception ex)
			{
				return new PushYnabTransactionsResult(false, pushedTransactions,
					Error: $"Failed to persist the YNAB operation for local transaction {localTx.Id}: {ex.Message}");
			}

			if (operation.SyncStatus == YnabSyncStatus.Synced)
			{
				continue;
			}

			if (operation.SourceVersion.Length > 0 && operation.SourceVersion != proposedSourceVersion)
			{
				snapshotWarning = "The receipt changed after its original YNAB attempt. The saved operation snapshot was reconciled or retried without changing its import ID.";
			}

			if (operation.Request is null)
			{
				return new PushYnabTransactionsResult(false, pushedTransactions,
					Error: operation.LastError, OperationStatus: YnabSyncStatus.Unknown);
			}

			bool hasAmbiguousPredecessor = operation.SyncStatus == YnabSyncStatus.Unknown ||
				(operation.SyncStatus == YnabSyncStatus.Pending && operation.AttemptCount > 0);

			YnabPushOperationClaim? claim = await syncRecordService.TryClaimPushOperationAsync(
				operation.SyncRecordId,
				cancellationToken);
			if (claim is null)
			{
				// The row may have become Synced after Prepare observed it but before the
				// atomic claim. Re-read instead of hard-coding Pending from a null claim.
				return await ResolveClaimChangedResultAsync(localTx.Id, budgetId, pushedTransactions);
			}

			YnabCreateTransactionRequest persistedRequest = claim.Operation.Request
				?? throw new InvalidOperationException($"Claimed YNAB operation {claim.Operation.SyncRecordId} has no request snapshot.");
			// Another attempt may have completed between preparation and our claim.
			// Its outcome was not observed, so only recovery is safe in that case.
			hasAmbiguousPredecessor |= claim.Operation.AttemptCount != operation.AttemptCount + 1;
			bool createStarted = false;

			try
			{
				// Every retry first reconciles the immutable import ID. This covers a lost
				// response and a prior local status-write failure without issuing a second
				// create, even when the receipt was edited after the original attempt.
				if (claim.Operation.AttemptCount > 1)
				{
					string? reconciledId = await ynabApiClient.FindTransactionByImportIdAsync(
						budgetId,
						persistedRequest.AccountId,
						persistedRequest.ImportId!,
						persistedRequest.Date.AddDays(-1),
						cancellationToken);
					if (reconciledId is not null)
					{
						if (!boundYnabTransactionIds.Add(reconciledId))
						{
							string duplicateError = $"YNAB transaction '{reconciledId}' is already bound to another sync record " +
								$"for this receipt; refusing to double-bind local transaction {localTx.Id}.";
							bool failureRecorded = await syncRecordService.CompletePushOperationAsync(
								operation.SyncRecordId, claim.ClaimToken, YnabSyncStatus.Failed, null, duplicateError, CancellationToken.None);
							if (!failureRecorded)
							{
								return await ResolveClaimChangedResultAsync(localTx.Id, budgetId, pushedTransactions);
							}
							await LogPushEventAsync(request.ReceiptId, localTx.Id, success: false, duplicateError, CancellationToken.None);
							return new PushYnabTransactionsResult(false, pushedTransactions, Error: duplicateError);
						}

						if (!await CompleteOrObserveSyncedAsync(
							operation.SyncRecordId, claim.ClaimToken, localTx.Id, budgetId, reconciledId))
						{
							return await ResolveClaimChangedResultAsync(localTx.Id, budgetId, pushedTransactions);
						}
						pushedTransactions.Add(new PushedTransactionInfo(
							localTx.Id, reconciledId, persistedRequest.Amount, persistedRequest.SubTransactions?.Count ?? 1));
						await LogPushEventAsync(request.ReceiptId, localTx.Id, success: true, errorMessage: null, CancellationToken.None);
						continue;
					}
				}

				if (hasAmbiguousPredecessor)
				{
					throw new InvalidOperationException("The earlier send could not be found by its saved reference. Review YNAB before resolving this operation; no new transaction was sent.");
				}

				YnabCreateTransactionResponse ynabResponse;
				try
				{
					createStarted = true;
					ynabResponse = await ynabApiClient.CreateTransactionAsync(
						budgetId, persistedRequest, cancellationToken);
				}
				catch (HttpRequestException conflictEx) when (conflictEx.StatusCode == System.Net.HttpStatusCode.Conflict)
				{
					string? recoveredId = await ynabApiClient.FindTransactionByImportIdAsync(
						budgetId, persistedRequest.AccountId, persistedRequest.ImportId!, persistedRequest.Date.AddDays(-1), cancellationToken);

					if (recoveredId is null)
					{
						throw;
					}

					// Reject a recovered id already bound to another local transaction's sync
					// record for this receipt: binding it here would point two local transactions
					// at one YNAB transaction and silently drop this amount (RECEIPTS-752). Fail
					// loudly instead of reporting a false success. Add returns false if present.
					if (!boundYnabTransactionIds.Add(recoveredId))
					{
						string dupError = $"YNAB transaction '{recoveredId}' is already bound to another sync record " +
							$"for this receipt; refusing to double-bind local transaction {localTx.Id}.";

						bool failureRecorded = await syncRecordService.CompletePushOperationAsync(
							operation.SyncRecordId, claim.ClaimToken, YnabSyncStatus.Failed, null, dupError, CancellationToken.None);
						if (!failureRecorded)
						{
							return await ResolveClaimChangedResultAsync(localTx.Id, budgetId, pushedTransactions);
						}

						await LogPushEventAsync(request.ReceiptId, localTx.Id, success: false, dupError, cancellationToken);

						return new PushYnabTransactionsResult(false, pushedTransactions, Error: dupError);
					}

					if (!await CompleteOrObserveSyncedAsync(
						operation.SyncRecordId, claim.ClaimToken, localTx.Id, budgetId, recoveredId))
					{
						return await ResolveClaimChangedResultAsync(localTx.Id, budgetId, pushedTransactions);
					}

					pushedTransactions.Add(new PushedTransactionInfo(
						localTx.Id,
						recoveredId,
						persistedRequest.Amount,
						persistedRequest.SubTransactions?.Count ?? 1));

					await LogPushEventAsync(request.ReceiptId, localTx.Id, success: true, errorMessage: null, CancellationToken.None);
					continue;
				}
				catch (Exception createException) when (YnabWriteFailure.IsDefiniteRejection(createException))
				{
					// This filter only surrounds CreateTransactionAsync. Failures from the
					// reconciliation lookup above or inside the 409 recovery path cannot prove
					// whether an earlier create was accepted and must remain Unknown.
					createDefinitelyRejected = true;
					throw;
				}

				// Record the freshly created YNAB id so a later split in this push cannot
				// recover-bind onto it (RECEIPTS-752 double-bind guard).
				boundYnabTransactionIds.Add(ynabResponse.TransactionId);

				await LogPushEventAsync(request.ReceiptId, localTx.Id, success: true, errorMessage: null, CancellationToken.None);

				// Update sync record to Synced — separate error handling (Bug 6)
				try
				{
					if (!await CompleteOrObserveSyncedAsync(
						operation.SyncRecordId, claim.ClaimToken, localTx.Id, budgetId, ynabResponse.TransactionId))
					{
						throw new InvalidOperationException("the persisted operation claim was lost before completion");
					}
				}
				catch (Exception statusEx)
				{
					// YNAB accepted the request, so never mark it Failed. Best-effort an
					// explicit Unknown transition; if persistence is still unavailable the
					// existing claim lease prevents an immediate duplicate send and the next
					// retry reconciles the immutable import ID.
					string statusError = $"YNAB transaction created but sync record update failed: {statusEx.Message}";
					PushedTransactionInfo acceptedTransaction = new(
						localTx.Id,
						ynabResponse.TransactionId,
						persistedRequest.Amount,
						persistedRequest.SubTransactions?.Count ?? 1);
					try
					{
						bool unknownRecorded = await syncRecordService.CompletePushOperationAsync(
							operation.SyncRecordId,
							claim.ClaimToken,
							YnabSyncStatus.Unknown,
							ynabResponse.TransactionId,
							statusError,
							CancellationToken.None);
						if (!unknownRecorded)
						{
							pushedTransactions.Add(acceptedTransaction);
							return await ResolveClaimChangedResultAsync(localTx.Id, budgetId, pushedTransactions);
						}
					}
					catch (Exception unknownStatusException)
					{
						logger.LogWarning(unknownStatusException,
							"Failed to persist Unknown for accepted YNAB operation {OperationId}", operation.SyncRecordId);
					}

					pushedTransactions.Add(acceptedTransaction);

					return new PushYnabTransactionsResult(true, pushedTransactions,
						Error: $"YNAB transaction created but sync record update failed for transaction {localTx.Id}: {statusEx.Message}",
						OperationStatus: YnabSyncStatus.Unknown);
				}

				pushedTransactions.Add(new PushedTransactionInfo(
					localTx.Id,
					ynabResponse.TransactionId,
					persistedRequest.Amount,
					persistedRequest.SubTransactions?.Count ?? 1));
			}
			catch (Exception ex)
			{
				YnabSyncStatus failureStatus = (createDefinitelyRejected || !createStarted) && !hasAmbiguousPredecessor
					? YnabSyncStatus.Failed
					: YnabSyncStatus.Unknown;
				string operationError = failureStatus == YnabSyncStatus.Unknown
					? $"YNAB may have accepted the transaction: {ex.Message}. Retry to look up the saved operation reference."
					: ex.Message;
				try
				{
					bool failureRecorded = await syncRecordService.CompletePushOperationAsync(
						operation.SyncRecordId, claim.ClaimToken, failureStatus, null, operationError, CancellationToken.None);
					if (!failureRecorded)
					{
						return await ResolveClaimChangedResultAsync(localTx.Id, budgetId, pushedTransactions);
					}
				}
				catch (Exception persistenceException)
				{
					logger.LogWarning(persistenceException,
						"Failed to persist {Status} for YNAB operation {OperationId}", failureStatus, operation.SyncRecordId);
				}

				await LogPushEventAsync(request.ReceiptId, localTx.Id, success: false, operationError, CancellationToken.None);

				return new PushYnabTransactionsResult(false, pushedTransactions,
					Error: $"Failed to push YNAB transaction for local transaction {localTx.Id}: {operationError}",
					OperationStatus: failureStatus);
			}
		}

		return new PushYnabTransactionsResult(true, pushedTransactions,
			Error: snapshotWarning, OperationStatus: YnabSyncStatus.Synced);
	}

	private static string ComputeSourceVersion(Guid receiptId, Guid transactionId, YnabCreateTransactionRequest request)
	{
		string source = $"{receiptId:N}:{transactionId:N}:{JsonSerializer.Serialize(request)}";
		return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
	}

	private async Task<bool> CompleteOrObserveSyncedAsync(
		Guid operationId,
		Guid claimToken,
		Guid localTransactionId,
		string budgetId,
		string ynabTransactionId)
	{
		try
		{
			if (await syncRecordService.CompletePushOperationAsync(
				operationId, claimToken, YnabSyncStatus.Synced, ynabTransactionId, null, CancellationToken.None))
			{
				return true;
			}
		}
		catch (Exception ex)
		{
			// Publication can fail after the row commit. Re-read before declaring the
			// operation ambiguous so a durable same-id completion is still authoritative.
			logger.LogWarning(ex, "YNAB operation {OperationId} completion did not return normally; verifying durable state", operationId);
		}

		YnabSyncRecordDto? authoritative = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
			localTransactionId, YnabSyncType.TransactionPush, budgetId, CancellationToken.None);
		return authoritative is
		{
			SyncStatus: YnabSyncStatus.Synced,
			YnabTransactionId: not null,
		} && authoritative.YnabTransactionId == ynabTransactionId;
	}

	private async Task<PushYnabTransactionsResult> ResolveClaimChangedResultAsync(
		Guid localTransactionId,
		string budgetId,
		List<PushedTransactionInfo> pushedTransactions) =>
		await ResolveClaimChangedResultCoreAsync(localTransactionId, budgetId, pushedTransactions);

	private async Task<PushYnabTransactionsResult> ResolveClaimChangedResultCoreAsync(
		Guid localTransactionId,
		string budgetId,
		List<PushedTransactionInfo> pushedTransactions)
	{
		YnabSyncRecordDto? authoritative = await syncRecordService.GetByTransactionTypeAndBudgetAsync(
			localTransactionId, YnabSyncType.TransactionPush, budgetId, CancellationToken.None);
		YnabSyncStatus status = authoritative?.SyncStatus ?? YnabSyncStatus.Unknown;
		return new PushYnabTransactionsResult(
			status == YnabSyncStatus.Synced,
			pushedTransactions,
			Error: status == YnabSyncStatus.Synced
				? null
				: $"The YNAB operation claim changed while processing local transaction {localTransactionId}. Refresh its status before retrying.",
			OperationStatus: status);
	}

	// RECEIPTS-737: append one YnabSyncEvent per push attempt. Best-effort — a logging failure
	// must never fail the push itself, so swallow and warn. httpStatus/requestId come from the
	// transport-layer response context captured on the CreateTransaction call.
	private async Task LogPushEventAsync(Guid receiptId, Guid transactionId, bool success, string? errorMessage, CancellationToken cancellationToken)
	{
		try
		{
			await ynabSyncEventService.WriteAsync(
				YnabSyncEventType.Push,
				success,
				receiptId,
				transactionId,
				ynabResponseContext.LastStatusCode,
				errorMessage,
				ynabResponseContext.LastRequestId,
				cancellationToken);
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Failed to write YnabSyncEvent for receipt {ReceiptId} transaction {TransactionId}", receiptId, transactionId);
		}
	}
}
