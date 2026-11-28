using Application.Classification;
using Common;
using Infrastructure.Jev;
using Infrastructure.Services;

namespace API.Configuration;

public static class JevConfiguration
{
	public static IHttpClientBuilder AddJevServices(this IServiceCollection services)
	{
		services.AddOptions<JevOptions>()
			.Configure<IConfiguration>((options, configuration) =>
			{
				options.Enabled = configuration.GetValue(ConfigurationVariables.JevEnabled, true);
				options.ApiKey = configuration[ConfigurationVariables.TypesafeApiKey];
			});
		services.AddSingleton<JevSuggestionConcurrency>();
		services.AddScoped<CategoryAssistanceConnectionCoordinator>();
		services.AddScoped<ICategoryAssistanceConnectionReconciler>(provider =>
				provider.GetRequiredService<CategoryAssistanceConnectionCoordinator>());
		services.AddScoped<ICategoryAssistanceConnectionBinding>(provider =>
				provider.GetRequiredService<CategoryAssistanceConnectionCoordinator>());
		services.AddScoped<ICategoryAssistanceDispatchStore, CategoryAssistanceDispatchStore>();
		services.AddScoped<ICategoryAssistanceReadStore, CategoryAssistanceReadStore>();
		services.AddScoped<ICategoryAssistanceDecisionStore, CategoryAssistanceDecisionStore>();
		services.AddScoped<ICategoryAssistanceReviewPreferenceStore, CategoryAssistanceReviewPreferenceStore>();
		services.AddScoped<CategoryAssistanceDispatcher>();
		services.AddOptions<CategoryAutoWriteOptions>().BindConfiguration(CategoryAutoWriteOptions.SectionName)
			.Validate(options => options.IsValid(), "CategoryAssistance auto-write thresholds must be between 0.7 and 1.")
			.ValidateOnStart();
		services.AddSingleton<CategoryAssistanceAutoWriteCursor>();
		services.AddScoped<CategoryAssistanceAutoWriter>();
		services.AddScoped<JevCategoryAssistanceSelectedProvider>();
		services.AddScoped<ICategoryAssistanceSelectedProvider>(provider =>
				provider.GetRequiredService<JevCategoryAssistanceSelectedProvider>());
		services.AddScoped<ICategoryAssistanceCapabilitySource>(provider =>
				provider.GetRequiredService<JevCategoryAssistanceSelectedProvider>());
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers: these clients own their single attempt.
		services.AddHttpClient<JevSuggestionProvider>()
	.RemoveAllResilienceHandlers()
	.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
	.RemoveAllLoggers();
		return services.AddHttpClient<IClassificationProviderConnection, JevConnection>()
			// An explicit user check is one bounded attempt, without inherited retries or circuits.
			.RemoveAllResilienceHandlers()
			.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
			.RemoveAllLoggers();
#pragma warning restore EXTEXP0001
	}
}
