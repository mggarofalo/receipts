using Application.Interfaces;
using Application.Interfaces.Services;
using Common;
using Infrastructure.Entities;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Mapping;
using Infrastructure.Repositories;
using Infrastructure.Ynab;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Npgsql;
using Polly;

namespace Infrastructure.Services;

public static class InfrastructureService
{
	public static bool IsDatabaseConfigured(IConfiguration configuration)
	{
		// Aspire-injected connection string takes precedence
		if (!string.IsNullOrEmpty(configuration[$"ConnectionStrings:{ConfigurationVariables.AspireConnectionStringName}"]))
		{
			return true;
		}

		// Fall back to individual POSTGRES_* environment variables (non-Aspire deployments)
		return !string.IsNullOrEmpty(configuration[ConfigurationVariables.PostgresHost])
			&& !string.IsNullOrEmpty(configuration[ConfigurationVariables.PostgresPort])
			&& !string.IsNullOrEmpty(configuration[ConfigurationVariables.PostgresUser])
			&& !string.IsNullOrEmpty(configuration[ConfigurationVariables.PostgresPassword])
			&& !string.IsNullOrEmpty(configuration[ConfigurationVariables.PostgresDb]);
	}

	public static string GetConnectionString(IConfiguration configuration)
	{
		// Aspire-injected connection string (set by WithReference(db) in AppHost)
		string? aspireConnectionString = configuration[$"ConnectionStrings:{ConfigurationVariables.AspireConnectionStringName}"];
		if (!string.IsNullOrEmpty(aspireConnectionString))
		{
			return aspireConnectionString;
		}

		// Build from individual POSTGRES_* environment variables
		Npgsql.NpgsqlConnectionStringBuilder builder = new()
		{
			Host = configuration[ConfigurationVariables.PostgresHost]!,
			Port = int.Parse(configuration[ConfigurationVariables.PostgresPort]!),
			Username = configuration[ConfigurationVariables.PostgresUser]!,
			Password = configuration[ConfigurationVariables.PostgresPassword]!,
			Database = configuration[ConfigurationVariables.PostgresDb]!
		};

		return builder.ConnectionString;
	}

	public static IServiceCollection RegisterInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
	{
		if (IsDatabaseConfigured(configuration))
		{
			services.AddSingleton<NpgsqlDataSource>(sp =>
			{
				NpgsqlDataSourceBuilder dataSourceBuilder = new(GetConnectionString(configuration));
				dataSourceBuilder.UseVector();
				return dataSourceBuilder.Build();
			});

			services.AddDbContextFactory<ApplicationDbContext>((sp, options) =>
			{
				NpgsqlDataSource dataSource = sp.GetRequiredService<NpgsqlDataSource>();
				options.UseNpgsql(dataSource, b =>
				{
					string? assemblyName = typeof(ApplicationDbContext).Assembly.FullName;
					b.MigrationsAssembly(assemblyName);
					b.UseVector();
					b.UsePublicMigrationsHistory();
				});
				options.ConfigureWarnings(w => w.Log(
					(RelationalEventId.PendingModelChangesWarning, LogLevel.Warning)));
			});
		}
		else
		{
			services.AddDbContextFactory<ApplicationDbContext>(options =>
			{
				options.UseNpgsql(b => b.UsePublicMigrationsHistory());
				options.ConfigureWarnings(w => w.Log(
					(RelationalEventId.PendingModelChangesWarning, LogLevel.Warning)));
			});
		}

		// Fallback ICurrentUserAccessor for when no HTTP context is available (tests, background services).
		// The API layer registers the real implementation (also a singleton) before this, so TryAdd is a
		// no-op in production. Registered as a SINGLETON (RECEIPTS-753) so the singleton IDbContextFactory
		// can resolve it from the root provider without a captive-dependency violation. NullCurrentUserAccessor
		// is stateless, and the real CurrentUserAccessor reads IHttpContextAccessor lazily on each property
		// access, so a singleton lifetime still observes the current request correctly.
		services.TryAddSingleton<ICurrentUserAccessor, NullCurrentUserAccessor>();
		// Long-running hosts replace this with a transport adapter before infrastructure is
		// registered. CLI tools and isolated harnesses have no connected clients to repair.
		services.TryAddSingleton<ICommittedChangePublisher, NullCommittedChangePublisher>();
		// The API registers the entity hub's registry first; hosts without one have no sockets to close.
		services.TryAddSingleton<ILiveConnectionRevoker, NullLiveConnectionRevoker>();
		services.AddSingleton<Application.Interfaces.IDatabaseHealthProbe, DatabaseHealthProbe>();

		services
			.AddIdentityCore<ApplicationUser>(options =>
			{
				// Account-lockout policy (RECEIPTS auth-hardening). AllowedForNewUsers makes CreateAsync
				// stamp LockoutEnabled=true so the failed-login counter can actually engage; the login
				// endpoint increments it via AccessFailedAsync and locks the account for the timespan
				// below once MaxFailedAccessAttempts consecutive failures are reached.
				options.Lockout.AllowedForNewUsers = true;
				options.Lockout.MaxFailedAccessAttempts = 5;
				options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
			})
			.AddRoles<IdentityRole>()
			.AddEntityFrameworkStores<ApplicationDbContext>();

		// Identity's EF stores resolve ApplicationDbContext as a scoped service. Route that scoped context
		// through the factory so it is built via the same 3-param constructor path as every repository
		// (ICurrentUserAccessor + IDescriptionChangeSignal injected). The factory now carries the
		// [ActivatorUtilitiesConstructor] on the 3-param ctor and both dependencies are singletons, so this
		// is correct and has no captive dependency. AddEntityFrameworkStores also registers a scoped context,
		// so this MUST come after it to win (RECEIPTS-753).
		services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext());

