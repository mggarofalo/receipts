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
		pushStatus == YnabSyncStatus.Synced ||
		MemoRecordsAMatch(memoStatus, memoYnabTransactionId) && !PushNeedsReconciliation(pushStatus, pushAttemptCount);

	// Memo sync binds its record to the YNAB transaction it matched. A record with no binding
	// proves nothing: it may have been created before its claim was won, or its match may
	// have been deleted from YNAB before the memo was written.
	private static bool MemoRecordsAMatch(YnabSyncStatus? memoStatus, string? memoYnabTransactionId) =>
		memoStatus == YnabSyncStatus.Synced || !string.IsNullOrEmpty(memoYnabTransactionId);

	// A send that YNAB may have accepted keeps its own repair path, which looks the send up
	// by its import ID and never creates a second transaction. A memo match must not skip it.
	private static bool PushNeedsReconciliation(YnabSyncStatus? pushStatus, int pushAttemptCount) =>
		pushStatus == YnabSyncStatus.Unknown ||
		pushStatus == YnabSyncStatus.Pending && pushAttemptCount > 0;
}
