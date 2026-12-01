using Infrastructure.Entities.Core;

namespace Infrastructure.Interfaces.Repositories;

/// <summary>
/// One live transaction of a receipt together with its YNAB sync records in one budget.
/// A transaction with no records is still listed, so a receipt-level reading can see it.
/// </summary>
public sealed record ReceiptTransactionSyncRecords(
	Guid ReceiptId,
	Guid TransactionId,
	IReadOnlyList<YnabSyncRecordEntity> Records);
