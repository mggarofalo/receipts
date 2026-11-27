using Application.Models;
using FluentAssertions;
using Infrastructure.Repositories;
using Infrastructure.Services;

namespace Infrastructure.Tests;

// The API validates sortBy against Application's SortableColumns, but the query is ordered by the
// Infrastructure AllowedSortColumns dictionary, and ApplySort silently falls back to the default
// order for any key it does not know. A key accepted by the API but missing here is therefore a
// sort that returns 200 and does nothing (Category and Subcategory "isActive" did exactly that).
// Each pair must name the same keys.
public class SortableColumnsParityTests
{
	private static readonly Dictionary<string, (IReadOnlySet<string> Expected, IEnumerable<string> Actual)> Pairs = new()
	{
		["Account"] = (SortableColumns.Account, AccountRepository.AllowedSortColumns.Keys),
		["Card"] = (SortableColumns.Card, CardRepository.AllowedSortColumns.Keys),
		["Category"] = (SortableColumns.Category, CategoryRepository.AllowedSortColumns.Keys),
		["Subcategory"] = (SortableColumns.Subcategory, SubcategoryRepository.AllowedSortColumns.Keys),
		["Transaction"] = (SortableColumns.Transaction, TransactionRepository.AllowedSortColumns.Keys),
		["Receipt"] = (SortableColumns.Receipt, ReceiptRepository.AllowedSortColumns.Keys),
		["ReceiptItem"] = (SortableColumns.ReceiptItem, ReceiptItemRepository.AllowedSortColumns.Keys),
		["ItemTemplate"] = (SortableColumns.ItemTemplate, ItemTemplateRepository.AllowedSortColumns.Keys),
		["Adjustment"] = (SortableColumns.Adjustment, AdjustmentRepository.AllowedSortColumns.Keys),
		["User"] = (SortableColumns.User, UserService.AllowedSortColumns.Keys),
		["AuditLog"] = (SortableColumns.AuditLog, AuditService.AllowedSortColumns.Keys),
		["AuthAudit"] = (SortableColumns.AuthAudit, AuthAuditService.AllowedSortColumns.Keys),
	};

	// ReceiptRepository orders "expectedTotal" in its own branch of the list query, because the
	// value is a sum over projected child rows rather than an entity column a dictionary selector
	// can name. ReceiptRepositoryTests covers that branch.
	private static readonly Dictionary<string, string[]> HandledOutsideDictionary = new()
	{
		["Receipt"] = ["expectedTotal"],
	};

	public static TheoryData<string> Entities => new(Pairs.Keys);

	[Theory]
	[MemberData(nameof(Entities))]
	public void AllowedSortColumns_NameTheSameKeysAsTheApplicationAllowlist(string entity)
	{
		// Arrange
		(IReadOnlySet<string> allowlist, IEnumerable<string> dictionaryKeys) = Pairs[entity];
		string[] exceptions = HandledOutsideDictionary.GetValueOrDefault(entity, []);
		IEnumerable<string> expected = allowlist
			.Except(exceptions, StringComparer.OrdinalIgnoreCase)
			.Select(key => key.ToLowerInvariant());

		// Act
		IEnumerable<string> actual = dictionaryKeys.Select(key => key.ToLowerInvariant());

		// Assert
		actual.Should().BeEquivalentTo(expected, because: $"{entity} sort keys accepted by the API must be orderable");
	}

	[Fact]
	public void EveryAllowlistIsChecked()
	{
		// Arrange
		IEnumerable<string> expected = typeof(SortableColumns)
			.GetFields()
			.Where(field => field.FieldType == typeof(IReadOnlySet<string>))
			.Select(field => field.Name);

		// Act
		IEnumerable<string> actual = Pairs.Keys;

		// Assert
		actual.Should().BeEquivalentTo(expected);
	}
}
