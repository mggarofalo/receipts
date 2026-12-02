using Domain.NormalizedDescriptions;
using FluentAssertions;

namespace Domain.Tests.NormalizedDescriptions;

public sealed class NormalizationReviewTests
{
	private static readonly Guid Decision = Guid.NewGuid();
	private static readonly Guid Target = Guid.NewGuid();
	private static readonly Guid MappingRevision = Guid.NewGuid();
	private static readonly DateTimeOffset At = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

	private static ReviewEvidence Evidence(Guid? mappingRevision = null) => new(Decision, "hash", "reviewer", At, mappingRevision);

	[Fact]
	public void NeedsReview_ReportsItsPendingReasonAndNoEvidence()
	{
		NormalizationReview review = new NormalizationReview.NeedsReview(NormalizationReviewReason.Deferred);

		review.State.Should().Be(NormalizationReviewState.NeedsReview);
		review.Reason.Should().Be(NormalizationReviewReason.Deferred);
		review.Decision.Should().BeNull();
		review.ConfirmedTargetId.Should().BeNull();
		review.ExclusionReasonIfExcluded.Should().BeNull();
	}

	[Fact]
	public void NeedsReview_AllowsNoReasonForNeverPreparedRows()
		=> new NormalizationReview.NeedsReview(null).Reason.Should().BeNull();

	[Theory]
	[InlineData(false, NormalizationReviewReason.PurchaseReview)]
	[InlineData(true, NormalizationReviewReason.ApprovedMapping)]
	public void Verified_DerivesItsAuthorityFromTheMappingRevision(bool byMapping, NormalizationReviewReason expected)
	{
		ReviewEvidence evidence = Evidence(byMapping ? MappingRevision : null);
		NormalizationReview review = new NormalizationReview.Verified(Target, evidence);

		review.State.Should().Be(NormalizationReviewState.Verified);
		review.Reason.Should().Be(expected);
		review.Decision.Should().Be(evidence);
		review.ConfirmedTargetId.Should().Be(Target);
		review.ExclusionReasonIfExcluded.Should().BeNull();
		evidence.IsIndependent.Should().Be(!byMapping);
	}

	[Theory]
	[InlineData(false, NormalizationReviewReason.PurchaseExclusion)]
	[InlineData(true, NormalizationReviewReason.ApprovedMapping)]
	public void Excluded_DerivesItsAuthorityFromTheMappingRevision(bool byMapping, NormalizationReviewReason expected)
	{
		ReviewEvidence evidence = Evidence(byMapping ? MappingRevision : null);
		NormalizationReview review = new NormalizationReview.Excluded("bag fee", evidence);

		review.State.Should().Be(NormalizationReviewState.Excluded);
		review.Reason.Should().Be(expected);
		review.Decision.Should().Be(evidence);
		review.ConfirmedTargetId.Should().BeNull();
		review.ExclusionReasonIfExcluded.Should().Be("bag fee");
	}

	[Theory]
	[InlineData(NormalizationReviewReason.PurchaseReview)]
	[InlineData(NormalizationReviewReason.PurchaseExclusion)]
	[InlineData(NormalizationReviewReason.ApprovedMapping)]
	public void NeedsReview_RejectsADecidingAuthorityAsItsReason(NormalizationReviewReason reason)
	{
		Action act = () => _ = new NormalizationReview.NeedsReview(reason);
		act.Should().Throw<ArgumentException>();
	}

