using Application.Classification;
using Infrastructure.Jev;
using Infrastructure.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

/// <summary>Sequential, bounded polling of post-consent save observations, then of strong matches to write.</summary>
public sealed class CategoryAssistanceWorker(
		IServiceScopeFactory scopes,
		IOptionsMonitor<JevOptions> options,
		ILogger<CategoryAssistanceWorker> logger,
		TimeProvider clock) : BackgroundService
{
	private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await RunOnceAsync(stoppingToken);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
			catch (Exception exception)
			{
				logger.LogWarning("Category assistance polling deferred ({ExceptionType})",
						exception.GetType().Name);
			}

			if (!await PollingDelay.WaitAsync(clock, PollInterval, stoppingToken)) { break; }
		}
	}

	/// <summary>One bounded pass. No history scan or provider call follows absent consent/configuration.</summary>
	/// <remarks>
	/// The connection binding is reconciled whenever the transport is configured, consent or not.
	/// Reconciliation is database-local, and it is the only thing that clears a parked
	/// <c>Changing</c> fence such as the one a backup restore leaves while it disables consent.
	/// </remarks>
	public async Task<bool> RunOnceAsync(CancellationToken ct = default)
	{
		JevOptions current = options.CurrentValue;
		if (!current.Enabled || string.IsNullOrWhiteSpace(current.ApiKey))
		{
			return false;
		}

		await using AsyncServiceScope scope = scopes.CreateAsyncScope();
		await scope.ServiceProvider.GetRequiredService<ICategoryAssistanceConnectionReconciler>()
				.ReconcileAsync(JevCategoryAssistanceSelectedProvider.ConfigurationFor(current.ApiKey), ct);
		var settings = await scope.ServiceProvider.GetRequiredService<ICategoryAssistanceSettingsStore>()
				.GetAsync(ct);
		if (!settings.Enabled || settings.Provider != "jev" || settings.Model != CategorySuggestionPolicy.Model)
		{
			return false;
		}

		bool dispatched = await scope.ServiceProvider.GetRequiredService<CategoryAssistanceDispatcher>()
				.DispatchOneAsync(ct);
		bool applied = await scope.ServiceProvider.GetRequiredService<CategoryAssistanceAutoWriter>()
				.ApplyNextAsync(ct);
		return dispatched || applied;
	}
}
