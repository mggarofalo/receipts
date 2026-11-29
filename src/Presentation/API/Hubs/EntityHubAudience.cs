using API.Authentication;

namespace API.Hubs;

/// <summary>
/// Re-checks every open hub connection against its user's live state before a broadcast.
/// A WebSocket authenticates once, when it opens, so the per-request security-stamp check
/// (<see cref="JwtSecurityStampValidator"/>) never runs again for it. Without this, a user who is
/// disabled, has their roles changed or has their password reset would keep receiving change
/// notifications until the token expired. Each user is checked once per broadcast, with the same
/// rule the HTTP pipeline uses. A connection that fails is closed and gets nothing (RECEIPTS-1181).
/// </summary>
public sealed class EntityHubAudience(
	EntityHubConnections connections,
	IServiceScopeFactory scopeFactory,
	ILogger<EntityHubAudience> logger) : IEntityHubAudience
{
	public async Task<IReadOnlyList<string>> AuthorizedConnectionIdsAsync(CancellationToken cancellationToken = default)
	{
		IReadOnlyCollection<EntityHubConnection> open = connections.Snapshot();
		if (open.Count == 0)
		{
			return [];
		}

		IReadOnlyDictionary<(string? UserId, string? Stamp), SecurityStampRevalidationResult> verdicts =
			await JwtSecurityStampValidator.EvaluateManyAsync(
				scopeFactory,
				open.Select(connection => (connection.UserId, connection.SecurityStamp)),
				cancellationToken);

		List<string> authorized = new(open.Count);
		foreach (EntityHubConnection connection in open)
		{
			SecurityStampRevalidationResult verdict = verdicts[(connection.UserId, connection.SecurityStamp)];
			if (verdict.IsValid)
			{
				authorized.Add(connection.ConnectionId);
				continue;
			}

			logger.LogInformation(
				"Closing entity hub connection {ConnectionId} for user {UserId}: {Reason}",
				connection.ConnectionId,
				connection.UserId,
				verdict.FailureReason);
			connections.Remove(connection.ConnectionId);
			connection.Abort();
		}

		return authorized;
	}
}
