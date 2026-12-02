using Domain.NormalizedDescriptions;

namespace Infrastructure.Entities.Core;

/// <summary>
/// A receipt item that rejecting a normalized description unlinked, kept so reinstating the row can link it back.
/// Written by <c>NormalizedDescriptionStatusWriter</c> on rejection and removed on reinstatement. Not backed up.
/// </summary>
public sealed class RejectionDetachedItemEntity
{
	public Guid NormalizedDescriptionId { get; set; }
	public Guid ReceiptItemId { get; set; }

	/// <summary>
	/// The item's source hash at rejection (receipt location, description, item code). An item whose source has changed
	/// since is no longer the purchase the row was rejected for. Null when the source could not be hashed; such an item
	/// is never relinked.
	/// </summary>
	public string? SourceHash { get; set; }

	/// <summary>How the item came to be linked, so reinstatement keeps that provenance where it still holds.</summary>
	public NormalizationOrigin Origin { get; set; }

	/// <summary>
	/// The assignment the rejection gave the item. Every later link change, by hand or by review, gives it a new one,
	/// so a match means nothing has decided anything about the item since.
	/// </summary>
	public Guid AssignmentId { get; set; }
}

/// <summary>
/// An item template that rejecting a normalized description unlinked, kept so reinstating the row can link it back.
/// </summary>
public sealed class RejectionDetachedTemplateEntity
{
	public Guid NormalizedDescriptionId { get; set; }
	public Guid ItemTemplateId { get; set; }

	/// <summary>The template's name at rejection. A template renamed since names something else.</summary>
	public string Name { get; set; } = string.Empty;
}
