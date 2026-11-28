using API.Services;
using Application.Models.CommittedChanges;
using Moq;

namespace Presentation.API.Tests.Services;

public class CommittedChangePublisherTests
{
	private readonly Mock<IEntityChangeNotifier> _notifier = new();

	[Theory]
	[InlineData(CommittedChangeType.Created)]
	[InlineData(CommittedChangeType.Updated)]
	[InlineData(CommittedChangeType.Deleted)]
	public async Task PublishAsync_EntityIdPresent_PreservesChangeKindAndIdentity(CommittedChangeType changeType)
	{
		Guid id = Guid.NewGuid();
		CommittedChangePublisher publisher = new(_notifier.Object);

		await publisher.PublishAsync(new(
			CommittedEntityType.NormalizedDescription,
			changeType,
			id));

		switch (changeType)
		{
			case CommittedChangeType.Created:
				_notifier.Verify(n => n.NotifyCreated(CommittedEntityType.NormalizedDescription, id), Times.Once);
				break;
			case CommittedChangeType.Updated:
				_notifier.Verify(n => n.NotifyUpdated(CommittedEntityType.NormalizedDescription, id), Times.Once);
				break;
			case CommittedChangeType.Deleted:
				_notifier.Verify(n => n.NotifyDeleted(CommittedEntityType.NormalizedDescription, id), Times.Once);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(changeType));
		}
		_notifier.VerifyNoOtherCalls();
	}

	[Theory]
	[InlineData(CommittedEntityType.Taxonomy, CommittedChangeType.Updated)]
	[InlineData(CommittedEntityType.YnabMapping, CommittedChangeType.Deleted)]
	[InlineData(CommittedEntityType.YnabSyncRecord, CommittedChangeType.Created)]
	public async Task PublishAsync_EntityIdAbsent_PublishesNeutralCollectionRepair(
		CommittedEntityType entityType,
		CommittedChangeType changeType)
	{
		CommittedChangePublisher publisher = new(_notifier.Object);

		await publisher.PublishAsync(new(entityType, changeType));

		_notifier.Verify(
			n => n.NotifyAllChanged(entityType, changeType, false),
			Times.Once);
		_notifier.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task PublishAsync_SilentBroadChange_PreservesSuppressionFlag()
	{
		CommittedChangePublisher publisher = new(_notifier.Object);

		await publisher.PublishAsync(new(
			CommittedEntityType.ItemEmbedding,
			CommittedChangeType.Updated,
			SuppressToast: true));

		_notifier.Verify(
			n => n.NotifyAllChanged(CommittedEntityType.ItemEmbedding, CommittedChangeType.Updated, true),
			Times.Once);
		_notifier.VerifyNoOtherCalls();
	}
}
