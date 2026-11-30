using Domain.NormalizedDescriptions;
using Infrastructure.Entities.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Configurations;

public class ReceiptItemEntityConfiguration : IEntityTypeConfiguration<ReceiptItemEntity>
{
	/// <summary>
	/// The SQL form of <see cref="NormalizationReview"/>'s invariants. NeedsReview may keep leftover evidence columns,
	/// because the SQL downgrade guards do not clear all of them; the application ignores them.
	/// Line endings are normalised so the constraint text does not depend on how this file was checked out.
	/// </summary>
	internal static readonly string ReviewEvidenceCheckSql =
		$"""
		("NormalizationReviewState" = 'NeedsReview' AND ("NormalizationReviewReason" IS NULL OR "NormalizationReviewReason" IN ({Quoted(Enum.GetValues<NormalizationReviewReason>().Where(reason => reason.IsPending()))})))
		OR ("NormalizationReviewReason" IS NOT NULL AND "NormalizationReviewDecisionId" IS NOT NULL AND "ReviewedSourceHash" IS NOT NULL AND "ReviewedBy" IS NOT NULL AND "ReviewedAt" IS NOT NULL
			AND (("NormalizationReviewState" = 'Verified' AND "ReviewedTargetId" IS NOT NULL AND "NormalizationExclusionReason" IS NULL)
				OR ("NormalizationReviewState" = 'Excluded' AND "ReviewedTargetId" IS NULL AND "NormalizationExclusionReason" IS NOT NULL))
			AND (("NormalizationReviewReason" = '{NormalizationReviewReason.ApprovedMapping.ToWire()}' AND "ReviewMappingRevision" IS NOT NULL)
				OR ("ReviewMappingRevision" IS NULL AND "NormalizationReviewReason" = CASE "NormalizationReviewState"
					WHEN 'Verified' THEN '{NormalizationReviewReason.PurchaseReview.ToWire()}' ELSE '{NormalizationReviewReason.PurchaseExclusion.ToWire()}' END)))
		""".ReplaceLineEndings("\n");

	private static string Quoted(IEnumerable<NormalizationReviewReason> reasons) => string.Join(", ", reasons.Select(reason => $"'{reason.ToWire()}'"));

	public void Configure(EntityTypeBuilder<ReceiptItemEntity> builder)
	{
		builder.Property(e => e.NormalizationOrigin).HasMaxLength(32).HasDefaultValue(NormalizationOrigin.Unassigned)
			.HasConversion(origin => NormalizationVocabulary.Origins.ToWire(origin), wire => NormalizationVocabulary.Origins.Parse(wire));
		builder.ToTable("ReceiptItems", "receipts", table =>
		{
			// The database enforces the same review rules as NormalizationReview, so direct SQL cannot store a
			// combination the application cannot represent. See docs/normalization-review-state.md.
			table.HasCheckConstraint("CK_ReceiptItems_NormalizationReviewState",
				$"\"NormalizationReviewState\" IN ({string.Join(", ", Enum.GetNames<NormalizationReviewState>().Select(name => $"'{name}'"))})");
			table.HasCheckConstraint("CK_ReceiptItems_NormalizationReviewReason", NormalizationVocabulary.Reasons.CheckSql("NormalizationReviewReason"));
			table.HasCheckConstraint("CK_ReceiptItems_NormalizationOrigin", NormalizationVocabulary.Origins.CheckSql("NormalizationOrigin"));
			table.HasCheckConstraint("CK_ReceiptItems_ReviewEvidence", ReviewEvidenceCheckSql);
		});
		builder.Property(e => e.NormalizationReviewState).HasConversion<string>().HasMaxLength(32).HasDefaultValue(Domain.NormalizedDescriptions.NormalizationReviewState.NeedsReview);
		builder.Property(e => e.NormalizationReviewReason).HasMaxLength(500)
			.HasConversion(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<NormalizationReviewReason, string>(
				reason => NormalizationVocabulary.Reasons.ToWire(reason), wire => NormalizationVocabulary.Reasons.Parse(wire)));
		builder.Property(e => e.NormalizationSourceHash).HasMaxLength(64);
		builder.Property(e => e.ReviewedSourceHash).HasMaxLength(64);
		builder.Property(e => e.ReviewedBy).HasMaxLength(450);

		builder.HasKey(e => e.Id);
		builder.Property(e => e.NormalizationRevision).HasDefaultValueSql("gen_random_uuid()").ValueGeneratedOnAddOrUpdate();
		builder.Property(e => e.NormalizationRevision).Metadata.SetBeforeSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
		builder.Property(e => e.NormalizationRevision).Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);

		builder.Property(e => e.Id)
			.IsRequired()
			.ValueGeneratedOnAdd();

		// RECEIPTS-765: ApplicationDbContext.PrepareEntityTypesInModelBuilder maps EVERY decimal
		// property to the money type decimal(18,2). That is wrong for Quantity and UnitPrice:
		//   - Quantity is a count/weight, not money. Postgres silently rounds fractional
		//     quantities (e.g. 2.5 kg, 1.125 dozen) to scale 2 on insert.
		//   - UnitPrice legitimately needs sub-cent precision (e.g. fuel at 3.459/gal, or
		//     per-gram produce). Rounding it to scale 2 corrupts the value on insert.
		// TotalAmount stays decimal(18,2): it is the reconciled money amount that must land on
		// whole cents. This configuration runs AFTER PrepareEntityTypesInModelBuilder, so these
		// explicit overrides win. Widening scale 2 -> 4 is non-lossy for existing data.
		builder.Property(e => e.Quantity)
			.HasColumnType("decimal(18,4)");

		builder.Property(e => e.UnitPrice)
			.HasColumnType("decimal(18,4)");

		builder.Navigation(e => e.Receipt)
			.AutoInclude();

		builder.HasOne(e => e.NormalizedDescription)
			.WithMany()
			.HasForeignKey(e => e.NormalizedDescriptionId)
			.OnDelete(DeleteBehavior.SetNull);

		builder.Navigation(e => e.NormalizedDescription)
			.AutoInclude();

		builder.HasIndex(e => e.NormalizedDescriptionId);

		builder.Property(e => e.EnvelopeSource).HasConversion<string>().HasMaxLength(16);
		builder.HasOne<Entities.Envelopes.EnvelopeEntity>().WithMany().HasForeignKey(e => e.EnvelopeId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Entities.Envelopes.OccasionEntity>().WithMany().HasForeignKey(e => e.OccasionId).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(e => e.EnvelopeId);
		builder.HasIndex(e => e.OccasionId);
	}
}
