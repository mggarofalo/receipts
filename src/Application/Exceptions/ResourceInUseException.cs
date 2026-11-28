using Application.Models;

namespace Application.Exceptions;

/// <summary>
/// A delete rejected because other rows still reference the target (409). The service that
/// owns the delete raises it from inside the delete's transaction, so the reference check and
/// the delete see the same data. Each factory names one guard; its counts ride as extensions.
/// </summary>
public sealed class ResourceInUseException : RejectionException
{
	private ResourceInUseException(string detail, IReadOnlyDictionary<string, object?> extensions)
		: base(409, detail, extensions: extensions)
	{
	}

	public static ResourceInUseException AccountHasCards(int cardCount) => new(
		$"Cannot delete — {cardCount} card(s) reference this account",
		new Dictionary<string, object?> { ["cardCount"] = cardCount });

	public static ResourceInUseException AccountHasTransactions(int transactionCount) => new(
		$"Cannot delete — {transactionCount} transaction(s) reference this account",
		new Dictionary<string, object?> { ["transactionCount"] = transactionCount });

	public static ResourceInUseException CardHasTransactions(int transactionCount) => new(
		$"Cannot delete — {transactionCount} transaction(s) reference this card",
		new Dictionary<string, object?> { ["transactionCount"] = transactionCount });

	public static ResourceInUseException CategoryHasReceiptItems(int receiptItemCount) => new(
		$"Cannot delete — {receiptItemCount} receipt item(s) use this category",
		new Dictionary<string, object?> { ["receiptItemCount"] = receiptItemCount });

	/// <summary>The count and a sample of affected receipts, which the client lists.</summary>
	public static ResourceInUseException SubcategoryHasReceiptItems(SubcategoryUsage usage) => new(
		$"Cannot delete — {usage.ReceiptItemCount} receipt item(s) use this subcategory",
		new Dictionary<string, object?>
		{
			["receiptItemCount"] = usage.ReceiptItemCount,
			["affectedReceipts"] = usage.AffectedReceipts.Select(r => new { id = r.ReceiptId, date = r.Date.ToString("yyyy-MM-dd"), location = r.Location, isDeleted = r.IsDeleted }).ToList(),
		});
}
