using API.Controllers;
using Application.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Presentation.API.Tests.Controllers;

/// <summary>
/// <c>GET /api/health</c> is the Docker HEALTHCHECK and the update/rollback scripts' probe, so
/// its status codes and bodies are pinned byte for byte.
/// </summary>
public class HealthControllerTests
{
	[Theory]
	[InlineData(true, StatusCodes.Status200OK, "{\"status\":\"Healthy\",\"database\":true}")]
	[InlineData(false, StatusCodes.Status503ServiceUnavailable, "{\"status\":\"Unhealthy\",\"database\":false}")]
	public async Task Get_ReportsTheDatabaseProbe(bool canConnect, int status, string body)
	{
		// Arrange
		Mock<IDatabaseHealthProbe> probe = new();
		probe.Setup(p => p.CanConnectAsync(It.IsAny<CancellationToken>())).ReturnsAsync(canConnect);
		HealthController controller = new();

		// Act
		IResult result = await controller.Get(probe.Object, CancellationToken.None);
		(int actualStatus, string actualBody) = await ExecuteAsync(result);

		// Assert
		actualStatus.Should().Be(status);
		actualBody.Should().Be(body);
	}

	private static async Task<(int Status, string Body)> ExecuteAsync(IResult result)
	{
		DefaultHttpContext context = new()
		{
			RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
			Response = { Body = new MemoryStream() },
		};
		await result.ExecuteAsync(context);
		context.Response.Body.Position = 0;
		using StreamReader reader = new(context.Response.Body);
		return (context.Response.StatusCode, await reader.ReadToEndAsync());
	}
}
