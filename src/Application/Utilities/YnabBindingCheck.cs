using Application.Models.Ynab;

namespace Application.Utilities;

/// <summary>
/// Checks a person's choice of YNAB transaction for a payment before binding them. There is
/// no override: a binding that fails one of these would keep a payment out of every push
/// while YNAB does not hold its spending.
/// </summary>
public static class YnabBindingCheck
{
	public const string DifferentAccount = "The YNAB transaction is in a different account.";
	public const string DifferentAmount = "The YNAB transaction's amount does not match the payment.";
	public const string BoundToAnotherPayment = "The YNAB transaction is already bound to another payment.";

	public static string? Refusal(YnabTransaction candidate, string expectedAccountId, long expectedAmount, bool boundToAnotherPayment)
	{
		if (!string.Equals(candidate.AccountId, expectedAccountId, StringComparison.Ordinal))
		{
			return DifferentAccount;
		}

		if (candidate.Amount != expectedAmount)
		{
			return DifferentAmount;
		}

		return boundToAnotherPayment ? BoundToAnotherPayment : null;
	}
}
