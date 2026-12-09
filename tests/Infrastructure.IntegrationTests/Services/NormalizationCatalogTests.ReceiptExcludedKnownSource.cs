using Application.Normalization;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.IntegrationTests.Services;

public sealed partial class NormalizationCatalogTests
{
	[Theory]
	[InlineData("")]
	[InlineData(null)]
	public async Task ReceiptKnownSource_BlankReasonOnAnExcludedMappingKeepsTheMappingsReason(string? reason)
	{
		// Arrange: remember the source as excluded.
		await ResetAsync();
		await EntryWriter().CreateAsync(EntryReceipt(), [], [EntryItem(new(ReceiptNormalizationIntentKind.Exclude, Guid.NewGuid(),
			NormalizationCatalogPolicy.Hash(Source), RememberSource: true, Reason: "Bag fee"))], [], CancellationToken.None);
		var known = await new ReceiptNormalizationPreviewService(new Factory(fixture)).PreviewAsync(Source, null, 0, 10, CancellationToken.None);
		known.MappingId.Should().NotBeNull();

		// Act: a client sends the known-source choice with an empty reason, as older clients did.
		var saved = await EntryWriter().CreateAsync(EntryReceipt(), [], [EntryItem(new(ReceiptNormalizationIntentKind.KnownSource, Guid.NewGuid(),
			NormalizationCatalogPolicy.Hash(Source), ExpectedMappingRevision: known.MappingRevision, Reason: reason))], [], CancellationToken.None);

		// Assert
		var item = (await ReadAsync([saved.Items.Single().Id])).Single();
		item.NormalizationReview.Should().BeOfType<NormalizationReview.Excluded>();
		item.NormalizationReviewReason.Should().Be(NormalizationReviewReason.ApprovedMapping);
		item.NormalizationExclusionReason.Should().Be("Bag fee");
		item.ReviewMappingRevision.Should().Be(known.MappingRevision);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReceiptExclude_WithoutAReason_SavesWithTheDefaultPurchaseReason(bool rememberSource)
	{
		await ResetAsync();

		var saved = await EntryWriter().CreateAsync(EntryReceipt(), [], [EntryItem(new(ReceiptNormalizationIntentKind.Exclude, Guid.NewGuid(),
			NormalizationCatalogPolicy.Hash(Source), RememberSource: rememberSource))], [], CancellationToken.None);

		var item = (await ReadAsync([saved.Items.Single().Id])).Single();
		item.NormalizationReview.Should().BeOfType<NormalizationReview.Excluded>();
		item.NormalizationReviewReason.Should().Be(NormalizationReviewReason.PurchaseExclusion);
		item.NormalizationExclusionReason.Should().Be("Excluded from product grouping");
		if (rememberSource)
		{
			await using var db = fixture.CreateDbContext();
			var mapping = await db.NormalizationSourceMappings.SingleAsync();
			mapping.Exclude.Should().BeTrue();
			mapping.ExclusionReason.Should().Be("Excluded from product grouping");
		}
	}
}
