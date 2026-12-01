using Application.NormalizationAi;

namespace Application.Classification;

/// <summary>One category assistance attempt. Stored and published as the lowercase wire name.</summary>
public enum CategoryAssistanceAttemptState
{
	Queued, Dispatching, Suggested, Abstained, Failed, Stale, Indeterminate, Applied, Accepted, Dismissed,
}

/// <summary>
/// The attempt lifecycle. This file is the only place its legal moves, its wire names and its state sets are
/// written down; the attempt entity changes state only through moves checked against <see cref="Table"/>.
/// </summary>
public static class CategoryAssistanceAttemptLifecycle
{
	public static readonly NormalizationAiLifecycle<CategoryAssistanceAttemptState> Table = new(
		new Dictionary<CategoryAssistanceAttemptState, CategoryAssistanceAttemptState[]>
		{
			// Dispatch starts (first stage, or a staged second stage); invalid input or an invalid stage fails it;
			// a changed fence, the deferral cap, a settings save or a restore retires it. Never sent, never debited.
			[CategoryAssistanceAttemptState.Queued] = [CategoryAssistanceAttemptState.Dispatching,
				CategoryAssistanceAttemptState.Failed, CategoryAssistanceAttemptState.Stale],
			// The worker completes it (a late or no longer current result is stale); the second stage is staged for
			// the next UTC day (back to queued); the lease lapses or a restore revokes the call (indeterminate).
			[CategoryAssistanceAttemptState.Dispatching] = [CategoryAssistanceAttemptState.Queued,
				CategoryAssistanceAttemptState.Suggested, CategoryAssistanceAttemptState.Abstained,
				CategoryAssistanceAttemptState.Failed, CategoryAssistanceAttemptState.Stale,
				CategoryAssistanceAttemptState.Indeterminate],
			// A reviewer decides it; a strong match is written automatically; a settings save or restore retires it.
			[CategoryAssistanceAttemptState.Suggested] = [CategoryAssistanceAttemptState.Accepted,
				CategoryAssistanceAttemptState.Dismissed, CategoryAssistanceAttemptState.Applied,
				CategoryAssistanceAttemptState.Stale],
			[CategoryAssistanceAttemptState.Abstained] = [CategoryAssistanceAttemptState.Accepted,
				CategoryAssistanceAttemptState.Dismissed, CategoryAssistanceAttemptState.Stale],
			// Automatic writes were switched off or the thresholds no longer call the match strong: later saves of
			// the source go back to review. Applied holds no pending slot, so a settings save leaves it alone, and
			// its fences (settings revision, restore generation) already keep it from being written again.
			[CategoryAssistanceAttemptState.Applied] = [CategoryAssistanceAttemptState.Suggested],
			[CategoryAssistanceAttemptState.Failed] = [],
			[CategoryAssistanceAttemptState.Stale] = [],
			// Terminal on purpose: the call may have been billed and answered, so it is never resent, and a late
			// answer is not trusted. Its debit is kept.
			[CategoryAssistanceAttemptState.Indeterminate] = [],
			[CategoryAssistanceAttemptState.Accepted] = [],
			[CategoryAssistanceAttemptState.Dismissed] = [],
		},
		new Dictionary<CategoryAssistanceAttemptState, string>
		{
			[CategoryAssistanceAttemptState.Queued] = "queued",
			[CategoryAssistanceAttemptState.Dispatching] = "dispatching",
			[CategoryAssistanceAttemptState.Suggested] = "suggested",
			[CategoryAssistanceAttemptState.Abstained] = "abstained",
			[CategoryAssistanceAttemptState.Failed] = "failed",
			[CategoryAssistanceAttemptState.Stale] = "stale",
			[CategoryAssistanceAttemptState.Indeterminate] = "indeterminate",
			[CategoryAssistanceAttemptState.Applied] = "applied",
			[CategoryAssistanceAttemptState.Accepted] = "accepted",
			[CategoryAssistanceAttemptState.Dismissed] = "dismissed",
		});

	/// <summary>States that count against the pending limit: unsent, in flight, or waiting for review.</summary>
	public static readonly IReadOnlyList<CategoryAssistanceAttemptState> HoldsPendingSlot =
	[
		CategoryAssistanceAttemptState.Queued, CategoryAssistanceAttemptState.Dispatching,
		CategoryAssistanceAttemptState.Suggested, CategoryAssistanceAttemptState.Abstained,
	];

	/// <summary>States a reviewer can decide.</summary>
	public static readonly IReadOnlyList<CategoryAssistanceAttemptState> Reviewable =
		[CategoryAssistanceAttemptState.Suggested, CategoryAssistanceAttemptState.Abstained];

	/// <summary>
	/// The one retire set. A settings save, a restore and a changed queue fence all move these to stale: they are
	/// unsent or undecided, so nothing billed is lost. A started dispatch is not in it; it finishes on its own
	/// (stale when no longer current), and only a restore revokes it as indeterminate.
	/// </summary>
	public static readonly IReadOnlyList<CategoryAssistanceAttemptState> Retirable =
	[
		CategoryAssistanceAttemptState.Queued, CategoryAssistanceAttemptState.Suggested,
		CategoryAssistanceAttemptState.Abstained,
	];

	/// <summary>The state a dispatch outcome is stored as. Written out so renaming an outcome cannot change stored data.</summary>
	public static CategoryAssistanceAttemptState FromOutcome(CategoryAssistanceAttemptOutcome outcome) => outcome switch
	{
		CategoryAssistanceAttemptOutcome.Suggested => CategoryAssistanceAttemptState.Suggested,
		CategoryAssistanceAttemptOutcome.Abstained => CategoryAssistanceAttemptState.Abstained,
		CategoryAssistanceAttemptOutcome.Failed => CategoryAssistanceAttemptState.Failed,
		CategoryAssistanceAttemptOutcome.Stale => CategoryAssistanceAttemptState.Stale,
		CategoryAssistanceAttemptOutcome.Indeterminate => CategoryAssistanceAttemptState.Indeterminate,
		_ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown dispatch outcome."),
	};

	public static string ToWire(this CategoryAssistanceAttemptState state) => Table.ToWire(state);
}