	[Fact]
	public void Verified_RejectsAnEmptyTargetOrMissingEvidence()
	{
		Action emptyTarget = () => _ = new NormalizationReview.Verified(Guid.Empty, Evidence());
		Action noEvidence = () => _ = new NormalizationReview.Verified(Target, null!);
		emptyTarget.Should().Throw<ArgumentException>();
		noEvidence.Should().Throw<ArgumentNullException>();
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	public void Excluded_RejectsABlankExclusionReason(string reason)
	{
		Action act = () => _ = new NormalizationReview.Excluded(reason, Evidence());
		act.Should().Throw<ArgumentException>();
	}

	[Fact]
	public void Excluded_RejectsMissingEvidence()
	{
		Action act = () => _ = new NormalizationReview.Excluded("bag fee", null!);
		act.Should().Throw<ArgumentNullException>();
	}

	public static TheoryData<Guid, string, string, Guid?> IllegalEvidence => new()
	{
		{ Guid.Empty, "hash", "reviewer", null },
		{ Guid.NewGuid(), "", "reviewer", null },
		{ Guid.NewGuid(), "  ", "reviewer", null },
		{ Guid.NewGuid(), "hash", "", null },
		{ Guid.NewGuid(), "hash", " ", null },
		{ Guid.NewGuid(), "hash", "reviewer", Guid.Empty },
	};

	[Theory]
	[MemberData(nameof(IllegalEvidence))]
	public void ReviewEvidence_RejectsEmptyIdsAndBlankReviewerOrSource(Guid decision, string hash, string reviewer, Guid? mappingRevision)
	{
		Action act = () => _ = new ReviewEvidence(decision, hash, reviewer, At, mappingRevision);
		act.Should().Throw<ArgumentException>();
	}

	[Fact]
	public void FromStored_HydratesACoherentVerifiedRow()
		=> NormalizationReview.FromStored(NormalizationReviewState.Verified, NormalizationReviewReason.ApprovedMapping, null,
				Decision, Target, "hash", "reviewer", At, MappingRevision)
			.Should().Be(new NormalizationReview.Verified(Target, Evidence(MappingRevision)));

	[Fact]
	public void FromStored_HydratesACoherentExcludedRow()
		=> NormalizationReview.FromStored(NormalizationReviewState.Excluded, NormalizationReviewReason.PurchaseExclusion, "bag fee",
				Decision, null, "hash", "reviewer", At, null)
			.Should().Be(new NormalizationReview.Excluded("bag fee", Evidence()));

	[Fact]
	public void FromStored_HydratesANeedsReviewRowWithOnlyItsPendingReason()
		=> NormalizationReview.FromStored(NormalizationReviewState.NeedsReview, NormalizationReviewReason.SourceChanged, null,
				null, null, null, null, null, null)
			.Should().Be(new NormalizationReview.NeedsReview(NormalizationReviewReason.SourceChanged));

	[Theory]
	[InlineData("NormalizationExclusionReason")]
	[InlineData("NormalizationReviewDecisionId")]
	[InlineData("ReviewedTargetId")]
	[InlineData("ReviewedSourceHash")]
	[InlineData("ReviewedBy")]
	[InlineData("ReviewedAt")]
	[InlineData("ReviewMappingRevision")]
	public void FromStored_RejectsANeedsReviewRowCarryingAnyEvidenceColumn(string column)
	{
		// Arrange
		Action act = () => NormalizationReview.FromStored(NormalizationReviewState.NeedsReview, NormalizationReviewReason.SourceChanged,
			column == "NormalizationExclusionReason" ? "old exclusion" : null,
			column == "NormalizationReviewDecisionId" ? Decision : null,
			column == "ReviewedTargetId" ? Target : null,
			column == "ReviewedSourceHash" ? "hash" : null,
			column == "ReviewedBy" ? "reviewer" : null,
			column == "ReviewedAt" ? At : null,
			column == "ReviewMappingRevision" ? MappingRevision : null);

		// Act / Assert
		act.Should().Throw<InvalidOperationException>();
	}

	public static TheoryData<NormalizationReviewState, NormalizationReviewReason?, string?, Guid?, Guid?, string?, string?, DateTimeOffset?, Guid?> CorruptDecidedRows => new()
	{
		// Incomplete evidence.
		{ NormalizationReviewState.Verified, NormalizationReviewReason.PurchaseReview, null, null, Target, "hash", "reviewer", At, null },
		{ NormalizationReviewState.Verified, NormalizationReviewReason.PurchaseReview, null, Decision, Target, null, "reviewer", At, null },
		{ NormalizationReviewState.Verified, NormalizationReviewReason.PurchaseReview, null, Decision, Target, "hash", null, At, null },
		{ NormalizationReviewState.Excluded, NormalizationReviewReason.PurchaseExclusion, "bag fee", Decision, null, "hash", "reviewer", null, null },
		// Verified without its product, or carrying an exclusion reason.
		{ NormalizationReviewState.Verified, NormalizationReviewReason.PurchaseReview, null, Decision, null, "hash", "reviewer", At, null },
		{ NormalizationReviewState.Verified, NormalizationReviewReason.PurchaseReview, "bag fee", Decision, Target, "hash", "reviewer", At, null },
		// Excluded carrying a product, or without an exclusion reason.
		{ NormalizationReviewState.Excluded, NormalizationReviewReason.PurchaseExclusion, "bag fee", Decision, Target, "hash", "reviewer", At, null },
		{ NormalizationReviewState.Excluded, NormalizationReviewReason.PurchaseExclusion, null, Decision, null, "hash", "reviewer", At, null },
		// The stored reason disagrees with the authority the evidence names.
		{ NormalizationReviewState.Verified, NormalizationReviewReason.ApprovedMapping, null, Decision, Target, "hash", "reviewer", At, null },
		{ NormalizationReviewState.Verified, NormalizationReviewReason.PurchaseReview, null, Decision, Target, "hash", "reviewer", At, MappingRevision },
		{ NormalizationReviewState.Verified, NormalizationReviewReason.PurchaseExclusion, null, Decision, Target, "hash", "reviewer", At, null },
		{ NormalizationReviewState.Excluded, NormalizationReviewReason.PurchaseReview, "bag fee", Decision, null, "hash", "reviewer", At, null },
		{ NormalizationReviewState.Excluded, NormalizationReviewReason.PurchaseExclusion, "bag fee", Decision, null, "hash", "reviewer", At, MappingRevision },
		{ NormalizationReviewState.Verified, null, null, Decision, Target, "hash", "reviewer", At, null },
		{ NormalizationReviewState.Verified, NormalizationReviewReason.Deferred, null, Decision, Target, "hash", "reviewer", At, null },
	};

	[Theory]
	[MemberData(nameof(CorruptDecidedRows))]
	public void FromStored_RejectsIncompleteOrInconsistentDecidedRows(NormalizationReviewState state, NormalizationReviewReason? reason,
		string? exclusionReason, Guid? decisionId, Guid? targetId, string? sourceHash, string? reviewedBy, DateTimeOffset? reviewedAt, Guid? mappingRevision)
	{
		Action act = () => NormalizationReview.FromStored(state, reason, exclusionReason, decisionId, targetId, sourceHash, reviewedBy, reviewedAt, mappingRevision);
		act.Should().Throw<InvalidOperationException>();
	}
}
