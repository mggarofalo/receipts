using Common;
using Domain.Core;
using FluentAssertions;

namespace Domain.Tests.Core;

public class ReceiptItemComputeTotalTests
{
	[Theory]
	[InlineData("2", "10.00", "20.00")]
	[InlineData("0.5", "2.01", "1.01")]
	[InlineData("3", "1.005", "3.02")]
	[InlineData("1", "0.125", "0.13")]
	[InlineData("1", "0.135", "0.14")]
	[InlineData("1.235", "1.72", "2.12")]
	[InlineData("2.5", "3.459", "8.65")]
	public void ComputeTotal_RoundsToCentsWithMidpointAwayFromZero(string quantity, string unitPrice, string expectedTotal)
	{
		// Arrange
		decimal expected = decimal.Parse(expectedTotal, System.Globalization.CultureInfo.InvariantCulture);

		// Act
		Money actual = ReceiptItem.ComputeTotal(
			decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture),
			new Money(decimal.Parse(unitPrice, System.Globalization.CultureInfo.InvariantCulture)));

		// Assert
		actual.Amount.Should().Be(expected);
	}

	[Fact]
	public void ComputeTotal_KeepsUnitPriceCurrency()
	{
		// Act
		Money actual = ReceiptItem.ComputeTotal(2m, new Money(1.50m, Currency.USD));

		// Assert
		actual.Should().Be(new Money(3.00m, Currency.USD));
	}

	[Fact]
	public void Constructor_AcceptsComputedTotal()
	{
		// Arrange
		Money unitPrice = new(1.005m);
		Money total = ReceiptItem.ComputeTotal(3m, unitPrice);

		// Act
		ReceiptItem actual = new(Guid.NewGuid(), null, "Item", 3m, unitPrice, total, "", null);

		// Assert
		actual.TotalAmount.Should().Be(total);
	}
}
