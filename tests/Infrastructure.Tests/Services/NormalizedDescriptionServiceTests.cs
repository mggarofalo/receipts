using Application.Interfaces.Services;
using Application.Models;
using Application.Models.CommittedChanges;
using Application.Models.NormalizedDescriptions;
using Application.Normalization;
using Common;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Audit;
using Infrastructure.Entities.Core;
using Infrastructure.Mapping;
using Infrastructure.Services;
using Infrastructure.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Moq;
using Pgvector;

namespace Infrastructure.Tests.Services;

[Trait("Category", "Unit")]
public class NormalizedDescriptionServiceTests
{
	private readonly IDbContextFactory<ApplicationDbContext> _contextFactory;
	private readonly Mock<IEmbeddingService> _embeddingServiceMock;
	private readonly Mock<ICommittedChangePublisher> _committedChangePublisherMock;
	private readonly NormalizedDescriptionMapper _mapper;

	public NormalizedDescriptionServiceTests()
	{
		(_contextFactory, MockCurrentUserAccessor accessor) = DbContextWithUserHelpers.CreateInMemoryContextFactoryWithUser();
		accessor.UserId = "test-user";
		using (var identity = _contextFactory.CreateDbContext())
		{
			identity.Users.Add(new Infrastructure.Entities.ApplicationUser { Id = "test-user", UserName = "test-user", SecurityStamp = Guid.NewGuid().ToString(), CreatedAt = DateTimeOffset.UtcNow });
			identity.SaveChanges();
		}
		_embeddingServiceMock = new Mock<IEmbeddingService>();
		_committedChangePublisherMock = new Mock<ICommittedChangePublisher>();
		_committedChangePublisherMock
			.Setup(p => p.PublishAsync(It.IsAny<CommittedEntityChange>()))
			.Returns(Task.CompletedTask);
		_mapper = new NormalizedDescriptionMapper();
	}

	// RECEIPTS-879 made the list paged. The tests that predate paging assert on row content, not on
	// the window, so they go through this helper and take a page wide enough to hold their seed.
	// Paging and search get their own tests further down.
	private static async Task<List<NormalizedDescriptionDetail>> GetAllRowsAsync(
		NormalizedDescriptionService service,
		NormalizedDescriptionStatus? filter) =>
		(await service.GetAllAsync(
			filter is null ? null : [filter.Value],
			null,
			0,
			NormalizedDescriptionService.MaxPageSize,
			CancellationToken.None)).Data;

