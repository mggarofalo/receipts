using API.Configuration;
using Application.Classification;
using FluentAssertions;
using Infrastructure.NormalizationAi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Presentation.API.Tests.Configuration;

/// <summary>
/// X5: the configuration keys deployments set (appsettings sections or <c>Section__Key</c>
/// environment variables) keep binding to the same options.
/// </summary>
public class OptionsBindingTests
{
	[Fact]
	public void JevServices_BindCategoryAutoWriteOptionsFromTheCategoryAssistanceSection()
	{
		// Arrange
		IConfiguration configuration = Configuration(new()
		{
			["CategoryAssistance:RootAutoWriteThreshold"] = "0.95",
			["CategoryAssistance:LeafAutoWriteThreshold"] = "0.97",
			["CategoryAssistance:LeafAutoWriteEnabled"] = "true",
		});
		ServiceCollection services = new();
		services.AddSingleton(configuration);
		services.AddJevServices();

		// Act
		CategoryAutoWriteOptions options = services.BuildServiceProvider().GetRequiredService<IOptions<CategoryAutoWriteOptions>>().Value;

		// Assert
		options.RootAutoWriteThreshold.Should().Be(0.95);
		options.LeafAutoWriteThreshold.Should().Be(0.97);
		options.LeafAutoWriteEnabled.Should().BeTrue();
	}

	[Fact]
	public void JevServices_StillRejectAnOutOfRangeAutoWriteThreshold()
	{
		// Arrange
		ServiceCollection services = new();
		services.AddSingleton(Configuration(new() { ["CategoryAssistance:RootAutoWriteThreshold"] = "0.5" }));
		services.AddJevServices();

		// Act
		Action resolve = () => _ = services.BuildServiceProvider().GetRequiredService<IOptions<CategoryAutoWriteOptions>>().Value;

		// Assert
		resolve.Should().Throw<OptionsValidationException>();
	}

	[Fact]
	public void SectionNames_MatchTheDocumentedDeploymentKeys()
	{
		// Program.cs binds these with BindConfiguration(SectionName); docs/chatgpt-normalization.md
		// tells deployments to set ChatGpt__* and ChatGptRunner__*.
		NormalizationAiOptions.SectionName.Should().Be("ChatGpt");
		PiNormalizationRunnerOptions.SectionName.Should().Be("ChatGptRunner");
		Application.Taxonomy.ClassificationOptions.SectionName.Should().Be("Classification");
		CategoryAutoWriteOptions.SectionName.Should().Be("CategoryAssistance");
	}

	[Fact]
	public void NormalizationAiOptions_BindFromTheChatGptSection()
	{
		// Arrange — the same call Program.cs makes.
		ServiceCollection services = new();
		services.AddSingleton(Configuration(new()
		{
			["ChatGpt:Enabled"] = "true",
			["ChatGpt:OwnerUserId"] = "owner",
			["ChatGptRunner:TimeoutSeconds"] = "42",
		}));
		services.AddOptions<NormalizationAiOptions>().BindConfiguration(NormalizationAiOptions.SectionName);
		services.AddOptions<PiNormalizationRunnerOptions>().BindConfiguration(PiNormalizationRunnerOptions.SectionName);

		// Act
		ServiceProvider provider = services.BuildServiceProvider();

		// Assert
		provider.GetRequiredService<IOptions<NormalizationAiOptions>>().Value.Should().Match<NormalizationAiOptions>(o => o.Enabled && o.OwnerUserId == "owner");
		provider.GetRequiredService<IOptions<PiNormalizationRunnerOptions>>().Value.TimeoutSeconds.Should().Be(42);
	}

	private static IConfiguration Configuration(Dictionary<string, string?> values) =>
		new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
