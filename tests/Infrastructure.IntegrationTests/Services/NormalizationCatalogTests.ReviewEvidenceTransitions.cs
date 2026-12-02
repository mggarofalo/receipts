using System.Text.Json.Nodes;
using Application.Normalization;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Mapping;
using Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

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
		item.NormalizationReviewReason.Should().Be(NormalizationReviewReason.PurchaseReview);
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
		before.NormalizationReviewReason.Should().Be(NormalizationReviewReason.ApprovedMapping);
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
		trashed.NormalizationReviewReason.Should().Be(NormalizationReviewReason.Unavailable);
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
		restored.NormalizationReviewReason.Should().Be(NormalizationReviewReason.UnknownSource);
		AssertNoReviewEvidence(restored);
	}

	[Fact]
	public async Task ReviewEvidence_BackupRestoreDropsLeftoverEvidenceOnNeedsReviewPurchase()
	{
		await ResetAsync();
		Guid id = (await ItemsAsync(Source, 1)).Single();
		var planted = (await ReadAsync([id])).Single();
		planted.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);

		// The database can no longer hold leftovers on a NeedsReview row, so they can only arrive in an archive written by older code.
		await ExportAndRestoreAsync(async archive =>
		{
			await using var command = archive.CreateCommand();
			command.CommandText = "SELECT payload FROM normalization_catalog WHERE kind='review_evidence' AND id=$id";
			command.Parameters.AddWithValue("$id", id.ToString());
			var payload = JsonNode.Parse((string)(await command.ExecuteScalarAsync())!)!;
			payload["ExclusionReason"] = "Coupon";
			payload["ReviewedBy"] = Actor;
			payload["ReviewedAt"] = DateTimeOffset.UtcNow;
			command.CommandText = "UPDATE normalization_catalog SET payload=$payload WHERE kind='review_evidence' AND id=$id";
			command.Parameters.AddWithValue("$payload", payload.ToJsonString());
			(await command.ExecuteNonQueryAsync()).Should().Be(1);
		});

		var restored = (await ReadAsync([id])).Single();
		restored.NormalizationReviewState.Should().Be(NormalizationReviewState.NeedsReview);
		restored.NormalizationReviewReason.Should().Be(planted.NormalizationReviewReason);
		AssertNoReviewEvidence(restored);
	}

	[Fact]
	public async Task ReviewEvidence_BackupRestoreDropsLeftoverExclusionReasonOnVerifiedPurchase()
	{
		await ResetAsync();
		Guid id = await VerifiedEntryItemAsync();
		var before = (await ReadAsync([id])).Single();
		before.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified);

		// The database can no longer hold this shape, so the leftover can only arrive in an archive written by older code.
		await ExportAndRestoreAsync(async archive =>
		{
			await using var command = archive.CreateCommand();
			command.CommandText = "SELECT payload FROM normalization_catalog WHERE kind='review_evidence' AND id=$id";
			command.Parameters.AddWithValue("$id", id.ToString());
			var payload = JsonNode.Parse((string)(await command.ExecuteScalarAsync())!)!;
			payload["ExclusionReason"] = "Coupon";
			command.CommandText = "UPDATE normalization_catalog SET payload=$payload WHERE kind='review_evidence' AND id=$id";
			command.Parameters.AddWithValue("$payload", payload.ToJsonString());
			(await command.ExecuteNonQueryAsync()).Should().Be(1);
		});

		var restored = (await ReadAsync([id])).Single();
		restored.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified, "an old archive is normalised, not rejected");
		restored.NormalizationReviewReason.Should().Be(NormalizationReviewReason.PurchaseReview);
		restored.NormalizationExclusionReason.Should().BeNull("a verified purchase is not excluded");
		restored.NormalizationReviewDecisionId.Should().Be(before.NormalizationReviewDecisionId);
		restored.ReviewedBy.Should().Be(before.ReviewedBy);
	}

	[Fact]
	public async Task ReviewEvidence_DatabaseRejectsAnExclusionReasonOnAVerifiedPurchase()
	{
		await ResetAsync();
		Guid id = await VerifiedEntryItemAsync();
		await using (var db = fixture.CreateDbContext())
		{
			// As a prepared save, so the review-evidence guard (which watches the exclusion reason) does not downgrade the row first.
			await using var transaction = await db.Database.BeginTransactionAsync();
			await db.PrepareReviewEvidenceAsync([id], CancellationToken.None);
			Func<Task> plant = () => db.Database.ExecuteSqlInterpolatedAsync($"""
				UPDATE receipts."ReceiptItems" SET "NormalizationExclusionReason" = 'Coupon' WHERE "Id" = {id}
				""");

			(await plant.Should().ThrowAsync<PostgresException>())
				.Which.ConstraintName.Should().Be("CK_ReceiptItems_ReviewEvidence");
		}
		var unchanged = (await ReadAsync([id])).Single();
		unchanged.NormalizationReviewState.Should().Be(NormalizationReviewState.Verified);
		unchanged.NormalizationExclusionReason.Should().BeNull();
	}

	private async Task<Guid> VerifiedEntryItemAsync()
	{
		var saved = await EntryWriter().CreateAsync(EntryReceipt(), [], [EntryItem(new(ReceiptNormalizationIntentKind.ConfirmNew, Guid.NewGuid(),
			NormalizationCatalogPolicy.Hash(Source), NewName: "Reviewed product"))], [], CancellationToken.None);
		await using var db = fixture.CreateDbContext();
		return (await db.ReceiptItems.AsNoTracking().SingleAsync(x => x.ReceiptId == saved.Receipt.Id)).Id;
	}

	private async Task ExportAndRestoreAsync(Func<SqliteConnection, Task>? editArchive = null)
	{
		string backup = await new BackupService(new Factory(fixture), Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupService>.Instance, TimeProvider.System).ExportToSqliteAsync();
		try
		{
			if (editArchive is not null)
			{
				await using var archive = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backup, Pooling = false }.ToString());
				await archive.OpenAsync();
				await editArchive(archive);
			}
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
