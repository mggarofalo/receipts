using Domain.NormalizedDescriptions;
using FluentAssertions;

namespace Domain.Tests.NormalizedDescriptions;

public sealed class ReviewTextTests
{
	private static readonly DateTimeOffset At = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("\t")]
	[InlineData("\n")]
	[InlineData("\r")]
	[InlineData("\v")]
	[InlineData("\f")]
	[InlineData(" \t\n\r\v\f ")]
	public void IsBlank_TreatsTheDatabaseWhitespaceSetAsBlank(string? value)
		=> ReviewText.IsBlank(value).Should().BeTrue();

	[Theory]
	[InlineData(" ")] // NBSP: the database's btrim does not strip it, so it is not blank either.
	[InlineData(" ")]
	[InlineData("x")]
	[InlineData(" x ")]
	[InlineData("Coupon")]
	public void IsBlank_KeepsEverythingElse(string value)
		=> ReviewText.IsBlank(value).Should().BeFalse();

	[Fact]
	public void Constructors_RejectAsciiWhitespaceOnlyText()
	{
		Action hash = () => _ = new ReviewEvidence(Guid.NewGuid(), "\t\n", "reviewer", At, null);
		Action reviewer = () => _ = new ReviewEvidence(Guid.NewGuid(), "hash", "\t\n", At, null);
		Action exclusion = () => _ = new NormalizationReview.Excluded("\t\n", new ReviewEvidence(Guid.NewGuid(), "hash", "reviewer", At, null));
		hash.Should().Throw<ArgumentException>();
		reviewer.Should().Throw<ArgumentException>();
		exclusion.Should().Throw<ArgumentException>();
	}

	[Fact]
	public void Constructors_KeepTextWithContentExactlyAsGiven()
	{
		ReviewEvidence evidence = new(Guid.NewGuid(), " x", " x", At, null);
		NormalizationReview.Excluded excluded = new(" x", evidence);

		evidence.SourceHash.Should().Be(" x");
		evidence.ReviewedBy.Should().Be(" x");
		excluded.ExclusionReason.Should().Be(" x");
	}
}
