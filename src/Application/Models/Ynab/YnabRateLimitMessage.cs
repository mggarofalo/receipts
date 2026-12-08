namespace Application.Models.Ynab;

/// <summary>The error a bulk YNAB action gives a receipt it refuses for lack of rate-limit budget.</summary>
public static class YnabRateLimitMessage
{
	public static string WouldBeExceeded(YnabRateLimitStatus status) =>
		$"YNAB API rate limit would be exceeded. {status.RemainingRequests}/{status.MaxRequests} requests remaining."
		+ (status.WindowResetAt.HasValue ? $" Try again after {status.WindowResetAt.Value:HH:mm:ss} UTC." : "");
}
