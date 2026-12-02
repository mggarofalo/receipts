using Application.Models.NormalizedDescriptions;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using FluentAssertions.Execution;
using Infrastructure.Entities.Audit;
using Infrastructure.Entities.Core;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.IntegrationTests.Services;

public partial class NormalizedDescriptionStaleWriteTests
{
	// RECEIPTS-1204: rejecting a row records what it unlinked, and reinstating it links that back. Against real
	// PostgreSQL the relink runs through the FOR UPDATE "= ANY(...)" reads, the revision/evidence triggers and
	// CK_ReceiptItems_ReviewEvidence, so a purchase that was Verified before the rejection must come back linked
	// and awaiting review, with no leftover evidence.
	[Fact]
	public async Task RejectThenReinstate_RelinksAPreviouslyVerifiedItem_AwaitingReviewWithoutEvidence()
	{
		// Arrange: the resolver links the item through an approved mapping, which verifies it.
		Seed seed = await SeedAsync();
		using (var provider = BuildProvider())
		using (NormalizedDescriptionResolutionService resolver = CreateResolver(provider))
		{
			(await resolver.ProcessPendingResolutionsAsync(CancellationToken.None)).Linked.Should().Be(1);
		}

		await using (ApplicationDbContext before = fixture.CreateDbContext())
		{
			ReceiptItemEntity linked = await before.ReceiptItems.AsNoTracking().SingleAsync(item => item.Id == seed.Item);
			linked.NormalizedDescriptionId.Should().Be(seed.Milk);
			linked.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified, "the precondition is a verified purchase");
		}

		NormalizedDescriptionService service = CanonicalService(fixture.CreateOptions());
		(await service.UpdateStatusAsync(seed.Milk, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		await using (ApplicationDbContext rejected = fixture.CreateDbContext())
		{
			(await rejected.RejectionDetachedItems.SingleAsync(record => record.ReceiptItemId == seed.Item))
				.NormalizedDescriptionId.Should().Be(seed.Milk);
		}

		// Act
		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			seed.Milk, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		change.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		ReceiptItemEntity stored = await verify.ReceiptItems.IgnoreQueryFilters().AsNoTracking().SingleAsync(item => item.Id == seed.Item);
		string milk = seed.Milk.ToString();
		List<AuditLogEntity> audits = await verify.AuditLogs
			.Where(audit => audit.EntityType == "NormalizedDescription" && audit.EntityId == milk).ToListAsync();
		using AssertionScope assertions = new();
		stored.NormalizedDescriptionId.Should().Be(seed.Milk);
		stored.NormalizationOrigin.Should().Be(NormalizationOrigin.Manual, "the mapping that verified it was revoked by the rejection");
		stored.NormalizationMappingId.Should().BeNull();
		stored.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
		stored.NormalizationExclusionReason.Should().BeNull();
		stored.NormalizationReviewDecisionId.Should().BeNull();
		stored.ReviewedTargetId.Should().BeNull();
		stored.ReviewedSourceHash.Should().BeNull();
		stored.ReviewedBy.Should().BeNull();
		stored.ReviewedAt.Should().BeNull();
		stored.ReviewMappingRevision.Should().BeNull();
		(await verify.RejectionDetachedItems.CountAsync(record => record.NormalizedDescriptionId == seed.Milk)).Should().Be(0);
		audits.Should().ContainSingle(audit => audit.GetChanges()
			.Any(field => field.FieldName == "operation" && field.NewValue == "RestoreRejectedLinks"));
	}

	[Fact]
	public async Task HardDeletingARejectedRowsItem_CascadesItsRecordAway()
	{
		// Arrange
		Seed seed = await SeedAsync();
		await using (ApplicationDbContext link = fixture.CreateDbContext())
		{
			(await link.ReceiptItems.SingleAsync(item => item.Id == seed.Item)).NormalizedDescriptionId = seed.Milk;
			await link.SaveChangesAsync();
		}

		NormalizedDescriptionService service = CanonicalService(fixture.CreateOptions());
		(await service.UpdateStatusAsync(seed.Milk, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		await using (ApplicationDbContext rejected = fixture.CreateDbContext())
		{
			(await rejected.RejectionDetachedItems.CountAsync(record => record.ReceiptItemId == seed.Item)).Should().Be(1);
		}

		// Act
		await using (ApplicationDbContext purge = fixture.CreateDbContext())
		{
			await purge.Database.ExecuteSqlInterpolatedAsync($"""DELETE FROM receipts."ReceiptItems" WHERE "Id" = {seed.Item}""");
		}

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		(await verify.RejectionDetachedItems.CountAsync(record => record.ReceiptItemId == seed.Item)).Should().Be(0);
	}
}
