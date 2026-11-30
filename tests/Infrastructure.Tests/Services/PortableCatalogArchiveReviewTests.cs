using System.Text.Json;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Services;

namespace Infrastructure.Tests.Services;

public sealed class PortableCatalogArchiveReviewTests
{
	private static readonly Guid Item = Guid.NewGuid();
	private static readonly DateTimeOffset At = new(2026, 5, 6, 7, 8, 9, TimeSpan.Zero);

	public static TheoryData<NormalizationReview> Reviews => new()
	{
		new NormalizationReview.NeedsReview(null),
		new NormalizationReview.NeedsReview(NormalizationReviewReason.LegacyUnknown),
		new NormalizationReview.Verified(Guid.NewGuid(), new ReviewEvidence(Guid.NewGuid(), "hash", "reviewer", At, null)),
		new NormalizationReview.Verified(Guid.NewGuid(), new ReviewEvidence(Guid.NewGuid(), "hash", "reviewer", At, Guid.NewGuid())),
		new NormalizationReview.Excluded("bag fee", new ReviewEvidence(Guid.NewGuid(), "hash", "reviewer", At, null)),
		new NormalizationReview.Excluded("bag fee", new ReviewEvidence(Guid.NewGuid(), "hash", "reviewer", At, Guid.NewGuid())),
	};

	[Theory]
	[MemberData(nameof(Reviews))]
	public void ToArchiveThenToReview_RoundTripsEveryReview(NormalizationReview review)
	{
		// Act
		PortableCatalogArchive.ReviewEvidence archived = PortableCatalogArchive.ToArchive(Item, review);

		// Assert
		archived.Id.Should().Be(Item);
		archived.State.Should().Be(review.State);
		archived.Reason.Should().Be(review.Reason);
		PortableCatalogArchive.ToReview(archived).Should().Be(review);
	}

	[Theory]
	[MemberData(nameof(Reviews))]
	public void ArchiveJson_RoundTripsThroughTheRecordReader(NormalizationReview review)
	{
		string json = JsonSerializer.Serialize(PortableCatalogArchive.ToArchive(Item, review));

		PortableCatalogArchive.ToReview(PortableCatalogArchive.Read<PortableCatalogArchive.ReviewEvidence>(json)).Should().Be(review);
	}

	[Fact]
	public void ArchiveJson_KeepsTheReasonAsItsWireName()
	{
		NormalizationReview review = new NormalizationReview.Verified(Guid.NewGuid(), new ReviewEvidence(Guid.NewGuid(), "hash", "reviewer", At, Guid.NewGuid()));

		using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(PortableCatalogArchive.ToArchive(Item, review)));

		json.RootElement.GetProperty("Reason").GetString().Should().Be("approved_mapping");
	}

	[Fact]
	public void ToArchive_NeedsReviewExportsNoEvidence()
	{
		PortableCatalogArchive.ReviewEvidence archived = PortableCatalogArchive.ToArchive(Item, new NormalizationReview.NeedsReview(NormalizationReviewReason.Deferred));

		archived.Should().Be(new PortableCatalogArchive.ReviewEvidence(Item, NormalizationReviewState.NeedsReview, null, null,
			NormalizationReviewReason.Deferred, null, null, null, null, null));
	}

	[Theory]
	[InlineData(NormalizationReviewReason.PurchaseReview)]
	[InlineData(NormalizationReviewReason.PurchaseExclusion)]
	[InlineData(NormalizationReviewReason.ApprovedMapping)]
	public void ToReview_OldNeedsReviewRecordWithADecidedAuthorityBecomesNeedsReviewWithoutReason(NormalizationReviewReason authority)
	{
		// Arrange: older archives could keep the previous decision's authority and evidence on a NeedsReview row.
		PortableCatalogArchive.ReviewEvidence archived = new(Item, NormalizationReviewState.NeedsReview, "old-hash", Guid.NewGuid(),
			authority, "old exclusion", Guid.NewGuid(), "old-reviewer", At, Guid.NewGuid());

		// Act / Assert
		PortableCatalogArchive.ToReview(archived).Should().Be(new NormalizationReview.NeedsReview(null));
	}

	[Fact]
	public void ToReview_NeedsReviewKeepsAPendingReasonAndDropsLeftoverEvidence()
	{
		PortableCatalogArchive.ReviewEvidence archived = new(Item, NormalizationReviewState.NeedsReview, "old-hash", Guid.NewGuid(),
			NormalizationReviewReason.SourceChanged, null, Guid.NewGuid(), "old-reviewer", At, null);

		PortableCatalogArchive.ToReview(archived).Should().Be(new NormalizationReview.NeedsReview(NormalizationReviewReason.SourceChanged));
	}
}
