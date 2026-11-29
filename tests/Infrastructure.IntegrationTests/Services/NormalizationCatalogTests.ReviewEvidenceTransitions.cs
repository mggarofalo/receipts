using Application.Normalization;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Mapping;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.IntegrationTests.Services;

/// <summary>
/// Every review-state transition writes a consistent evidence set: Verified carries no
/// exclusion reason, and NeedsReview carries no decision, exclusion or reviewer evidence.
/// </summary>
public sealed partial class NormalizationCatalogTests
{
	[Fact]
	public async Task ReviewEvidence_SplittingExcludedPurchaseVerifiesWithoutExclusionReason()
	{
		await ResetAsync();
		Guid id = await ExcludedPurchaseAsync(rememberSource: false);
		var service = new NormalizedDescriptionService(new EntryActorFactory(fixture.CreateOptions(), Actor), new UnavailableEmbeddingService(),
			new NormalizedDescriptionMapper(), new NullCommittedChangePublisher(), TimeProvider.System);

		await service.SplitAsync([id], "Reviewed split identity", CancellationToken.None);

		var item = (await ReadAsync([id])).Single();
		item.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified);
		item.NormalizationReviewReason.Should().Be("purchase_review");
		item.NormalizationExclusionReason.Should().BeNull("a verified purchase is not excluded");
		item.NormalizationReviewDecisionId.Should().Be(item.NormalizationAssignmentId);
	}

	[Fact]
	public async Task ReviewEvidence_TrashingMappingExcludedPurchaseClearsExclusionAndDecisionEvidence()
	{
		await ResetAsync();
		await ExcludedPurchaseAsync(rememberSource: true);
		Guid id = (await ItemsAsync(Source, 1)).Single();
		var before = (await ReadAsync([id])).Single();
		before.NormalizationReviewState.Should().Be(NormalizationReviewState.Excluded);
		before.NormalizationReviewReason.Should().Be("approved_mapping");
		before.NormalizationExclusionReason.Should().Be("Coupon");
		before.NormalizationReviewDecisionId.Should().NotBeNull();

		await using (var db = fixture.CreateDbContext())
		{
			(await db.ReceiptItems.SingleAsync(x => x.Id == id)).DeletedAt = DateTimeOffset.UtcNow;
			await db.SaveChangesAsync();
		}

		await using var read = fixture.CreateDbContext();
		var trashed = await read.ReceiptItems.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
		trashed.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
		trashed.NormalizationReviewReason.Should().Be("unavailable");
		AssertNoReviewEvidence(trashed);
		trashed.NormalizationMappingId.Should().Be(before.NormalizationMappingId, "availability changes review state, not the assignment");
	}

	[Fact]
	public async Task ReviewEvidence_RestoreWithoutEvidenceClearsExclusionAndReviewedTarget()
	{
		await ResetAsync();
		Guid id = await ExcludedPurchaseAsync(rememberSource: false);
		(await ReadAsync([id])).Single().NormalizationExclusionReason.Should().Be("Coupon");

		await using (var db = fixture.CreateDbContext())
		{
			db.RestoringNormalizationEvidence = true;
			(await db.ReceiptItems.SingleAsync(x => x.Id == id)).Quantity += 1;
			await db.SaveChangesAsync();
		}

		var restored = (await ReadAsync([id])).Single();
		restored.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
		restored.NormalizationReviewReason.Should().Be("unknown_source");
		AssertNoReviewEvidence(restored);
	}

	[Fact]
	public async Task ReviewEvidence_BackupRestoreDropsLeftoverEvidenceOnNeedsReviewPurchase()
	{
		await ResetAsync();
		Guid id = (await ItemsAsync(Source, 1)).Single();
		await using (var db = fixture.CreateDbContext())
		{
			// Leftovers an older writer could persist on a NeedsReview row.
			(await db.ReceiptItems.AsNoTracking().SingleAsync(x => x.Id == id)).NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				UPDATE receipts."ReceiptItems" SET "NormalizationExclusionReason" = 'Coupon', "ReviewedBy" = {Actor}, "ReviewedAt" = now()
				WHERE "Id" = {id}
				""");
		}
		var planted = (await ReadAsync([id])).Single();
		planted.NormalizationExclusionReason.Should().Be("Coupon");
		planted.ReviewedBy.Should().Be(Actor);

		await ExportAndRestoreAsync();

		var restored = (await ReadAsync([id])).Single();
		restored.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
		restored.NormalizationReviewReason.Should().Be(planted.NormalizationReviewReason);
		AssertNoReviewEvidence(restored);
	}

	[Fact]
	public async Task ReviewEvidence_BackupRestoreDropsLeftoverExclusionReasonOnVerifiedPurchase()
	{
		await ResetAsync();
		var saved = await EntryWriter().CreateAsync(EntryReceipt(), [], [EntryItem(new(ReceiptNormalizationIntentKind.ConfirmNew, Guid.NewGuid(),
			NormalizationCatalogPolicy.Hash(Source), NewName: "Reviewed product"))], [], CancellationToken.None);
		Guid id;
		await using (var db = fixture.CreateDbContext())
		{
			id = (await db.ReceiptItems.AsNoTracking().SingleAsync(x => x.ReceiptId == saved.Receipt.Id)).Id;
			// The leftover an older split/relink could persist on a Verified row.
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				UPDATE receipts."ReceiptItems" SET "NormalizationExclusionReason" = 'Coupon' WHERE "Id" = {id}
				""");
		}
		var planted = (await ReadAsync([id])).Single();
		planted.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified);
		planted.NormalizationExclusionReason.Should().Be("Coupon");

		await ExportAndRestoreAsync();

		var restored = (await ReadAsync([id])).Single();
		restored.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified, "an old archive is normalised, not rejected");
		restored.NormalizationReviewReason.Should().Be("purchase_review");
		restored.NormalizationExclusionReason.Should().BeNull("a verified purchase is not excluded");
		restored.NormalizationReviewDecisionId.Should().Be(planted.NormalizationReviewDecisionId);
		restored.ReviewedBy.Should().Be(planted.ReviewedBy);
	}

	private async Task ExportAndRestoreAsync()
	{
		string backup = await new BackupService(new Factory(fixture), Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupService>.Instance, TimeProvider.System).ExportToSqliteAsync();
		try
		{
			await using var stream = File.OpenRead(backup);
			await new BackupImportService(new Factory(fixture), Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupImportService>.Instance, TimeProvider.System)
				.ImportFromSqliteAsync(stream, CancellationToken.None);
		}
		finally { File.Delete(backup); }
	}

	private async Task<Guid> ExcludedPurchaseAsync(bool rememberSource)
	{
		var saved = await EntryWriter().CreateAsync(EntryReceipt(), [], [EntryItem(new(ReceiptNormalizationIntentKind.Exclude, Guid.NewGuid(),
			NormalizationCatalogPolicy.Hash(Source), Reason: "Coupon", RememberSource: rememberSource))], [], CancellationToken.None);
		await using var db = fixture.CreateDbContext();
		var item = await db.ReceiptItems.AsNoTracking().SingleAsync(x => x.ReceiptId == saved.Receipt.Id);
		item.NormalizationReviewState.Should().Be(NormalizationReviewState.Excluded);
		return item.Id;
	}

	private static void AssertNoReviewEvidence(ReceiptItemEntity item)
	{
		item.NormalizationExclusionReason.Should().BeNull();
		item.NormalizationReviewDecisionId.Should().BeNull();
		item.ReviewedTargetId.Should().BeNull();
		item.ReviewedSourceHash.Should().BeNull();
		item.ReviewMappingRevision.Should().BeNull();
		item.ReviewedBy.Should().BeNull();
		item.ReviewedAt.Should().BeNull();
	}
}
