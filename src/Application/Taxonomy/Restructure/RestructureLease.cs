namespace Application.Taxonomy.Restructure;

/// <summary>
/// A restructure moves purchases only while an administrator drives it, one chunk at a time, and category edits are
/// refused until it finishes. Nothing drives it in the background, so a restructure nobody has advanced for
/// <see cref="IdleLimit"/> is treated as walked away from: the next category edit cancels it instead of waiting forever.
/// Cancelling keeps every purchase it already moved, and it can still be undone.
/// </summary>
public static class RestructureLease
{
	public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);

	/// <summary>
	/// Whether an apply that last made progress at <paramref name="lastProgress"/> has been walked away from. An undo never
	/// is: its categories are already back, and it can always be finished, so it keeps refusing edits until it is.
	/// </summary>
	public static bool IsAbandoned(HistoricalOperationState state, DateTimeOffset lastProgress, DateTimeOffset now) =>
		state is HistoricalOperationState.Preview or HistoricalOperationState.Applying && now - lastProgress >= IdleLimit;
}
