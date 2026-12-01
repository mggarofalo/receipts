using Application.Interfaces.Services;
using Application.Models.CommittedChanges;
using Application.Models.NormalizedDescriptions;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities;
using Infrastructure.Entities.Audit;
using Infrastructure.Entities.Core;
using Infrastructure.Services;
using Infrastructure.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;

namespace Infrastructure.Tests.Services;

// PostgreSQL behaviour (the revision trigger, the write gate and row locks) is covered by
// NormalizationCatalogTests.PendingPromotion. These run undo's decisions and its status writes
// through the real NormalizedDescriptionStatusWriter without a database server.
[Trait("Category", "Unit")]
public class PendingNamePromotionServiceTests
{
	private readonly IDbContextFactory<ApplicationDbContext> _contextFactory;
	private readonly Mock<ICommittedChangePublisher> _publisher = new();

	public PendingNamePromotionServiceTests()
	{
		DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
			.UseInMemoryDatabase($"TestDatabase_{Guid.NewGuid()}")
			.ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
			.Options;
		_contextFactory = new TestDbContextFactoryWithUser(options, new MockCurrentUserAccessor { UserId = "test-user" });
		using ApplicationDbContext identity = _contextFactory.CreateDbContext();
		identity.Users.Add(new ApplicationUser { Id = "test-user", UserName = "test-user", SecurityStamp = Guid.NewGuid().ToString(), CreatedAt = DateTimeOffset.UtcNow });
		identity.SaveChanges();
		_publisher.Setup(publisher => publisher.PublishAsync(It.IsAny<CommittedEntityChange>())).Returns(Task.CompletedTask);
	}

	[Fact]
	public async Task UndoAsync_ReturnsUnchangedNamesToReviewAndKeepsChangedOnes()
	{
		Guid unchanged = Guid.NewGuid(), edited = Guid.NewGuid(), mapped = Guid.NewGuid();
		Guid promotionId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(Active(unchanged, "Milk"), Active(edited, "Bread"), Active(mapped, "Eggs"));
			seed.NormalizationSourceMappings.Add(new NormalizationSourceMappingEntity
			{
				Id = Guid.NewGuid(),
				SourceHash = "eggs",
				Location = "store",
				Description = "eggs",
				TargetId = mapped,
				ApprovedBy = "reviewer",
				ApprovedAt = DateTimeOffset.UtcNow,
			});
			await seed.SaveChangesAsync();
		}

		Dictionary<Guid, Guid> revisions = await RevisionsAsync();
		await SeedPromotionAsync(promotionId,
			(unchanged, revisions[unchanged]),
			// Edited since the promotion: its revision no longer matches the one the promotion recorded.
			(edited, Guid.NewGuid()),
			(mapped, revisions[mapped]));

		PendingNamePromotionUndo result = await Service().UndoAsync("admin", promotionId, CancellationToken.None);

		result.Outcome.Should().Be(PendingNamePromotionUndoOutcome.Undone);
		result.RestoredCount.Should().Be(1);
		result.KeptCount.Should().Be(2);
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		Dictionary<Guid, NormalizedDescriptionStatus> statuses = await verify.NormalizedDescriptions
			.ToDictionaryAsync(row => row.Id, row => row.Status);
		statuses[unchanged].Should().Be(NormalizedDescriptionStatus.PendingReview);
		statuses[edited].Should().Be(NormalizedDescriptionStatus.Active);
		statuses[mapped].Should().Be(NormalizedDescriptionStatus.Active);
		// A kept name keeps its scoped mapping: undo only moved the unmapped name back to review.
		(await verify.NormalizationSourceMappings.SingleAsync()).State.Should().Be("active");

		PendingNamePromotionEntity promotion = await verify.PendingNamePromotions.Include(value => value.Entries).SingleAsync();
		promotion.UndoneBy.Should().Be("admin");
		promotion.Entries.Single(entry => entry.NormalizedDescriptionId == unchanged).Restored.Should().BeTrue();
		promotion.Entries.Where(entry => entry.NormalizedDescriptionId != unchanged).Should().OnlyContain(entry => entry.Restored == false);

		AuditLogEntity audit = (await verify.AuditLogs.Where(a => a.EntityType == "NormalizedDescription").ToListAsync())
			.Should().ContainSingle(a => a.GetChanges().Any(c => c.FieldName == "operation" && c.NewValue == "UndoPendingNamePromotion")).Subject;
		audit.GetChanges().Should().ContainEquivalentOf(new FieldChange { FieldName = "restoredCount", OldValue = null, NewValue = "1" });
		_publisher.Verify(publisher => publisher.PublishAsync(It.Is<CommittedEntityChange>(change =>
			change.EntityType == CommittedEntityType.NormalizedDescription && change.ChangeType == CommittedChangeType.Updated)), Times.Once);
	}

	[Fact]
	public async Task UndoAsync_ASecondUndoChangesNothing()
	{
		Guid id = Guid.NewGuid(), promotionId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(Active(id, "Milk"));
			await seed.SaveChangesAsync();
		}
		await SeedPromotionAsync(promotionId, (id, (await RevisionsAsync())[id]));

		PendingNamePromotionService service = Service();
		await service.UndoAsync("admin", promotionId, CancellationToken.None);
		PendingNamePromotionUndo second = await service.UndoAsync("admin", promotionId, CancellationToken.None);

		// The row is PendingReview now. A second pass through the writer would ask for a
		// PendingReview -> PendingReview move, which the transition table refuses.
		second.Outcome.Should().Be(PendingNamePromotionUndoOutcome.AlreadyUndone);
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.SingleAsync()).Status.Should().Be(NormalizedDescriptionStatus.PendingReview);
	}

	private PendingNamePromotionService Service() => new(_contextFactory, _publisher.Object, TimeProvider.System);

	// Saving issues each name a new revision (the nonrelational stand-in for the database trigger), so a
	// promotion entry has to record the revision as saved, just as PromoteAsync reads it back.
	private async Task<Dictionary<Guid, Guid>> RevisionsAsync()
	{
		using ApplicationDbContext context = _contextFactory.CreateDbContext();
		return await context.NormalizedDescriptions.ToDictionaryAsync(row => row.Id, row => row.NormalizationRevision);
	}

	private async Task SeedPromotionAsync(Guid promotionId, params (Guid Id, Guid RevisionAfter)[] entries)
	{
		using ApplicationDbContext seed = _contextFactory.CreateDbContext();
		seed.PendingNamePromotions.Add(new PendingNamePromotionEntity
		{
			Id = promotionId,
			CreatedBy = "admin",
			CreatedAt = DateTimeOffset.UtcNow,
			MinimumPurchases = 2,
			PurchaseCount = 2 * entries.Length,
			Entries = [.. entries.Select(entry => new PendingNamePromotionEntryEntity
			{
				PromotionId = promotionId, NormalizedDescriptionId = entry.Id, RevisionAfter = entry.RevisionAfter,
			})],
		});
		await seed.SaveChangesAsync();
	}

	private static NormalizedDescriptionEntity Active(Guid id, string name) => new()
	{
		Id = id,
		CanonicalName = name,
		Status = NormalizedDescriptionStatus.Active,
		CreatedAt = DateTimeOffset.UtcNow,
	};
}
