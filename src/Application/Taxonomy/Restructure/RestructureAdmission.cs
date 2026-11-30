namespace Application.Taxonomy.Restructure;

/// <summary>
/// Whether an existing restructure stops a new one from beginning. Only one restructure can be unfinished at a time, and
/// a plan applies again only once its previous application is undone.
/// </summary>
public static class RestructureAdmission
{
	/// <summary>
	/// Whether an existing restructure in <paramref name="state"/> refuses a new application. <paramref name="samePlan"/>
	/// says whether it applied the plan being begun.
	/// </summary>
	public static bool Blocks(HistoricalOperationState state, bool samePlan) =>
		state != HistoricalOperationState.Undone && (samePlan || IsUnfinished(state));

	private static bool IsUnfinished(HistoricalOperationState state) => state is HistoricalOperationState.Preview
		or HistoricalOperationState.Applying or HistoricalOperationState.Cancelled or HistoricalOperationState.Undoing;
}
