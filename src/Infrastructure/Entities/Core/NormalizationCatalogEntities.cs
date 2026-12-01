using System.Text.Json.Serialization;
using Application.Normalization;

namespace Infrastructure.Entities.Core;

public sealed class NormalizationSourceMappingEntity
{
	public Guid Id { get; set; }
	public Guid Revision { get; set; } = Guid.NewGuid();
	public string SourceHash { get; set; } = "";
	public string Location { get; set; } = "";
	public string Description { get; set; } = "";
	public string? ItemCode { get; set; }
	public Guid? TargetId { get; set; }
	public string State { get; set; } = "active";
	public bool Exclude { get; set; }
	public string? ExclusionReason { get; set; }
	public string ApprovedBy { get; set; } = "";
	public DateTimeOffset ApprovedAt { get; set; }
}

public sealed class NormalizationCatalogOperationEntity
{
	public Guid Id { get; set; }
	public Guid Revision { get; set; } = Guid.NewGuid();
	public Guid ClientRequestId { get; set; }
	public string Actor { get; set; } = "";
	public string RequestHash { get; set; } = "";
	/// <summary>Changes only through <see cref="Transition"/>; the setter is private so no writer can skip the lifecycle.</summary>
	[JsonInclude]
	public CatalogOperationState State { get; private set; } = CatalogOperationState.Preview;
	public string? ErrorCode { get; set; }
	public string? ErrorDetail { get; set; }
	public string Location { get; set; } = "";
	public string Description { get; set; } = "";
	public string? ItemCode { get; set; }
	public Guid? TargetId { get; set; }
	public Guid? TargetRevision { get; set; }
	public string? NewCanonicalName { get; set; }
	public Guid? MappingId { get; set; }
	public Guid? SuggestionRunId { get; set; }
	public Guid? SuggestionProposalId { get; set; }
	public Guid? SuggestionRunRevision { get; set; }
	public bool IncludeLegacyUnknown { get; set; }
	public bool Exclude { get; set; }
	public DateTimeOffset CreatedAt { get; set; }
	public List<NormalizationCatalogMemberEntity> Members { get; set; } = [];

	/// <summary>Moves the operation by <paramref name="event"/> and rotates <see cref="Revision"/>, the concurrency token.</summary>
	public void Transition(CatalogOperationEvent @event)
	{
		State = CatalogOperationLifecycle.Next(State, @event);
		Revision = Guid.NewGuid();
	}
}

public sealed class NormalizationCatalogMemberEntity
{
	public Guid Id { get; set; }
	public Guid OperationId { get; set; }
	public Guid ItemId { get; set; }
	public Guid ReceiptId { get; set; }
	public Guid SourceRevision { get; set; }
	public Guid ReceiptRevision { get; set; }
	public Guid? PreviousTargetId { get; set; }
	public Domain.NormalizedDescriptions.NormalizationOrigin PreviousOrigin { get; set; } = Domain.NormalizedDescriptions.NormalizationOrigin.Unassigned;
	public Guid? PreviousMappingId { get; set; }
	public Guid? PreviousAssignmentId { get; set; }
	public string State { get; set; } = "pending";
	public Guid? AppliedRevision { get; set; }
	public Guid? AssignmentId { get; set; }
}
