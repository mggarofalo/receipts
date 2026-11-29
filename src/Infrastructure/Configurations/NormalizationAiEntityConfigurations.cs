using Application.NormalizationAi;
using Infrastructure.Entities.NormalizationAi;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Configurations;

public sealed class NormalizationAiConnectionConfiguration : IEntityTypeConfiguration<NormalizationAiConnectionEntity>
{
	public void Configure(EntityTypeBuilder<NormalizationAiConnectionEntity> builder)
	{
		builder.ToTable("NormalizationAiConnection", "matching");
		builder.HasKey(e => e.Id);
		builder.Property(e => e.Id).ValueGeneratedNever();
	}
}

public sealed class NormalizationAiRunConfiguration : IEntityTypeConfiguration<NormalizationAiRunEntity>
{
	public void Configure(EntityTypeBuilder<NormalizationAiRunEntity> builder)
	{
		builder.ToTable("NormalizationAiRuns", "matching", table =>
		{
			table.HasCheckConstraint("CK_NormalizationAiRuns_State", NormalizationAiLifecycles.Run.CheckSql("State"));
			// A claim and its lease exist exactly while running; only a queued run waits on NotBefore.
			table.HasCheckConstraint("CK_NormalizationAiRuns_Lease",
				"(\"State\" = 'running') = (\"ClaimToken\" IS NOT NULL) AND (\"State\" = 'running') = (\"LeaseExpiresAt\" IS NOT NULL)");
			table.HasCheckConstraint("CK_NormalizationAiRuns_NotBefore", "\"NotBefore\" IS NULL OR \"State\" = 'queued'");
		});
		builder.HasKey(e => e.Id);
		builder.HasIndex(e => new { e.OwnerUserId, e.ClientRequestId }).IsUnique();
		builder.HasIndex(e => new { e.State, e.CreatedAt });
		builder.Property(e => e.OwnerUserId).HasMaxLength(450);
		builder.Property(e => e.State).HasMaxLength(24)
			.HasConversion(state => NormalizationAiLifecycles.Run.ToWire(state), value => NormalizationAiLifecycles.Run.FromWire(value));
		builder.Property(e => e.Model).HasMaxLength(200);
		builder.HasMany(e => e.Proposals).WithOne().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Cascade);
	}
}

public sealed class NormalizationAiProposalConfiguration : IEntityTypeConfiguration<NormalizationAiProposalEntity>
{
	public void Configure(EntityTypeBuilder<NormalizationAiProposalEntity> builder)
	{
		builder.ToTable("NormalizationAiProposals", "matching", table =>
			table.HasCheckConstraint("CK_NormalizationAiProposals_State", NormalizationAiLifecycles.Proposal.CheckSql("State")));
		builder.HasKey(e => e.Id);
		builder.HasIndex(e => new { e.RunId, e.ReceiptItemId }).IsUnique();
		builder.HasIndex(e => e.ReceiptItemId);
		// Source IDs are immutable historical observations, not cascading business FKs.
		builder.Property(e => e.Action).HasMaxLength(24);
		builder.Property(e => e.State).HasMaxLength(24)
			.HasConversion(state => NormalizationAiLifecycles.Proposal.ToWire(state), value => NormalizationAiLifecycles.Proposal.FromWire(value));
	}
}
