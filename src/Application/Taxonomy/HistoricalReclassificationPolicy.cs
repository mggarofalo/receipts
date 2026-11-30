namespace Application.Taxonomy;

public static class HistoricalReclassificationPolicy
{
	public const int MaximumSelectedGroups = 25;
	public const int MaximumChunkSize = 100;

	/// <summary>
	/// Every header state change, and nothing else. The database trigger <c>taxonomy.guard_historical_operation</c>
	/// (AddHistoricalReclassification) enforces this same table; keep the two identical. Staying in the same state is
	/// always allowed, which is what makes a resumed apply, cancel or undo idempotent.
	/// </summary>
	private static readonly HashSet<(HistoricalOperationState From, HistoricalOperationState To)> Transitions =
	[
		(HistoricalOperationState.Preview, HistoricalOperationState.Applying),
		(HistoricalOperationState.Preview, HistoricalOperationState.Cancelled),
		(HistoricalOperationState.Applying, HistoricalOperationState.Completed),
		(HistoricalOperationState.Applying, HistoricalOperationState.Cancelled),
		(HistoricalOperationState.Completed, HistoricalOperationState.Undoing),
		(HistoricalOperationState.Cancelled, HistoricalOperationState.Undoing),
		(HistoricalOperationState.Undoing, HistoricalOperationState.Undone)
	];

	public static bool CanTransition(HistoricalOperationState from, HistoricalOperationState to) =>
		from == to || Transitions.Contains((from, to));

	public static HistoricalOperationState BeginApply(HistoricalOperationState state) =>
		Move(state, HistoricalOperationState.Applying, "Only a preview or interrupted apply can begin applying.");

	public static HistoricalOperationState Complete(HistoricalOperationState state) =>
		Move(state, HistoricalOperationState.Completed, "Only an apply in progress can complete.");

	public static HistoricalOperationState Cancel(HistoricalOperationState state) =>
		Move(state, HistoricalOperationState.Cancelled, "Only a preview or active apply can be cancelled.");

	public static HistoricalOperationState BeginUndo(HistoricalOperationState state) =>
		Move(state, HistoricalOperationState.Undoing, "Apply must complete or be cancelled before undo begins.");

	public static HistoricalOperationState FinishUndo(HistoricalOperationState state) =>
		Move(state, HistoricalOperationState.Undone, "Only an undo in progress can finish.");

	private static HistoricalOperationState Move(HistoricalOperationState from, HistoricalOperationState to, string refusal) =>
		CanTransition(from, to) ? to : throw new InvalidOperationException(refusal);

	public static HistoricalApplyPhase ApplyPhase(HistoricalOperationState state) => state switch
	{
		HistoricalOperationState.Preview or HistoricalOperationState.Applying => HistoricalApplyPhase.Open,
		HistoricalOperationState.Completed => HistoricalApplyPhase.Completed,
		_ => HistoricalApplyPhase.Withdrawn
	};

	public static bool IsApplyOpen(HistoricalOperationState state) => ApplyPhase(state) == HistoricalApplyPhase.Open;

	/// <summary>
	/// A purchase's apply outcome is decided once, from Pending. The database refuses any later change
	/// (MakeHistoricalOperationTransitionsExplicit).
	/// </summary>
	public static HistoricalItemState ApplyOutcome(HistoricalItemState state, HistoricalDecisionKind decision) =>
		state == HistoricalItemState.Pending ? Outcome(decision)
			: throw new InvalidOperationException("A purchase's apply outcome is already recorded.");

	/// <summary>Only a purchase the apply moved has an undo to decide, and it is decided once, from Pending.</summary>
	public static HistoricalItemState UndoOutcome(HistoricalItemState state, HistoricalItemState undoState,
		HistoricalDecisionKind decision) =>
		state == HistoricalItemState.Applied && undoState == HistoricalItemState.Pending ? Outcome(decision)
			: throw new InvalidOperationException("Only an applied purchase with no undo outcome can be undone.");

	private static HistoricalItemState Outcome(HistoricalDecisionKind decision) => decision switch
	{
		HistoricalDecisionKind.Append => HistoricalItemState.Applied,
		HistoricalDecisionKind.Conflict => HistoricalItemState.Conflicted,
		HistoricalDecisionKind.Skip => HistoricalItemState.Skipped,
		_ => throw new ArgumentOutOfRangeException(nameof(decision))
	};

