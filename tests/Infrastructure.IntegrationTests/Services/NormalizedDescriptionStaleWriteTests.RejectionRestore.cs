using Application.Models.NormalizedDescriptions;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using FluentAssertions.Execution;
using Infrastructure.Entities.Audit;
using Infrastructure.Entities.Core;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using SampleData.Entities;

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

	[Fact]
	public async Task RejectThenAdminReinstate_RestoresAutomaticAndTemplateOrigins_AwaitingReview()
	{
		// Arrange
		Guid row = Guid.NewGuid();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		ReceiptItemEntity automatic = LinkedItem(receipt.Id, "Oat milk", row, NormalizationOrigin.Automatic);
		ReceiptItemEntity template = LinkedItem(receipt.Id, "Oat milk carton", row, NormalizationOrigin.Template);
		ReceiptItemEntity trashed = LinkedItem(receipt.Id, "Oat milk jug", row, NormalizationOrigin.Automatic);
		trashed.DeletedAt = DateTimeOffset.UtcNow;
		await using (ApplicationDbContext seed = fixture.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(CurrentCanonical(row, "Oat Milk"));
			seed.Receipts.Add(receipt);
			seed.ReceiptItems.AddRange(automatic, template, trashed);
			await seed.SaveChangesAsync();
		}

		await using (ApplicationDbContext before = fixture.CreateDbContext())
		{
			Dictionary<Guid, NormalizationOrigin> origins = await before.ReceiptItems.IgnoreQueryFilters().AsNoTracking()
				.Where(item => item.ReceiptId == receipt.Id).ToDictionaryAsync(item => item.Id, item => item.NormalizationOrigin);
			origins.Should().Equal(new Dictionary<Guid, NormalizationOrigin>
			{
				[automatic.Id] = NormalizationOrigin.Automatic,
				[template.Id] = NormalizationOrigin.Template,
				[trashed.Id] = NormalizationOrigin.Automatic,
			});
		}

		NormalizedDescriptionService service = CanonicalService(fixture.CreateOptions());
		(await service.UpdateStatusAsync(row, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);

		// Act
		(await service.UpdateStatusAsync(row, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		Dictionary<Guid, ReceiptItemEntity> stored = await verify.ReceiptItems.IgnoreQueryFilters().AsNoTracking()
			.Where(item => item.ReceiptId == receipt.Id).ToDictionaryAsync(item => item.Id);
		using AssertionScope assertions = new();
		stored.Values.Should().OnlyContain(item => item.NormalizedDescriptionId == row);
		stored[automatic.Id].NormalizationOrigin.Should().Be(NormalizationOrigin.Automatic);
		stored[template.Id].NormalizationOrigin.Should().Be(NormalizationOrigin.Template);
		stored[trashed.Id].NormalizationOrigin.Should().Be(NormalizationOrigin.Automatic);
		stored[trashed.Id].DeletedAt.Should().NotBeNull();
		stored.Values.Should().OnlyContain(item => item.NormalizationReviewState == NormalizationReviewState.NeedsReview);
		stored[automatic.Id].NormalizationReviewReason.Should().Be(NormalizationReviewReason.LegacyUnknown);
		stored[template.Id].NormalizationReviewReason.Should().Be(NormalizationReviewReason.LegacyUnknown);
		stored[trashed.Id].NormalizationReviewReason.Should().Be(NormalizationReviewReason.Unavailable);
		foreach (ReceiptItemEntity item in stored.Values)
		{
			AssertNoReviewEvidence(item);
		}

		(await verify.RejectionDetachedItems.CountAsync(record => record.NormalizedDescriptionId == row)).Should().Be(0);
	}

	[Fact]
	public async Task RejectThenAdminReinstate_DoesNotRelinkItemsWhoseCodeChangedOrThatWereExcluded()
	{
		// Arrange
		Guid row = Guid.NewGuid();
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		ReceiptItemEntity recoded = LinkedItem(receipt.Id, "Rye bread", row, NormalizationOrigin.Automatic);
		ReceiptItemEntity excluded = LinkedItem(receipt.Id, "Rye bread loaf", row, NormalizationOrigin.Automatic);
		ReceiptItemEntity untouched = LinkedItem(receipt.Id, "Rye bread slice", row, NormalizationOrigin.Automatic);
		await using (ApplicationDbContext seed = fixture.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(CurrentCanonical(row, "Rye Bread"));
			seed.Receipts.Add(receipt);
			seed.ReceiptItems.AddRange(recoded, excluded, untouched);
			await seed.SaveChangesAsync();
		}

		NormalizedDescriptionService service = CanonicalService(fixture.CreateOptions());
		(await service.UpdateStatusAsync(row, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		Guid excludedAssignment;
		await using (ApplicationDbContext change = fixture.CreateDbContext())
		{
			(await change.ReceiptItems.SingleAsync(item => item.Id == recoded.Id)).ReceiptItemCode = "NEW-CODE";
			// Excluded with evidence bound to the assignment the rejection gave it: only the review state tells.
			ReceiptItemEntity item = await change.ReceiptItems.SingleAsync(i => i.Id == excluded.Id);
			excludedAssignment = item.NormalizationAssignmentId!.Value;
			item.RecordReview(new NormalizationReview.Excluded(
				"Coupon", new ReviewEvidence(excludedAssignment, item.NormalizationSourceHash!, "test-reviewer", DateTimeOffset.UtcNow, mappingRevision: null)));
			await change.SaveChangesAsync();
		}

		await using (ApplicationDbContext changed = fixture.CreateDbContext())
		{
			ReceiptItemEntity item = await changed.ReceiptItems.AsNoTracking().SingleAsync(i => i.Id == excluded.Id);
			item.NormalizationReviewState.Should().Be(NormalizationReviewState.Excluded);
			item.NormalizationAssignmentId.Should().Be(excludedAssignment);
		}

		// Act
		await service.UpdateStatusAsync(row, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		Dictionary<Guid, ReceiptItemEntity> stored = await verify.ReceiptItems.AsNoTracking()
			.Where(item => item.ReceiptId == receipt.Id).ToDictionaryAsync(item => item.Id);
		string rowId = row.ToString();
		List<AuditLogEntity> audits = await verify.AuditLogs
			.Where(audit => audit.EntityType == "NormalizedDescription" && audit.EntityId == rowId).ToListAsync();
		using AssertionScope assertions = new();
		stored[untouched.Id].NormalizedDescriptionId.Should().Be(row);
		stored[recoded.Id].NormalizedDescriptionId.Should().BeNull();
		stored[excluded.Id].NormalizedDescriptionId.Should().BeNull();
		stored[excluded.Id].NormalizationReviewState.Should().Be(NormalizationReviewState.Excluded);
		Dictionary<string, string?> fields = audits.Single(audit => audit.GetChanges()
			.Any(field => field.FieldName == "operation" && field.NewValue == "RestoreRejectedLinks"))
			.GetChanges().ToDictionary(field => field.FieldName, field => field.NewValue);
		fields["relinkedItemCount"].Should().Be("1");
		fields["keptItemCount"].Should().Be("2");
	}

	[Fact]
	public async Task RejectThenAdminReinstate_DoesNotRelinkATemplateLinkedElsewhereAndUnlinkedByItsRowsDeletion()
	{
		// Arrange: A's rejection unlinks T; a save links T to B; deleting B nulls T's link through the foreign key.
		Guid rowA = Guid.NewGuid();
		Guid rowB = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		await using (ApplicationDbContext seed = fixture.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(CurrentCanonical(rowA, "Butter"), CurrentCanonical(rowB, "Salted Butter"));
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Butter", NormalizedDescriptionId = rowA });
			await seed.SaveChangesAsync();
		}

		NormalizedDescriptionService service = CanonicalService(fixture.CreateOptions());
		(await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		await using (ApplicationDbContext link = fixture.CreateDbContext())
		{
			(await link.ItemTemplates.SingleAsync(template => template.Id == templateId)).NormalizedDescriptionId = rowB;
			await link.SaveChangesAsync();
		}

		await using (ApplicationDbContext linked = fixture.CreateDbContext())
		{
			(await linked.RejectionDetachedTemplates.CountAsync(record => record.ItemTemplateId == templateId)).Should().Be(0);
		}

		await using (ApplicationDbContext purge = fixture.CreateDbContext())
		{
			await purge.Database.ExecuteSqlInterpolatedAsync($"""DELETE FROM matching."NormalizedDescriptions" WHERE "Id" = {rowB}""");
		}

		await using (ApplicationDbContext purged = fixture.CreateDbContext())
		{
			(await purged.ItemTemplates.AsNoTracking().SingleAsync(template => template.Id == templateId)).NormalizedDescriptionId.Should().BeNull();
		}

		// Act
		(await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);

		// Assert
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		ItemTemplateEntity stored = await verify.ItemTemplates.AsNoTracking().SingleAsync(template => template.Id == templateId);
		stored.NormalizedDescriptionId.Should().BeNull();
		stored.Name.Should().Be("Butter");
	}

	private static ReceiptItemEntity LinkedItem(Guid receiptId, string description, Guid row, NormalizationOrigin origin)
	{
		ReceiptItemEntity item = ReceiptItemEntityGenerator.Generate(receiptId);
		item.Description = description;
		item.ReceiptItemCode = null;
		item.NormalizedDescriptionId = row;
		item.NormalizationOrigin = origin;
		item.NormalizationAssignmentId = Guid.NewGuid();
		return item;
	}

	private static void AssertNoReviewEvidence(ReceiptItemEntity item)
	{
		item.NormalizationExclusionReason.Should().BeNull();
		item.NormalizationReviewDecisionId.Should().BeNull();
		item.ReviewedTargetId.Should().BeNull();
		item.ReviewedSourceHash.Should().BeNull();
		item.ReviewedBy.Should().BeNull();
		item.ReviewedAt.Should().BeNull();
		item.ReviewMappingRevision.Should().BeNull();
	}
}
