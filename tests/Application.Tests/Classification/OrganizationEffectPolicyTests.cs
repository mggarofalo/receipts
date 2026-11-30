using Application.Classification;
using Application.Taxonomy;
using FluentAssertions;

namespace Application.Tests.Classification;

public sealed class OrganizationEffectPolicyTests
{
	[Fact]
	public void UnassignedPurchaseIsEligible() =>
		OrganizationEffectPolicy.Eligibility(null, true, false, false)
			.Should().Be(OrganizationEligibility.Eligible);

	[Theory]
	[InlineData("legacy_import", null)]
	[InlineData("legacy_write", "unresolved_path")]
	[InlineData("restructure", null)]
	public void UnresolvedLegacyObservationIsEligible(string source, string? resolution) =>
		OrganizationEffectPolicy.Eligibility(Assignment(source, null, resolution), true, false, false)
			.Should().Be(OrganizationEligibility.Eligible);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ManualChoiceIncludingExplicitClearIsProtected(bool selected) =>
		OrganizationEffectPolicy.Eligibility(Assignment("manual", selected ? Guid.NewGuid() : null), true, false, false)
			.Should().Be(OrganizationEligibility.ManualChoice);

	[Theory]
	[InlineData("legacy_import")]
	[InlineData("legacy_write")]
	[InlineData("approved_mapping")]
	[InlineData("automation")]
	[InlineData("restructure")]
	[InlineData("unknown")]
	public void AnySelectedCategoryIsProtected(string source) =>
		OrganizationEffectPolicy.Eligibility(Assignment(source, Guid.NewGuid(), "unresolved_path"), true, false, false)
			.Should().Be(OrganizationEligibility.ExistingAssignment);

	[Theory]
	[InlineData("legacy_write", null)]
	[InlineData("legacy_write", "resolved_path")]
	[InlineData("approved_mapping", null)]
	[InlineData("automation", null)]
	[InlineData("unknown", "unresolved_path")]
	public void NullCategoryWithoutKnownUnresolvedProvenanceIsProtected(string source, string? resolution) =>
		OrganizationEffectPolicy.Eligibility(Assignment(source, null, resolution), true, false, false)
			.Should().Be(OrganizationEligibility.UnknownProvenance);

	[Theory]
	[InlineData(false, false, false, OrganizationEligibility.Unavailable)]
	[InlineData(true, true, false, OrganizationEligibility.LeaveAsIs)]
	[InlineData(true, false, true, OrganizationEligibility.Suppressed)]
	public void UnavailableExcludedAndSuppressedPurchasesRemainUnchanged(bool available, bool leaveAsIs,
		bool suppressed, OrganizationEligibility expected) =>
		OrganizationEffectPolicy.Eligibility(null, available, leaveAsIs, suppressed).Should().Be(expected);

	private static PurchaseClassification Assignment(string source, Guid? category, string? resolution = null) =>
		new(Guid.NewGuid(), Guid.NewGuid(), 1, null, category, Guid.NewGuid(), DateTimeOffset.UtcNow,
			"actor", source, "reason", Guid.NewGuid(), [], LegacyResolution: resolution);
}
