namespace Common;

public static class ConfigurationVariables
{
	public const string PostgresHost = "POSTGRES_HOST";
	public const string PostgresPort = "POSTGRES_PORT";
	public const string PostgresUser = "POSTGRES_USER";
	public const string PostgresPassword = "POSTGRES_PASSWORD";
	public const string PostgresDb = "POSTGRES_DB";

	// Aspire-injected connection string name (set via WithReference(db) in AppHost)
	public const string AspireConnectionStringName = "receiptsdb";

	public const string JwtKey = "Jwt:Key";
	public const string JwtIssuer = "Jwt:Issuer";
	public const string JwtAudience = "Jwt:Audience";

	public const string AdminSeedEmail = "AdminSeed:Email";
	public const string AdminSeedPassword = "AdminSeed:Password";
	public const string AdminSeedFirstName = "AdminSeed:FirstName";
	public const string AdminSeedLastName = "AdminSeed:LastName";

	public const string YnabPat = "YNAB_PAT";

	/// <summary>Jev (Typesafe) category assistance.</summary>
	public const string JevEnabled = "Jev:Enabled";
	public const string TypesafeApiKey = "TYPESAFE_API_KEY";

	/// <summary>Sentry DSN for the API; <see cref="SentryDsn"/> is the shared fallback.</summary>
	public const string SentryBackendDsn = "SENTRY_BACKEND_DSN";
	public const string SentryDsn = "SENTRY_DSN";

	/// <summary>Set to <c>1</c> by scripts/generate-api-contract.cs to boot the API without runtime services.</summary>
	public const string ContractGeneration = "RECEIPTS_CONTRACT_GENERATION";

	/// <summary>DbSeeder: also seed sample data when <c>true</c>.</summary>
	public const string SampleDataEnabled = "SampleData:Enabled";

	/// <summary>EF Core design-time connection string (migrations tooling only).</summary>
	public const string PostgresConnectionString = "POSTGRES_CONNECTION_STRING";
}

