namespace Application.Models.Ynab;

/// <summary>How many receipts a bulk memo sync may spend YNAB requests on, and why it refuses the rest.</summary>
public sealed record YnabMemoBulkBudget(int MaxReceiptsNeedingYnab, string DeferredError)
{
	public static YnabMemoBulkBudget Unlimited { get; } = new(int.MaxValue, string.Empty);
}
