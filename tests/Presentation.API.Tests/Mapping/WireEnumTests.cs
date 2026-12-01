using System.Reflection;
using API.Generated.Dtos;
using API.Mapping;
using Application.Normalization;
using Application.NormalizationAi;
using FluentAssertions;

namespace Presentation.API.Tests.Mapping;

public class WireEnumTests
{
	[Fact]
	public void Parse_SnakeCaseWireName_ReturnsDeclaredMember()
	{
		// Act
		NormalizationCatalogOperationResponseState undoPaused = WireEnum.Parse<NormalizationCatalogOperationResponseState>("undo_paused");
		NormalizationAiProposalResponseState noChange = WireEnum.Parse<NormalizationAiProposalResponseState>("no_change");
		ChatGptSignInResponseState waiting = WireEnum.Parse<ChatGptSignInResponseState>("waiting");

		// Assert
		undoPaused.Should().Be(NormalizationCatalogOperationResponseState.Undo_paused);
		noChange.Should().Be(NormalizationAiProposalResponseState.No_change);
		waiting.Should().Be(ChatGptSignInResponseState.Waiting);
	}

	[Theory]
	[InlineData("not_a_state")]
	[InlineData("")]
	[InlineData("Undo_paused")]
	[InlineData("UndoPaused")]
	[InlineData("UNDO_PAUSED")]
	[InlineData("5")]
	public void Parse_NameTheSpecDoesNotDeclare_Throws(string wire)
	{
		// Act
		Action act = () => WireEnum.Parse<NormalizationCatalogOperationResponseState>(wire);

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage($"*'{wire}'*{nameof(NormalizationCatalogOperationResponseState)}*");
	}

	[Fact]
	public void CatalogOperationSpecStates_MatchServerVocabularyInOrder()
	{
		WireEnum.WireNames<NormalizationCatalogOperationResponseState>()
			.Should().BeEquivalentTo(CatalogOperationLifecycle.WireNames, options => options.WithStrictOrdering());
	}

	[Fact]
	public void NormalizationAiRunSpecStates_MatchServerVocabulary()
	{
		WireEnum.WireNames<NormalizationAiRunResponseState>()
			.Should().BeEquivalentTo(NormalizationAiLifecycles.Run.WireNames);
	}

	[Fact]
	public void NormalizationAiProposalSpecStates_MatchServerVocabulary()
	{
		WireEnum.WireNames<NormalizationAiProposalResponseState>()
			.Should().BeEquivalentTo(NormalizationAiLifecycles.Proposal.WireNames);
	}

	[Fact]
	public void ChatGptSignInSpecStates_MatchDeviceSignInVocabulary()
	{
		// ChatGptSignInStates is the source of truth the device sign-in uses for every state it produces, so each
		// constant must have a spec value and each spec value must have a constant.
		string[] deviceSignInStates = typeof(ChatGptSignInStates)
			.GetFields(BindingFlags.Public | BindingFlags.Static)
			.Where(field => field.IsLiteral && !field.IsInitOnly)
			.Select(field => (string)field.GetRawConstantValue()!)
			.ToArray();

		deviceSignInStates.Should().NotBeEmpty();
		WireEnum.WireNames<ChatGptSignInResponseState>().Should().BeEquivalentTo(deviceSignInStates);
		deviceSignInStates.Should().BeEquivalentTo(WireEnum.WireNames<ChatGptSignInResponseState>());
	}
}
