using Application.Models.Ynab;
using Application.Taxonomy;
using Domain;
using Domain.Core;
using Domain.Envelopes;
using Domain.Taxonomy;
using FluentAssertions;

namespace Application.Tests.Taxonomy;

public sealed class YnabReceiptMappingResolverTests
{
	private static readonly Guid Groceries = Guid.NewGuid();
	private static readonly Guid Household = Guid.NewGuid();
	private static readonly Guid Root = Guid.NewGuid();
	private static readonly Guid Leaf = Guid.NewGuid();
	private static readonly Guid Revision = Guid.NewGuid();
	private static readonly Dictionary<Guid, string> Names = new() { [Groceries] = "Groceries", [Household] = "Household" };

	private static ReceiptItem Item(Guid? envelopeId, EnvelopeSource source = EnvelopeSource.Default, Guid? categoryId = null,
		string description = "Item")
		=> new(Guid.NewGuid(), null, description, 1, new Money(10), new Money(10), "Display", null)
		{
			EnvelopeId = envelopeId,
			EnvelopeSource = source,
			CurrentClassification = categoryId is Guid id
				? new(Guid.NewGuid(), id, Revision, [new(Root, null, "Root", null, false), new(Leaf, Root, "Leaf", null, false)])
				: null,
		};

	private static YnabEnvelopeMappingDto Mapping(Guid envelopeId, string budget, string target) =>
		new(Guid.NewGuid(), envelopeId, Names.GetValueOrDefault(envelopeId) ?? "Envelope", target, "Target", "Group", budget,
			DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

	private static TaxonomyRevision CurrentRevision() => new(Revision, 1, null, DateTimeOffset.UtcNow, "test", "test",
		Guid.NewGuid(), [new(Root, null, "Root", null, false), new(Leaf, Root, "Leaf", null, false)], 0);

	[Fact]
	public void Resolve_EnvelopeMappedInSelectedBudget_UsesThatBudgetsCategory()
	{
		// Arrange
		ReceiptItem item = Item(Groceries);

		// Act
		(Dictionary<string, string> targets, List<string> unmapped, List<string> withoutEnvelope) = YnabReceiptMappingResolver.Resolve([item], "budget-a",
			[Mapping(Groceries, "budget-b", "wrong-budget"), Mapping(Groceries, "budget-a", "direct")], Names);

		// Assert
		unmapped.Should().BeEmpty();
		targets[YnabReceiptMappingResolver.ItemKey(item.Id)].Should().Be("direct");
	}

	[Fact]
	public void Resolve_ItemWithoutEnvelope_IsReportedByDescriptionAndNotAsUnmapped()
	{
		// Arrange
		ReceiptItem item = Item(null, description: "Dish soap");

		// Act
		(Dictionary<string, string> targets, List<string> unmapped, List<string> withoutEnvelope) =
			YnabReceiptMappingResolver.Resolve([item], "budget-a", [Mapping(Groceries, "budget-a", "x")], Names);

		// Assert
		targets.Should().BeEmpty();
		unmapped.Should().BeEmpty();
		withoutEnvelope.Should().Equal("Dish soap");
	}

	[Fact]
	public void Resolve_EnvelopeMappedOnlyInAnotherBudget_IsUnmappedByEnvelopeName()
	{
		// Arrange
		ReceiptItem item = Item(Household);

		// Act
		(Dictionary<string, string> targets, List<string> unmapped, List<string> withoutEnvelope) =
			YnabReceiptMappingResolver.Resolve([item], "budget-a", [Mapping(Household, "budget-b", "x")], Names);

		// Assert
		targets.Should().BeEmpty();
		unmapped.Should().Equal("Household");
		withoutEnvelope.Should().BeEmpty();
	}

	[Fact]
	public void Resolve_UnknownEnvelopeName_FallsBackToEnvelopeId()
	{
		// Arrange
		Guid unknown = Guid.NewGuid();
		ReceiptItem item = Item(unknown);

		// Act
		(_, List<string> unmapped, _) = YnabReceiptMappingResolver.Resolve([item], "budget-a", [], Names);

		// Assert
		unmapped.Should().Equal(unknown.ToString("D"));
	}

	[Fact]
	public void ResolveCurrent_DefaultSourcedItem_FollowsCurrentItemTypeDefault()
	{
		// Arrange
		ReceiptItem item = Item(Groceries, EnvelopeSource.Default, Leaf);
		Dictionary<Guid, Guid> defaults = new() { [Root] = Household };

		// Act
		(Dictionary<string, string> targets, List<string> unmapped, List<string> withoutEnvelope) = YnabReceiptMappingResolver.ResolveCurrent([item], "budget-a",
			[Mapping(Groceries, "budget-a", "groceries"), Mapping(Household, "budget-a", "household")], Names, CurrentRevision(), defaults);

		// Assert
		unmapped.Should().BeEmpty();
		targets[YnabReceiptMappingResolver.ItemKey(item.Id)].Should().Be("household");
	}

	[Theory]
	[InlineData(EnvelopeSource.Item)]
	[InlineData(EnvelopeSource.Receipt)]
	[InlineData(EnvelopeSource.Historical)]
	public void ResolveCurrent_NonDefaultSourcedItem_KeepsRecordedEnvelope(EnvelopeSource source)
	{
		// Arrange
		ReceiptItem item = Item(Groceries, source, Leaf);
		Dictionary<Guid, Guid> defaults = new() { [Leaf] = Household };

		// Act
		(Dictionary<string, string> targets, _, _) = YnabReceiptMappingResolver.ResolveCurrent([item], "budget-a",
			[Mapping(Groceries, "budget-a", "groceries"), Mapping(Household, "budget-a", "household")], Names, CurrentRevision(), defaults);

		// Assert
		targets[YnabReceiptMappingResolver.ItemKey(item.Id)].Should().Be("groceries");
	}

	[Fact]
	public void ResolveCurrent_DefaultRemoved_DefaultSourcedItemBecomesUnresolved()
	{
		// Arrange
		ReceiptItem item = Item(Groceries, EnvelopeSource.Default, Leaf);

		// Act
		(Dictionary<string, string> targets, List<string> unmapped, List<string> withoutEnvelope) = YnabReceiptMappingResolver.ResolveCurrent([item], "budget-a",
			[Mapping(Groceries, "budget-a", "groceries")], Names, CurrentRevision(), new Dictionary<Guid, Guid>());

		// Assert
		targets.Should().BeEmpty();
		unmapped.Should().BeEmpty();
		withoutEnvelope.Should().Equal("Item");
	}

	[Fact]
	public void Resolve_TwoItemsSharingAnUnmappedEnvelope_ReportTheEnvelopeOnce()
	{
		// Arrange
		ReceiptItem first = Item(Household, description: "Bleach");
		ReceiptItem second = Item(Household, description: "Sponges");
		ReceiptItem mapped = Item(Groceries, description: "Apples");

		// Act
		(Dictionary<string, string> targets, List<string> unmapped, List<string> withoutEnvelope) =
			YnabReceiptMappingResolver.Resolve([first, mapped, second], "budget-a", [Mapping(Groceries, "budget-a", "groceries")], Names);

		// Assert
		unmapped.Should().Equal("Household");
		withoutEnvelope.Should().BeEmpty();
		targets.Should().ContainSingle().Which.Key.Should().Be(YnabReceiptMappingResolver.ItemKey(mapped.Id));
	}

	[Fact]
	public void Resolve_ItemsWithoutEnvelopeAndUnmappedEnvelopes_AreReportedSeparately()
	{
		// Arrange
		ReceiptItem noEnvelope = Item(null, description: "Dish soap");
		ReceiptItem alsoNoEnvelope = Item(null, description: "Batteries");
		ReceiptItem unlinked = Item(Household, description: "Bleach");

		// Act
		(_, List<string> unmapped, List<string> withoutEnvelope) =
			YnabReceiptMappingResolver.Resolve([noEnvelope, unlinked, alsoNoEnvelope], "budget-a", [], Names);

		// Assert
		unmapped.Should().Equal("Household");
		withoutEnvelope.Should().Equal("Dish soap", "Batteries");
	}

	[Theory]
	[InlineData(false, false, null)]
	[InlineData(true, false, "Unmapped envelopes found.")]
	[InlineData(false, true, "Some items have no envelope.")]
	[InlineData(true, true, "Some items have no envelope, and some envelopes are not linked to a YNAB category.")]
	public void Reason_NamesWhatIsUnresolved(bool hasUnmapped, bool hasItemsWithoutEnvelope, string? expected)
	{
		// Arrange
		List<string> unmapped = hasUnmapped ? ["Household"] : [];
		List<string> withoutEnvelope = hasItemsWithoutEnvelope ? ["Dish soap"] : [];

		// Act
		string? reason = YnabReceiptMappingResolver.Reason(unmapped, withoutEnvelope);

		// Assert
		reason.Should().Be(expected);
	}
}
