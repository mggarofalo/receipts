namespace Application.Interfaces;

/// <summary>Reports whether the application database accepts connections.</summary>
public interface IDatabaseHealthProbe
{
	Task<bool> CanConnectAsync(CancellationToken cancellationToken);
}
