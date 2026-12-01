using Application.Envelopes;
using Application.Models.Ynab;
using Domain.Core;
using Domain.Envelopes;
using Domain.Taxonomy;

namespace Application.Taxonomy;

/// <summary>
/// Resolves every item's YNAB category from its recorded envelope before split arithmetic begins.
/// An envelope with no YNAB category in the budget is unmapped, reported once by name. An item with no
/// envelope is reported separately by its description: it is fixed on the item, not in the YNAB links.
/// </summary>
public static class YnabReceiptMappingResolver
{
	public static (Dictionary<string, string> ItemTargets, List<string> Unmapped, List<string> ItemsWithoutEnvelope) Resolve(
		IReadOnlyList<ReceiptItem> items, string budgetId, IReadOnlyList<YnabEnvelopeMappingDto> mappings,
		IReadOnlyDictionary<Guid, string> envelopeNames)
		=> ResolveEnvelopes(items.Select(item => (item, item.EnvelopeId)), budgetId, mappings, envelopeNames);

	/// <summary>
	/// Preview under the current item-type defaults: envelopes that follow the item type are re-derived
	/// from the current tree; receipt, item and historical envelopes are kept, as a save would keep them.
	/// </summary>
	public static (Dictionary<string, string> ItemTargets, List<string> Unmapped, List<string> ItemsWithoutEnvelope) ResolveCurrent(
		IReadOnlyList<ReceiptItem> items, string budgetId, IReadOnlyList<YnabEnvelopeMappingDto> mappings,
		IReadOnlyDictionary<Guid, string> envelopeNames, TaxonomyRevision revision, IReadOnlyDictionary<Guid, Guid> defaults)
	{
		Dictionary<Guid, TaxonomyNode> nodes = revision.Nodes.GroupBy(node => node.Id).ToDictionary(group => group.Key, group => group.First());
		return ResolveEnvelopes(items.Select(item =>
		{
			EnvelopeAssignment stored = new(item.EnvelopeId, item.EnvelopeSource);
			return (item, EnvelopeDerivationPolicy.FollowsItemType(stored)
				? EnvelopeDerivationPolicy.AfterItemTypeChange(stored,
					EnvelopeDerivationPolicy.ResolveDefault(item.CurrentClassification?.CategoryId, nodes, defaults)).EnvelopeId
				: stored.EnvelopeId);
		}), budgetId, mappings, envelopeNames);
	}

	public static string ItemKey(Guid itemId) => $"item:{itemId:D}";

	private static (Dictionary<string, string> ItemTargets, List<string> Unmapped, List<string> ItemsWithoutEnvelope) ResolveEnvelopes(
		IEnumerable<(ReceiptItem Item, Guid? EnvelopeId)> items, string budgetId,
		IReadOnlyList<YnabEnvelopeMappingDto> mappings, IReadOnlyDictionary<Guid, string> envelopeNames)
	{
		Dictionary<Guid, string> targetsByEnvelope = mappings.Where(m => m.YnabBudgetId == budgetId)
			.ToDictionary(m => m.EnvelopeId, m => m.YnabCategoryId);
		Dictionary<string, string> targets = new(StringComparer.Ordinal);
		List<string> unmapped = [];
		List<string> itemsWithoutEnvelope = [];
		foreach ((ReceiptItem item, Guid? envelopeId) in items)
		{
			if (envelopeId is not Guid envelope)
			{
				itemsWithoutEnvelope.Add(item.Description);
				continue;
			}
			if (!targetsByEnvelope.TryGetValue(envelope, out string? target))
			{
				string name = envelopeNames.GetValueOrDefault(envelope) ?? envelope.ToString("D");
				if (!unmapped.Contains(name))
				{
					unmapped.Add(name);
				}
				continue;
			}
			targets.Add(ItemKey(item.Id), target);
		}
		return (targets, unmapped, itemsWithoutEnvelope);
	}

	/// <summary>Why a receipt cannot be split yet, or null when every item resolved.</summary>
	public static string? Reason(IReadOnlyCollection<string> unmapped, IReadOnlyCollection<string> itemsWithoutEnvelope)
		=> (unmapped.Count > 0, itemsWithoutEnvelope.Count > 0) switch
		{
			(true, true) => "Some items have no envelope, and some envelopes are not linked to a YNAB category.",
			(false, true) => "Some items have no envelope.",
			(true, false) => "Unmapped envelopes found.",
			_ => null,
		};
}
