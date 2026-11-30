using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Core;

namespace Infrastructure.Tests;

public sealed class ExclusionReasonForTests
{
	private static ReceiptNormalizationIntent Intent(string? reason)
		=> new(ReceiptNormalizationIntentKind.KnownSource, Guid.NewGuid(), new string('a', 64), Reason: reason);

	private static NormalizationSourceMappingEntity Mapping(string? reason) => new() { Id = Guid.NewGuid(), ExclusionReason = reason };

	[Fact]
	public void TheChoicesOwnReasonWins()
		=> ApplicationDbContext.ExclusionReasonFor(Intent("Bag fee"), Mapping("Coupon")).Should().Be("Bag fee");

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("\t\n")]
	public void ABlankChoiceReasonFallsBackToTheMappingsReason(string? reason)
		=> ApplicationDbContext.ExclusionReasonFor(Intent(reason), Mapping("Coupon")).Should().Be("Coupon");

	[Fact]
	public void NoChoiceFallsBackToTheMappingsReason()
		=> ApplicationDbContext.ExclusionReasonFor(null, Mapping("Coupon")).Should().Be("Coupon");

	[Theory]
	[InlineData(null, null)]
	[InlineData("", "")]
	[InlineData(" ", "\t")]
	[InlineData(null, "  ")]
	public void BothBlankFallBackToTheDefault(string? intentReason, string? mappingReason)
	{
		ApplicationDbContext.ExclusionReasonFor(Intent(intentReason), Mapping(mappingReason)).Should().Be(ApplicationDbContext.DefaultExclusionReason);
		ApplicationDbContext.ExclusionReasonFor(null, null).Should().Be("Approved source exclusion");
	}
}
