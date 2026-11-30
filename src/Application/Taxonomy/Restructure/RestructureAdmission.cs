namespace Application.Taxonomy.Restructure;

/// <summary>
/// Whether an existing restructure stops a new one from beginning. Only one restructure can be unfinished at a time, and
/// a plan applies again only once its previous application is undone. A cancelled restructure is finished: it ended
/// early, the purchases it moved stay moved, and like a completed one it can be undone only while the categories still
/// match what it left. So it never stands in a later restructure's way, which would otherwise leave a cancelled one,
/// followed by any category edit, blocking every restructure until that edit was reverted.
/// </summary>
public static class RestructureAdmission
{
	/// <summary>
	/// Whether an existing restructure in <paramref name="state"/> refuses a new application. <paramref name="samePlan"/>
	/// says whether it applied the plan being begun.
	/// </summary>
	public static bool Blocks(HistoricalOperationState state, bool samePlan) =>
		state != HistoricalOperationState.Undone && (samePlan || IsUnfinished(state));

	/// <summary>
	/// Whether a restructure in <paramref name="state"/> is still being applied or undone. Nothing else may begin, or begin
	/// undoing, while one is.
	/// </summary>
	public static bool IsUnfinished(HistoricalOperationState state) => state is HistoricalOperationState.Preview
		or HistoricalOperationState.Applying or HistoricalOperationState.Undoing;
}
