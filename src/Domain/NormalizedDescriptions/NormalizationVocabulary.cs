using System.Text.Json;
using System.Text.Json.Serialization;

namespace Domain.NormalizedDescriptions;

/// <summary>
/// Why a purchase awaits review, or which authority decided it. Stored, archived and sent over the API as the
/// wire names in <see cref="NormalizationVocabulary.Reasons"/>, never as the member names.
/// </summary>
[JsonConverter(typeof(NormalizationWireJsonConverter<NormalizationReviewReason>))]
public enum NormalizationReviewReason
{
	// Authorities: only a decided (Verified or Excluded) review carries one.
	/// <summary>The user confirmed this purchase's product.</summary>
	PurchaseReview,
	/// <summary>The user excluded this purchase.</summary>
	PurchaseExclusion,
	/// <summary>A remembered source mapping decided it.</summary>
	ApprovedMapping,

	// Pending reasons: only a NeedsReview item carries one.
	/// <summary>The user chose to decide later; automatic linking leaves it alone.</summary>
	Deferred,
	UnknownSource,
	/// <summary>The item keeps a product link from before reviewed evidence existed.</summary>
	LegacyUnknown,
	/// <summary>The item or its receipt is in the trash.</summary>
	Unavailable,
	/// <summary>Written by the SQL evidence guards when the source changed outside a prepared save.</summary>
	SourceChanged,
	/// <summary>Written by the SQL mapping guard when the deciding mapping changed or was withdrawn.</summary>
	MappingChanged,
	/// <summary>Written by the SQL target guard when the confirmed product stopped being active.</summary>
	TargetChanged,
}

/// <summary>
/// How an item's current product link was assigned. Descriptive provenance, never review evidence.
/// Stored and archived as the wire names in <see cref="NormalizationVocabulary.Origins"/>.
/// </summary>
[JsonConverter(typeof(NormalizationWireJsonConverter<NormalizationOrigin>))]
public enum NormalizationOrigin
{
	Unassigned,
	LegacyUnknown,
	Automatic,
	Manual,
	Template,
	Reviewed,
	Mapped,
	Excluded,
	PurchaseExcluded,
}

/// <summary>One enum's wire names. The database check constraints are built from <see cref="WireNames"/>.</summary>
public sealed class NormalizationWireNames<TEnum> where TEnum : struct, Enum
{
	private readonly IReadOnlyDictionary<TEnum, string> wire;
	private readonly IReadOnlyDictionary<string, TEnum> parsed;

	internal NormalizationWireNames(IReadOnlyDictionary<TEnum, string> wire)
	{
		if (Enum.GetValues<TEnum>().Any(value => !wire.ContainsKey(value)))
		{ throw new InvalidOperationException($"Every {typeof(TEnum).Name} needs a wire name."); }
		this.wire = wire;
		parsed = wire.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
		WireNames = Array.AsReadOnly(Enum.GetValues<TEnum>().Select(value => wire[value]).ToArray());
	}

	/// <summary>Every wire name, in declaration order.</summary>
	public IReadOnlyList<string> WireNames { get; }

	public string ToWire(TEnum value) => wire[value];

	public TEnum Parse(string value) => parsed.TryGetValue(value, out TEnum result) ? result
		: throw new FormatException($"'{value}' is not a {typeof(TEnum).Name}.");

	/// <summary>A SQL check-constraint body limiting <paramref name="column"/> to these wire names (or NULL).</summary>
	public string CheckSql(string column)
		=> $"\"{column}\" IN ({string.Join(", ", WireNames.Select(name => $"'{name}'"))})";
}

/// <summary>The only place the review-reason and origin vocabularies and their stored names are written down.</summary>
public static class NormalizationVocabulary
{
	public static NormalizationWireNames<NormalizationReviewReason> Reasons { get; } = new(new Dictionary<NormalizationReviewReason, string>
	{
		[NormalizationReviewReason.PurchaseReview] = "purchase_review",
		[NormalizationReviewReason.PurchaseExclusion] = "purchase_exclusion",
		[NormalizationReviewReason.ApprovedMapping] = "approved_mapping",
		[NormalizationReviewReason.Deferred] = "deferred",
		[NormalizationReviewReason.UnknownSource] = "unknown_source",
		[NormalizationReviewReason.LegacyUnknown] = "legacy_unknown",
		[NormalizationReviewReason.Unavailable] = "unavailable",
		[NormalizationReviewReason.SourceChanged] = "source_changed",
		[NormalizationReviewReason.MappingChanged] = "mapping_changed",
		[NormalizationReviewReason.TargetChanged] = "target_changed",
	});

	public static NormalizationWireNames<NormalizationOrigin> Origins { get; } = new(new Dictionary<NormalizationOrigin, string>
	{
		[NormalizationOrigin.Unassigned] = "unassigned",
		[NormalizationOrigin.LegacyUnknown] = "legacy_unknown",
		[NormalizationOrigin.Automatic] = "automatic",
		[NormalizationOrigin.Manual] = "manual",
		[NormalizationOrigin.Template] = "template",
		[NormalizationOrigin.Reviewed] = "reviewed",
		[NormalizationOrigin.Mapped] = "mapped",
		[NormalizationOrigin.Excluded] = "excluded",
		[NormalizationOrigin.PurchaseExcluded] = "purchase_excluded",
	});

	/// <summary>True for the reasons a NeedsReview item may carry; false for decision authorities.</summary>
	public static bool IsPending(this NormalizationReviewReason reason)
		=> reason is not (NormalizationReviewReason.PurchaseReview or NormalizationReviewReason.PurchaseExclusion or NormalizationReviewReason.ApprovedMapping);

	public static string ToWire(this NormalizationReviewReason reason) => Reasons.ToWire(reason);
	public static string ToWire(this NormalizationOrigin origin) => Origins.ToWire(origin);

	/// <summary>An origin set by a remembered source mapping: it follows that mapping and is cleared when the source changes.</summary>
	public static bool IsMappingOwned(this NormalizationOrigin origin)
		=> origin is NormalizationOrigin.Mapped or NormalizationOrigin.Excluded;

	internal static NormalizationWireNames<TEnum> For<TEnum>() where TEnum : struct, Enum
		=> typeof(TEnum) == typeof(NormalizationReviewReason) ? (NormalizationWireNames<TEnum>)(object)Reasons
			: typeof(TEnum) == typeof(NormalizationOrigin) ? (NormalizationWireNames<TEnum>)(object)Origins
			: throw new NotSupportedException($"{typeof(TEnum).Name} has no normalization wire names.");
}

/// <summary>Serializes a normalization vocabulary value as its wire name, so backups keep their string format.</summary>
public sealed class NormalizationWireJsonConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
{
	public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		string? value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
		try { return NormalizationVocabulary.For<TEnum>().Parse(value ?? throw new JsonException()); }
		catch (FormatException ex) { throw new JsonException(ex.Message, ex); }
	}

	public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
		=> writer.WriteStringValue(NormalizationVocabulary.For<TEnum>().ToWire(value));
}
