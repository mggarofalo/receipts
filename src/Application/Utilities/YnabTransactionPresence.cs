using Common;

namespace Application.Utilities;

/// <summary>
/// What a transaction's local YNAB sync records prove about its presence in YNAB. The push
/// uses it to never send a transaction that is already there, and the receipt status uses it
/// so it never invites a push that the push would refuse.
/// </summary>
public static class YnabTransactionPresence
{
	/// <param name="pushStatus">The transaction's push record status, or null when it has none.</param>
	/// <param name="pushAttemptCount">How many sends the push record has started.</param>
	/// <param name="memoStatus">The transaction's memo-update record status, or null when it has none.</param>
	/// <param name="memoYnabTransactionId">The YNAB transaction the memo record is bound to, if any.</param>
	public static bool IsAlreadyInYnab(
		YnabSyncStatus? pushStatus,
		int pushAttemptCount,
		YnabSyncStatus? memoStatus,
		string? memoYnabTransactionId) =>
		pushStatus == YnabSyncStatus.Synced || memoStatus is not null;
}
