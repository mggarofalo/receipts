using Application.Utilities;
using Common;
using FluentAssertions;

namespace Application.Tests.Utilities;

public class YnabTransactionPresenceTests
{
	[Theory]
	[InlineData(YnabSyncStatus.Synced, 1, null, null, true)]
	[InlineData(YnabSyncStatus.Synced, 1, YnabSyncStatus.Failed, null, true)]
	[InlineData(null, 0, YnabSyncStatus.Synced, "ynab-1", true)]
	[InlineData(null, 0, YnabSyncStatus.Synced, null, true)]
	[InlineData(null, 0, YnabSyncStatus.Failed, "ynab-1", true)]
	[InlineData(null, 0, YnabSyncStatus.Failed, null, false)]
	[InlineData(null, 0, YnabSyncStatus.Failed, "", false)]
	[InlineData(null, 0, YnabSyncStatus.Pending, null, false)]
	[InlineData(YnabSyncStatus.Unknown, 1, YnabSyncStatus.Synced, "ynab-1", false)]
	[InlineData(YnabSyncStatus.Pending, 1, YnabSyncStatus.Synced, "ynab-1", false)]
	[InlineData(YnabSyncStatus.Pending, 0, YnabSyncStatus.Synced, "ynab-1", true)]
	[InlineData(YnabSyncStatus.Failed, 1, YnabSyncStatus.Failed, "ynab-1", true)]
	[InlineData(YnabSyncStatus.Failed, 1, null, null, false)]
	[InlineData(null, 0, null, null, false)]
	public void IsAlreadyInYnab_ReflectsWhatTheRecordsProve(
		YnabSyncStatus? pushStatus,
		int pushAttemptCount,
		YnabSyncStatus? memoStatus,
		string? memoYnabTransactionId,
		bool expected)
	{
		bool actual = YnabTransactionPresence.IsAlreadyInYnab(
			pushStatus, pushAttemptCount, memoStatus, memoYnabTransactionId);

		actual.Should().Be(expected);
	}
}
