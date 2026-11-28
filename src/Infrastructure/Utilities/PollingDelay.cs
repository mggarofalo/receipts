namespace Infrastructure.Utilities;

/// <summary>The pause between a background worker's passes, measured on its clock.</summary>
internal static class PollingDelay
{
	/// <summary>
	/// Waits <paramref name="delay"/> on <paramref name="clock"/>. Returns <c>false</c> instead
	/// of throwing when <paramref name="stoppingToken"/> is cancelled, so a worker loop reads
	/// <c>if (!await PollingDelay.WaitAsync(clock, delay, stoppingToken)) { break; }</c>.
	/// </summary>
	internal static async Task<bool> WaitAsync(TimeProvider clock, TimeSpan delay, CancellationToken stoppingToken)
	{
		try
		{
			await Task.Delay(delay, clock, stoppingToken);
			return true;
		}
		catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
		{
			return false;
		}
	}
}