	[Fact]
	public async Task GetEmbeddingCoverageAsync_CountsOnlyEligibleRowsInCurrentEmbeddingSpace()
	{
		Guid currentTemplateId = Guid.NewGuid();
		Guid staleTemplateId = Guid.NewGuid();
		Guid currentReceiptItemId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				Canonical("current canonical", NormalizedDescriptionStatus.Active, OnnxEmbeddingService.EmbeddingSpaceFingerprint),
				Canonical("stale canonical", NormalizedDescriptionStatus.Active, "obsolete-space"),
				Canonical("missing canonical", NormalizedDescriptionStatus.PendingReview, null, includeVector: false),
				Canonical("rejected canonical", NormalizedDescriptionStatus.Rejected, OnnxEmbeddingService.EmbeddingSpaceFingerprint));
			seed.ItemTemplates.AddRange(
				new ItemTemplateEntity { Id = currentTemplateId, Name = "Current template" },
				new ItemTemplateEntity { Id = staleTemplateId, Name = "Stale template" },
				new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Missing template" },
				new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "X" },
				new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Deleted template", DeletedAt = DateTimeOffset.UtcNow });
			seed.Receipts.Add(new ReceiptEntity
			{
				Id = receiptId,
				Date = new DateOnly(2026, 9, 10),
				Location = "Coverage fixture",
				TaxAmountCurrency = Currency.USD,
			});
			seed.ReceiptItems.Add(new ReceiptItemEntity
			{
				Id = currentReceiptItemId,
				ReceiptId = receiptId,
				Description = "Current receipt item",
				Category = "Test",
				Quantity = 1,
				UnitPrice = 1,
				UnitPriceCurrency = Currency.USD,
				TotalAmount = 1,
				TotalAmountCurrency = Currency.USD,
			});
			seed.ItemEmbeddings.AddRange(
				ItemEmbedding(currentTemplateId, "ItemTemplate", "Current template", OnnxEmbeddingService.EmbeddingSpaceFingerprint),
				ItemEmbedding(staleTemplateId, "ItemTemplate", "Stale template", "obsolete-space"),
				ItemEmbedding(currentReceiptItemId, "ReceiptItem", "Current receipt item", OnnxEmbeddingService.EmbeddingSpaceFingerprint));
			await SaveSeedAsync(seed);
		}
		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		EmbeddingCoverage coverage = await service.GetEmbeddingCoverageAsync(CancellationToken.None);

		coverage.Fingerprint.Should().Be(OnnxEmbeddingService.EmbeddingSpaceFingerprint);
		coverage.CanonicalTotal.Should().Be(3);
		coverage.CanonicalReady.Should().Be(1);
		coverage.CanonicalPending.Should().Be(2);
		coverage.ItemTotal.Should().Be(4);
		coverage.ItemReady.Should().Be(2);
		coverage.ItemPending.Should().Be(2);
		coverage.IsComplete.Should().BeFalse();
	}

	private static NormalizedDescriptionEntity Canonical(
		string name,
		NormalizedDescriptionStatus status,
		string? fingerprint,
		bool includeVector = true) => new()
		{
			Id = Guid.NewGuid(),
			CanonicalName = name,
			Status = status,
			Embedding = includeVector ? new Vector(new float[OnnxEmbeddingService.EmbeddingDimension]) : null,
			EmbeddingModelVersion = fingerprint,
			CreatedAt = DateTimeOffset.UtcNow,
		};

	private static ItemEmbeddingEntity ItemEmbedding(
		Guid entityId,
		string entityType,
		string text,
		string fingerprint) => new()
		{
			Id = Guid.NewGuid(),
			EntityId = entityId,
			EntityType = entityType,
			EntityText = text,
			Embedding = new Vector(new float[OnnxEmbeddingService.EmbeddingDimension]),
			ModelVersion = fingerprint,
			CreatedAt = DateTimeOffset.UtcNow,
		};







	[Fact]
	public async Task MergeAsync_ReLinksReceiptItemsAndDeletesDiscard()
	{
		// Arrange — two NormalizedDescriptions plus two ReceiptItems pointing at the discard entry.
		Guid keepId = Guid.NewGuid();
		Guid discardId = Guid.NewGuid();
		Guid itemAId = Guid.NewGuid();
		Guid itemBId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = keepId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = discardId, CanonicalName = "Mlik", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(itemAId, receiptId, "Mlik", discardId),
				BuildReceiptItem(itemBId, receiptId, "Mlik", discardId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		// Act
		int moved = await service.MergeAsync(keepId, discardId, CancellationToken.None);

		// Assert
		moved.Should().Be(2);
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.AnyAsync(e => e.Id == discardId)).Should().BeFalse();
		(await verify.NormalizedDescriptions.AnyAsync(e => e.Id == keepId)).Should().BeTrue();
		List<Guid?> linkedIds = await verify.ReceiptItems
			.IgnoreAutoIncludes()
			.Where(r => r.Id == itemAId || r.Id == itemBId)
			.Select(r => r.NormalizedDescriptionId)
			.ToListAsync();
		linkedIds.Should().OnlyContain(id => id == keepId);
		_committedChangePublisherMock.Verify(p => p.PublishAsync(
			It.Is<CommittedEntityChange>(change =>
				change.EntityType == CommittedEntityType.NormalizedDescription
				&& change.ChangeType == CommittedChangeType.Updated
				&& change.EntityId == null)), Times.Once);
	}

	[Fact]
	public async Task SplitAsync_CreatesNewActiveEntryAndRepointsReceiptItem()
	{
		// Arrange — an existing NormalizedDescription shared by a ReceiptItem.
		Guid sharedId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = sharedId,
				CanonicalName = "Shared Name",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, receiptId, "Specific Raw Text", sharedId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		// Act — the name is the caller's now, so pass the raw text the old signature derived.
		NormalizedDescriptionDetail created = await service.SplitAsync([itemId], "Specific Raw Text", CancellationToken.None);

		// Assert — a new Active entry was created with the ReceiptItem's raw text, and the
		// ReceiptItem now points at the new entry.
		created.Description.Status.Should().Be(NormalizedDescriptionStatus.Active);
		created.Description.CanonicalName.Should().Be("Specific Raw Text");
		created.Description.Id.Should().NotBe(sharedId);
		// The split row owns exactly the item it was carved out for, and reports it as such
		// rather than the 0 a non-projecting implementation would return (RECEIPTS-873).
		created.LinkedItemCount.Should().Be(1);
		created.SampleRawDescriptions.Should().ContainSingle().Which.Should().Be("Specific Raw Text");
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ReceiptItemEntity updatedItem = await verify.ReceiptItems
			.IgnoreAutoIncludes()
			.SingleAsync(r => r.Id == itemId);
		updatedItem.NormalizedDescriptionId.Should().Be(created.Description.Id);
	}

	[Fact]
	public async Task SplitAsync_ProviderFailureDoesNotCreateIdentityOrPublish()
	{
		Guid sourceId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(sourceId, "Source", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, Guid.NewGuid(), "raw item", sourceId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(true);
		_embeddingServiceMock
			.Setup(e => e.GenerateEmbeddingAsync("New Canonical", It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("embedding failed"));
		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		await service.Invoking(s => s.SplitAsync([itemId], "New Canonical", CancellationToken.None))
			.Should().ThrowAsync<InvalidOperationException>()
			.WithMessage("embedding failed");

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.AnyAsync(row => row.CanonicalName == "New Canonical")).Should().BeFalse();
		(await verify.ReceiptItems.SingleAsync(row => row.Id == itemId)).NormalizedDescriptionId.Should().Be(sourceId);
		_committedChangePublisherMock.Verify(p => p.PublishAsync(It.IsAny<CommittedEntityChange>()), Times.Never);
	}

	[Fact]
	public async Task UpdateStatusAsync_ChangesPendingReviewToActive()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = id,
				CanonicalName = "Pending Entry",
				Status = NormalizedDescriptionStatus.PendingReview,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		// Act
		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			id, NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		change.Should().Be(new NormalizedDescriptionStatusChange(NormalizedDescriptionStatusChangeOutcome.Changed, NormalizedDescriptionStatus.Active));
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		NormalizedDescriptionEntity stored = await verify.NormalizedDescriptions.SingleAsync(e => e.Id == id);
		stored.Status.Should().Be(NormalizedDescriptionStatus.Active);
		_committedChangePublisherMock.Verify(p => p.PublishAsync(
			It.Is<CommittedEntityChange>(change =>
				change.ChangeType == CommittedChangeType.Updated
				&& change.EntityId == id)), Times.Once);
	}

	[Fact]
	public async Task UpdateStatusAsync_AlreadyAtTarget_ReturnsUnchangedEvenWithAStaleExpectedStatus()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = id,
				CanonicalName = "Already Active",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		// Act
		// The caller last saw it pending, but someone already approved it. Repeating a request whose
		// outcome already holds is safe, so this is not a conflict.
		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			id, NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		change.Should().Be(new NormalizedDescriptionStatusChange(NormalizedDescriptionStatusChangeOutcome.Unchanged, NormalizedDescriptionStatus.Active));
		_committedChangePublisherMock.Verify(
			p => p.PublishAsync(It.IsAny<CommittedEntityChange>()),
			Times.Never);
	}

	[Fact]
	public async Task UpdateStatusAsync_UnknownId_ReturnsNotFound()
	{
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			Guid.NewGuid(), NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Active, CancellationToken.None);

		change.Should().Be(new NormalizedDescriptionStatusChange(NormalizedDescriptionStatusChangeOutcome.NotFound, null));
		_committedChangePublisherMock.Verify(p => p.PublishAsync(It.IsAny<CommittedEntityChange>()), Times.Never);
	}

	[Fact]
	public async Task UpdateStatusAsync_StatusChangedSinceRead_ReturnsConflictAndWritesNothing()
	{
		// Arrange: one reviewer loaded the row while it was pending; another has since rejected it.
		Guid id = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(id, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, Guid.NewGuid(), "gallon milk", id));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		// Act: the stale reviewer rejects, believing the row is still pending.
		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			id, NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		// Assert
		change.Should().Be(new NormalizedDescriptionStatusChange(NormalizedDescriptionStatusChangeOutcome.StatusConflict, NormalizedDescriptionStatus.Active));
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.SingleAsync(e => e.Id == id)).Status.Should().Be(NormalizedDescriptionStatus.Active);
		(await verify.ReceiptItems.SingleAsync(e => e.Id == itemId)).NormalizedDescriptionId.Should().Be(id);
		_committedChangePublisherMock.Verify(p => p.PublishAsync(It.IsAny<CommittedEntityChange>()), Times.Never);
	}

	[Fact]
	public async Task UpdateStatusAsync_RejectedToPendingReview_ReturnsNotAllowedAndWritesNothing()
	{
		Guid id = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(id, "MISC 4.99", NormalizedDescriptionStatus.Rejected));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			id, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.PendingReview, CancellationToken.None);

		change.Should().Be(new NormalizedDescriptionStatusChange(NormalizedDescriptionStatusChangeOutcome.NotAllowed, NormalizedDescriptionStatus.Rejected));
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.SingleAsync(e => e.Id == id)).Status.Should().Be(NormalizedDescriptionStatus.Rejected);
		_committedChangePublisherMock.Verify(p => p.PublishAsync(It.IsAny<CommittedEntityChange>()), Times.Never);
	}

	[Fact]
	public async Task UpdateStatusAsync_LeavingActive_RevokesOnlyTheRowsActiveSourceMappings()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid otherId = Guid.NewGuid();
		Guid activeMappingId = Guid.NewGuid();
		Guid alreadyRevokedMappingId = Guid.NewGuid();
		Guid otherRowMappingId = Guid.NewGuid();
		Guid alreadyRevokedRevision = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(id, "Gallon of Milk", NormalizedDescriptionStatus.Active),
				BuildDescription(otherId, "Dozen Eggs", NormalizedDescriptionStatus.Active));
			seed.NormalizationSourceMappings.AddRange(
				new NormalizationSourceMappingEntity { Id = activeMappingId, SourceHash = "a", Location = "Store", Description = "milk", TargetId = id, State = "active" },
				new NormalizationSourceMappingEntity { Id = alreadyRevokedMappingId, Revision = alreadyRevokedRevision, SourceHash = "b", Location = "Store", Description = "milk gal", TargetId = id, State = "revoked" },
				new NormalizationSourceMappingEntity { Id = otherRowMappingId, SourceHash = "c", Location = "Store", Description = "eggs", TargetId = otherId, State = "active" });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		// Act
		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			id, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.PendingReview, CancellationToken.None);

		// Assert: a scoped mapping may only point at an Active row.
		change.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		Dictionary<Guid, NormalizationSourceMappingEntity> mappings = await verify.NormalizationSourceMappings.ToDictionaryAsync(m => m.Id);
		mappings[activeMappingId].State.Should().Be("revoked");
		mappings[alreadyRevokedMappingId].Revision.Should().Be(alreadyRevokedRevision);
		mappings[otherRowMappingId].State.Should().Be("active");
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_LeavesItsSourceMappingsAlone()
	{
		Guid id = Guid.NewGuid();
		Guid mappingId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(id, "Gallon of Milk", NormalizedDescriptionStatus.Rejected));
			seed.NormalizationSourceMappings.Add(
				new NormalizationSourceMappingEntity { Id = mappingId, SourceHash = "a", Location = "Store", Description = "milk", TargetId = id, State = "revoked" });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			id, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Reinstating brings back the text, not the revoked mappings; those need a fresh decision.
		change.Should().Be(new NormalizedDescriptionStatusChange(NormalizedDescriptionStatusChangeOutcome.Changed, NormalizedDescriptionStatus.Active));
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.SingleAsync(e => e.Id == id)).Status.Should().Be(NormalizedDescriptionStatus.Active);
		(await verify.NormalizationSourceMappings.SingleAsync(m => m.Id == mappingId)).State.Should().Be("revoked");
	}

	[Fact]
	public async Task GetByIdAsync_ReturnsEntity_WhenPresent()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = id,
				CanonicalName = "Findable",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		NormalizedDescriptionDetail? result = await service.GetByIdAsync(id, CancellationToken.None);

		// Assert
		result.Should().NotBeNull();
		result!.Description.CanonicalName.Should().Be("Findable");
	}

	[Fact]
	public async Task GetAllAsync_FilterByStatus_ReturnsOnlyMatching()
	{
		// Arrange
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Active A", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Pending B", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Active C", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		List<NormalizedDescriptionDetail> pending = await GetAllRowsAsync(service, NormalizedDescriptionStatus.PendingReview);
		List<NormalizedDescriptionDetail> all = await GetAllRowsAsync(service, null);

		// Assert
		pending.Should().ContainSingle();
		pending[0].Description.CanonicalName.Should().Be("Pending B");
		all.Should().HaveCount(3);
	}

	// ── RECEIPTS-879: paging and search ───────────────────────────────────────

	private async Task SeedRowsAsync(params string[] canonicalNames)
	{
		using ApplicationDbContext seed = _contextFactory.CreateDbContext();
		foreach (string name in canonicalNames)
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = Guid.NewGuid(),
				CanonicalName = name,
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
		}

		await SaveSeedAsync(seed);
	}

	[Fact]
	public async Task GetAllAsync_PagesThroughTheOrderedSetWithoutGapsOrRepeats()
	{
		await SeedRowsAsync("Apples", "Bananas", "Cherries", "Dates", "Elderberries");

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		PagedResult<NormalizedDescriptionDetail> first = await service.GetAllAsync(null, null, 0, 2, CancellationToken.None);
		PagedResult<NormalizedDescriptionDetail> second = await service.GetAllAsync(null, null, 2, 2, CancellationToken.None);
		PagedResult<NormalizedDescriptionDetail> third = await service.GetAllAsync(null, null, 4, 2, CancellationToken.None);

		// Total is the size of the matching set, not of the page — the client's page count depends
		// on it, so a total that tracked the page length would report one page forever.
		first.Total.Should().Be(5);
		second.Total.Should().Be(5);
		third.Total.Should().Be(5);

		first.Offset.Should().Be(0);
		first.Limit.Should().Be(2);

		// The ordering is by display name with an id tiebreak, so consecutive windows partition the
		// set exactly. Without a deterministic order, offset paging drops and duplicates rows.
		first.Data.Select(d => d.Description.CanonicalName).Should().Equal("Apples", "Bananas");
		second.Data.Select(d => d.Description.CanonicalName).Should().Equal("Cherries", "Dates");
		third.Data.Select(d => d.Description.CanonicalName).Should().Equal("Elderberries");
	}

	[Fact]
	public async Task GetAllAsync_OffsetPastTheEnd_ReturnsEmptyPageWithTheRealTotal()
	{
		await SeedRowsAsync("Apples", "Bananas");

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		PagedResult<NormalizedDescriptionDetail> page = await service.GetAllAsync(null, null, 500, 50, CancellationToken.None);

		// An empty page is not an empty set. A client that paged too far needs to be able to tell
		// the difference and walk back.
		page.Data.Should().BeEmpty();
		page.Total.Should().Be(2);
	}

	[Fact]
	public async Task GetAllAsync_SearchMatchesDisplayLabelAndMatchedText()
	{
		Guid renamedId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity
				{
					Id = renamedId,
					CanonicalName = "WHL MLK GAL",
					DisplayLabel = "Whole Milk",
					Status = NormalizedDescriptionStatus.Active,
					CreatedAt = DateTimeOffset.UtcNow,
				},
				new NormalizedDescriptionEntity
				{
					Id = Guid.NewGuid(),
					CanonicalName = "Sourdough Loaf",
					Status = NormalizedDescriptionStatus.Active,
					CreatedAt = DateTimeOffset.UtcNow,
				});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// A renamed row has to stay findable by both names. The admin who renamed it searches for
		// what they typed; the admin looking at a receipt searches for the text on the receipt.
		PagedResult<NormalizedDescriptionDetail> byLabel = await service.GetAllAsync(null, "whole", 0, 50, CancellationToken.None);
		PagedResult<NormalizedDescriptionDetail> byMatchedText = await service.GetAllAsync(null, "mlk", 0, 50, CancellationToken.None);
		PagedResult<NormalizedDescriptionDetail> noMatch = await service.GetAllAsync(null, "zzz", 0, 50, CancellationToken.None);

		byLabel.Data.Should().ContainSingle().Which.Description.Id.Should().Be(renamedId);
		byMatchedText.Data.Should().ContainSingle().Which.Description.Id.Should().Be(renamedId);
		noMatch.Data.Should().BeEmpty();
		noMatch.Total.Should().Be(0);
	}

	[Fact]
	public async Task GetAllAsync_SearchIsCaseInsensitiveAndTotalReflectsTheFilteredSet()
	{
		await SeedRowsAsync("Coffee Beans", "COFFEE FILTERS", "Sourdough Loaf");

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		PagedResult<NormalizedDescriptionDetail> page = await service.GetAllAsync(null, "  CoFfEe  ", 0, 1, CancellationToken.None);

		// Total counts the matches, not the whole table — this is what drives the pager, so a total
		// of 3 here would offer the admin a page that does not exist.
		page.Total.Should().Be(2);
		page.Data.Should().ContainSingle();
	}

	[Fact]
	public async Task GetAllAsync_SearchCombinesWithTheStatusFilter()
	{
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Coffee Beans", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Coffee Filters", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		PagedResult<NormalizedDescriptionDetail> page =
			await service.GetAllAsync([NormalizedDescriptionStatus.PendingReview], "coffee", 0, 50, CancellationToken.None);

		page.Total.Should().Be(1);
		page.Data.Should().ContainSingle().Which.Description.CanonicalName.Should().Be("Coffee Filters");
	}

	// ── RECEIPTS-881: templates own a canonical entry ─────────────────────────

	[Fact]
	public async Task GetOrCreateForTemplateAsync_CreatesAnActiveEntry()
	{
		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		NormalizedDescription created = await service.GetOrCreateForTemplateAsync("Gallon of Milk", CancellationToken.None);

		// Active, never PendingReview. A template is a user declaring what the item is; parking
		// that in the review queue asks a human to confirm what the same human just said.
		created.Status.Should().Be(NormalizedDescriptionStatus.Active);
		created.CanonicalName.Should().Be("Gallon of Milk");
	}

	[Fact]
	public async Task GetOrCreateForTemplateAsync_ReusesAnExistingEntryCaseInsensitively()
	{
		Guid existingId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = existingId,
				CanonicalName = "Gallon of Milk",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		NormalizedDescription result = await service.GetOrCreateForTemplateAsync("GALLON OF MILK", CancellationToken.None);

		// A second row would collide with the unique index on lower("CanonicalName") and, worse,
		// split one item's spending across two buckets.
		result.Id.Should().Be(existingId);
		_committedChangePublisherMock.Verify(
			publisher => publisher.PublishAsync(It.IsAny<CommittedEntityChange>()),
			Times.Never);
	}

	[Fact]
	public async Task GetOrCreateForTemplateAsync_DoesNotFoldTheNameIntoANeighbour()
	{
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = Guid.NewGuid(),
				CanonicalName = "Milk",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		NormalizedDescription created = await service.GetOrCreateForTemplateAsync("Gallon of Milk", CancellationToken.None);

		// A "Milk" entry already exists, but similarity is not the question here: the user named
		// their template, so it gets its own entry rather than being folded into the neighbour
		// through advisory approximate matching.
		created.CanonicalName.Should().Be("Gallon of Milk");
		created.Status.Should().Be(NormalizedDescriptionStatus.Active);
	}

	[Fact]
	public async Task GetOrCreateForTemplateAsync_ReinstatesATombstoneTheUserHasContradicted()
	{
		Guid rejectedId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = rejectedId,
				CanonicalName = "Gallon of Milk",
				Status = NormalizedDescriptionStatus.Rejected,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		NormalizedDescription result = await service.GetOrCreateForTemplateAsync("Gallon of Milk", CancellationToken.None);

		// Creating a template for rejected text is a deliberate, later contradiction of that
		// decision, and the explicit action wins. Refusing would leave the user unable to name
		// their own item with nowhere to find out why — tombstones appear on no screen they
		// would look at.
		result.Id.Should().Be(rejectedId);
		result.Status.Should().Be(NormalizedDescriptionStatus.Active);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		verify.NormalizedDescriptions.Single(n => n.Id == rejectedId).Status
			.Should().Be(NormalizedDescriptionStatus.Active);
		_committedChangePublisherMock.Verify(publisher => publisher.PublishAsync(
			It.Is<CommittedEntityChange>(change =>
				change.EntityType == CommittedEntityType.NormalizedDescription
				&& change.ChangeType == CommittedChangeType.Updated
				&& change.EntityId == rejectedId)), Times.Once);
	}

	[Fact]
	public async Task GetOrCreateForTemplateAsync_AuditsTheReinstatementAsATemplateDecision()
	{
		Guid rejectedId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = rejectedId,
				CanonicalName = "Gallon of Milk",
				Status = NormalizedDescriptionStatus.Rejected,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		await service.GetOrCreateForTemplateAsync("Gallon of Milk", CancellationToken.None);

		// The status writer applies the move; the reversal of a reviewer's rejection still needs its
		// own entry naming why it happened, or the audit shows a tombstone coming back for no reason.
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> entries = await verify.AuditLogs
			.Where(a => a.EntityType == "NormalizedDescription" && a.EntityId == rejectedId.ToString())
			.ToListAsync();
		AuditLogEntity reinstatement = entries.Should().ContainSingle(a => a.GetChanges()
			.Any(c => c.FieldName == "operation" && c.NewValue == "ReinstateForTemplate")).Subject;
		reinstatement.Action.Should().Be(AuditAction.Update);
		reinstatement.GetChanges().Should().ContainEquivalentOf(new FieldChange
		{
			FieldName = "status",
			OldValue = nameof(NormalizedDescriptionStatus.Rejected),
			NewValue = nameof(NormalizedDescriptionStatus.Active),
		});
		reinstatement.GetChanges().Should().ContainEquivalentOf(new FieldChange
		{
			FieldName = "canonicalName",
			OldValue = null,
			NewValue = "Gallon of Milk",
		});
	}

	[Fact]
	public async Task GetOrCreateForTemplateAsync_WritesNoReinstatementAuditForALiveEntry()
	{
		Guid activeId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = activeId,
				CanonicalName = "Gallon of Milk",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		NormalizedDescription result = await service.GetOrCreateForTemplateAsync("Gallon of Milk", CancellationToken.None);

		result.Status.Should().Be(NormalizedDescriptionStatus.Active);
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.AuditLogs.Where(a => a.EntityType == "NormalizedDescription").ToListAsync())
			.Should().NotContain(a => a.GetChanges().Any(c => c.FieldName == "operation" && c.NewValue == "ReinstateForTemplate"));
		_committedChangePublisherMock.Verify(
			publisher => publisher.PublishAsync(It.IsAny<CommittedEntityChange>()),
			Times.Never);
	}

	[Fact]
	public async Task GetOrCreateForTemplateAsync_LeavesAPendingEntryPending()
	{
		Guid pendingId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = pendingId,
				CanonicalName = "Gallon of Milk",
				Status = NormalizedDescriptionStatus.PendingReview,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		NormalizedDescription result = await service.GetOrCreateForTemplateAsync("Gallon of Milk", CancellationToken.None);

		// Linked but still pending. The template says what the item is called; it does not vouch
		// for the resolver's grouping of whatever raw receipt text landed on that row, and that
		// grouping is exactly what review is for.
		result.Id.Should().Be(pendingId);
		result.Status.Should().Be(NormalizedDescriptionStatus.PendingReview);
		_committedChangePublisherMock.Verify(
			publisher => publisher.PublishAsync(It.IsAny<CommittedEntityChange>()),
			Times.Never);
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	public async Task GetOrCreateForTemplateAsync_BlankName_Throws(string name)
	{
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		Func<Task> act = async () => await service.GetOrCreateForTemplateAsync(name, CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>();
	}

	[Fact]
	public async Task MergeAsync_RepointsTemplatesAtTheSurvivingRow()
	{
		Guid keepId = Guid.NewGuid();
		Guid discardId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = keepId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = discardId, CanonicalName = "Whole Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.AddRange(
				new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Whole Milk", NormalizedDescriptionId = discardId },
				new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Old Whole Milk", NormalizedDescriptionId = discardId, DeletedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.MergeAsync(keepId, discardId, CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<ItemTemplateEntity> templates = await verify.ItemTemplates
			.IgnoreQueryFilters()
			.ToListAsync();

		// The FK is ON DELETE SET NULL, so leaving this to the database would silently unlink both
		// templates and quietly put every item entered from them back through the resolver, with
		// nothing raised anywhere. The trashed one counts too — it would otherwise come back from
		// the recycle bin unlinked.
		templates.Should().HaveCount(2);
		templates.Should().OnlyContain(t => t.NormalizedDescriptionId == keepId);
	}

	[Fact]
	public async Task UpdateStatusAsync_ToRejected_UnlinksTemplatesButKeepsThem()
	{
		Guid rejectedId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = rejectedId,
				CanonicalName = "Gallon of Milk",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = rejectedId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			rejectedId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		change.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ItemTemplateEntity template = verify.ItemTemplates.IgnoreQueryFilters().Single(t => t.Id == templateId);

		// Unlinked, because a template still pointing at a tombstone would go on stamping new
		// receipt items with it — the resolver bypass working against the reviewer's decision.
		template.NormalizedDescriptionId.Should().BeNull();
		// Not deleted, though. Rejecting a canonical entry is a judgement about receipt text, not
		// about somebody's curated entry-time defaults, and destroying their template as a side
		// effect of an admin action on another screen would be a far bigger surprise.
		template.Name.Should().Be("Gallon of Milk");
	}

	// ── RECEIPTS-930: template evidence, and recognising a template's item ────

	[Fact]
	public async Task GetAllAsync_NamesTheTemplateThatDeclaresARow()
	{
		Guid rowId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rowId, CanonicalName = "Gallon of Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Gallon of Milk", NormalizedDescriptionId = rowId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.Active);

		NormalizedDescriptionDetail row = rows.Single(r => r.Description.Id == rowId);
		row.LinkedTemplateName.Should().Be("Gallon of Milk");
		row.LinkedTemplateCount.Should().Be(1);
		row.LinkedTemplateId.Should().NotBeNull();
	}

	[Fact]
	public async Task GetAllAsync_CountsEveryTemplateOnARowAndNamesTheFirstAlphabetically()
	{
		// Two templates on one row is not an anomaly — it is what merging two template-backed
		// entries leaves behind, since MergeAsync re-points both. Naming one while implying it is
		// the only one would hide exactly that.
		Guid rowId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rowId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.AddRange(
				new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Whole Milk", NormalizedDescriptionId = rowId },
				new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Gallon of Milk", NormalizedDescriptionId = rowId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.Active);

		NormalizedDescriptionDetail row = rows.Single(r => r.Description.Id == rowId);
		row.LinkedTemplateCount.Should().Be(2);
		// Ordered, so the name a reviewer sees does not shuffle between refreshes.
		row.LinkedTemplateName.Should().Be("Gallon of Milk");
	}

	[Fact]
	public async Task GetAllAsync_DoesNotCiteASoftDeletedTemplateAsEvidence()
	{
		Guid rowId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rowId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Hidden Milk", NormalizedDescriptionId = rowId, DeletedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.Active);

		// A template sitting in the recycle bin is not evidence of anything, and the badge is read
		// as "a user vouched for this".
		NormalizedDescriptionDetail row = rows.Single(r => r.Description.Id == rowId);
		row.LinkedTemplateName.Should().BeNull();
		row.LinkedTemplateId.Should().BeNull();
		row.LinkedTemplateCount.Should().Be(0);
	}

	[Fact]
	public async Task GetAllAsync_LeavesTemplateEvidenceEmptyForAResolverDerivedRow()
	{
		Guid rowId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rowId, CanonicalName = "MILK 2% GAL", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			// A template exists with a similar name but no link. Evidence is read off the FK, never
			// matched by name, so this must not be cited.
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = Guid.NewGuid(), Name = "Milk", NormalizedDescriptionId = null });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.Active);

		NormalizedDescriptionDetail row = rows.Single(r => r.Description.Id == rowId);
		row.LinkedTemplateName.Should().BeNull();
		row.LinkedTemplateCount.Should().Be(0);
	}

	[Fact]
	public async Task LinkTemplateAsync_ConsolidatesTheRowIntoTheTemplatesEntry()
	{
		Guid templateEntryId = Guid.NewGuid();
		Guid pendingId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = templateEntryId, CanonicalName = "Gallon of Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = pendingId, CanonicalName = "MILK 2% GAL", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow });
			// Unlinked on purpose: a template that predates RECEIPTS-881, or whose link failed while
			// the embedding service was down, still has to work here.
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = null });
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(Guid.NewGuid(), receiptId, "MILK 2% GAL", pendingId),
				BuildReceiptItem(Guid.NewGuid(), receiptId, "MILK 2% GAL", pendingId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		LinkTemplateResult result = await service.LinkTemplateAsync(pendingId, templateId, CancellationToken.None);

		// The template's entry survives, not the row the caller pointed at: that is the row the name
		// invariant keeps re-deriving, so it is the only durable survivor.
		result.Merged.Should().BeTrue();
		result.ItemsRelinkedCount.Should().Be(2);
		result.Survivor.Description.Id.Should().Be(templateEntryId);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.AnyAsync(e => e.Id == pendingId)).Should().BeFalse();
		(await verify.ReceiptItems.CountAsync(r => r.NormalizedDescriptionId == templateEntryId)).Should().Be(2);
		ItemTemplateEntity template = await verify.ItemTemplates.SingleAsync(t => t.Id == templateId);
		template.NormalizedDescriptionId.Should().Be(templateEntryId);
	}

	[Fact]
	public async Task LinkTemplateAsync_CreatesTheTemplatesEntryWhenNoneExistsYet()
	{
		Guid pendingId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = pendingId, CanonicalName = "MILK 2% GAL", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = null });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		LinkTemplateResult result = await service.LinkTemplateAsync(pendingId, templateId, CancellationToken.None);

		// Reporting "that template has no entry" would leave the admin with nothing they could do
		// about it from this screen.
		result.Merged.Should().BeTrue();
		result.Survivor.Description.CanonicalName.Should().Be("Gallon of Milk");
		result.Survivor.Description.Status.Should().Be(NormalizedDescriptionStatus.Active);
		result.Survivor.LinkedTemplateName.Should().Be("Gallon of Milk");

		List<CommittedEntityChange> publications = _committedChangePublisherMock.Invocations
			.Select(invocation => (CommittedEntityChange)invocation.Arguments[0])
			.ToList();
		publications.Should().ContainSingle(change =>
			change.ChangeType == CommittedChangeType.Created
			&& change.EntityId == result.Survivor.Description.Id);
		publications.Should().Contain(change =>
			change.ChangeType == CommittedChangeType.Updated
			&& change.EntityId == null,
			"the merge is a separately committed stage");
		publications.Should().Contain(change =>
			change.ChangeType == CommittedChangeType.Updated
			&& change.EntityId == result.Survivor.Description.Id,
			"the template-link save commits after the merge");
	}

	[Fact]
	public async Task LinkTemplateAsync_OnlySetsTheForeignKeyWhenTheRowAlreadyIsTheTemplatesEntry()
	{
		Guid rowId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rowId, CanonicalName = "Gallon of Milk", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "gallon of milk", NormalizedDescriptionId = null });
			seed.ReceiptItems.Add(BuildReceiptItem(Guid.NewGuid(), receiptId, "GALLON OF MILK", rowId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		LinkTemplateResult result = await service.LinkTemplateAsync(rowId, templateId, CancellationToken.None);

		// Matched case-insensitively, so this is the same row — nothing to consolidate, nothing to
		// delete. Reporting it as a merge would send an admin looking for data that never moved.
		result.Merged.Should().BeFalse();
		result.ItemsRelinkedCount.Should().Be(0);
		result.Survivor.Description.Id.Should().Be(rowId);
		// Left pending: the template says what the item is called, not that the resolver's grouping
		// of the raw text on this row is right, and that grouping is what review is for.
		result.Survivor.Description.Status.Should().Be(NormalizedDescriptionStatus.PendingReview);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.AnyAsync(e => e.Id == rowId)).Should().BeTrue();
		(await verify.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().Be(rowId);
	}

	[Fact]
	public async Task LinkTemplateAsync_UsesTheTemplatesExistingLinkRatherThanItsName()
	{
		// The scenario the app creates for itself: MergeAsync re-points templates at the survivor, so
		// after "Gallon of Milk" is merged into "Milk" the template declares "Milk" and no row named
		// "Gallon of Milk" exists. Resolving by name would mint a fresh empty entry, move the template
		// onto it, and consolidate the reviewer's row into it — three buckets instead of one.
		Guid survivorId = Guid.NewGuid();
		Guid pendingId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = survivorId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = pendingId, CanonicalName = "MLK GAL", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = survivorId });
			seed.ReceiptItems.Add(BuildReceiptItem(Guid.NewGuid(), receiptId, "MLK GAL", pendingId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		LinkTemplateResult result = await service.LinkTemplateAsync(pendingId, templateId, CancellationToken.None);

		result.Survivor.Description.Id.Should().Be(survivorId);
		result.ItemsRelinkedCount.Should().Be(1);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		// No stray entry invented from the template's name.
		(await verify.NormalizedDescriptions.AnyAsync(e => e.CanonicalName == "Gallon of Milk")).Should().BeFalse();
		(await verify.NormalizedDescriptions.CountAsync()).Should().Be(1);
		// And the template still declares the row holding its history.
		(await verify.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().Be(survivorId);
	}

	[Fact]
	public async Task LinkTemplateAsync_RefusesWhenTheTemplatesOwnEntryIsATombstone()
	{
		// The guard on the caller's row does not cover this: GetOrCreateForTemplateAsync reinstates a
		// tombstone it finds by name, which is right when a user types that name into a template and
		// wrong here, where they picked an existing template while looking at a different row.
		Guid pendingId = Guid.NewGuid();
		Guid tombstoneId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = pendingId, CanonicalName = "BANANA BUNCH", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = tombstoneId, CanonicalName = "Bananas", Status = NormalizedDescriptionStatus.Rejected, CreatedAt = DateTimeOffset.UtcNow });
			// Unlinked, as DetachItemsForRejectionAsync leaves it.
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Bananas", NormalizedDescriptionId = null });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.Invoking(s => s.LinkTemplateAsync(pendingId, templateId, CancellationToken.None))
			.Should().ThrowAsync<InvalidOperationException>()
			.WithMessage(NormalizedDescriptionService.CannotLinkTemplateToRejectedEntry);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		// The rejection stands, and nothing was consolidated into it.
		(await verify.NormalizedDescriptions.SingleAsync(e => e.Id == tombstoneId)).Status
			.Should().Be(NormalizedDescriptionStatus.Rejected);
		(await verify.NormalizedDescriptions.AnyAsync(e => e.Id == pendingId)).Should().BeTrue();
	}

	[Fact]
	public async Task LinkTemplateAsync_RefusesWhenTheTemplateNameIsTakenAsAnotherRowsDisplayName()
	{
		// The unique index is on lower(COALESCE(DisplayLabel, CanonicalName)), so a row renamed *to*
		// this template's name collides even though no CanonicalName matches. Left to InsertAsync it
		// surfaced as an unhandled DbUpdateException — a 500 that retrying could never clear.
		Guid pendingId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = pendingId, CanonicalName = "BANANA BUNCH", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "BANANAS ORG 4011", DisplayLabel = "Bananas", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Bananas", NormalizedDescriptionId = null });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.Invoking(s => s.LinkTemplateAsync(pendingId, templateId, CancellationToken.None))
			.Should().ThrowAsync<InvalidOperationException>()
			.WithMessage(string.Format(NormalizedDescriptionService.TemplateNameCollidesWithDisplayName, "Bananas"));
	}

	[Fact]
	public async Task LinkTemplateAsync_LeavesTheTemplateAloneWhenTheMergeFails()
	{
		// The FK is committed only after the merge succeeds. The reverse order left the template
		// permanently torn off its entry when the merge threw, with the row still in the queue and
		// no audit entry to explain the move.
		Guid templateEntryId = Guid.NewGuid();
		Guid pendingId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		Guid previousEntryId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = templateEntryId, CanonicalName = "Gallon of Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = previousEntryId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = pendingId, CanonicalName = "MILK 2% GAL", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = previousEntryId });
			await SaveSeedAsync(seed);
		}

		ThrowingMergeNormalizedDescriptionService service = new(
			_contextFactory, _embeddingServiceMock.Object, _mapper);

		await service.Invoking(s => s.LinkTemplateAsync(pendingId, templateId, CancellationToken.None))
			.Should().ThrowAsync<InvalidOperationException>()
			.WithMessage("merge exploded");

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		// Still on the entry it declared before the call — not moved to a bucket nobody chose.
		(await verify.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId
			.Should().Be(previousEntryId);

		// And no entry claiming a link that did not happen. Scoped to the semantic entry rather than
		// counting every row: seeding writes automatic Create entries of its own.
		List<AuditLogEntity> entries = await verify.AuditLogs
			.Where(a => a.EntityType == "NormalizedDescription")
			.ToListAsync();
		entries.Should().NotContain(a => a.GetChanges()
			.Any(c => c.FieldName == "operation" && c.NewValue == "LinkItemTemplate"));
	}

	// Fails the merge only, leaving every other step real, so the test exercises the actual ordering
	// rather than a mock of it.
	private sealed class ThrowingMergeNormalizedDescriptionService(
		IDbContextFactory<ApplicationDbContext> contextFactory,
		IEmbeddingService embeddingService,
		NormalizedDescriptionMapper mapper)
		: NormalizedDescriptionService(contextFactory, embeddingService, mapper, new NullCommittedChangePublisher(), TimeProvider.System)
	{
		public override Task<int> MergeAsync(Guid keepId, Guid discardId, CancellationToken cancellationToken) =>
			throw new InvalidOperationException("merge exploded");
	}

	[Fact]
	public async Task LinkTemplateAsync_RefusesATombstone()
	{
		Guid rejectedId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rejectedId, CanonicalName = "MISC", Status = NormalizedDescriptionStatus.Rejected, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = null });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Consolidating it away would delete the only record that a reviewer decided this text was
		// not worth an entry, and the resolver would be free to recreate it on the next receipt.
		await service.Invoking(s => s.LinkTemplateAsync(rejectedId, templateId, CancellationToken.None))
			.Should().ThrowAsync<InvalidOperationException>()
			.WithMessage(NormalizedDescriptionService.CannotLinkTemplateToRejected);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.AnyAsync(e => e.Id == rejectedId)).Should().BeTrue();
		(await verify.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().BeNull();
	}

	[Fact]
	public async Task LinkTemplateAsync_UnknownTemplate_Throws()
	{
		Guid rowId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rowId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.Invoking(s => s.LinkTemplateAsync(rowId, Guid.NewGuid(), CancellationToken.None))
			.Should().ThrowAsync<KeyNotFoundException>()
			.WithMessage(NormalizedDescriptionService.LinkTemplateTemplateNotFound);
	}

	[Fact]
	public async Task LinkTemplateAsync_SoftDeletedTemplate_Throws()
	{
		Guid rowId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity { Id = rowId, CanonicalName = "Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Hidden Milk", DeletedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Linking to something in the recycle bin would produce a link that evaporates when it is
		// purged, and the picker never offers one.
		await service.Invoking(s => s.LinkTemplateAsync(rowId, templateId, CancellationToken.None))
			.Should().ThrowAsync<KeyNotFoundException>()
			.WithMessage(NormalizedDescriptionService.LinkTemplateTemplateNotFound);
	}

	[Fact]
	public async Task LinkTemplateAsync_UnknownDescription_Throws()
	{
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk" });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.Invoking(s => s.LinkTemplateAsync(Guid.NewGuid(), templateId, CancellationToken.None))
			.Should().ThrowAsync<KeyNotFoundException>()
			.WithMessage(NormalizedDescriptionService.LinkTemplateDescriptionNotFound);
	}

	[Fact]
	public async Task LinkTemplateAsync_RecordsTheOperatorsIntentInTheAuditTrail()
	{
		Guid templateEntryId = Guid.NewGuid();
		Guid pendingId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = templateEntryId, CanonicalName = "Gallon of Milk", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = pendingId, CanonicalName = "MILK 2% GAL", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow });
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = templateEntryId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.LinkTemplateAsync(pendingId, templateId, CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> entries = await verify.AuditLogs
			.Where(a => a.EntityType == "NormalizedDescription")
			.ToListAsync();

		// The merge files its own pair of entries for what physically moved. This one adds why —
		// that an operator recognised the row as a template's item — which no mechanical trail can
		// reconstruct.
		List<AuditLogEntity> linkEntries = [.. entries.Where(a => a.GetChanges()
			.Any(c => c.FieldName == "operation" && c.NewValue == "LinkItemTemplate"))];
		AuditLogEntity linkEntry = linkEntries.Should().ContainSingle().Subject;

		linkEntry.EntityId.Should().Be(templateEntryId.ToString());
		List<FieldChange> changes = [.. linkEntry.GetChanges()];
		changes.Should().Contain(c => c.FieldName == "itemTemplateName" && c.NewValue == "Gallon of Milk");
		changes.Should().Contain(c => c.FieldName == "relinkedItemCount" && c.NewValue == "0");
		// The row that was consolidated away is named on the entry filed under the survivor —
		// otherwise "what happened to MILK 2% GAL?" has no answer once the row is gone.
		changes.Should().Contain(c => c.FieldName == "consolidatedFromId" && c.OldValue == pendingId.ToString());
	}

	// ── RECEIPTS-878: several statuses at once ────────────────────────────────

	[Fact]
	public async Task GetAllAsync_MatchesAnyOfSeveralStatuses()
	{
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Active Row", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Pending Row", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Rejected Row", Status = NormalizedDescriptionStatus.Rejected, CreatedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// The merge dialog's exact query: every legitimate target, and nothing else. A rejected
		// row appearing here would let a reviewer merge items into a tombstone, resurrecting text
		// somebody retired on purpose.
		PagedResult<NormalizedDescriptionDetail> page = await service.GetAllAsync(
			[NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.PendingReview],
			null,
			0,
			50,
			CancellationToken.None);

		page.Total.Should().Be(2);
		page.Data.Select(d => d.Description.CanonicalName).Should().BeEquivalentTo(["Active Row", "Pending Row"]);
	}

	[Fact]
	public async Task GetAllAsync_EmptyStatusSetIsNoFilterRatherThanNoRows()
	{
		await SeedRowsAsync("Apples", "Bananas");

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// An empty set reads as "I did not filter", not "match nothing" — the alternative is a
		// caller that builds a filter from an empty list and silently gets zero rows back.
		PagedResult<NormalizedDescriptionDetail> page =
			await service.GetAllAsync([], null, 0, 50, CancellationToken.None);

		page.Total.Should().Be(2);
	}

	[Fact]
	public async Task GetAllAsync_SeveralStatusesCombineWithSearchAndPaging()
	{
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Coffee Beans", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Coffee Filters", Status = NormalizedDescriptionStatus.PendingReview, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Coffee Grinder", Status = NormalizedDescriptionStatus.Rejected, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Sourdough Loaf", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		PagedResult<NormalizedDescriptionDetail> page = await service.GetAllAsync(
			[NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.PendingReview],
			"coffee",
			0,
			1,
			CancellationToken.None);

		// Two of the three "coffee" rows are legitimate targets, and the total must count those
		// two rather than all three or the whole table.
		page.Total.Should().Be(2);
		page.Data.Should().ContainSingle().Which.Description.CanonicalName.Should().Be("Coffee Beans");
	}

	[Fact]
	public async Task GetAllAsync_OrdersByDisplayNameNotMatchedText()
	{
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "ZZZ RAW TEXT", DisplayLabel = "Apples", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow },
				new NormalizedDescriptionEntity { Id = Guid.NewGuid(), CanonicalName = "Bananas", Status = NormalizedDescriptionStatus.Active, CreatedAt = DateTimeOffset.UtcNow });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		PagedResult<NormalizedDescriptionDetail> page = await service.GetAllAsync(null, null, 0, 50, CancellationToken.None);

		// The list is sorted by what the admin reads on screen. Sorting by CanonicalName would put
		// a renamed row somewhere alphabetically unrelated to its own label.
		page.Data.Select(d => d.Description.DisplayName).Should().Equal("Apples", "Bananas");
	}

	// ── RECEIPTS-873: review-queue evidence ───────────────────────────────────






	// ── RECEIPTS-880: last seen ───────────────────────────────────────────────

	[Fact]
	public async Task GetAllAsync_LastSeenIsTheLatestReceiptDateAmongLinkedItems()
	{
		Guid descriptionId = Guid.NewGuid();
		Guid oldReceiptId = Guid.NewGuid();
		Guid recentReceiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = descriptionId,
				CanonicalName = "Coffee Beans",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			seed.Receipts.AddRange(
				new ReceiptEntity { Id = oldReceiptId, Location = "Old", Date = new DateOnly(2024, 1, 15), TaxAmountCurrency = Currency.USD },
				new ReceiptEntity { Id = recentReceiptId, Location = "Recent", Date = new DateOnly(2026, 5, 2), TaxAmountCurrency = Currency.USD });
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(Guid.NewGuid(), oldReceiptId, "COFFEE", descriptionId),
				BuildReceiptItem(Guid.NewGuid(), recentReceiptId, "COFFEE BEANS", descriptionId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.Active);

		// The latest, not the earliest and not the row's own CreatedAt: the question is whether
		// this entry is still matching new receipts.
		NormalizedDescriptionDetail row = rows.Should().ContainSingle().Subject;
		row.LastSeen.Should().Be(new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero));
	}

	[Fact]
	public async Task GetAllAsync_LastSeenIsNullWhenNothingIsLinked()
	{
		await SeedRowsAsync("Orphaned Entry");

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.Active);

		// Null, not DateTimeOffset.MinValue or the creation date. "Never matched anything" and
		// "last matched a long time ago" call for opposite decisions about the entry.
		rows.Should().ContainSingle().Which.LastSeen.Should().BeNull();
	}

	[Fact]
	public async Task GetAllAsync_LastSeenIgnoresSoftDeletedItems()
	{
		Guid descriptionId = Guid.NewGuid();
		Guid oldReceiptId = Guid.NewGuid();
		Guid recentReceiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = descriptionId,
				CanonicalName = "Coffee Beans",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			seed.Receipts.AddRange(
				new ReceiptEntity { Id = oldReceiptId, Location = "Old", Date = new DateOnly(2024, 1, 15), TaxAmountCurrency = Currency.USD },
				new ReceiptEntity { Id = recentReceiptId, Location = "Recent", Date = new DateOnly(2026, 5, 2), TaxAmountCurrency = Currency.USD });

			ReceiptItemEntity live = BuildReceiptItem(Guid.NewGuid(), oldReceiptId, "COFFEE", descriptionId);
			ReceiptItemEntity trashed = BuildReceiptItem(Guid.NewGuid(), recentReceiptId, "COFFEE BEANS", descriptionId);
			trashed.DeletedAt = DateTimeOffset.UtcNow;
			seed.ReceiptItems.AddRange(live, trashed);
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.Active);

		// A trashed item is not evidence the entry is still live — the same reasoning that keeps
		// soft-deleted rows out of LinkedItemCount.
		rows.Should().ContainSingle().Which.LastSeen
			.Should().Be(new DateTimeOffset(2024, 1, 15, 0, 0, 0, TimeSpan.Zero));
	}

	[Fact]
	public async Task GetAllAsync_ReturnsLinkedItemCountAndDistinctSamples()
	{
		Guid pendingId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = pendingId,
				CanonicalName = "Strawberry Preserves",
				Status = NormalizedDescriptionStatus.PendingReview,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			// Five items across four distinct texts: the count reports every linked item, while
			// the samples de-duplicate and cap at MaxSampleRawDescriptions.
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(Guid.NewGuid(), receiptId, "STRAWBERRY PRES", pendingId),
				BuildReceiptItem(Guid.NewGuid(), receiptId, "STRAWBERRY PRES", pendingId),
				BuildReceiptItem(Guid.NewGuid(), receiptId, "STRWBRY PRESERVE", pendingId),
				BuildReceiptItem(Guid.NewGuid(), receiptId, "Strawberry Jam Jar", pendingId),
				BuildReceiptItem(Guid.NewGuid(), receiptId, "ZZZ Preserves", pendingId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.PendingReview);

		NormalizedDescriptionDetail row = rows.Should().ContainSingle().Subject;
		row.LinkedItemCount.Should().Be(5);
		row.SampleRawDescriptions.Should().HaveCount(NormalizedDescriptionService.MaxSampleRawDescriptions);
		row.SampleRawDescriptions.Should().OnlyHaveUniqueItems();
		row.SampleRawDescriptions.Should().BeSubsetOf(["STRAWBERRY PRES", "STRWBRY PRESERVE", "Strawberry Jam Jar", "ZZZ Preserves"]);

		// The samples are ordered before the cap so the evidence an admin sees does not reshuffle
		// between refreshes. Asserting repeatability rather than a specific sequence keeps the test
		// honest: the actual collation is the database's, and InMemory does not share it.
		List<NormalizedDescriptionDetail> secondCall = await GetAllRowsAsync(service, NormalizedDescriptionStatus.PendingReview);
		secondCall.Single().SampleRawDescriptions.Should().Equal(row.SampleRawDescriptions);
	}

	[Fact]
	public async Task GetAllAsync_ExcludesSoftDeletedItemsFromTheLinkedCount()
	{
		Guid pendingId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = pendingId,
				CanonicalName = "Half Deleted",
				Status = NormalizedDescriptionStatus.PendingReview,
				CreatedAt = DateTimeOffset.UtcNow,
			});

			ReceiptItemEntity live = BuildReceiptItem(Guid.NewGuid(), receiptId, "LIVE ITEM", pendingId);
			ReceiptItemEntity deleted = BuildReceiptItem(Guid.NewGuid(), receiptId, "DELETED ITEM", pendingId);
			deleted.DeletedAt = DateTimeOffset.UtcNow;
			seed.ReceiptItems.AddRange(live, deleted);
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.PendingReview);

		// A count that included soft-deleted rows would overstate how much data an
		// Approve/Merge/Split decision actually moves.
		NormalizedDescriptionDetail row = rows.Should().ContainSingle().Subject;
		row.LinkedItemCount.Should().Be(1);
		row.SampleRawDescriptions.Should().BeEquivalentTo(["LIVE ITEM"]);
	}

	[Fact]
	public async Task GetAllAsync_ResolvesTheNearestNeighbourName()
	{
		Guid neighbourId = Guid.NewGuid();
		Guid pendingId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity
				{
					Id = neighbourId,
					CanonicalName = "Strawberry Jam",
					Status = NormalizedDescriptionStatus.Active,
					CreatedAt = DateTimeOffset.UtcNow,
				},
				new NormalizedDescriptionEntity
				{
					Id = pendingId,
					CanonicalName = "Strawberry Preserves",
					Status = NormalizedDescriptionStatus.PendingReview,
					CreatedAt = DateTimeOffset.UtcNow,
					NearestNeighbourId = neighbourId,
					NearestNeighbourSimilarity = 0.86,
				});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.PendingReview);

		NormalizedDescriptionDetail row = rows.Should().ContainSingle().Subject;
		row.NearestNeighbourName.Should().Be("Strawberry Jam");
		row.Description.NearestNeighbourSimilarity.Should().Be(0.86);
		// No linked receipt items — the count is a truthful 0 and the samples are empty, which is
		// a different statement from "no comparison recorded".
		row.LinkedItemCount.Should().Be(0);
		row.SampleRawDescriptions.Should().BeEmpty();
	}

	[Fact]
	public async Task GetAllAsync_NoRecordedNeighbour_ReturnsNullsRatherThanZero()
	{
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = Guid.NewGuid(),
				CanonicalName = "Legacy Pending Row",
				Status = NormalizedDescriptionStatus.PendingReview,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		List<NormalizedDescriptionDetail> rows = await GetAllRowsAsync(service, NormalizedDescriptionStatus.PendingReview);

		// Rows that predate RECEIPTS-873 (and rows whose neighbour was merged away) must surface as
		// "no comparison recorded" — a 0.0 default here would read as "scored zero against
		// something", which is a different and false claim.
		NormalizedDescriptionDetail row = rows.Should().ContainSingle().Subject;
		row.NearestNeighbourName.Should().BeNull();
		row.Description.NearestNeighbourSimilarity.Should().BeNull();
	}

	[Fact]
	public async Task PreviewRequeuePendingAsync_ReportsBlastRadius()
	{
		Guid pendingId = Guid.NewGuid();
		Guid activeId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(pendingId, "Pending Row", NormalizedDescriptionStatus.PendingReview),
				BuildDescription(activeId, "Active Row", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.AddRange(
				BuildLinkedReceiptItem(receiptId, "milk", pendingId),
				BuildLinkedReceiptItem(receiptId, "bread", pendingId),
				// Linked to an Active row — must not be counted at all.
				BuildLinkedReceiptItem(receiptId, "eggs", activeId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		RequeuePendingPreview preview = await service.PreviewRequeuePendingAsync(CancellationToken.None);

		preview.PendingDescriptionCount.Should().Be(1);
		preview.PendingFingerprint.Should().Be(FingerprintOf(pendingId), "the digest identifies the exact set the caller was shown");
		preview.LinkedItemCount.Should().Be(2);
	}

	[Fact]
	public async Task PreviewRequeuePendingAsync_NothingPending_ReportsAllZeroes()
	{
		Guid activeId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(activeId, "Active Row", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildLinkedReceiptItem(Guid.NewGuid(), "eggs", activeId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		RequeuePendingPreview preview = await service.PreviewRequeuePendingAsync(CancellationToken.None);

		// This all-zero shape is also the post-run verification: nothing pending is left behind.
		preview.PendingDescriptionCount.Should().Be(0);
		preview.PendingFingerprint.Should().Be(FingerprintOf(), "the empty set still has a stable digest");
		preview.LinkedItemCount.Should().Be(0);
	}

	[Fact]
	public async Task RequeuePendingAsync_DeletesPendingRowsAndClearsFk()
	{
		Guid pendingId = Guid.NewGuid();
		Guid activeId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(pendingId, "Pending Row", NormalizedDescriptionStatus.PendingReview),
				BuildDescription(activeId, "Active Row", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.AddRange(
				BuildLinkedReceiptItem(receiptId, "milk", pendingId),
				BuildLinkedReceiptItem(receiptId, "eggs", activeId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		RequeuePendingResult? result = await service.RequeuePendingAsync(FingerprintOf(pendingId), CancellationToken.None);

		result.Should().NotBeNull();
		result!.DeletedDescriptionCount.Should().Be(1);
		result.UnlinkedItemCount.Should().Be(1);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		verify.NormalizedDescriptions.Should().ContainSingle().Which.Id.Should().Be(activeId);

		ReceiptItemEntity requeued = await verify.ReceiptItems.IgnoreAutoIncludes()
			.SingleAsync(r => r.Description == "milk");
		// Both halves must be cleared. The FK alone would leave a score with nothing behind it —
		// the delete cascade covers the FK only, which is exactly why this is done explicitly.
		requeued.NormalizedDescriptionId.Should().BeNull();

		ReceiptItemEntity untouched = await verify.ReceiptItems.IgnoreAutoIncludes()
			.SingleAsync(r => r.Description == "eggs");
		untouched.NormalizedDescriptionId.Should().Be(activeId);
		_committedChangePublisherMock.Verify(p => p.PublishAsync(
			It.Is<CommittedEntityChange>(change =>
				change.EntityType == CommittedEntityType.NormalizedDescription
				&& change.ChangeType == CommittedChangeType.Deleted
				&& change.EntityId == null)), Times.Once);
	}

	[Fact]
	public async Task RequeuePendingAsync_UnlinksTrashedItemsButExcludesThemFromCounts()
	{
		Guid pendingId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid trashedId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(pendingId, "Pending Row", NormalizedDescriptionStatus.PendingReview));
			ReceiptItemEntity trashed = BuildLinkedReceiptItem(receiptId, "trashed milk", pendingId);
			trashed.Id = trashedId;
			trashed.DeletedAt = DateTimeOffset.UtcNow;
			seed.ReceiptItems.AddRange(BuildLinkedReceiptItem(receiptId, "live milk", pendingId), trashed);
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		RequeuePendingResult? result = await service.RequeuePendingAsync(FingerprintOf(pendingId), CancellationToken.None);

		// Counts describe live items only, matching MergeAsync's established convention.
		result!.UnlinkedItemCount.Should().Be(1);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ReceiptItemEntity trashedAfter = await verify.ReceiptItems
			.IgnoreQueryFilters()
			.IgnoreAutoIncludes()
			.SingleAsync(r => r.Id == trashedId);
		// Repointed even though it isn't counted: restoring it from the recycle bin must not
		// resurrect an item carrying a stale score for a description that no longer exists.
		trashedAfter.NormalizedDescriptionId.Should().BeNull();
	}

	[Fact]
	public async Task RequeuePendingAsync_FingerprintMismatch_DeletesNothing()
	{
		Guid pendingId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(pendingId, "Pending Row", NormalizedDescriptionStatus.PendingReview));
			seed.ReceiptItems.Add(BuildLinkedReceiptItem(receiptId, "milk", pendingId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// The caller previewed a different set. Acting anyway would destroy a row nobody reviewed,
		// so the guard refuses and reports nothing happened.
		RequeuePendingResult? result = await service.RequeuePendingAsync(FingerprintOf(Guid.NewGuid()), CancellationToken.None);

		result.Should().BeNull();

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		verify.NormalizedDescriptions.Should().ContainSingle();
		ReceiptItemEntity item = await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync();
		item.NormalizedDescriptionId.Should().Be(pendingId);
	}

	[Fact]
	public async Task RequeuePendingAsync_NothingPending_IsANoOpNotAnError()
	{
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(Guid.NewGuid(), "Active Row", NormalizedDescriptionStatus.Active));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, _committedChangePublisherMock.Object, TimeProvider.System);

		// Re-runnable by design — running it twice must not be an error the second time.
		RequeuePendingResult? result = await service.RequeuePendingAsync(FingerprintOf(), CancellationToken.None);

		result.Should().NotBeNull();
		result!.DeletedDescriptionCount.Should().Be(0);
		result.UnlinkedItemCount.Should().Be(0);
		_committedChangePublisherMock.Verify(
			p => p.PublishAsync(It.IsAny<CommittedEntityChange>()),
			Times.Never);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		verify.NormalizedDescriptions.Should().ContainSingle();
	}

	[Fact]
	public async Task MergeAsync_WritesAMergeAuditEntryForBothSides()
	{
		Guid keepId = Guid.NewGuid();
		Guid discardId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(keepId, "Strawberry Jam", NormalizedDescriptionStatus.Active),
				BuildDescription(discardId, "Strawbery Jam", NormalizedDescriptionStatus.PendingReview));
			ReceiptItemEntity trashed = BuildLinkedReceiptItem(receiptId, "trashed jam", discardId);
			trashed.DeletedAt = DateTimeOffset.UtcNow;
			seed.ReceiptItems.AddRange(
				BuildLinkedReceiptItem(receiptId, "jam a", discardId),
				BuildLinkedReceiptItem(receiptId, "jam b", discardId),
				trashed);
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.MergeAsync(keepId, discardId, CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> mergeLogs = await verify.AuditLogs
			.Where(a => a.Action == AuditAction.Merge)
			.ToListAsync();

		// One entry per side: the discarded id is about to stop existing, and an entry filed under
		// it is the only way to answer "what happened to this row?" afterwards.
		mergeLogs.Should().HaveCount(2);
		mergeLogs.Should().OnlyContain(a => a.EntityType == "NormalizedDescription");

		AuditLogEntity keepLog = mergeLogs.Single(a => a.EntityId == keepId.ToString());
		Dictionary<string, string?> keepFields = keepLog.GetChanges().ToDictionary(c => c.FieldName, c => c.NewValue);
		keepLog.GetChanges().Single(c => c.FieldName == "mergedFrom").OldValue.Should().Be("Strawbery Jam");
		keepFields["mergedFrom"].Should().Be("Strawberry Jam");
		keepFields["discardedId"].Should().BeNull();
		keepFields["relinkedItemCount"].Should().Be("2");
		// Trashed re-links are reported separately so the gap between this and the returned count
		// is inspectable rather than looking like a miscount.
		keepFields["relinkedTrashedItemCount"].Should().Be("1");

		AuditLogEntity discardLog = mergeLogs.Single(a => a.EntityId == discardId.ToString());
		Dictionary<string, string?> discardFields = discardLog.GetChanges().ToDictionary(c => c.FieldName, c => c.NewValue);
		discardFields["mergedInto"].Should().Be("Strawberry Jam");
		discardFields["keptId"].Should().Be(keepId.ToString());
	}

	[Fact]
	public async Task MergeAsync_MissingDiscardRow_ThrowsAndWritesNoAuditEntry()
	{
		// RECEIPTS-891: this used to return 0, which the controller answered 200 to — the
		// same answer a real merge with nothing to re-link gets. The registry list an admin
		// merges from can be minutes old, so a stale id is routine and must be told apart.
		Guid keepId = Guid.NewGuid();
		Guid missingId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(keepId, "Strawberry Jam", NormalizedDescriptionStatus.Active));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		Func<Task> act = () => service.MergeAsync(keepId, missingId, CancellationToken.None);

		// The message names which id was missing: an admin who merged the wrong way round
		// needs to know which of the two was stale.
		(await act.Should().ThrowAsync<KeyNotFoundException>())
			.WithMessage($"*{missingId}*");

		// No merge happened, so recording one would be a lie in the audit trail.
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.AuditLogs.CountAsync(a => a.Action == AuditAction.Merge)).Should().Be(0);
	}

	[Fact]
	public async Task MergeAsync_MissingKeepRow_ThrowsNamingTheKeptId()
	{
		Guid missingKeepId = Guid.NewGuid();
		Guid discardId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(discardId, "Strawberry Preserve", NormalizedDescriptionStatus.Active));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		Func<Task> act = () => service.MergeAsync(missingKeepId, discardId, CancellationToken.None);

		(await act.Should().ThrowAsync<KeyNotFoundException>())
			.WithMessage($"*{missingKeepId}*");

		// The row that does exist survives — a rejected merge writes nothing.
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.CountAsync(d => d.Id == discardId)).Should().Be(1);
	}

	[Fact]
	public async Task MergeAsync_SameIdOnBothSides_ThrowsRatherThanReportingANoOp()
	{
		Guid id = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(id, "Strawberry Jam", NormalizedDescriptionStatus.Active));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		Func<Task> act = () => service.MergeAsync(id, id, CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage($"{NormalizedDescriptionService.MergeIdsMustDiffer}*");
	}

	[Fact]
	public async Task SplitAsync_WritesASplitAuditEntryForBothSides()
	{
		Guid originId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(originId, "Jam", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, receiptId, "Strawberry Preserves", originId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		NormalizedDescriptionDetail created = await service.SplitAsync([itemId], "Strawberry Preserves", CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> splitLogs = await verify.AuditLogs
			.Where(a => a.Action == AuditAction.Split)
			.ToListAsync();

		splitLogs.Should().HaveCount(2);

		AuditLogEntity newRowLog = splitLogs.Single(a => a.EntityId == created.Description.Id.ToString());
		Dictionary<string, string?> newFields = newRowLog.GetChanges().ToDictionary(c => c.FieldName, c => c.NewValue);
		newRowLog.GetChanges().Single(c => c.FieldName == "splitFrom").OldValue.Should().Be("Jam");
		newFields["splitFrom"].Should().Be("Strawberry Preserves");
		newFields["receiptItemIds"].Should().Be(itemId.ToString());
		newFields["receiptItemCount"].Should().Be("1");

		AuditLogEntity originLog = splitLogs.Single(a => a.EntityId == originId.ToString());
		Dictionary<string, string?> originFields = originLog.GetChanges().ToDictionary(c => c.FieldName, c => c.NewValue);
		originFields["splitToId"].Should().Be(created.Description.Id.ToString());
	}

	[Fact]
	public async Task SplitAsync_UnlinkedItem_WritesOnlyTheNewRowEntry()
	{
		Guid receiptId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, receiptId, "Strawberry Preserves", normalizedId: null));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.SplitAsync([itemId], "Strawberry Preserves", CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> splitLogs = await verify.AuditLogs
			.Where(a => a.Action == AuditAction.Split)
			.ToListAsync();

		// Splitting an item that was never resolved is legitimate; there is simply no origin row to
		// file a second entry against, and inventing one would point at nothing.
		splitLogs.Should().ContainSingle();
		splitLogs[0].GetChanges().Single(c => c.FieldName == "splitFrom").OldValue.Should().BeNull();
	}

	[Theory]
	[InlineData("jam")]
	[InlineData("  Jam  ")]
	public async Task SplitAsync_ItemAlreadyOnAMatchingRow_RecordsNoSplit(string rawDescription)
	{
		// InsertAsync returns ANY existing row with this canonical name, including the item's own
		// current description when the raw text differs only by case or whitespace. Nothing is
		// detached, so an entry here would record a row as having been split out of itself.
		Guid originId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(originId, "Jam", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, receiptId, rawDescription, originId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// The chosen name resolves to the row the item is already on, so nothing moves.
		NormalizedDescriptionDetail result = await service.SplitAsync([itemId], rawDescription, CancellationToken.None);

		// The item stays where it was — SplitAsync is a no-op in this case.
		result.Description.Id.Should().Be(originId);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.AuditLogs.CountAsync(a => a.Action == AuditAction.Split)).Should().Be(0);
	}

	[Fact]
	public async Task SplitAsync_LandsOnAPreexistingRow_RecordsThatNoRowWasCreated()
	{
		// A different pre-existing row means the item was re-linked, not split into a new
		// description. Claiming otherwise would imply a row was created when none was.
		Guid originId = Guid.NewGuid();
		Guid existingTargetId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(originId, "Jam", NormalizedDescriptionStatus.Active),
				BuildDescription(existingTargetId, "Strawberry Preserves", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, receiptId, "Strawberry Preserves", originId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.SplitAsync([itemId], "Strawberry Preserves", CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> splitLogs = await verify.AuditLogs
			.Where(a => a.Action == AuditAction.Split)
			.ToListAsync();

		splitLogs.Should().HaveCount(2);
		splitLogs.Should().OnlyContain(a =>
			a.ChangesJson.Contains("\"FieldName\":\"targetWasExistingRow\"") &&
			a.ChangesJson.Contains("\"NewValue\":\"true\""));
	}

	[Fact]
	public async Task SplitAsync_NewRowCreated_RecordsThatTheTargetIsNew()
	{
		Guid originId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(originId, "Jam", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, receiptId, "Strawberry Preserves", originId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.SplitAsync([itemId], "Strawberry Preserves", CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> splitLogs = await verify.AuditLogs
			.Where(a => a.Action == AuditAction.Split)
			.ToListAsync();

		splitLogs.Should().HaveCount(2);
		splitLogs[0].GetChanges().Single(c => c.FieldName == "targetWasExistingRow").NewValue.Should().Be("false");
	}

	[Fact]
	public async Task RequeuePendingAsync_WritesOneSemanticEntryForTheWholeOperation()
	{
		Guid pendingId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(pendingId, "Pending Row", NormalizedDescriptionStatus.PendingReview));
			ReceiptItemEntity trashed = BuildLinkedReceiptItem(receiptId, "trashed milk", pendingId);
			trashed.DeletedAt = DateTimeOffset.UtcNow;
			seed.ReceiptItems.AddRange(BuildLinkedReceiptItem(receiptId, "live milk", pendingId), trashed);
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.RequeuePendingAsync(FingerprintOf(pendingId), CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> requeueLogs = await verify.AuditLogs
			.Where(a => a.EntityType == "NormalizedDescription" && a.EntityId == string.Empty)
			.ToListAsync();

		// One entry for the operator's single decision — not N entries, which would bury the intent
		// under the same row-by-row noise the semantic entry exists to summarise.
		AuditLogEntity log = requeueLogs.Should().ContainSingle().Subject;
		Dictionary<string, string?> fields = log.GetChanges().ToDictionary(c => c.FieldName, c => c.NewValue);
		fields["operation"].Should().Be("RequeuePending");
		fields["deletedDescriptionCount"].Should().Be("1");
		fields["unlinkedItemCount"].Should().Be("1");
		fields["unlinkedTrashedItemCount"].Should().Be("1");
	}

	[Fact]
	public async Task RequeuePendingAsync_RejectedGuard_WritesNoAuditEntry()
	{
		Guid pendingId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(pendingId, "Pending Row", NormalizedDescriptionStatus.PendingReview));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		await service.RequeuePendingAsync(FingerprintOf(Guid.NewGuid()), CancellationToken.None);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		// Nothing was destroyed, so nothing may be recorded as destroyed.
		(await verify.AuditLogs.CountAsync(a => a.EntityId == string.Empty && a.EntityType == "NormalizedDescription"))
			.Should().Be(0);
	}

	// The requeue guard takes the digest of the exact pending set the caller previewed, so a test
	// asserting the happy path has to hand back the ids it seeded, and a test asserting refusal
	// hands back anything else.
	private static string FingerprintOf(params Guid[] ids) =>
		NormalizedDescriptionService.ComputePendingFingerprint(ids);

	private static NormalizedDescriptionEntity BuildDescription(Guid id, string canonicalName, NormalizedDescriptionStatus status)
	{
		return new NormalizedDescriptionEntity
		{
			Id = id,
			CanonicalName = canonicalName,
			Status = status,
			CreatedAt = DateTimeOffset.UtcNow,
		};
	}

	private static async Task SaveSeedAsync(ApplicationDbContext context)
	{
		foreach (var receiptId in context.ReceiptItems.Local.Select(x => x.ReceiptId).Distinct().ToArray())
		{
			if (!context.Receipts.Local.Any(x => x.Id == receiptId) && !await context.Receipts.IgnoreQueryFilters().AnyAsync(x => x.Id == receiptId))
			{
				context.Receipts.Add(new ReceiptEntity { Id = receiptId, Location = "Test store", Date = new DateOnly(2026, 10, 20) });
			}
		}
		await context.SaveChangesAsync();
	}

	private static ReceiptItemEntity BuildReceiptItem(Guid id, Guid receiptId, string description, Guid? normalizedId)
	{
		return new ReceiptItemEntity
		{
			Id = id,
			ReceiptId = receiptId,
			Description = description,
			Quantity = 1,
			UnitPrice = 1,
			UnitPriceCurrency = Currency.USD,
			TotalAmount = 1,
			TotalAmountCurrency = Currency.USD,
			Category = "Groceries",
			NormalizedDescriptionId = normalizedId,
		};
	}

	private static ReceiptItemEntity BuildLinkedReceiptItem(Guid receiptId, string description, Guid? normalizedId)
	{
		return new ReceiptItemEntity
		{
			Id = Guid.NewGuid(),
			ReceiptId = receiptId,
			Description = description,
			Quantity = 1,
			UnitPrice = 1,
			UnitPriceCurrency = Currency.USD,
			TotalAmount = 1,
			TotalAmountCurrency = Currency.USD,
			Category = "Groceries",
			NormalizedDescriptionId = normalizedId,
		};
	}

	// ── RECEIPTS-877: multi-item split ─────────────────────────────────────────────────

	[Fact]
	public async Task SplitAsync_MovesEveryItemInTheSelectionUnderTheGivenName()
	{
		// Arrange — three items on one row, two of them selected. Heterogeneous raw text, which
		// is exactly why the name is the caller's rather than derived from the selection.
		Guid originId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid firstId = Guid.NewGuid();
		Guid secondId = Guid.NewGuid();
		Guid stayingId = Guid.NewGuid();

		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(originId, "Dairy", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(firstId, receiptId, "MILK 2% GAL", originId),
				BuildReceiptItem(secondId, receiptId, "milk gallon", originId),
				BuildReceiptItem(stayingId, receiptId, "CHEDDAR BLOCK", originId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		NormalizedDescriptionDetail created = await service.SplitAsync([firstId, secondId], "Milk", CancellationToken.None);

		// Assert
		created.Description.CanonicalName.Should().Be("Milk");
		created.LinkedItemCount.Should().Be(2);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<ReceiptItemEntity> items = await verify.ReceiptItems.IgnoreAutoIncludes().ToListAsync();

		items.Single(r => r.Id == firstId).NormalizedDescriptionId.Should().Be(created.Description.Id);
		items.Single(r => r.Id == secondId).NormalizedDescriptionId.Should().Be(created.Description.Id);
		// One split, one call — not N calls, and the unselected item is untouched.
		items.Single(r => r.Id == stayingId).NormalizedDescriptionId.Should().Be(originId);
	}

	[Fact]
	public async Task SplitAsync_UnknownIdInSelection_MovesNothing()
	{
		// Arrange
		Guid originId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid goodId = Guid.NewGuid();

		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(originId, "Dairy", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(goodId, receiptId, "MILK 2% GAL", originId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		Func<Task> act = async () => await service.SplitAsync([goodId, Guid.NewGuid()], "Milk", CancellationToken.None);

		// Assert
		await act.Should().ThrowAsync<KeyNotFoundException>();

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		// All-or-nothing. A partial split would leave a half-corrected group with no indication
		// of which half moved, which is worse than an outright failure.
		verify.ReceiptItems.IgnoreAutoIncludes().Single(r => r.Id == goodId)
			.NormalizedDescriptionId.Should().Be(originId);
		verify.NormalizedDescriptions.Should().ContainSingle();
	}

	[Fact]
	public async Task SplitAsync_EmptySelection_Throws()
	{
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		Func<Task> act = async () => await service.SplitAsync([], "Milk", CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage($"{NormalizedDescriptionService.SplitRequiresAtLeastOneItem}*");
	}

	[Fact]
	public async Task SplitAsync_ItemsFromSeveralOrigins_RecordsAnEntryPerOrigin()
	{
		// Arrange — a selection can span more than one source row.
		Guid firstOriginId = Guid.NewGuid();
		Guid secondOriginId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid fromFirstId = Guid.NewGuid();
		Guid fromSecondId = Guid.NewGuid();

		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(firstOriginId, "Dairy", NormalizedDescriptionStatus.Active),
				BuildDescription(secondOriginId, "Drinks", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(fromFirstId, receiptId, "MILK 2% GAL", firstOriginId),
				BuildReceiptItem(fromSecondId, receiptId, "milk gallon", secondOriginId));
			await SaveSeedAsync(seed);
		}

		_embeddingServiceMock.Setup(e => e.IsConfigured).Returns(false);
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		NormalizedDescriptionDetail created = await service.SplitAsync([fromFirstId, fromSecondId], "Milk", CancellationToken.None);

		// Assert — one entry for the new row plus one per source, so the trail reads from any side.
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<AuditLogEntity> splitLogs = await verify.AuditLogs
			.Where(a => a.Action == AuditAction.Split)
			.ToListAsync();

		splitLogs.Should().HaveCount(3);
		splitLogs.Should().Contain(a => a.EntityId == created.Description.Id.ToString());
		splitLogs.Should().Contain(a => a.EntityId == firstOriginId.ToString());
		splitLogs.Should().Contain(a => a.EntityId == secondOriginId.ToString());

		AuditLogEntity newRowLog = splitLogs.Single(a => a.EntityId == created.Description.Id.ToString());
		newRowLog.GetChanges().Single(c => c.FieldName == "receiptItemCount").NewValue.Should().Be("2");
		// Both origins named, so "where did this come from?" is answerable without opening two
		// more entries.
		newRowLog.GetChanges().Single(c => c.FieldName == "splitFrom").OldValue
			.Should().ContainAll("Dairy", "Drinks");
	}

	// ── RECEIPTS-876: rename and reject ────────────────────────────────────────────────


	[Fact]
	public async Task UpdateStatusAsync_ToRejected_UnlinksItems()
	{
		// Arrange
		Guid descriptionId = Guid.NewGuid();
		Guid liveItemId = Guid.NewGuid();
		Guid trashedItemId = Guid.NewGuid();

		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = descriptionId,
				CanonicalName = "MISC 4.99",
				Status = NormalizedDescriptionStatus.PendingReview,
				CreatedAt = DateTimeOffset.UtcNow,
			});

			ReceiptItemEntity live = BuildReceiptItem(liveItemId, Guid.NewGuid(), "misc 4.99", descriptionId);

			ReceiptItemEntity trashed = BuildReceiptItem(trashedItemId, Guid.NewGuid(), "misc 4.99", descriptionId);
			trashed.DeletedAt = DateTimeOffset.UtcNow;

			seed.ReceiptItems.AddRange(live, trashed);
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			descriptionId, NormalizedDescriptionStatus.PendingReview, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		// Assert
		change.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();

		// The row survives — it is the tombstone.
		verify.NormalizedDescriptions.Single(e => e.Id == descriptionId)
			.Status.Should().Be(NormalizedDescriptionStatus.Rejected);

		List<ReceiptItemEntity> items = await verify.ReceiptItems
			.IgnoreQueryFilters()
			.IgnoreAutoIncludes()
			.Where(r => r.Id == liveItemId || r.Id == trashedItemId)
			.ToListAsync();

		items.Should().HaveCount(2);
		items.Should().OnlyContain(r => r.NormalizedDescriptionId == null);

		// The score has to go with the link. A live item carrying a score with nothing to explain
		// it is the inconsistent state RECEIPTS-883 exists to prevent.
	}

	[Fact]
	public async Task RenameAsync_SetsLabelWithoutTouchingMatchTextOrEmbedding()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		float[] original = CreateFakeEmbedding();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = id,
				CanonicalName = "MILK 2% GAL",
				Status = NormalizedDescriptionStatus.Active,
				Embedding = new Vector(original),
				EmbeddingModelVersion = "test-model",
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		NormalizedDescriptionDetail result = await service.RenameAsync(id, "  Milk  ", CancellationToken.None);

		// Assert
		result.Description.DisplayLabel.Should().Be("Milk", "the label is trimmed before storing");
		result.Description.DisplayName.Should().Be("Milk");

		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		NormalizedDescriptionEntity row = verify.NormalizedDescriptions.Single(e => e.Id == id);

		// The two things a rename must never touch. Re-embedding on rename would let a clean
		// human label match receipt text worse than the messy original, silently degrading
		// resolution for every future receipt.
		row.CanonicalName.Should().Be("MILK 2% GAL");
		row.Embedding!.ToArray().Should().BeEquivalentTo(original);
		row.EmbeddingModelVersion.Should().Be("test-model");

		// No embedding was generated at all — renaming is a metadata write, not a re-resolution.
		_embeddingServiceMock.Verify(
			e => e.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
			Times.Never);
	}

	[Fact]
	public async Task RenameAsync_LabelMatchingItsOwnMatchText_StoresNullRatherThanADuplicate()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = id,
				CanonicalName = "Bananas",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act — "renaming" a row to what it already displays.
		await service.RenameAsync(id, "bananas", CancellationToken.None);

		// Assert — stored as "not renamed" rather than a redundant copy of the matched text.
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		verify.NormalizedDescriptions.Single(e => e.Id == id).DisplayLabel.Should().BeNull();
	}

	[Fact]
	public async Task RenameAsync_NullLabel_ClearsBackToMatchText()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(new NormalizedDescriptionEntity
			{
				Id = id,
				CanonicalName = "MILK 2% GAL",
				DisplayLabel = "Milk",
				Status = NormalizedDescriptionStatus.Active,
				CreatedAt = DateTimeOffset.UtcNow,
			});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		NormalizedDescriptionDetail result = await service.RenameAsync(id, null, CancellationToken.None);

		// Assert
		result.Description.DisplayLabel.Should().BeNull();
		result.Description.DisplayName.Should().Be("MILK 2% GAL");
	}

	[Fact]
	public async Task RenameAsync_CollidingWithAnotherRowsUnrenamedName_Throws()
	{
		// Arrange — the collision an index on DisplayLabel alone would miss: renaming one row
		// onto a name another row already displays via its matched text.
		Guid targetId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				new NormalizedDescriptionEntity
				{
					Id = targetId,
					CanonicalName = "MILK 2% GAL",
					Status = NormalizedDescriptionStatus.Active,
					CreatedAt = DateTimeOffset.UtcNow,
				},
				new NormalizedDescriptionEntity
				{
					Id = Guid.NewGuid(),
					CanonicalName = "Milk",
					Status = NormalizedDescriptionStatus.Active,
					CreatedAt = DateTimeOffset.UtcNow,
				});
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		Func<Task> act = async () => await service.RenameAsync(targetId, "milk", CancellationToken.None);

		// Assert
		await act.Should().ThrowAsync<InvalidOperationException>()
			.WithMessage(NormalizedDescriptionService.DisplayNameAlreadyTaken);
	}

	[Fact]
	public async Task RenameAsync_WhitespaceOnlyLabel_Throws()
	{
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// A blank text box is far more often a slip than an intent to clear, so it is an error
		// rather than a silent fallback to the matched text.
		Func<Task> act = async () => await service.RenameAsync(Guid.NewGuid(), "   ", CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>();
	}

	[Fact]
	public async Task RenameAsync_UnknownId_Throws()
	{
		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		Func<Task> act = async () => await service.RenameAsync(Guid.NewGuid(), "Milk", CancellationToken.None);

		await act.Should().ThrowAsync<KeyNotFoundException>();
	}

	private static float[] CreateFakeEmbedding()
	{
		float[] embedding = new float[OnnxEmbeddingService.EmbeddingDimension];
		Random rng = new(42);
		for (int i = 0; i < embedding.Length; i++)
		{
			embedding[i] = (float)(rng.NextDouble() * 2 - 1);
		}

		return embedding;
	}

	// ── RECEIPTS-1204: reinstating a rejected row links back what its rejection unlinked ──

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_RelinksItsLiveAndTrashedItemsAndTemplates()
	{
		// Arrange
		Guid rowId = Guid.NewGuid();
		Guid liveItemId = Guid.NewGuid();
		Guid trashedItemId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			ReceiptItemEntity trashed = BuildReceiptItem(trashedItemId, Guid.NewGuid(), "gallon milk", rowId);
			trashed.DeletedAt = DateTimeOffset.UtcNow;
			seed.ReceiptItems.AddRange(BuildReceiptItem(liveItemId, Guid.NewGuid(), "gallon milk", rowId), trashed);
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		(await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None))
			.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);

		// Act
		NormalizedDescriptionStatusChange change = await service.UpdateStatusAsync(
			rowId, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		change.Should().Be(new NormalizedDescriptionStatusChange(NormalizedDescriptionStatusChangeOutcome.Changed, NormalizedDescriptionStatus.Active));
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<ReceiptItemEntity> items = await verify.ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(item => item.Id == liveItemId || item.Id == trashedItemId).ToListAsync();
		items.Should().HaveCount(2);
		items.Should().OnlyContain(item => item.NormalizedDescriptionId == rowId);
		items.Single(item => item.Id == trashedItemId).DeletedAt.Should().NotBeNull("reinstating relinks a trashed item without restoring it");
		(await verify.ItemTemplates.IgnoreQueryFilters().SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().Be(rowId);
		(await verify.RejectionDetachedItems.CountAsync()).Should().Be(0);
		(await verify.RejectionDetachedTemplates.CountAsync()).Should().Be(0);
		Dictionary<string, string?> fields = await RestoreAuditFieldsAsync(verify, rowId);
		fields["relinkedItemCount"].Should().Be("2");
		fields["keptItemCount"].Should().Be("0");
		fields["relinkedTemplateCount"].Should().Be("1");
		fields["keptTemplateCount"].Should().Be("0");
	}

	[Fact]
	public async Task UpdateStatusAsync_ToRejected_RecordsEachUnlinkedItemAndTemplate()
	{
		// Arrange
		Guid rowId = Guid.NewGuid();
		Guid automaticItemId = Guid.NewGuid();
		Guid manualItemId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.AddRange(
				BuildReceiptItemWithOrigin(automaticItemId, "gallon milk", rowId, NormalizationOrigin.Automatic),
				BuildReceiptItem(manualItemId, Guid.NewGuid(), "milk gal", rowId));
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		List<RejectionDetachedItemEntity> itemRecords = await verify.RejectionDetachedItems.ToListAsync();
		itemRecords.Should().BeEquivalentTo(
			new[]
			{
				new RejectionDetachedItemEntity { NormalizedDescriptionId = rowId, ReceiptItemId = automaticItemId, SourceHash = SourceHashOf("gallon milk"), Origin = NormalizationOrigin.Automatic },
				new RejectionDetachedItemEntity { NormalizedDescriptionId = rowId, ReceiptItemId = manualItemId, SourceHash = SourceHashOf("milk gal"), Origin = NormalizationOrigin.Manual },
			},
			options => options.Excluding(record => record.AssignmentId));
		// The record holds the assignment the rejection gave the item, so a later decision about the item shows as a
		// different assignment.
		Dictionary<Guid, ReceiptItemEntity> items = await verify.ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(item => item.Id == automaticItemId || item.Id == manualItemId).ToDictionaryAsync(item => item.Id);
		foreach (RejectionDetachedItemEntity record in itemRecords)
		{
			ReceiptItemEntity item = items[record.ReceiptItemId];
			record.AssignmentId.Should().NotBe(Guid.Empty);
			record.AssignmentId.Should().Be(item.NormalizationAssignmentId!.Value);
			record.SourceHash.Should().Be(item.NormalizationSourceHash, "the record hashes the source as a save does");
			item.NormalizedDescriptionId.Should().BeNull();
			item.NormalizationOrigin.Should().Be(NormalizationOrigin.Unassigned);
			item.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
			item.NormalizationMappingId.Should().BeNull();
		}

		itemRecords.Select(record => record.AssignmentId).Should().OnlyHaveUniqueItems();
		RejectionDetachedTemplateEntity templateRecord = (await verify.RejectionDetachedTemplates.ToListAsync()).Should().ContainSingle().Subject;
		templateRecord.Should().BeEquivalentTo(new RejectionDetachedTemplateEntity { NormalizedDescriptionId = rowId, ItemTemplateId = templateId, Name = "Gallon of Milk" });
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_KeepsLinksChangedSinceTheRejection()
	{
		// Arrange
		Guid rowId = Guid.NewGuid();
		Guid otherRowId = Guid.NewGuid();
		Guid untouchedItemId = Guid.NewGuid();
		Guid editedItemId = Guid.NewGuid();
		Guid relinkedElsewhereItemId = Guid.NewGuid();
		Guid untouchedTemplateId = Guid.NewGuid();
		Guid renamedTemplateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active),
				BuildDescription(otherRowId, "Whole Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(untouchedItemId, Guid.NewGuid(), "gallon milk", rowId),
				BuildReceiptItem(editedItemId, Guid.NewGuid(), "gallon milk", rowId),
				BuildReceiptItem(relinkedElsewhereItemId, Guid.NewGuid(), "gallon milk", rowId));
			seed.ItemTemplates.AddRange(
				new ItemTemplateEntity { Id = untouchedTemplateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowId },
				new ItemTemplateEntity { Id = renamedTemplateId, Name = "Milk gallon", NormalizedDescriptionId = rowId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		using (ApplicationDbContext change = _contextFactory.CreateDbContext())
		{
			(await change.ReceiptItems.SingleAsync(item => item.Id == editedItemId)).Description = "oat milk";
			(await change.ReceiptItems.SingleAsync(item => item.Id == relinkedElsewhereItemId)).NormalizedDescriptionId = otherRowId;
			(await change.ItemTemplates.SingleAsync(t => t.Id == renamedTemplateId)).Name = "Oat Milk";
			await change.SaveChangesAsync();
		}

		// Act
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert: a later decision about an item or template outranks reinstating an old row.
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		Dictionary<Guid, ReceiptItemEntity> items = await verify.ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes()
			.Where(item => item.Id == untouchedItemId || item.Id == editedItemId || item.Id == relinkedElsewhereItemId)
			.ToDictionaryAsync(item => item.Id);
		items[untouchedItemId].NormalizedDescriptionId.Should().Be(rowId);
		items[editedItemId].NormalizedDescriptionId.Should().BeNull();
		items[editedItemId].Description.Should().Be("oat milk");
		items[relinkedElsewhereItemId].NormalizedDescriptionId.Should().Be(otherRowId);
		Dictionary<Guid, ItemTemplateEntity> templates = await verify.ItemTemplates.IgnoreQueryFilters()
			.Where(t => t.Id == untouchedTemplateId || t.Id == renamedTemplateId).ToDictionaryAsync(t => t.Id);
		templates[untouchedTemplateId].NormalizedDescriptionId.Should().Be(rowId);
		templates[renamedTemplateId].NormalizedDescriptionId.Should().BeNull();
		(await verify.RejectionDetachedItems.CountAsync()).Should().Be(0, "every record is settled by the reinstatement, relinked or not");
		(await verify.RejectionDetachedTemplates.CountAsync()).Should().Be(0);
		Dictionary<string, string?> fields = await RestoreAuditFieldsAsync(verify, rowId);
		fields["relinkedItemCount"].Should().Be("1");
		fields["keptItemCount"].Should().Be("2");
		fields["relinkedTemplateCount"].Should().Be("1");
		fields["keptTemplateCount"].Should().Be("1");
	}

	[Theory]
	[InlineData(NormalizationOrigin.Automatic, NormalizationOrigin.Automatic)]
	[InlineData(NormalizationOrigin.Template, NormalizationOrigin.Template)]
	[InlineData(NormalizationOrigin.Mapped, NormalizationOrigin.Manual)]
	[InlineData(NormalizationOrigin.Manual, NormalizationOrigin.Manual)]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_RestoresOnlyOriginsTheRejectionDidNotRevoke(
		NormalizationOrigin before, NormalizationOrigin after)
	{
		// Arrange
		Guid rowId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItemWithOrigin(itemId, "gallon milk", rowId, before));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		// Act
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ReceiptItemEntity item = await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId);
		item.NormalizedDescriptionId.Should().Be(rowId);
		item.NormalizationOrigin.Should().Be(after);
		item.NormalizationMappingId.Should().BeNull();
	}

	[Fact]
	public async Task GetOrCreateForTemplateAsync_ReinstatingARejectedRow_RelinksNothingAndKeepsTheRecords()
	{
		// Arrange
		Guid rowId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, Guid.NewGuid(), "gallon milk", rowId));
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		// Act
		NormalizedDescription result = await service.GetOrCreateForTemplateAsync("Gallon of Milk", CancellationToken.None);

		// Assert: naming a template brings the row back, but relinking every purchase the rejection unlinked is the
		// admin's decision. The template being saved links itself; nothing else is touched.
		result.Id.Should().Be(rowId);
		result.Status.Should().Be(NormalizedDescriptionStatus.Active);
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.NormalizedDescriptions.SingleAsync(e => e.Id == rowId)).Status.Should().Be(NormalizedDescriptionStatus.Active);
		(await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId)).NormalizedDescriptionId.Should().BeNull();
		(await verify.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().BeNull();
		(await verify.RejectionDetachedItems.SingleAsync()).ReceiptItemId.Should().Be(itemId);
		(await verify.RejectionDetachedTemplates.SingleAsync()).ItemTemplateId.Should().Be(templateId);
		string entityId = rowId.ToString();
		List<AuditLogEntity> entries = await verify.AuditLogs
			.Where(a => a.EntityType == "NormalizedDescription" && a.EntityId == entityId)
			.ToListAsync();
		entries.Should().NotContain(a => a.GetChanges().Any(c => c.FieldName == "operation" && c.NewValue == "RestoreRejectedLinks"));
	}

	[Fact]
	public async Task UpdateStatusAsync_RejectingARowWithStaleRecords_ReplacesThemWithThisRejectionsSet()
	{
		// Arrange: records left behind by a reinstatement that predates them — one for an item still
		// linked (same key as the record this rejection writes) and one for an item and template no
		// longer linked to the row.
		Guid rowId = Guid.NewGuid();
		Guid linkedItemId = Guid.NewGuid();
		Guid staleItemId = Guid.NewGuid();
		Guid linkedTemplateId = Guid.NewGuid();
		Guid staleTemplateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.AddRange(
				BuildReceiptItem(linkedItemId, Guid.NewGuid(), "gallon milk", rowId),
				BuildReceiptItem(staleItemId, Guid.NewGuid(), "old milk", null));
			seed.ItemTemplates.AddRange(
				new ItemTemplateEntity { Id = linkedTemplateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowId },
				new ItemTemplateEntity { Id = staleTemplateId, Name = "Old Milk" });
			seed.RejectionDetachedItems.AddRange(
				new RejectionDetachedItemEntity { NormalizedDescriptionId = rowId, ReceiptItemId = linkedItemId, SourceHash = "stale-hash", Origin = NormalizationOrigin.Mapped },
				new RejectionDetachedItemEntity { NormalizedDescriptionId = rowId, ReceiptItemId = staleItemId, SourceHash = SourceHashOf("old milk"), Origin = NormalizationOrigin.Manual });
			seed.RejectionDetachedTemplates.AddRange(
				new RejectionDetachedTemplateEntity { NormalizedDescriptionId = rowId, ItemTemplateId = linkedTemplateId, Name = "stale name" },
				new RejectionDetachedTemplateEntity { NormalizedDescriptionId = rowId, ItemTemplateId = staleTemplateId, Name = "Old Milk" });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);

		// Act
		Func<Task<NormalizedDescriptionStatusChange>> act = () => service.UpdateStatusAsync(
			rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);

		// Assert
		(await act.Should().NotThrowAsync()).Subject.Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		RejectionDetachedItemEntity itemRecord = (await verify.RejectionDetachedItems.ToListAsync()).Should().ContainSingle().Subject;
		itemRecord.Should().BeEquivalentTo(
			new RejectionDetachedItemEntity { NormalizedDescriptionId = rowId, ReceiptItemId = linkedItemId, SourceHash = SourceHashOf("gallon milk"), Origin = NormalizationOrigin.Manual },
			options => options.Excluding(record => record.AssignmentId));
		ReceiptItemEntity linkedItem = await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(item => item.Id == linkedItemId);
		itemRecord.AssignmentId.Should().NotBe(Guid.Empty, "the stale record's assignment is replaced too");
		itemRecord.AssignmentId.Should().Be(linkedItem.NormalizationAssignmentId!.Value);
		RejectionDetachedTemplateEntity templateRecord = (await verify.RejectionDetachedTemplates.ToListAsync()).Should().ContainSingle().Subject;
		templateRecord.Should().BeEquivalentTo(new RejectionDetachedTemplateEntity { NormalizedDescriptionId = rowId, ItemTemplateId = linkedTemplateId, Name = "Gallon of Milk" });
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARow_DoesNotRelinkAnItemALaterRejectionOfAnotherRowUnlinked()
	{
		// Arrange: A's rejection unlinks X; X is then linked to B by hand, and B is rejected in turn.
		Guid rowA = Guid.NewGuid();
		Guid rowB = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(rowA, "Gallon of Milk", NormalizedDescriptionStatus.Active),
				BuildDescription(rowB, "Whole Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, Guid.NewGuid(), "gallon milk", rowA));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		using (ApplicationDbContext link = _contextFactory.CreateDbContext())
		{
			(await link.ReceiptItems.SingleAsync(item => item.Id == itemId)).NormalizedDescriptionId = rowB;
			await link.SaveChangesAsync();
		}

		await service.UpdateStatusAsync(rowB, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		using (ApplicationDbContext afterB = _contextFactory.CreateDbContext())
		{
			// B's rejection is now the latest decision about X, so A's older record is gone.
			(await afterB.RejectionDetachedItems.Where(record => record.ReceiptItemId == itemId).Select(record => record.NormalizedDescriptionId).ToListAsync())
				.Should().Equal(rowB);
		}

		// Act
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(item => item.Id == itemId)).NormalizedDescriptionId.Should().BeNull();
		(await verify.RejectionDetachedItems.AnyAsync(record => record.NormalizedDescriptionId == rowA)).Should().BeFalse();
		RejectionDetachedItemEntity bRecord = (await verify.RejectionDetachedItems.ToListAsync()).Should().ContainSingle().Subject;
		bRecord.NormalizedDescriptionId.Should().Be(rowB);
		bRecord.ReceiptItemId.Should().Be(itemId);
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARow_DoesNotRelinkATemplateALaterRejectionOfAnotherRowUnlinked()
	{
		// Arrange: A's rejection unlinks T; T is then linked to B by hand, and B is rejected in turn. T keeps its
		// name throughout, so only the later rejection's claim on T stops A from taking it back.
		Guid rowA = Guid.NewGuid();
		Guid rowB = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(rowA, "Gallon of Milk", NormalizedDescriptionStatus.Active),
				BuildDescription(rowB, "Whole Milk", NormalizedDescriptionStatus.Active));
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowA });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		using (ApplicationDbContext link = _contextFactory.CreateDbContext())
		{
			(await link.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId = rowB;
			await link.SaveChangesAsync();
		}

		using (ApplicationDbContext linked = _contextFactory.CreateDbContext())
		{
			// A save that leaves the template linked forgets the rejection's claim on it.
			(await linked.RejectionDetachedTemplates.CountAsync(record => record.ItemTemplateId == templateId)).Should().Be(0);
		}

		await service.UpdateStatusAsync(rowB, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		using (ApplicationDbContext afterB = _contextFactory.CreateDbContext())
		{
			(await afterB.RejectionDetachedTemplates.Where(record => record.ItemTemplateId == templateId).Select(record => record.NormalizedDescriptionId).ToListAsync())
				.Should().Equal(rowB);
		}

		// Act
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ItemTemplateEntity template = await verify.ItemTemplates.SingleAsync(t => t.Id == templateId);
		template.NormalizedDescriptionId.Should().BeNull();
		template.Name.Should().Be("Gallon of Milk");
		(await verify.RejectionDetachedTemplates.AnyAsync(record => record.NormalizedDescriptionId == rowA)).Should().BeFalse();
		RejectionDetachedTemplateEntity bRecord = (await verify.RejectionDetachedTemplates.ToListAsync()).Should().ContainSingle().Subject;
		bRecord.NormalizedDescriptionId.Should().Be(rowB);
		bRecord.ItemTemplateId.Should().Be(templateId);
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARow_DoesNotRelinkAnItemLinkedAndUnlinkedByHandSince()
	{
		// Arrange: A's rejection unlinks X; X is linked to B by hand and then unlinked by hand. X ends unlinked with
		// its original text, but someone has decided about it since the rejection.
		Guid rowA = Guid.NewGuid();
		Guid rowB = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(rowA, "Gallon of Milk", NormalizedDescriptionStatus.Active),
				BuildDescription(rowB, "Whole Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, Guid.NewGuid(), "gallon milk", rowA));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		using (ApplicationDbContext link = _contextFactory.CreateDbContext())
		{
			(await link.ReceiptItems.SingleAsync(item => item.Id == itemId)).NormalizedDescriptionId = rowB;
			await link.SaveChangesAsync();
		}

		using (ApplicationDbContext unlink = _contextFactory.CreateDbContext())
		{
			(await unlink.ReceiptItems.SingleAsync(item => item.Id == itemId)).NormalizedDescriptionId = null;
			await unlink.SaveChangesAsync();
		}

		// Act
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ReceiptItemEntity stored = await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(item => item.Id == itemId);
		stored.NormalizedDescriptionId.Should().BeNull();
		stored.Description.Should().Be("gallon milk");
		stored.NormalizationOrigin.Should().Be(NormalizationOrigin.Unassigned);
		(await verify.RejectionDetachedItems.CountAsync()).Should().Be(0);
		Dictionary<string, string?> fields = await RestoreAuditFieldsAsync(verify, rowA);
		fields["relinkedItemCount"].Should().Be("0");
		fields["keptItemCount"].Should().Be("1");
	}

	[Theory]
	[InlineData("item-code")]
	[InlineData("location")]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_DoesNotRelinkAnItemWhoseSourceChangedSinceTheRejection(string change)
	{
		// Arrange
		Guid rowId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, receiptId, "gallon milk", rowId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		using (ApplicationDbContext edit = _contextFactory.CreateDbContext())
		{
			if (change == "item-code")
			{
				(await edit.ReceiptItems.SingleAsync(item => item.Id == itemId)).ReceiptItemCode = "SKU-42";
			}
			else
			{
				(await edit.Receipts.SingleAsync(receipt => receipt.Id == receiptId)).Location = "Another store";
			}

			await edit.SaveChangesAsync();
		}

		using (ApplicationDbContext edited = _contextFactory.CreateDbContext())
		{
			// The edit leaves everything but the source as the rejection left it, so only the source hash tells them apart.
			ReceiptItemEntity item = await edited.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId);
			RejectionDetachedItemEntity record = await edited.RejectionDetachedItems.SingleAsync();
			item.NormalizationAssignmentId.Should().Be(record.AssignmentId);
			item.NormalizationOrigin.Should().Be(NormalizationOrigin.Unassigned);
			item.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
			item.NormalizationSourceHash.Should().NotBe(record.SourceHash);
		}

		// Act
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId)).NormalizedDescriptionId.Should().BeNull();
		(await verify.RejectionDetachedItems.CountAsync()).Should().Be(0);
		Dictionary<string, string?> fields = await RestoreAuditFieldsAsync(verify, rowId);
		fields["relinkedItemCount"].Should().Be("0");
		fields["keptItemCount"].Should().Be("1");
	}

	[Theory]
	[InlineData(NormalizationOrigin.Unassigned)]
	[InlineData(NormalizationOrigin.PurchaseExcluded)]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_DoesNotRelinkAnItemExcludedSinceUnderTheSameAssignment(NormalizationOrigin origin)
	{
		// Arrange: after the rejection the purchase is excluded with evidence bound to the very assignment the rejection
		// gave it, so the assignment id alone cannot tell that someone decided about it since.
		Guid rowId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, Guid.NewGuid(), "gallon milk", rowId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		Guid recordedAssignment;
		using (ApplicationDbContext exclude = _contextFactory.CreateDbContext())
		{
			ReceiptItemEntity item = await exclude.ReceiptItems.SingleAsync(i => i.Id == itemId);
			recordedAssignment = item.NormalizationAssignmentId!.Value;
			item.NormalizationOrigin = origin;
			item.RecordReview(new NormalizationReview.Excluded(
				"Coupon", new ReviewEvidence(recordedAssignment, item.NormalizationSourceHash!, "test-user", DateTimeOffset.UtcNow, mappingRevision: null)));
			await exclude.SaveChangesAsync();
		}

		using (ApplicationDbContext excluded = _contextFactory.CreateDbContext())
		{
			ReceiptItemEntity item = await excluded.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId);
			item.NormalizationReviewState.Should().Be(NormalizationReviewState.Excluded, "the save keeps current, independent exclusion evidence");
			item.NormalizationAssignmentId.Should().Be(recordedAssignment);
			item.NormalizedDescriptionId.Should().BeNull();
		}

		// Act
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ReceiptItemEntity stored = await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId);
		stored.NormalizedDescriptionId.Should().BeNull();
		stored.NormalizationReviewState.Should().Be(NormalizationReviewState.Excluded);
		stored.NormalizationExclusionReason.Should().Be("Coupon");
		(await verify.RejectionDetachedItems.CountAsync()).Should().Be(0);
		Dictionary<string, string?> fields = await RestoreAuditFieldsAsync(verify, rowId);
		fields["relinkedItemCount"].Should().Be("0");
		fields["keptItemCount"].Should().Be("1");
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_DoesNotRelinkAnUnlinkedItemWhoseOriginChangedUnderTheSameAssignment()
	{
		// Arrange
		Guid rowId = Guid.NewGuid();
		Guid itemId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ReceiptItems.Add(BuildReceiptItem(itemId, Guid.NewGuid(), "gallon milk", rowId));
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		using (ApplicationDbContext change = _contextFactory.CreateDbContext())
		{
			(await change.ReceiptItems.SingleAsync(i => i.Id == itemId)).NormalizationOrigin = NormalizationOrigin.Manual;
			await change.SaveChangesAsync();
		}

		using (ApplicationDbContext changed = _contextFactory.CreateDbContext())
		{
			ReceiptItemEntity item = await changed.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId);
			item.NormalizationOrigin.Should().Be(NormalizationOrigin.Manual);
			item.NormalizedDescriptionId.Should().BeNull();
			item.NormalizationAssignmentId.Should().Be((await changed.RejectionDetachedItems.SingleAsync()).AssignmentId);
		}

		// Act
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ReceiptItemEntity stored = await verify.ReceiptItems.IgnoreAutoIncludes().SingleAsync(i => i.Id == itemId);
		stored.NormalizedDescriptionId.Should().BeNull();
		stored.NormalizationOrigin.Should().Be(NormalizationOrigin.Manual);
		(await RestoreAuditFieldsAsync(verify, rowId))["keptItemCount"].Should().Be("1");
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_RelinksATemplateWhoseFailedRelinkLeftItUnlinked()
	{
		// Arrange: A's rejection unlinks T. Saving T again while its canonical lookup fails leaves T unlinked under the
		// same name, which is no newer decision about its link, so the record survives.
		Guid rowId = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.Add(BuildDescription(rowId, "Gallon of Milk", NormalizedDescriptionStatus.Active));
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowId });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		Mock<INormalizedDescriptionService> failingLookup = new();
		failingLookup.Setup(n => n.GetOrCreateForTemplateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("embedding service unavailable"));
		ItemTemplateService templates = new(new Infrastructure.Repositories.ItemTemplateRepository(_contextFactory), new ItemTemplateMapper(), failingLookup.Object);
		await templates.UpdateAsync([new Domain.Core.ItemTemplate(templateId, "Gallon of Milk")], CancellationToken.None);
		using (ApplicationDbContext afterSave = _contextFactory.CreateDbContext())
		{
			(await afterSave.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().BeNull();
			(await afterSave.RejectionDetachedTemplates.CountAsync(record => record.ItemTemplateId == templateId)).Should().Be(1);
		}

		// Act
		await service.UpdateStatusAsync(rowId, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		(await verify.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().Be(rowId);
		(await verify.RejectionDetachedTemplates.CountAsync()).Should().Be(0);
		(await RestoreAuditFieldsAsync(verify, rowId))["relinkedTemplateCount"].Should().Be("1");
	}

	[Fact]
	public async Task UpdateStatusAsync_ReinstatingARejectedRow_DoesNotRelinkATemplateLinkedThenUnlinkedByAFailedRelink()
	{
		// Arrange: A's rejection unlinks T; a template save renames T to B's name and links it to B; a later save renames
		// it back while its lookup fails, so T ends unlinked under the very name the rejection recorded.
		Guid rowA = Guid.NewGuid();
		Guid rowB = Guid.NewGuid();
		Guid templateId = Guid.NewGuid();
		using (ApplicationDbContext seed = _contextFactory.CreateDbContext())
		{
			seed.NormalizedDescriptions.AddRange(
				BuildDescription(rowA, "Gallon of Milk", NormalizedDescriptionStatus.Active),
				BuildDescription(rowB, "Whole Milk", NormalizedDescriptionStatus.Active));
			seed.ItemTemplates.Add(new ItemTemplateEntity { Id = templateId, Name = "Gallon of Milk", NormalizedDescriptionId = rowA });
			await SaveSeedAsync(seed);
		}

		NormalizedDescriptionService service = new(_contextFactory, _embeddingServiceMock.Object, _mapper, new NullCommittedChangePublisher(), TimeProvider.System);
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
		Mock<INormalizedDescriptionService> lookup = new();
		lookup.SetupSequence(n => n.GetOrCreateForTemplateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new NormalizedDescription(rowB, "Whole Milk", NormalizedDescriptionStatus.Active, DateTimeOffset.UtcNow))
			.ThrowsAsync(new InvalidOperationException("embedding service unavailable"));
		ItemTemplateService templates = new(new Infrastructure.Repositories.ItemTemplateRepository(_contextFactory), new ItemTemplateMapper(), lookup.Object);

		await templates.UpdateAsync([new Domain.Core.ItemTemplate(templateId, "Whole Milk")], CancellationToken.None);
		using (ApplicationDbContext linked = _contextFactory.CreateDbContext())
		{
			// Any save that leaves the template linked forgets the rejection's claim on it.
			(await linked.ItemTemplates.SingleAsync(t => t.Id == templateId)).NormalizedDescriptionId.Should().Be(rowB);
			(await linked.RejectionDetachedTemplates.CountAsync(record => record.ItemTemplateId == templateId)).Should().Be(0);
		}

		await templates.UpdateAsync([new Domain.Core.ItemTemplate(templateId, "Gallon of Milk")], CancellationToken.None);
		using (ApplicationDbContext unlinked = _contextFactory.CreateDbContext())
		{
			ItemTemplateEntity renamedBack = await unlinked.ItemTemplates.SingleAsync(t => t.Id == templateId);
			renamedBack.NormalizedDescriptionId.Should().BeNull();
			renamedBack.Name.Should().Be("Gallon of Milk");
		}

		// Act
		await service.UpdateStatusAsync(rowA, NormalizedDescriptionStatus.Rejected, NormalizedDescriptionStatus.Active, CancellationToken.None);

		// Assert
		using ApplicationDbContext verify = _contextFactory.CreateDbContext();
		ItemTemplateEntity template = await verify.ItemTemplates.SingleAsync(t => t.Id == templateId);
		template.NormalizedDescriptionId.Should().BeNull();
		template.Name.Should().Be("Gallon of Milk");
		(await verify.RejectionDetachedTemplates.CountAsync()).Should().Be(0);
	}

	private static string SourceHashOf(string description, string location = "Test store", string? itemCode = null) =>
		NormalizationCatalogPolicy.Hash(new NormalizationSourceKey(location, description, itemCode));

	private static async Task<Dictionary<string, string?>> RestoreAuditFieldsAsync(ApplicationDbContext context, Guid rowId)
	{
		string entityId = rowId.ToString();
		List<AuditLogEntity> entries = await context.AuditLogs
			.Where(a => a.EntityType == "NormalizedDescription" && a.EntityId == entityId)
			.ToListAsync();
		AuditLogEntity restore = entries.Should().ContainSingle(a => a.GetChanges()
			.Any(c => c.FieldName == "operation" && c.NewValue == "RestoreRejectedLinks")).Subject;
		restore.Action.Should().Be(AuditAction.Update);
		return restore.GetChanges().ToDictionary(c => c.FieldName, c => c.NewValue);
	}

	private static ReceiptItemEntity BuildReceiptItemWithOrigin(Guid id, string description, Guid normalizedId, NormalizationOrigin origin)
	{
		ReceiptItemEntity item = BuildReceiptItem(id, Guid.NewGuid(), description, normalizedId);
		item.NormalizationOrigin = origin;
		item.NormalizationAssignmentId = Guid.NewGuid();
		return item;
	}

	private sealed class LaneRecordingEmbeddingService : IEmbeddingService, IBackgroundEmbeddingService
	{
		public bool IsConfigured => true;
		public float[] ForegroundResult { get; init; } = [];
		public float[] BackgroundResult { get; init; } = [];
		public Exception? BackgroundException { get; init; }
		public int ForegroundCalls { get; private set; }
		public int BackgroundCalls { get; private set; }

		public Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken cancellationToken)
		{
			ForegroundCalls++;
			return Task.FromResult(ForegroundResult);
		}

		public Task<float[]> GenerateBackgroundEmbeddingAsync(string text, CancellationToken cancellationToken)
		{
			BackgroundCalls++;
			return BackgroundException is null
				? Task.FromResult(BackgroundResult)
				: Task.FromException<float[]>(BackgroundException);
		}

		public Task<List<float[]>> GenerateEmbeddingsAsync(
			List<string> texts,
			CancellationToken cancellationToken) => throw new NotSupportedException();
	}
}
