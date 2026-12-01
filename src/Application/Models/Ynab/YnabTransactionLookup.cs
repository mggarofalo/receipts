namespace Application.Models.Ynab;

/// <summary>
/// What YNAB says about one transaction looked up by id. YNAB answers 404 both for a missing
/// transaction and for a missing budget, so a 404 alone does not prove the transaction is gone.
/// </summary>
public abstract record YnabTransactionLookup
{
	private YnabTransactionLookup()
	{
	}

	public sealed record Found(YnabTransaction Transaction) : YnabTransactionLookup;

	/// <summary>
	/// YNAB proves the transaction no longer exists: it is flagged deleted, or the budget it
	/// was looked up in exists and does not hold it.
	/// </summary>
	public sealed record Gone : YnabTransactionLookup;

	/// <summary>
	/// YNAB answered not found, but did not confirm the budget exists. The transaction may
	/// still be in YNAB.
	/// </summary>
	public sealed record Unconfirmed : YnabTransactionLookup;
}
