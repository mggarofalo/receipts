using Domain.NormalizedDescriptions;
using Pgvector;

namespace Infrastructure.Entities.Core;

public class NormalizedDescriptionEntity
{
	public Guid Id { get; set; }
	public Guid NormalizationRevision { get; set; }
	public string CanonicalName { get; set; } = string.Empty;

	// Optional human-chosen name (RECEIPTS-876). Null means nobody has renamed this row, and
	// readers fall back to CanonicalName. Kept separate from CanonicalName so a rename never
	// touches the text the embedding is anchored to. The label has its own vector in ItemEmbeddings
	// (RECEIPTS-1096, CatalogSemanticNeighbours).
	public string? DisplayLabel { get; set; }

	// Set at creation; after that, ChangeStatus (a checked transition) and RestoreStatus (a snapshot) are the only
	// writers. Go through NormalizedDescriptionStatusWriter, which also applies the transition's side effects.
	public NormalizedDescriptionStatus Status { get => _status; init => _status = value; }
	public Vector? Embedding { get; set; }
	public string? EmbeddingModelVersion { get; set; }
	public DateTimeOffset CreatedAt { get; set; }

	// Self-referencing near-miss: the canonical row this entry was closest to when the resolver
	// decided it was too different to auto-accept but too similar to create outright (RECEIPTS-873).
	// Populated only on the PendingReview path; null everywhere else.
	public Guid? NearestNeighbourId { get; set; }
	public double? NearestNeighbourSimilarity { get; set; }
	public virtual NormalizedDescriptionEntity? NearestNeighbour { get; set; }

	private NormalizedDescriptionStatus _status;

	/// <summary>
	/// Moves this row along the lifecycle. Fails fast on a move the table does not allow, including a move to
	/// the status it already has. Callers use <c>NormalizedDescriptionStatusWriter</c>, which applies the side effects.
	/// </summary>
	internal void ChangeStatus(NormalizedDescriptionStatus to)
	{
		if (!NormalizedDescriptionStatusTransitions.IsAllowed(_status, to))
		{
			throw new InvalidOperationException($"Normalized description {Id} cannot move from {_status} to {to}.");
		}

		_status = to;
	}

	/// <summary>
	/// Writes a status recorded elsewhere, such as a backup snapshot, as it was. Not a transition: no table
	/// check and no side effects, because the snapshot carries its own links and mappings.
	/// </summary>
	internal void RestoreStatus(NormalizedDescriptionStatus status) => _status = status;
}
