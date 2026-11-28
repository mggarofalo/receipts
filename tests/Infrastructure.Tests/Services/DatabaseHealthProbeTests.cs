using Application.Interfaces;
using FluentAssertions;
using Infrastructure.Services;
using Infrastructure.Tests.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Infrastructure.Tests.Services;

public class DatabaseHealthProbeTests
{
	[Fact]
	public async Task CanConnectAsync_ReportsTheDatabaseConnection()
	{
		// Arrange
		DatabaseHealthProbe probe = new(DbContextHelpers.CreateInMemoryContextFactory());

		// Act
		bool canConnect = await probe.CanConnectAsync(CancellationToken.None);

		// Assert
		canConnect.Should().BeTrue();
	}

	[Fact]
	public void RegisterInfrastructureServices_RegistersTheProbe()
	{
		// Arrange
		ServiceCollection services = new();
		services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);

		// Act
		services.RegisterInfrastructureServices(new ConfigurationBuilder().Build());

		// Assert
		services.BuildServiceProvider().GetRequiredService<IDatabaseHealthProbe>().Should().BeOfType<DatabaseHealthProbe>();
	}
}
