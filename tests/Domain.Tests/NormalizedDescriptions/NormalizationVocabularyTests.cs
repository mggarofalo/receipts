using System.Text.Json;
using Domain.NormalizedDescriptions;
using FluentAssertions;

namespace Domain.Tests.NormalizedDescriptions;

public sealed class NormalizationVocabularyTests
{
	// The stored, archived and API strings that existed before the enums; they must never drift.
	public static TheoryData<NormalizationReviewReason, string> ReasonWireNames => new()
	{
		{ NormalizationReviewReason.PurchaseReview, "purchase_review" },
		{ NormalizationReviewReason.PurchaseExclusion, "purchase_exclusion" },
		{ NormalizationReviewReason.ApprovedMapping, "approved_mapping" },
		{ NormalizationReviewReason.Deferred, "deferred" },
		{ NormalizationReviewReason.UnknownSource, "unknown_source" },
		{ NormalizationReviewReason.LegacyUnknown, "legacy_unknown" },
		{ NormalizationReviewReason.Unavailable, "unavailable" },
		{ NormalizationReviewReason.SourceChanged, "source_changed" },
		{ NormalizationReviewReason.MappingChanged, "mapping_changed" },
		{ NormalizationReviewReason.TargetChanged, "target_changed" },
	};

	public static TheoryData<NormalizationOrigin, string> OriginWireNames => new()
	{
		{ NormalizationOrigin.Unassigned, "unassigned" },
		{ NormalizationOrigin.LegacyUnknown, "legacy_unknown" },
		{ NormalizationOrigin.Automatic, "automatic" },
		{ NormalizationOrigin.Manual, "manual" },
		{ NormalizationOrigin.Template, "template" },
		{ NormalizationOrigin.Reviewed, "reviewed" },
		{ NormalizationOrigin.Mapped, "mapped" },
		{ NormalizationOrigin.Excluded, "excluded" },
		{ NormalizationOrigin.PurchaseExcluded, "purchase_excluded" },
	};

	[Theory]
	[MemberData(nameof(ReasonWireNames))]
	public void Reasons_KeepTheirStoredWireNamesAndRoundTrip(NormalizationReviewReason reason, string wire)
	{
		reason.ToWire().Should().Be(wire);
		NormalizationVocabulary.Reasons.Parse(wire).Should().Be(reason);
	}

	[Theory]
	[MemberData(nameof(OriginWireNames))]
	public void Origins_KeepTheirStoredWireNamesAndRoundTrip(NormalizationOrigin origin, string wire)
	{
		origin.ToWire().Should().Be(wire);
		NormalizationVocabulary.Origins.Parse(wire).Should().Be(origin);
	}

	[Fact]
	public void EveryValueHasAUniqueWireName()
	{
		NormalizationVocabulary.Reasons.WireNames.Should().HaveCount(Enum.GetValues<NormalizationReviewReason>().Length).And.OnlyHaveUniqueItems();
		NormalizationVocabulary.Origins.WireNames.Should().HaveCount(Enum.GetValues<NormalizationOrigin>().Length).And.OnlyHaveUniqueItems();
		ReasonWireNames.Should().HaveCount(Enum.GetValues<NormalizationReviewReason>().Length);
		OriginWireNames.Should().HaveCount(Enum.GetValues<NormalizationOrigin>().Length);
	}

	[Theory]
	[InlineData("PurchaseReview")]
	[InlineData("PURCHASE_REVIEW")]
	[InlineData("")]
	[InlineData("future_reason")]
	public void Parse_RejectsUnknownNames(string value)
	{
		Action reason = () => NormalizationVocabulary.Reasons.Parse(value);
		Action origin = () => NormalizationVocabulary.Origins.Parse(value);
		reason.Should().Throw<FormatException>();
		origin.Should().Throw<FormatException>();
	}

	[Fact]
	public void OnlyDecisionAuthoritiesAreNotPending()
		=> Enum.GetValues<NormalizationReviewReason>().Where(reason => !reason.IsPending()).Should().BeEquivalentTo(
			[NormalizationReviewReason.PurchaseReview, NormalizationReviewReason.PurchaseExclusion, NormalizationReviewReason.ApprovedMapping]);

	[Fact]
	public void OnlyMappedAndExcludedOriginsAreMappingOwned()
		=> Enum.GetValues<NormalizationOrigin>().Where(origin => origin.IsMappingOwned()).Should().BeEquivalentTo(
			[NormalizationOrigin.Mapped, NormalizationOrigin.Excluded]);

	[Fact]
	public void CheckSql_ListsEveryWireName()
		=> NormalizationVocabulary.Origins.CheckSql("origin").Should().Be(
			"\"origin\" IN ('unassigned', 'legacy_unknown', 'automatic', 'manual', 'template', 'reviewed', 'mapped', 'excluded', 'purchase_excluded')");

	private sealed record Carrier(NormalizationReviewReason Reason, NormalizationReviewReason? Pending, NormalizationOrigin Origin);

	[Fact]
	public void Json_WritesAndReadsWireNames()
	{
		Carrier value = new(NormalizationReviewReason.ApprovedMapping, NormalizationReviewReason.LegacyUnknown, NormalizationOrigin.PurchaseExcluded);

		string json = JsonSerializer.Serialize(value);

		json.Should().Be("{\"Reason\":\"approved_mapping\",\"Pending\":\"legacy_unknown\",\"Origin\":\"purchase_excluded\"}");
		JsonSerializer.Deserialize<Carrier>(json).Should().Be(value);
	}

	[Fact]
	public void Json_ReadsANullOptionalValue()
		=> JsonSerializer.Deserialize<Carrier>("{\"Reason\":\"deferred\",\"Pending\":null,\"Origin\":\"manual\"}")!
			.Pending.Should().BeNull();

	[Theory]
	[InlineData("{\"Reason\":\"future_reason\",\"Pending\":null,\"Origin\":\"manual\"}")]
	[InlineData("{\"Reason\":\"ApprovedMapping\",\"Pending\":null,\"Origin\":\"manual\"}")]
	[InlineData("{\"Reason\":0,\"Pending\":null,\"Origin\":\"manual\"}")]
	[InlineData("{\"Reason\":\"deferred\",\"Pending\":null,\"Origin\":\"future_origin\"}")]
	public void Json_RejectsUnknownOrNonStringValues(string json)
	{
		Action act = () => JsonSerializer.Deserialize<Carrier>(json);
		act.Should().Throw<JsonException>();
	}
}
