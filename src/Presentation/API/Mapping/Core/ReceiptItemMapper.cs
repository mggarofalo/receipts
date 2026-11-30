using API.Generated.Dtos;
using Common;
using Domain;
using Domain.Core;
using Riok.Mapperly.Abstractions;

namespace API.Mapping.Core;

[Mapper]
public partial class ReceiptItemMapper
{
	[MapProperty(nameof(ReceiptItem.UnitPrice.Amount), nameof(ReceiptItemResponse.UnitPrice))]
	[MapperIgnoreSource(nameof(ReceiptItem.TotalAmount))]
	[MapperIgnoreSource(nameof(ReceiptItem.Classification))]
	[MapperIgnoreSource(nameof(ReceiptItem.NormalizationIntent))]
	[MapperIgnoreSource(nameof(ReceiptItem.EnvelopeOverrideId))]
	[MapperIgnoreTarget(nameof(ReceiptItemResponse.AdditionalProperties))]
	[MapperIgnoreSource(nameof(ReceiptItem.NormalizationReview))]
	[MapperIgnoreTarget(nameof(ReceiptItemResponse.NormalizationReviewState))]
	[MapperIgnoreTarget(nameof(ReceiptItemResponse.NormalizationReviewReason))]
	[MapperIgnoreTarget(nameof(ReceiptItemResponse.NormalizationExclusionReason))]
	[MapperIgnoreTarget(nameof(ReceiptItemResponse.NormalizationReviewDecisionId))]
	private partial ReceiptItemResponse ToResponsePartial(ReceiptItem source);

	public ReceiptItemResponse ToResponse(ReceiptItem source)
	{
		ReceiptItemResponse response = ToResponsePartial(source);
		// The review is one value; the response flattens it, sending the reason as its stored wire name.
		Domain.NormalizedDescriptions.NormalizationReview review = source.NormalizationReview;
		response.NormalizationReviewState = MapReviewState(review.State);
		response.NormalizationReviewReason = review.Reason is { } reason ? Domain.NormalizedDescriptions.NormalizationVocabulary.ToWire(reason) : null;
		response.NormalizationExclusionReason = review.ExclusionReasonIfExcluded;
		response.NormalizationReviewDecisionId = review.Decision?.DecisionId;
		return response;
	}

	private partial NormalizationReviewState MapReviewState(Domain.NormalizedDescriptions.NormalizationReviewState state);

	public ReceiptItem ToDomain(CreateReceiptItemRequest source)
	{
		decimal quantity = (decimal)source.Quantity;
		decimal unitPrice = (decimal)source.UnitPrice;
		Money unitPriceMoney = new(unitPrice, Currency.USD);
		Money totalAmount = ReceiptItem.ComputeTotal(quantity, unitPriceMoney);

		return new ReceiptItem(
			Guid.Empty,
			source.ReceiptItemCode,
			source.Description,
			quantity,
			unitPriceMoney,
			totalAmount,
			// Request labels are retired and ignored; a new item stores none.
			"",
			null
		)
		{
			NormalizationIntent = MapIntent(source.NormalizationIntent),
			Classification = MapClassification(source.Classification),
			EnvelopeOverrideId = source.EnvelopeId,
			OccasionId = source.OccasionId,
		};
	}

	public ReceiptItem ToDomain(UpdateReceiptItemRequest source)
	{
		decimal quantity = (decimal)source.Quantity;
		decimal unitPrice = (decimal)source.UnitPrice;
		Money unitPriceMoney = new(unitPrice, Currency.USD);
		Money totalAmount = ReceiptItem.ComputeTotal(quantity, unitPriceMoney);

		return new ReceiptItem(
			source.Id,
			source.ReceiptItemCode,
			source.Description,
			quantity,
			unitPriceMoney,
			totalAmount,
			// Request labels are retired and ignored; an edit keeps the stored labels.
			"",
			null
		)
		{
			NormalizationIntent = MapIntent(source.NormalizationIntent),
			Classification = MapClassification(source.Classification),
			EnvelopeOverrideId = source.EnvelopeId,
			OccasionId = source.OccasionId,
		};
	}

	private static Domain.Taxonomy.ClassificationIntent? MapClassification(ClassificationRequest? value)
		=> value is null ? null : new(value.CategoryId, value.TaxonomyRevisionId, value.ExpectedAssignmentId, value.OperationId, value.Reason);

	private static Domain.NormalizedDescriptions.ReceiptNormalizationIntent? MapIntent(API.Generated.Dtos.ReceiptNormalizationIntent? value)
		=> value is null ? null : new((Domain.NormalizedDescriptions.ReceiptNormalizationIntentKind)value.Kind,
			value.ClientRowId, value.SourceFingerprint, value.TargetId, value.ExpectedTargetRevision, value.ExpectedMappingRevision,
			value.ExpectedItemRevision, value.NewName, value.RememberSource, value.Reason);

	private static CurrentClassificationResponse MapCurrentClassification(Domain.Taxonomy.CurrentClassification source) => new()
	{
		AssignmentId = source.AssignmentId,
		CategoryId = source.CategoryId,
		TaxonomyRevisionId = source.TaxonomyRevisionId,
		RecordedPath = source.RecordedPath.Select(node => new TaxonomyNodeResponse
		{
			Id = node.Id,
			ParentId = node.ParentId,
			Name = node.Name,
			Definition = node.Definition,
			Archived = node.Archived
		}).ToList()
	};

	private double MapDecimalToDouble(decimal value) => (double)value;
}
