using Application.Normalization;
using Domain.NormalizedDescriptions;
using FluentAssertions;
namespace Application.Tests.Normalization;

public sealed class NormalizationCatalogClassificationTests
{
	[Theory]
	[InlineData(NormalizationOrigin.Unassigned, false, false, false, false, "unassigned", false, true)]
	[InlineData(NormalizationOrigin.Automatic, false, false, false, false, "automatic", false, true)]
	[InlineData(NormalizationOrigin.Manual, false, true, false, false, "legacy_unknown", false, false)]
	[InlineData(NormalizationOrigin.Template, true, true, false, false, "legacy_unknown", false, true)]
	[InlineData(NormalizationOrigin.Reviewed, true, true, false, false, "legacy_unknown", false, true)]
	[InlineData(NormalizationOrigin.LegacyUnknown, true, true, false, false, "legacy_unknown", false, true)]
	[InlineData(NormalizationOrigin.Manual, true, true, true, false, "reviewed", true, false)]
	[InlineData(NormalizationOrigin.Template, true, true, true, false, "reviewed", true, false)]
	[InlineData(NormalizationOrigin.Reviewed, true, true, true, false, "reviewed", true, false)]
	[InlineData(NormalizationOrigin.Mapped, true, true, true, false, "mapped", true, false)]
	[InlineData(NormalizationOrigin.Mapped, true, true, false, true, "revisable", false, true)]
	[InlineData(NormalizationOrigin.Excluded, true, false, true, false, "excluded", true, false)]
	[InlineData(NormalizationOrigin.Excluded, true, false, false, true, "revisable", false, true)]
	public void Classification_SeparatesHistoricalProvenanceFromReviewedAuthority(NormalizationOrigin origin, bool legacy, bool linked, bool proof, bool revoked, string disposition, bool protectedValue, bool eligible)
	{
		var decision = NormalizationCatalogPolicy.Classify(new(origin, true, true, false, false, origin == NormalizationOrigin.Template, revoked, proof, linked), legacy);
		decision.Should().Be(new CatalogAssignmentDecision(disposition, protectedValue, eligible));
	}
	[Theory]
	[InlineData(false, true, false, false, "unavailable")]
	[InlineData(true, false, false, false, "unavailable")]
	[InlineData(true, true, true, false, "rejected")]
	[InlineData(true, true, false, true, "rejected")]
	public void RejectionAndDeletionOverrideOtherwiseReviewedEvidence(bool itemLive, bool parentLive, bool targetRejected, bool sourceRejected, string disposition)
		=> NormalizationCatalogPolicy.Classify(new(NormalizationOrigin.Mapped, itemLive, parentLive, targetRejected, sourceRejected, false, true, true, true), true)
			.Should().Be(new CatalogAssignmentDecision(disposition, true, false));
}
