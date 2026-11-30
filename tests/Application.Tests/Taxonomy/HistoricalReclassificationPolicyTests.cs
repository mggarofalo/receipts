using Application.Taxonomy;
using FluentAssertions;

namespace Application.Tests.Taxonomy;

public class HistoricalReclassificationPolicyTests
{
	private static readonly Guid Revision = Guid.NewGuid();
	private static readonly HistoricalGroupKey Group = new("Store", "MILK 2L", null);
	private static HistoricalReclassificationItem Item() => new(Guid.NewGuid(), Guid.NewGuid(), Group,
		Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
	private static HistoricalCurrentState Current(HistoricalReclassificationItem item) =>
		new(true, item.Group, item.ItemRevision, item.ReceiptRevision, item.ExpectedAssignmentId, Revision, true);

	[Fact]
	public void ExplicitManualRefinementUsesExistingAssignmentCompareAndSwap()
	{
		HistoricalReclassificationItem item = Item();
		HistoricalDecision actual = HistoricalReclassificationPolicy.Apply(item, Revision, Current(item));
		Assert.Equal(HistoricalDecisionKind.Append, actual.Kind);
		Assert.Equal(new ClassificationCommand(item.TargetCategoryId, Revision, item.ExpectedAssignmentId,
			item.ApplyOperationId, "historical refinement"),
			HistoricalReclassificationPolicy.Command(item, Revision, "historical refinement"));
	}

	[Fact]
	public void ApplyRejectsStaleSourceTaxonomyAndAssignmentIndependently()
	{
		HistoricalReclassificationItem item = Item();
		HistoricalCurrentState current = Current(item);
		HistoricalCurrentState[] changed = [current with { ItemRevision = Guid.NewGuid() },
			current with { ReceiptRevision = Guid.NewGuid() }, current with { Group = Group with { RawDescription = "milk 2l" } },
			current with { AssignmentId = Guid.NewGuid() }, current with { TaxonomyRevisionId = Guid.NewGuid() }];
		foreach (HistoricalCurrentState state in changed)
		{
			Assert.Equal(HistoricalDecisionKind.Conflict, HistoricalReclassificationPolicy.Apply(item, Revision, state).Kind);
		}
		Assert.Equal(HistoricalDecisionKind.Skip, HistoricalReclassificationPolicy.Apply(item, Revision, current with { Available = false }).Kind);
	}

	[Fact]
	public void UndoOnlyAppendsWhenTheExactAppliedAssignmentIsStillCurrent()
	{
		HistoricalReclassificationItem item = Item();
		Guid applied = Guid.NewGuid();
		HistoricalCurrentState owned = Current(item) with { AssignmentId = applied };
		Assert.Equal(HistoricalDecisionKind.Append, HistoricalReclassificationPolicy.Undo(item, applied, Revision, owned).Kind);
		Assert.Equal(HistoricalDecisionKind.Conflict, HistoricalReclassificationPolicy.Undo(item, applied, Revision, Current(item)).Kind);
		Assert.Equal(HistoricalDecisionKind.Skip, HistoricalReclassificationPolicy.Undo(item, null, Revision, owned).Kind);
		ClassificationCommand actual = HistoricalReclassificationPolicy.UndoCommand(item, applied, Revision, "undo refinement");
		Assert.Equal(item.PreviousCategoryId, actual.CategoryId);
		Assert.Equal(applied, actual.ExpectedAssignmentId);
		Assert.Equal(item.UndoOperationId, actual.OperationId);
	}

	[Fact]
	public void ExactGroupSelectionDoesNotIncludeUnseenGroupsOrNormalizeRawText()
	{
		HistoricalReclassificationItem item = Item();
		HistoricalReclassificationItem unseen = Item() with { Group = Group with { ItemCode = "123" } };
		Assert.Throws<ArgumentException>(() => HistoricalReclassificationPolicy.ValidateSelection([Group], [item, unseen]));
		Assert.Throws<ArgumentException>(() => HistoricalReclassificationPolicy.ValidateSelection([Group], [item, item]));
		HistoricalReclassificationPolicy.ValidateSelection([Group], [item]);
	}

	[Fact]
	public void RestartUsesPendingRowsOnlyAndCancellationStopsNewChunks()
	{
		HistoricalItemResult applied = new(Item(), HistoricalItemState.Applied, Guid.NewGuid(), null);
		HistoricalItemResult pending = new(Item(), HistoricalItemState.Pending, null, null);
		HistoricalItemResult conflict = new(Item(), HistoricalItemState.Conflicted, null, "assignment-changed");
		Assert.Equal(new[] { pending }, HistoricalReclassificationPolicy.NextChunk(HistoricalOperationState.Applying, [applied, pending, conflict], 1));
		Assert.Empty(HistoricalReclassificationPolicy.NextChunk(HistoricalOperationState.Cancelled, [pending], 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => HistoricalReclassificationPolicy.NextChunk(HistoricalOperationState.Applying, [pending], 101));
	}

	[Fact]
	public void LifecycleAllowsRestartAndUndoAfterPartialCancellationButNeverResumesCancelledApply()
	{
		Assert.Equal(HistoricalOperationState.Applying, HistoricalReclassificationPolicy.BeginApply(HistoricalOperationState.Preview));
		Assert.Equal(HistoricalOperationState.Applying, HistoricalReclassificationPolicy.BeginApply(HistoricalOperationState.Applying));
		Assert.Equal(HistoricalOperationState.Cancelled, HistoricalReclassificationPolicy.Cancel(HistoricalOperationState.Applying));
		Assert.Throws<InvalidOperationException>(() => HistoricalReclassificationPolicy.BeginApply(HistoricalOperationState.Cancelled));
		Assert.Equal(HistoricalOperationState.Undoing, HistoricalReclassificationPolicy.BeginUndo(HistoricalOperationState.Cancelled));
		Assert.Equal(HistoricalOperationState.Undoing, HistoricalReclassificationPolicy.BeginUndo(HistoricalOperationState.Completed));
		Assert.Throws<InvalidOperationException>(() => HistoricalReclassificationPolicy.BeginUndo(HistoricalOperationState.Applying));
	}

	[Fact]
	public void NoOpAndUnclassifiedRestorationDoNotNeedSelectableCategory()
	{
		HistoricalReclassificationItem item = Item();
		HistoricalReclassificationItem noOp = item with { TargetCategoryId = item.PreviousCategoryId };
		Assert.Equal(HistoricalDecisionKind.Skip, HistoricalReclassificationPolicy.Apply(noOp, Revision, Current(item)).Kind);
		Guid applied = Guid.NewGuid();
		Assert.Equal(HistoricalDecisionKind.Append, HistoricalReclassificationPolicy.Undo(item with { PreviousCategoryId = null },
			applied, Revision, Current(item) with { AssignmentId = applied, CategorySelectable = false }).Kind);
	}

	[Fact]
	public void UndoRefusesNewTaxonomyOrUnavailablePreviousCategory()
	{
		HistoricalReclassificationItem item = Item();
		Guid applied = Guid.NewGuid();
		HistoricalCurrentState current = Current(item) with { AssignmentId = applied };
		Assert.Equal(HistoricalDecisionKind.Conflict, HistoricalReclassificationPolicy.Undo(item, applied, Revision,
			current with { TaxonomyRevisionId = Guid.NewGuid() }).Kind);
		Assert.Equal(HistoricalDecisionKind.Conflict, HistoricalReclassificationPolicy.Undo(item, applied, Revision,
			current with { CategorySelectable = false }).Kind);
	}

	// The trigger taxonomy.guard_historical_operation (AddHistoricalReclassification), copied independently so a
	// change to either side fails here rather than drifting silently.
	private static readonly (HistoricalOperationState From, HistoricalOperationState To)[] TriggerTransitions =
	[
		(HistoricalOperationState.Preview, HistoricalOperationState.Applying),
		(HistoricalOperationState.Preview, HistoricalOperationState.Cancelled),
		(HistoricalOperationState.Applying, HistoricalOperationState.Completed),
		(HistoricalOperationState.Applying, HistoricalOperationState.Cancelled),
		(HistoricalOperationState.Cancelled, HistoricalOperationState.Undoing),
		(HistoricalOperationState.Completed, HistoricalOperationState.Undoing),
		(HistoricalOperationState.Undoing, HistoricalOperationState.Undone)
	];

	public static TheoryData<HistoricalOperationState, HistoricalOperationState> AllStatePairs()
	{
		TheoryData<HistoricalOperationState, HistoricalOperationState> pairs = [];
		foreach (HistoricalOperationState from in Enum.GetValues<HistoricalOperationState>())
		{
			foreach (HistoricalOperationState to in Enum.GetValues<HistoricalOperationState>()) { pairs.Add(from, to); }
		}
		return pairs;
	}

	[Fact]
	public void AllStatePairsCoverEveryCombination() => AllStatePairs().Should().HaveCount(36);

	[Theory]
	[MemberData(nameof(AllStatePairs))]
	public void CanTransitionMatchesTheDatabaseTriggerTableAndAllowsStayingInPlace(HistoricalOperationState from,
		HistoricalOperationState to) =>
		HistoricalReclassificationPolicy.CanTransition(from, to)
			.Should().Be(from == to || TriggerTransitions.Contains((from, to)));

	[Theory]
	[InlineData(HistoricalOperationState.Applying)]
	[InlineData(HistoricalOperationState.Completed)]
	public void CompleteAcceptsAnApplyInProgressOrAnAlreadyCompletedOne(HistoricalOperationState state) =>
		HistoricalReclassificationPolicy.Complete(state).Should().Be(HistoricalOperationState.Completed);

	[Theory]
	[InlineData(HistoricalOperationState.Preview)]
	[InlineData(HistoricalOperationState.Cancelled)]
	[InlineData(HistoricalOperationState.Undoing)]
	[InlineData(HistoricalOperationState.Undone)]
	public void CompleteRefusesEveryOtherState(HistoricalOperationState state) =>
		FluentActions.Invoking(() => HistoricalReclassificationPolicy.Complete(state)).Should().Throw<InvalidOperationException>();

	[Theory]
	[InlineData(HistoricalOperationState.Undoing)]
	[InlineData(HistoricalOperationState.Undone)]
	public void FinishUndoAcceptsAnUndoInProgressOrAnAlreadyFinishedOne(HistoricalOperationState state) =>
		HistoricalReclassificationPolicy.FinishUndo(state).Should().Be(HistoricalOperationState.Undone);

	[Theory]
	[InlineData(HistoricalOperationState.Preview)]
	[InlineData(HistoricalOperationState.Applying)]
	[InlineData(HistoricalOperationState.Completed)]
	[InlineData(HistoricalOperationState.Cancelled)]
	public void FinishUndoRefusesEveryOtherState(HistoricalOperationState state) =>
		FluentActions.Invoking(() => HistoricalReclassificationPolicy.FinishUndo(state)).Should().Throw<InvalidOperationException>();

	[Theory]
	[InlineData(HistoricalOperationState.Preview, HistoricalApplyPhase.Open)]
	[InlineData(HistoricalOperationState.Applying, HistoricalApplyPhase.Open)]
	[InlineData(HistoricalOperationState.Completed, HistoricalApplyPhase.Completed)]
	[InlineData(HistoricalOperationState.Cancelled, HistoricalApplyPhase.Withdrawn)]
	[InlineData(HistoricalOperationState.Undoing, HistoricalApplyPhase.Withdrawn)]
	[InlineData(HistoricalOperationState.Undone, HistoricalApplyPhase.Withdrawn)]
	public void ApplyPhaseClassifiesEveryState(HistoricalOperationState state, HistoricalApplyPhase expected)
	{
		HistoricalReclassificationPolicy.ApplyPhase(state).Should().Be(expected);
		HistoricalReclassificationPolicy.IsApplyOpen(state).Should().Be(expected == HistoricalApplyPhase.Open);
	}

	[Fact]
	public void ApplyPhaseCoversEveryState() =>
		Enum.GetValues<HistoricalOperationState>().Select(HistoricalReclassificationPolicy.ApplyPhase)
			.Should().HaveCount(6);

	[Theory]
	[InlineData(HistoricalDecisionKind.Append, HistoricalItemState.Applied)]
	[InlineData(HistoricalDecisionKind.Conflict, HistoricalItemState.Conflicted)]
	[InlineData(HistoricalDecisionKind.Skip, HistoricalItemState.Skipped)]
	public void ApplyOutcomeIsDecidedFromPending(HistoricalDecisionKind decision, HistoricalItemState expected) =>
		HistoricalReclassificationPolicy.ApplyOutcome(HistoricalItemState.Pending, decision).Should().Be(expected);

	[Theory]
	[InlineData(HistoricalItemState.Applied)]
	[InlineData(HistoricalItemState.Conflicted)]
	[InlineData(HistoricalItemState.Skipped)]
	public void ApplyOutcomeIsFinalOnceRecorded(HistoricalItemState state)
	{
		foreach (HistoricalDecisionKind decision in Enum.GetValues<HistoricalDecisionKind>())
		{
			FluentActions.Invoking(() => HistoricalReclassificationPolicy.ApplyOutcome(state, decision))
				.Should().Throw<InvalidOperationException>();
		}
	}

	[Theory]
	[InlineData(HistoricalDecisionKind.Append, HistoricalItemState.Applied)]
	[InlineData(HistoricalDecisionKind.Conflict, HistoricalItemState.Conflicted)]
	[InlineData(HistoricalDecisionKind.Skip, HistoricalItemState.Skipped)]
	public void UndoOutcomeIsDecidedForAnAppliedPurchaseWithPendingUndo(HistoricalDecisionKind decision,
		HistoricalItemState expected) =>
		HistoricalReclassificationPolicy.UndoOutcome(HistoricalItemState.Applied, HistoricalItemState.Pending, decision)
			.Should().Be(expected);

	[Fact]
	public void UndoOutcomeRefusesUnappliedPurchasesAndRecordedUndos()
	{
		foreach (HistoricalItemState state in Enum.GetValues<HistoricalItemState>())
		{
			foreach (HistoricalItemState undoState in Enum.GetValues<HistoricalItemState>())
			{
				if (state == HistoricalItemState.Applied && undoState == HistoricalItemState.Pending) { continue; }
				FluentActions.Invoking(() => HistoricalReclassificationPolicy.UndoOutcome(state, undoState,
					HistoricalDecisionKind.Append)).Should().Throw<InvalidOperationException>($"{state}/{undoState}");
			}
		}
	}

	// Undo guard cases moved from OrganizationEffectPolicyTests when the two undo guards were merged.
	private static readonly HistoricalReclassificationItem Effect = new(Guid.NewGuid(), Guid.NewGuid(),
		new("Store", " Milk ", null), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
		Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
	private static readonly Guid AppliedAssignment = Guid.NewGuid();
	private static readonly HistoricalCurrentState Owned = new(true, Effect.Group, Effect.ItemRevision,
		Effect.ReceiptRevision, AppliedAssignment, Guid.NewGuid(), true);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void UndoCanRestorePreviousCategoryOrNullWhenEffectIsStillOwned(bool previousNull)
	{
		HistoricalReclassificationItem effect = Effect with { PreviousCategoryId = previousNull ? null : Effect.PreviousCategoryId };
		HistoricalReclassificationPolicy.Undo(effect, AppliedAssignment, Owned.TaxonomyRevisionId,
			Owned with { CategorySelectable = !previousNull }).Should().Be(new HistoricalDecision(HistoricalDecisionKind.Append));
	}

	[Fact]
	public void UndoKeepsLaterAssignmentEvenWhenCategoryCouldBeTheSame() =>
		HistoricalReclassificationPolicy.Undo(Effect, AppliedAssignment, Owned.TaxonomyRevisionId,
			Owned with { AssignmentId = Guid.NewGuid() })
			.Should().Be(new HistoricalDecision(HistoricalDecisionKind.Conflict, "assignment-no-longer-owned"));

	// Source text edits alone do not prevent undo (docs/historical-reclassification.md, "Conditional undo"): only the
	// exact assignment the apply wrote proves ownership. A source edit gives the purchase new revisions, so revisions
	// are not compared either.
	[Theory]
	[InlineData("store")]
	[InlineData("description")]
	[InlineData("code")]
	[InlineData("item-revision")]
	[InlineData("receipt-revision")]
	[InlineData("all")]
	public void UndoIsNotBlockedBySourceEditsOrRevisionChanges(string change)
	{
		HistoricalCurrentState current = change switch
		{
			"store" => Owned with { Group = Effect.Group with { Store = "store" } },
			"description" => Owned with { Group = Effect.Group with { RawDescription = "Milk" } },
			"code" => Owned with { Group = Effect.Group with { ItemCode = "" } },
			"item-revision" => Owned with { ItemRevision = Guid.NewGuid() },
			"receipt-revision" => Owned with { ReceiptRevision = Guid.NewGuid() },
			_ => Owned with { Group = new("other", "other", "1"), ItemRevision = Guid.NewGuid(), ReceiptRevision = Guid.NewGuid() }
		};
		HistoricalReclassificationPolicy.Undo(Effect, AppliedAssignment, Owned.TaxonomyRevisionId, current)
			.Should().Be(new HistoricalDecision(HistoricalDecisionKind.Append));
	}

	[Fact]
	public void UndoSkipsMissingOrEmptyAppliedAssignmentEvidence()
	{
		foreach (Guid? applied in new Guid?[] { null, Guid.Empty })
		{
			HistoricalReclassificationPolicy.Undo(Effect, applied, Owned.TaxonomyRevisionId, Owned with { AssignmentId = applied })
				.Should().Be(new HistoricalDecision(HistoricalDecisionKind.Skip, "not-applied"));
		}
	}

	[Fact]
	public void UndoPreservesUnavailablePurchase() =>
		HistoricalReclassificationPolicy.Undo(Effect, AppliedAssignment, Owned.TaxonomyRevisionId, Owned with { Available = false })
			.Should().Be(new HistoricalDecision(HistoricalDecisionKind.Skip, "source-unavailable"));

	[Fact]
	public void UndoRequiresCurrentTaxonomyAndSelectablePreviousCategory()
	{
		HistoricalReclassificationPolicy.Undo(Effect, AppliedAssignment, Guid.NewGuid(), Owned)
			.Should().Be(new HistoricalDecision(HistoricalDecisionKind.Conflict, "taxonomy-changed"));
		HistoricalReclassificationPolicy.Undo(Effect, AppliedAssignment, Owned.TaxonomyRevisionId, Owned with { CategorySelectable = false })
			.Should().Be(new HistoricalDecision(HistoricalDecisionKind.Conflict, "previous-category-unavailable"));
	}
}
