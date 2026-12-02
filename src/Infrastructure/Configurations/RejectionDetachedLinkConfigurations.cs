using Domain.NormalizedDescriptions;
using Infrastructure.Entities.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Configurations;

public sealed class RejectionDetachedItemConfiguration : IEntityTypeConfiguration<RejectionDetachedItemEntity>
{
	public void Configure(EntityTypeBuilder<RejectionDetachedItemEntity> builder)
	{
		builder.ToTable("RejectionDetachedItems", "matching", table =>
			table.HasCheckConstraint("CK_RejectionDetachedItems_Origin", NormalizationVocabulary.Origins.CheckSql("Origin")));
		builder.HasKey(e => new { e.NormalizedDescriptionId, e.ReceiptItemId });
		builder.Property(e => e.Origin).HasMaxLength(32)
			.HasConversion(origin => NormalizationVocabulary.Origins.ToWire(origin), wire => NormalizationVocabulary.Origins.Parse(wire));
		// Either side going away ends the record: there is nothing left to relink, or nowhere to relink it to.
		builder.HasOne<NormalizedDescriptionEntity>().WithMany().HasForeignKey(e => e.NormalizedDescriptionId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<ReceiptItemEntity>().WithMany().HasForeignKey(e => e.ReceiptItemId).OnDelete(DeleteBehavior.Cascade);
		builder.Property(e => e.SourceHash).HasMaxLength(64);
		builder.HasIndex(e => e.ReceiptItemId);
	}
}

public sealed class RejectionDetachedTemplateConfiguration : IEntityTypeConfiguration<RejectionDetachedTemplateEntity>
{
	public void Configure(EntityTypeBuilder<RejectionDetachedTemplateEntity> builder)
	{
		builder.ToTable("RejectionDetachedTemplates", "matching");
		builder.HasKey(e => new { e.NormalizedDescriptionId, e.ItemTemplateId });
		builder.HasOne<NormalizedDescriptionEntity>().WithMany().HasForeignKey(e => e.NormalizedDescriptionId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<ItemTemplateEntity>().WithMany().HasForeignKey(e => e.ItemTemplateId).OnDelete(DeleteBehavior.Cascade);
		builder.HasIndex(e => e.ItemTemplateId);
	}
}