		services
			.AddScoped<IReceiptService, ReceiptService>()
			.AddScoped<IAccountService, AccountService>()
			.AddScoped<IAccountMergeService, AccountMergeService>()
			.AddScoped<ICardService, CardService>()
			.AddScoped<ICategoryService, CategoryService>()
			.AddScoped<ISubcategoryService, SubcategoryService>()
			.AddScoped<ITransactionService, TransactionService>()
			.AddScoped<IAdjustmentService, AdjustmentService>()
			.AddScoped<IReceiptItemService, ReceiptItemService>()
			.AddScoped<ICompleteReceiptWriter, CompleteReceiptWriter>()
			.AddScoped<Application.Normalization.IReceiptNormalizationPreview, ReceiptNormalizationPreviewService>()
			.AddScoped<Application.Normalization.IReceiptNormalizationCandidates, ReceiptNormalizationCandidatesService>()
			.AddScoped<IBackupImportService, BackupImportService>()
			.AddScoped<IItemTemplateService, ItemTemplateService>()
			.AddScoped<IItemTemplateSimilarityService, ItemTemplateSimilarityService>()
			.AddScoped<IItemTemplateHistoryCandidateService, ItemTemplateHistoryCandidateService>()
			.AddScoped<INormalizedDescriptionService, NormalizedDescriptionService>()
			.AddScoped<IPendingNamePromotionService, PendingNamePromotionService>()
			.AddScoped<IReceiptRepository, ReceiptRepository>()
			.AddScoped<IReceiptListReader, ReceiptRepository>()
			.AddScoped<IAccountRepository, AccountRepository>()
			.AddScoped<ICardRepository, CardRepository>()
			.AddScoped<ICategoryRepository, CategoryRepository>()
			.AddScoped<ISubcategoryRepository, SubcategoryRepository>()
			.AddScoped<ITransactionRepository, TransactionRepository>()
			.AddScoped<IAdjustmentRepository, AdjustmentRepository>()
			.AddScoped<IReceiptItemRepository, ReceiptItemRepository>()
			.AddScoped<IItemTemplateRepository, ItemTemplateRepository>()
			.AddScoped<IDatabaseMigratorService, DatabaseMigratorService>()
			.AddScoped<ITokenService, TokenService>()
			.AddScoped<IApiKeyService, ApiKeyService>()
			.AddScoped<IAuditService, AuditService>()
			.AddScoped<IAuthAuditService, AuthAuditService>()
			.AddScoped<IUserService, UserService>()
			.AddScoped<IRoleManagementService, RoleManagementService>()
			.AddScoped<ITrashService, TrashService>()
			.AddScoped<IDashboardService, DashboardService>()
			.AddScoped<IReportService, ReportService>()
			.AddScoped<IPurchaseSearchReader, PurchaseSearchReader>()
			.AddScoped<IDuplicateReportReader, DuplicateReportReader>()
			.AddScoped<IDuplicateAcceptanceStore, DuplicateAcceptanceStore>()
			.AddScoped<IBackupService, BackupService>()
			.AddScoped<IYnabSyncRecordRepository, YnabSyncRecordRepository>()
			.AddScoped<IYnabBudgetSelectionRepository, YnabBudgetSelectionRepository>()
			.AddScoped<IYnabAccountMappingRepository, YnabAccountMappingRepository>()
			.AddScoped<IYnabBudgetSelectionService, YnabBudgetSelectionService>()
			.AddScoped<IYnabSyncRecordService, YnabSyncRecordService>()
			.AddScoped<IYnabAccountMappingService, YnabAccountMappingService>()
			.AddScoped<IYnabEnvelopeMappingService, YnabEnvelopeMappingService>()
			.AddScoped<IEnvelopeService, EnvelopeService>()
			.AddScoped<IOccasionService, OccasionService>()
			.AddScoped<IItemTypeEnvelopeDefaultService, ItemTypeEnvelopeDefaultService>()
			.AddScoped<IBudgetChoiceService, BudgetChoiceService>()
			.AddScoped<IYnabMemoSyncService, YnabMemoSyncService>()
			.AddScoped<IYnabResponseContext, YnabResponseContext>();

