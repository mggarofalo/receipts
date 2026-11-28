using API.Services;
using Application.Models.CommittedChanges;
using FluentAssertions;

namespace Presentation.API.Tests.Services;

/// <summary>
/// Pins every entity-change wire name. The React client keys cache invalidation on these exact
/// strings (<c>src/client/src/lib/query-invalidation.ts</c>); renaming an enum member must not
/// rename what goes over SignalR.
/// </summary>
public class EntityChangeNamesTests
{
	[Fact]
	public void Of_EntityType_MapsEveryValueToItsWireName()
	{
		// Arrange
		Dictionary<CommittedEntityType, string> expected = new()
		{
			[CommittedEntityType.Receipt] = "receipt",
			[CommittedEntityType.ReceiptItem] = "receipt-item",
			[CommittedEntityType.Transaction] = "transaction",
			[CommittedEntityType.Adjustment] = "adjustment",
			[CommittedEntityType.Account] = "account",
			[CommittedEntityType.Card] = "card",
			[CommittedEntityType.Category] = "category",
			[CommittedEntityType.Subcategory] = "subcategory",
			[CommittedEntityType.ItemTemplate] = "item-template",
			[CommittedEntityType.ItemEmbedding] = "item-embedding",
			[CommittedEntityType.NormalizedDescription] = "normalized-description",
			[CommittedEntityType.DuplicateAcceptance] = "duplicate-acceptance",
			[CommittedEntityType.BackupImport] = "backup-import",
			[CommittedEntityType.Taxonomy] = "taxonomy",
			[CommittedEntityType.YnabBudget] = "ynab-budget",
			[CommittedEntityType.YnabMapping] = "ynab-mapping",
			[CommittedEntityType.YnabSyncRecord] = "ynab-sync-record",
			[CommittedEntityType.YnabSyncEvent] = "ynab-sync-event",
		};

		// Act
		Dictionary<CommittedEntityType, string> actual = Enum.GetValues<CommittedEntityType>()
			.ToDictionary(value => value, EntityChangeNames.Of);

		// Assert
		actual.Should().Equal(expected);
	}

	[Fact]
	public void Of_ChangeType_MapsEveryValueToItsWireName()
	{
		// Arrange
		Dictionary<CommittedChangeType, string> expected = new()
		{
			[CommittedChangeType.Created] = "created",
			[CommittedChangeType.Updated] = "updated",
			[CommittedChangeType.Deleted] = "deleted",
		};

		// Act
		Dictionary<CommittedChangeType, string> actual = Enum.GetValues<CommittedChangeType>()
			.ToDictionary(value => value, EntityChangeNames.Of);

		// Assert
		actual.Should().Equal(expected);
	}

	[Fact]
	public void Of_UndefinedEntityType_Throws()
	{
		// Act
		Action act = () => EntityChangeNames.Of((CommittedEntityType)999);

		// Assert
		act.Should().Throw<ArgumentOutOfRangeException>();
	}
}