	public static void ValidateSelection(IReadOnlyList<HistoricalGroupKey> selectedGroups,
		IReadOnlyList<HistoricalReclassificationItem> items)
	{
		if (selectedGroups.Count is < 1 or > MaximumSelectedGroups || selectedGroups.Distinct().Count() != selectedGroups.Count)
		{ throw new ArgumentException("Select between one and 25 distinct exact groups.", nameof(selectedGroups)); }
		HashSet<HistoricalGroupKey> selected = selectedGroups.ToHashSet();
		if (items.Select(item => item.ItemId).Distinct().Count() != items.Count || items.Any(item => !selected.Contains(item.Group)))
		{ throw new ArgumentException("Preview items must be distinct and belong to explicitly selected groups.", nameof(items)); }
		Guid[] operations = items.SelectMany(item => new[] { item.ApplyOperationId, item.UndoOperationId }).ToArray();
		if (operations.Any(id => id == Guid.Empty) || operations.Distinct().Count() != operations.Length)
		{ throw new ArgumentException("Each item needs distinct durable apply and undo operation IDs.", nameof(items)); }
	}

	public static HistoricalDecision Apply(HistoricalReclassificationItem item, Guid expectedTaxonomyRevision,
		HistoricalCurrentState current)
	{
		if (!current.Available) { return new(HistoricalDecisionKind.Skip, "source-unavailable"); }
		if (current.TaxonomyRevisionId != expectedTaxonomyRevision) { return new(HistoricalDecisionKind.Conflict, "taxonomy-changed"); }
		if (current.ItemRevision != item.ItemRevision || current.ReceiptRevision != item.ReceiptRevision || current.Group != item.Group)
		{ return new(HistoricalDecisionKind.Conflict, "source-changed"); }
		if (current.AssignmentId != item.ExpectedAssignmentId) { return new(HistoricalDecisionKind.Conflict, "assignment-changed"); }
		if (item.TargetCategoryId.HasValue && !current.CategorySelectable) { return new(HistoricalDecisionKind.Conflict, "target-unavailable"); }
		if (item.TargetCategoryId == item.PreviousCategoryId) { return new(HistoricalDecisionKind.Skip, "already-selected-category"); }
		return new(HistoricalDecisionKind.Append);
	}

	/// <summary>
	/// The one undo guard. A recorded effect is compensated only while the exact assignment it wrote is still current;
	/// category equality never proves ownership, so a later edit blocks undo even if it chose the same category. History
	/// is never deleted: the caller appends compensation. CategorySelectable refers to the previous category here.
	/// </summary>
	/// <remarks>
	/// Unlike <see cref="Apply"/>, this deliberately ignores the purchase's source. Source text edits alone do not
	/// prevent undo (docs/historical-reclassification.md, "Conditional undo"; the automatic-classification-activity
	/// spec's conditional correction), so neither the raw source nor the item and receipt revisions are compared: a
	/// description edit gives the purchase a new revision. The exact-assignment check alone decides ownership.
	/// </remarks>
	public static HistoricalDecision Undo(HistoricalReclassificationItem item, Guid? appliedAssignmentId,
		Guid expectedTaxonomyRevision, HistoricalCurrentState current)
	{
		if (appliedAssignmentId is null || appliedAssignmentId == Guid.Empty) { return new(HistoricalDecisionKind.Skip, "not-applied"); }
		if (!current.Available) { return new(HistoricalDecisionKind.Skip, "source-unavailable"); }
		if (current.AssignmentId != appliedAssignmentId) { return new(HistoricalDecisionKind.Conflict, "assignment-no-longer-owned"); }
		if (current.TaxonomyRevisionId != expectedTaxonomyRevision) { return new(HistoricalDecisionKind.Conflict, "taxonomy-changed"); }
		if (item.PreviousCategoryId.HasValue && !current.CategorySelectable) { return new(HistoricalDecisionKind.Conflict, "previous-category-unavailable"); }
		return new(HistoricalDecisionKind.Append);
	}

	public static ClassificationCommand Command(HistoricalReclassificationItem item, Guid revisionId, string reason) =>
		new(item.TargetCategoryId, revisionId, item.ExpectedAssignmentId, item.ApplyOperationId, reason);

	public static ClassificationCommand UndoCommand(HistoricalReclassificationItem item, Guid appliedAssignmentId, Guid revisionId, string reason) =>
		new(item.PreviousCategoryId, revisionId, appliedAssignmentId, item.UndoOperationId, reason);

	public static IReadOnlyList<HistoricalItemResult> NextChunk(HistoricalOperationState state,
		IReadOnlyList<HistoricalItemResult> items, int limit)
	{
		if (limit is < 1 or > MaximumChunkSize) { throw new ArgumentOutOfRangeException(nameof(limit)); }
		return IsApplyOpen(state)
			? items.Where(item => item.State == HistoricalItemState.Pending).Take(limit).ToArray()
			: [];
	}
}