		// Append-only YNAB sync-event log (RECEIPTS-737).
		services.AddScoped<IYnabSyncEventService>(sp => new YnabSyncEventService(
			sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(),
			sp.GetRequiredService<ICurrentUserAccessor>(),
			sp.GetRequiredService<TimeProvider>(),
			sp.GetRequiredService<ICommittedChangePublisher>()));

		services.AddMemoryCache();

		// Deliberately not bound to configuration: no YNAB setting is documented for deployments,
		// and binding would newly let configuration redirect BaseUrl or change the rate limits.
		YnabClientOptions ynabOptions = new();
		services.AddSingleton(ynabOptions);
		services.AddSingleton<IYnabRateLimitTracker>(sp =>
			new YnabRateLimitTracker(
				sp.GetRequiredService<YnabClientOptions>(),
				sp.GetRequiredService<TimeProvider>()));
		services.AddHttpClient<IYnabApiClient, YnabApiClient>(client =>
		{
			client.BaseAddress = new Uri(ynabOptions.BaseUrl.TrimEnd('/') + "/");
		})
		.AddResilienceHandler("ynab", builder =>
		{
			HttpRetryStrategyOptions retryOptions = new()
			{
				MaxRetryAttempts = 3,
				BackoffType = DelayBackoffType.Exponential,
				UseJitter = true,
				ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
				.Handle<HttpRequestException>()
				.HandleResult(r => r.StatusCode is System.Net.HttpStatusCode.TooManyRequests
					or System.Net.HttpStatusCode.ServiceUnavailable
					or System.Net.HttpStatusCode.GatewayTimeout),
				DelayGenerator = args =>
				{
					if (args.Outcome.Result?.Headers.RetryAfter?.Delta is TimeSpan delta)
					{
						return ValueTask.FromResult<TimeSpan?>(delta);
					}

					return ValueTask.FromResult<TimeSpan?>(null); // fall back to exponential backoff
				},
			};
			// Manual YNAB transactions have no remote idempotency key. Retrying a
			// POST after a lost response can create duplicate spending.
			retryOptions.DisableForUnsafeHttpMethods();
			builder.AddRetry(retryOptions);
			builder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
			{
				SamplingDuration = TimeSpan.FromSeconds(30),
				FailureRatio = 0.5,
				MinimumThroughput = 5,
				BreakDuration = TimeSpan.FromSeconds(60),
			});
		});

		// Singleton AI/ML services. The ONNX model is provisioned onto a volume at runtime
		// rather than shipped in the image (RECEIPTS-929), so this resolves whether or not
		// the model files are present yet — see OnnxEmbeddingService.IsConfigured.
		// Options here bind from the configuration this method is given (not DI's IConfiguration,
		// which BindConfiguration would read), so callers composing Infrastructure alone still bind.
		services.AddOptions<EmbeddingModelOptions>().Bind(configuration.GetSection(EmbeddingModelOptions.SectionName));
		services.AddSingleton<OnnxEmbeddingService>();
		services.AddSingleton<IEmbeddingService>(provider => provider.GetRequiredService<OnnxEmbeddingService>());
		services.AddSingleton<IEmbeddingModelRuntime>(provider => provider.GetRequiredService<OnnxEmbeddingService>());

		// TryAdd so callers (tests, specific deployments) can override with a FakeTimeProvider.
		// Registered here as well as in Application because the CLI tools compose Infrastructure alone.
		services.TryAddSingleton(TimeProvider.System);
		services.AddScoped<Application.Classification.ICategoryAssistanceSettingsStore, CategoryAssistanceSettingsStore>();
		services.AddScoped<OrganizationDiscoveryStore>();
		services.AddScoped<Application.Classification.IOrganizationDiscoveryReader>(sp => sp.GetRequiredService<OrganizationDiscoveryStore>());
		services.AddScoped<Application.Taxonomy.ITaxonomyService, TaxonomyService>();
		services.AddScoped<Application.Taxonomy.ICategoryMappingService, CategoryMappingService>();
		services.AddOptions<Application.Taxonomy.ClassificationOptions>().Bind(configuration.GetSection(Application.Taxonomy.ClassificationOptions.SectionName));
		services.AddScoped<Application.Taxonomy.IClassificationService, ClassificationService>();
		services.AddScoped<HistoricalReclassificationService>();
		services.AddScoped<Application.Taxonomy.IHistoricalOperationService>(provider => provider.GetRequiredService<HistoricalReclassificationService>());
		services.AddScoped<Application.Taxonomy.Restructure.IRestructurePlanService, RestructurePlanService>();
		services.AddScoped<Application.Taxonomy.IHistoricalGroupReader, HistoricalGroupReader>();
		services.AddScoped<Application.Classification.ICategoryAssistanceHistoricalRequestStore, CategoryAssistanceHistoricalRequestStore>();
		services.AddScoped<Application.Taxonomy.ILegacyTaxonomyMigrationService, LegacyTaxonomyMigrationService>();

		services.AddSingleton<IDescriptionChangeSignal, DescriptionChangeSignal>();

		services
			.AddSingleton<AccountMapper>()
			.AddSingleton<CardMapper>()
			.AddSingleton<CategoryMapper>()
			.AddSingleton<SubcategoryMapper>()
			.AddSingleton<ReceiptMapper>()
			.AddSingleton<ReceiptItemMapper>()
			.AddSingleton<TransactionMapper>()
			.AddSingleton<AdjustmentMapper>()
			.AddSingleton<ItemTemplateMapper>()
			.AddSingleton<NormalizedDescriptionMapper>();

		return services;
	}

	/// <summary>
	/// Registers the long-running background workers. Kept separate from
	/// <see cref="RegisterInfrastructureServices"/> so that short-lived CLI tools (DbSeeder,
	/// DbExporter) get the service graph without starting workers they have no use for —
	/// notably the embedding pipeline, which would otherwise load a 1.34 GB model during a
	/// migration or a seed run (RECEIPTS-929). Call this from long-running hosts only.
	/// </summary>
	public static IServiceCollection AddInfrastructureBackgroundServices(this IServiceCollection services)
	{
		// Long download with no natural retry semantics of its own; the service handles its
		// own backoff, so remove the inherited standard handler (its timeouts and circuit
		// breaker) and let the service manage the deadline.
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is the framework's opt-out.
		services.AddHttpClient(EmbeddingModelProvisioningService.HttpClientName, client =>
		{
			client.Timeout = Timeout.InfiniteTimeSpan;
		})
		.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

		services.AddHostedService<EmbeddingModelProvisioningService>();
		services.AddHostedService<EmbeddingModelWarmupService>();
		services.AddHostedService<EmbeddingGenerationService>();
		services.AddHostedService<AuthAuditCleanupService>();

		// Resolver for RECEIPTS-578 — scans unresolved ReceiptItems, groups by description,
		// and links each to a NormalizedDescription via NormalizedDescriptionService.
		services.AddHostedService<NormalizedDescriptionResolutionService>();

		return services;
	}
}
