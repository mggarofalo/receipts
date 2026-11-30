using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Core;

namespace Infrastructure.Tests.Entities.Core;

public sealed class ReceiptItemEntityReviewTests
{
	private static readonly Guid Decision = Guid.NewGuid();
	private static readonly Guid Target = Guid.NewGuid();
	private static readonly Guid MappingRevision = Guid.NewGuid();
	private static readonly DateTimeOffset At = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

	// A row whose every review column is filled, so a write that forgets a column is visible.
	private static ReceiptItemEntity FullyPopulated() => new()
	{
		Id = Guid.NewGuid(),
		NormalizationReviewState = NormalizationReviewState.Excluded,
		NormalizationReviewReason = NormalizationReviewReason.ApprovedMapping,
		NormalizationExclusionReason = "stale exclusion",
		NormalizationReviewDecisionId = Guid.NewGuid(),
		ReviewedTargetId = Guid.NewGuid(),
		ReviewedSourceHash = "stale-hash",
		ReviewedBy = "stale-reviewer",
		ReviewedAt = At.AddDays(-30),
		ReviewMappingRevision = Guid.NewGuid(),
	};

	[Fact]
	public void RecordReview_NeedsReviewClearsEveryEvidenceColumn()
	{
		// Arrange
		ReceiptItemEntity item = FullyPopulated();

		// Act
		item.RecordReview(new NormalizationReview.NeedsReview(NormalizationReviewReason.SourceChanged));

		// Assert
		item.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
		item.NormalizationReviewReason.Should().Be(NormalizationReviewReason.SourceChanged);
		item.NormalizationExclusionReason.Should().BeNull();
		item.NormalizationReviewDecisionId.Should().BeNull();
		item.ReviewedTargetId.Should().BeNull();
		item.ReviewedSourceHash.Should().BeNull();
		item.ReviewedBy.Should().BeNull();
		item.ReviewedAt.Should().BeNull();
		item.ReviewMappingRevision.Should().BeNull();
	}

	[Fact]
	public void RequireReview_IsNeedsReviewWithTheGivenReason()
	{
		ReceiptItemEntity item = FullyPopulated();

		item.RequireReview(null);

		item.NormalizationReview.Should().Be(new NormalizationReview.NeedsReview(null));
		item.NormalizationReviewDecisionId.Should().BeNull();
		item.ReviewedTargetId.Should().BeNull();
	}

	[Theory]
	[InlineData(false, NormalizationReviewReason.PurchaseReview)]
	[InlineData(true, NormalizationReviewReason.ApprovedMapping)]
	public void RecordReview_VerifiedWritesExactlyItsEvidenceAndClearsTheExclusion(bool byMapping, NormalizationReviewReason expectedReason)
	{
		// Arrange
		ReceiptItemEntity item = FullyPopulated();
		Guid? revision = byMapping ? MappingRevision : null;
		NormalizationReview review = new NormalizationReview.Verified(Target, new ReviewEvidence(Decision, "hash", "reviewer", At, revision));

		// Act
		item.RecordReview(review);

		// Assert
		item.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified);
		item.NormalizationReviewReason.Should().Be(expectedReason);
		item.NormalizationExclusionReason.Should().BeNull();
		item.NormalizationReviewDecisionId.Should().Be(Decision);
		item.ReviewedTargetId.Should().Be(Target);
		item.ReviewedSourceHash.Should().Be("hash");
		item.ReviewedBy.Should().Be("reviewer");
		item.ReviewedAt.Should().Be(At);
		item.ReviewMappingRevision.Should().Be(revision);
		item.NormalizationReview.Should().Be(review);
	}

	[Theory]
	[InlineData(false, NormalizationReviewReason.PurchaseExclusion)]
	[InlineData(true, NormalizationReviewReason.ApprovedMapping)]
	public void RecordReview_ExcludedWritesExactlyItsEvidenceAndClearsTheTarget(bool byMapping, NormalizationReviewReason expectedReason)
	{
		// Arrange
		ReceiptItemEntity item = FullyPopulated();
		Guid? revision = byMapping ? MappingRevision : null;
		NormalizationReview review = new NormalizationReview.Excluded("bag fee", new ReviewEvidence(Decision, "hash", "reviewer", At, revision));

		// Act
		item.RecordReview(review);

		// Assert
		item.NormalizationReviewState.Should().Be(NormalizationReviewState.Excluded);
		item.NormalizationReviewReason.Should().Be(expectedReason);
		item.NormalizationExclusionReason.Should().Be("bag fee");
		item.NormalizationReviewDecisionId.Should().Be(Decision);
		item.ReviewedTargetId.Should().BeNull();
		item.ReviewedSourceHash.Should().Be("hash");
		item.ReviewedBy.Should().Be("reviewer");
		item.ReviewedAt.Should().Be(At);
		item.ReviewMappingRevision.Should().Be(revision);
		item.NormalizationReview.Should().Be(review);
	}

	[Fact]
	public void RecordReview_LeavesTheAssignmentAlone()
	{
		// Arrange
		Guid assignment = Guid.NewGuid(), mapping = Guid.NewGuid(), product = Guid.NewGuid();
		ReceiptItemEntity item = new()
		{
			NormalizedDescriptionId = product,
			NormalizationOrigin = NormalizationOrigin.Mapped,
			NormalizationMappingId = mapping,
			NormalizationAssignmentId = assignment,
		};

		// Act
		item.RecordReview(new NormalizationReview.NeedsReview(NormalizationReviewReason.MappingChanged));

		// Assert
		item.NormalizedDescriptionId.Should().Be(product);
		item.NormalizationOrigin.Should().Be(NormalizationOrigin.Mapped);
		item.NormalizationMappingId.Should().Be(mapping);
		item.NormalizationAssignmentId.Should().Be(assignment);
	}
}
