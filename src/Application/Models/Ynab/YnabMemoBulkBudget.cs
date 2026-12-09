namespace Application.Models.Ynab;

/// <summary>
/// How a bulk memo sync spends the YNAB rate-limit budget. <see cref="CanSpend"/> is asked
/// before each YNAB call; a payment whose call it refuses gets the error <see cref="DeferredError"/> describes.
/// </summary>
public sealed record YnabMemoBulkBudget(Func<int, bool> CanSpend, Func<string> DeferredError)
{
	public static readonly YnabMemoBulkBudget Unlimited = new(_ => true, () => string.Empty);
}

/// <summary>A local payment bound to a YNAB transaction by its push or memo record.</summary>
public sealed record YnabTransactionBinding(string YnabTransactionId, Guid LocalTransactionId);
