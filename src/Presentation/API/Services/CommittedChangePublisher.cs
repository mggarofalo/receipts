using Application.Interfaces.Services;
using Application.Models.CommittedChanges;

namespace API.Services;

public sealed class CommittedChangePublisher(IEntityChangeNotifier notifier) : ICommittedChangePublisher
{
	public Task PublishAsync(CommittedEntityChange change)
	{
		if (change.EntityId is not Guid id)
		{
			return notifier.NotifyAllChanged(change.EntityType, change.ChangeType, change.SuppressToast);
		}

		return change.ChangeType switch
		{
			CommittedChangeType.Created => notifier.NotifyCreated(change.EntityType, id),
			CommittedChangeType.Updated => notifier.NotifyUpdated(change.EntityType, id),
			CommittedChangeType.Deleted => notifier.NotifyDeleted(change.EntityType, id),
			_ => throw new ArgumentOutOfRangeException(nameof(change), change.ChangeType, "Unknown committed change type."),
		};
	}
}
