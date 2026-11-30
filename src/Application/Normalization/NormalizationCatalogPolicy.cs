using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Exceptions;
using Domain.NormalizedDescriptions;

namespace Application.Normalization;

public sealed record CatalogAssignmentFacts(NormalizationOrigin Origin, bool ItemLive, bool ParentLive,
	bool TargetRejected, bool SourceRejected, bool TemplateLinked, bool RevokedMappingOwned,
	bool HasReviewedEvidence = false, bool HasLinkedTarget = false);
public sealed record CatalogAssignmentDecision(string Disposition, bool Protected, bool Eligible);

public static class NormalizationCatalogPolicy
{
	public const int ChunkSize = 100;
	public static NormalizationSourceKey Normalize(NormalizationSourceKey source)
	{
		// PostgreSQL btrim(text), used by the grouped read projections, removes U+0020 only.
		// Preserve tabs/NBSP/other Unicode characters rather than silently hashing a different key.
		string location = source.Location.Trim(' ');
		string description = source.Description.Trim(' ');
		string? code = source.ItemCode?.Trim(' ');
		if (code?.Length == 0) { code = null; }
		if (description.Length is < 1 or > 2000 || location.Length > 1000 || code?.Length > 200)
		{
			throw new NormalizationCatalogException(400, "invalid_source", "Select a valid nonempty source description.");
		}
		return new(location, description, code);
	}
	public static string Hash(NormalizationSourceKey source)
		=> Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Normalize(source)))));
	public static CatalogAssignmentDecision Classify(CatalogAssignmentFacts facts, bool includeLegacy)
	{
		if (!facts.ItemLive || !facts.ParentLive) { return new("unavailable", true, false); }
		if (facts.TargetRejected || facts.SourceRejected) { return new("rejected", true, false); }
		if (facts.RevokedMappingOwned) { return new("revisable", false, true); }
		// Provenance strings and template references describe history, not reviewed authority.
		if (!facts.HasReviewedEvidence)
		{
			if (facts.HasLinkedTarget) { return new("legacy_unknown", false, includeLegacy); }
			return new(facts.Origin == NormalizationOrigin.Automatic ? "automatic" : "unassigned", false, true);
		}
		return facts.Origin.IsMappingOwned()
			? new(facts.Origin.ToWire(), true, false) : new("reviewed", true, false);
	}

}

public sealed class NormalizationCatalogException(int status, string code, string detail, IReadOnlyDictionary<string, object?>? extensions = null)
	: RejectionException(status, detail, code, extensions)
{
	/// <summary>Always present for catalog rejections; workers persist it as the failure code.</summary>
	public new string Code => base.Code!;
}
