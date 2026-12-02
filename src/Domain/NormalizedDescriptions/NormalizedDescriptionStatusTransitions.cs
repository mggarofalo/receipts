namespace Domain.NormalizedDescriptions;

/// <summary>
/// The lifecycle of a <see cref="NormalizedDescriptionStatus"/>: which moves are allowed, and what each move
/// must do to the rows around it. Every status change in the application is checked against this table.
/// </summary>
/// <remarks>
/// Creating a row is not a transition (a new row may start in any status), and neither is restoring a
/// backup, which writes a snapshot as it was recorded.
/// </remarks>
public static class NormalizedDescriptionStatusTransitions
{
	private static readonly IReadOnlyDictionary<NormalizedDescriptionStatus, NormalizedDescriptionStatus[]> Allowed =
		new Dictionary<NormalizedDescriptionStatus, NormalizedDescriptionStatus[]>
		{
			// Approve, or reject as garbage text.
			[NormalizedDescriptionStatus.PendingReview] = [NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected],
			// Send back to review, or reject.
			[NormalizedDescriptionStatus.Active] = [NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Rejected],
			// Reinstate. Only an explicit decision to keep the text (the admin, or a template naming it) brings it
			// back. An admin's reinstatement also links back what the rejection unlinked (RestoresLinks); those purchases then
			// await review again.
			[NormalizedDescriptionStatus.Rejected] = [NormalizedDescriptionStatus.Active],
		};

	/// <summary>The statuses a row in <paramref name="from"/> may move to. Never includes <paramref name="from"/> itself.</summary>
	public static IReadOnlyCollection<NormalizedDescriptionStatus> From(NormalizedDescriptionStatus from) =>
		Allowed.TryGetValue(from, out NormalizedDescriptionStatus[]? targets) ? targets : [];

	public static bool IsAllowed(NormalizedDescriptionStatus from, NormalizedDescriptionStatus to) => From(from).Contains(to);

	/// <summary>
	/// A scoped source mapping may only point at an Active row, so every move to another status revokes
	/// the row's active mappings.
	/// </summary>
	public static bool RevokesSourceMappings(NormalizedDescriptionStatus to) => to != NormalizedDescriptionStatus.Active;

	/// <summary>
	/// A rejected row is a tombstone: its receipt items and templates are unlinked so they fall back to
	/// unnormalized instead of reporting under text the reviewer called garbage.
	/// </summary>
	public static bool DetachesLinks(NormalizedDescriptionStatus to) => to == NormalizedDescriptionStatus.Rejected;

	/// <summary>
	/// Reinstating a rejected row can undo its rejection: the receipt items and templates the rejection unlinked are
	/// linked back, where nothing has changed them since. Only an admin's explicit status change does this; a template
	/// reinstating its own name links only itself.
	/// </summary>
	public static bool RestoresLinks(NormalizedDescriptionStatus from, NormalizedDescriptionStatus to) =>
		from == NormalizedDescriptionStatus.Rejected && to == NormalizedDescriptionStatus.Active;
}
