using System.ComponentModel.DataAnnotations.Schema;
using Common;
using Domain.NormalizedDescriptions;
using Infrastructure.Interfaces;

namespace Infrastructure.Entities.Core;

public class ReceiptItemEntity : ISoftDeletable, IOwnedBy<ReceiptEntity>
{
	public Guid Id { get; set; }
	[NotMapped]
	public Domain.Taxonomy.CurrentClassification? CurrentClassification { get; set; }
	public Guid NormalizationRevision { get; set; }
	[NotMapped]
	public Domain.Taxonomy.ClassificationIntent? Classification { get; set; }
	[NotMapped]
	public ReceiptNormalizationIntent? NormalizationIntent { get; set; }
	// The stored review columns. They are init-only so persistence and read projections can hydrate them;
	// after construction the only writer is RecordReview, which writes them all from one NormalizationReview.
	public NormalizationReviewState NormalizationReviewState { get => _normalizationReviewState; init => _normalizationReviewState = value; }
	public NormalizationReviewReason? NormalizationReviewReason { get => _normalizationReviewReason; init => _normalizationReviewReason = value; }
	public string? NormalizationExclusionReason { get => _normalizationExclusionReason; init => _normalizationExclusionReason = value; }
	public Guid? NormalizationReviewDecisionId { get => _normalizationReviewDecisionId; init => _normalizationReviewDecisionId = value; }
	public Guid? ReviewedTargetId { get => _reviewedTargetId; init => _reviewedTargetId = value; }
	public string? ReviewedSourceHash { get => _reviewedSourceHash; init => _reviewedSourceHash = value; }
	public string? ReviewedBy { get => _reviewedBy; init => _reviewedBy = value; }
	public DateTimeOffset? ReviewedAt { get => _reviewedAt; init => _reviewedAt = value; }
	public Guid? ReviewMappingRevision { get => _reviewMappingRevision; init => _reviewMappingRevision = value; }
	public string? NormalizationSourceHash { get; set; }
	public NormalizationOrigin NormalizationOrigin { get; set; } = NormalizationOrigin.Unassigned;
	public Guid? NormalizationMappingId { get; set; }
	public Guid? NormalizationAssignmentId { get; set; }
	public Guid ReceiptId { get; set; }
	public string? ReceiptItemCode { get; set; }
	public string Description { get; set; } = string.Empty;
	public decimal Quantity { get; set; }
	public decimal UnitPrice { get; set; }
	public Currency UnitPriceCurrency { get; set; }
	public decimal TotalAmount { get; set; }
	public Currency TotalAmountCurrency { get; set; }
	public string Category { get; set; } = string.Empty;
	public string? Subcategory { get; set; }
	public Guid? NormalizedDescriptionId { get; set; }
	public Guid? EnvelopeId { get; set; }
	public Domain.Envelopes.EnvelopeSource EnvelopeSource { get; set; }
	[NotMapped]
	public Guid? EnvelopeOverrideId { get; set; }
	public Guid? OccasionId { get; set; }
	public virtual NormalizedDescriptionEntity? NormalizedDescription { get; set; }
	public virtual ReceiptEntity? Receipt { get; set; }
	public DateTimeOffset? DeletedAt { get; set; }
	public string? DeletedByUserId { get; set; }
	public Guid? DeletedByApiKeyId { get; set; }
	public Guid? CascadeDeletedByParentId { get; set; }

	private NormalizationReviewState _normalizationReviewState;
	private NormalizationReviewReason? _normalizationReviewReason;
	private string? _normalizationExclusionReason;
	private Guid? _normalizationReviewDecisionId;
	private Guid? _reviewedTargetId;
	private string? _reviewedSourceHash;
	private string? _reviewedBy;
	private DateTimeOffset? _reviewedAt;
	private Guid? _reviewMappingRevision;

	/// <summary>The stored review as one value. A corrupt decided row fails fast; see <see cref="NormalizationReview.FromStored"/>.</summary>
	[NotMapped]
	public NormalizationReview NormalizationReview => NormalizationReview.FromStored(NormalizationReviewState, NormalizationReviewReason,
		NormalizationExclusionReason, NormalizationReviewDecisionId, ReviewedTargetId, ReviewedSourceHash, ReviewedBy, ReviewedAt, ReviewMappingRevision);

	/// <summary>
	/// The one writer of this item's review columns. Every field is written from <paramref name="review"/>, so a state
	/// never keeps another state's evidence: awaiting review clears all of it. The assignment (target, origin, mapping,
	/// assignment id) is not review evidence and stays as the caller left it.
	/// </summary>
	internal void RecordReview(NormalizationReview review)
	{
		ReviewEvidence? evidence = review.Decision;
		_normalizationReviewState = review.State;
		_normalizationReviewReason = review.Reason;
		_normalizationExclusionReason = review.ExclusionReasonIfExcluded;
		_normalizationReviewDecisionId = evidence?.DecisionId;
		_reviewedTargetId = review.ConfirmedTargetId;
		_reviewedSourceHash = evidence?.SourceHash;
		_reviewedBy = evidence?.ReviewedBy;
		_reviewedAt = evidence?.ReviewedAt;
		_reviewMappingRevision = evidence?.MappingRevision;
	}

	/// <summary>Moves this purchase to <see cref="NormalizationReviewState.NeedsReview"/>, clearing all review evidence.</summary>
	internal void RequireReview(NormalizationReviewReason? reason) => RecordReview(new NormalizationReview.NeedsReview(reason));
}
