using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Exceptions;

namespace Application.Normalization;

public sealed record CatalogAssignmentFacts(string Origin, bool ItemLive, bool ParentLive,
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
			return new(facts.Origin == "automatic" ? "automatic" : "unassigned", false, true);
		}
		return facts.Origin is "mapped" or "excluded"
			? new(facts.Origin, true, false) : new("reviewed", true, false);
	}

	/// <summary>
	/// Every non-terminal operation state: the states a cancel, a backup-restore fence and a merge of
	/// the approved target all end. One list, so adding a state cannot leave one of those fences open.
	/// An array so EF Core translates <c>CancellableStates.Contains(operation.State)</c> to SQL.
	/// </summary>
	public static readonly string[] CancellableStates = ["preview", "applying", "paused", "undoing", "undo_paused"];

	public static void RequireAction(string state, string action)
	{
		bool allowed = action switch
		{
			"approve" => state == "preview",
			"resume" => state is "applying" or "paused" or "undoing" or "undo_paused" or "completed" or "undone",
			"cancel" => CancellableStates.Contains(state),
			"undo" => state is "applying" or "paused" or "completed" or "cancelled" or "undoing" or "undo_paused" or "undone",
			_ => false
		};
		if (!allowed) { throw new NormalizationCatalogException(409, "operation_state", $"The {action} action is not available for this operation state."); }
	}
}

public sealed class NormalizationCatalogException(int status, string code, string detail, IReadOnlyDictionary<string, object?>? extensions = null)
	: RejectionException(status, detail, code, extensions)
{
	/// <summary>Always present for catalog rejections; workers persist it as the failure code.</summary>
	public new string Code => base.Code!;
}
