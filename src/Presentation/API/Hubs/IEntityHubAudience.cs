namespace API.Hubs;

/// <summary>
/// Decides which open hub connections may receive an entity-change broadcast right now.
/// </summary>
public interface IEntityHubAudience
{
	/// <summary>
	/// The connection ids that are still authorized. A connection whose session has been revoked
	/// is closed and left out.
	/// </summary>
	Task<IReadOnlyList<string>> AuthorizedConnectionIdsAsync(CancellationToken cancellationToken = default);
}
