using Domain.NormalizedDescriptions;
using Infrastructure.Entities.Core;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure;

public partial class ApplicationDbContext
{
	public DbSet<NormalizationSourceMappingEntity> NormalizationSourceMappings { get; set; } = null!;
	public DbSet<NormalizationCatalogOperationEntity> NormalizationCatalogOperations { get; set; } = null!;
	public DbSet<NormalizationCatalogMemberEntity> NormalizationCatalogMembers { get; set; } = null!;
	public DbSet<PendingNamePromotionEntity> PendingNamePromotions { get; set; } = null!;
	public DbSet<PendingNamePromotionEntryEntity> PendingNamePromotionEntries { get; set; } = null!;
	public DbSet<RejectionDetachedItemEntity> RejectionDetachedItems { get; set; } = null!;
	public DbSet<RejectionDetachedTemplateEntity> RejectionDetachedTemplates { get; set; } = null!;

	private void PrepareNormalizationProvenance()
	{
		ChangeTracker.DetectChanges();
		ForgetRejectionRecordsOfLinkedTemplates();
		// Load changed-location assignments before audit collection. The database trigger remains
		// a defense for direct SQL; ordinary application writes produce child audit entries too.
		Guid[] movedReceipts = ChangeTracker.Entries<ReceiptEntity>().Where(entry => entry.State == EntityState.Modified
			&& entry.Property(receipt => receipt.Location).IsModified
			&& entry.Property(receipt => receipt.Location).OriginalValue != entry.Entity.Location).Select(entry => entry.Entity.Id).ToArray();
		if (movedReceipts.Length > 0)
		{
			ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes().Where(item => movedReceipts.Contains(item.ReceiptId)
				&& (item.NormalizationOrigin == NormalizationOrigin.Mapped || item.NormalizationOrigin == NormalizationOrigin.Excluded)).Load();
			foreach (var entry in ChangeTracker.Entries<ReceiptItemEntity>().Where(entry => movedReceipts.Contains(entry.Entity.ReceiptId)
				&& entry.Entity.NormalizationOrigin is NormalizationOrigin.Mapped or NormalizationOrigin.Excluded).ToArray())
			{
				entry.Entity.NormalizedDescriptionId = null;
				entry.Entity.NormalizationOrigin = NormalizationOrigin.Unassigned;
				entry.Entity.NormalizationMappingId = null;
				entry.Entity.NormalizationAssignmentId = Guid.NewGuid();
			}
			ChangeTracker.DetectChanges();
		}
		foreach (var entry in ChangeTracker.Entries<ReceiptItemEntity>().Where(entry => entry.State is EntityState.Added or EntityState.Modified))
		{
			ReceiptItemEntity item = entry.Entity;
			bool linkChanged = entry.State == EntityState.Added
				? item.NormalizedDescriptionId.HasValue
				: entry.Property(value => value.NormalizedDescriptionId).IsModified;
			bool explicitAssignment = entry.State == EntityState.Added
				? item.NormalizationOrigin != NormalizationOrigin.Unassigned
				: entry.Property(value => value.NormalizationAssignmentId).IsModified;
			if (linkChanged && !explicitAssignment)
			{
				// Unstamped links retain descriptive provenance only; they never establish reviewed evidence.
				item.NormalizationOrigin = item.NormalizedDescriptionId.HasValue ? NormalizationOrigin.Manual : NormalizationOrigin.Unassigned;
				item.NormalizationMappingId = null;
				item.NormalizationAssignmentId = Guid.NewGuid();
			}
			if (entry.State == EntityState.Modified
				&& ((entry.Property(value => value.Description).IsModified && entry.Property(value => value.Description).OriginalValue != item.Description)
					|| (entry.Property(value => value.ReceiptItemCode).IsModified && entry.Property(value => value.ReceiptItemCode).OriginalValue != item.ReceiptItemCode))
				&& item.NormalizationOrigin is NormalizationOrigin.Mapped or NormalizationOrigin.Excluded)
			{
				item.NormalizedDescriptionId = null;
				item.NormalizationOrigin = NormalizationOrigin.Unassigned;
				item.NormalizationMappingId = null;
				item.NormalizationAssignmentId = Guid.NewGuid();
			}
		}
	}

	/// <summary>
	/// A template that a save leaves linked has had a decision since any rejection unlinked it, so the rejection's
	/// records for it are dropped. A record therefore only exists while its template has stayed unlinked since the
	/// rejection, and a later unlink by another path (a failed relink, or its row deleted) can never bring it back.
	/// </summary>
	private void ForgetRejectionRecordsOfLinkedTemplates()
	{
		Guid[] linked = [.. ChangeTracker.Entries<ItemTemplateEntity>()
			.Where(entry => entry.State is EntityState.Added or EntityState.Modified && entry.Entity.NormalizedDescriptionId is not null)
			.Select(entry => entry.Entity.Id)];
		if (linked.Length == 0)
		{
			return;
		}

		foreach (RejectionDetachedTemplateEntity record in RejectionDetachedTemplates.Where(record => linked.Contains(record.ItemTemplateId)).ToList())
		{
			if (Entry(record).State != EntityState.Deleted)
			{
				RejectionDetachedTemplates.Remove(record);
			}
		}

		ChangeTracker.DetectChanges();
	}
}
