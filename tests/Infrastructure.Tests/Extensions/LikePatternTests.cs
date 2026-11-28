using FluentAssertions;
using Infrastructure.Extensions;

namespace Infrastructure.Tests.Extensions;

public class LikePatternTests
{
	[Theory]
	[InlineData("", "")]
	[InlineData("milk", "milk")]
	[InlineData("50%", @"50\%")]
	[InlineData("a_b", @"a\_b")]
	[InlineData(@"C:\dir", @"C:\\dir")]
	[InlineData(@"\%", @"\\\%")]
	[InlineData(@"%_\", @"\%\_\\")]
	[InlineData("  spaced  ", "  spaced  ")]
	public void Escape_EscapesBackslashAndWildcards(string value, string expected)
	{
		// Act
		string actual = LikePattern.Escape(value);

		// Assert
		actual.Should().Be(expected);
	}

	[Fact]
	public void Contains_WrapsEscapedValueInWildcards()
	{
		// Act
		string actual = LikePattern.Contains("10%_off");

		// Assert
		actual.Should().Be(@"%10\%\_off%");
	}

	[Fact]
	public void Contains_Empty_MatchesEverything()
	{
		// Act
		string actual = LikePattern.Contains("");

		// Assert
		actual.Should().Be("%%");
	}

	[Fact]
	public void StartsWith_AppendsWildcardToEscapedValue()
	{
		// Act
		string actual = LikePattern.StartsWith(@"a\b");

		// Assert
		actual.Should().Be(@"a\\b%");
	}

	[Fact]
	public void EscapeCharacter_IsBackslash()
	{
		// Assert
		LikePattern.EscapeCharacter.Should().Be(@"\");
	}
}
