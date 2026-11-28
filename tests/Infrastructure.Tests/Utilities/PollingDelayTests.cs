using FluentAssertions;
using Infrastructure.Utilities;
using Microsoft.Extensions.Time.Testing;

namespace Infrastructure.Tests.Utilities;

public class PollingDelayTests
{
	[Fact]
	public async Task WaitAsync_CompletesWithTrue_OnlyOnceTheClockHasAdvancedTheWholeDelay()
	{
		// Arrange
		FakeTimeProvider clock = new();
		using CancellationTokenSource stopping = new();

		// Act
		Task<bool> wait = PollingDelay.WaitAsync(clock, TimeSpan.FromSeconds(30), stopping.Token);
		clock.Advance(TimeSpan.FromSeconds(29));
		bool completedEarly = wait.IsCompleted;
		clock.Advance(TimeSpan.FromSeconds(1));

		// Assert
		completedEarly.Should().BeFalse();
		(await wait).Should().BeTrue();
	}

	[Fact]
	public async Task WaitAsync_ReturnsFalse_WhenStoppedDuringTheWait()
	{
		// Arrange
		FakeTimeProvider clock = new();
		using CancellationTokenSource stopping = new();
		Task<bool> wait = PollingDelay.WaitAsync(clock, TimeSpan.FromHours(1), stopping.Token);

		// Act
		await stopping.CancelAsync();

		// Assert
		(await wait).Should().BeFalse();
	}

	[Fact]
	public async Task WaitAsync_ReturnsFalse_WhenAlreadyStopped()
	{
		// Arrange
		using CancellationTokenSource stopping = new();
		await stopping.CancelAsync();

		// Act
		bool waited = await PollingDelay.WaitAsync(new FakeTimeProvider(), TimeSpan.FromSeconds(5), stopping.Token);

		// Assert
		waited.Should().BeFalse();
	}
}
