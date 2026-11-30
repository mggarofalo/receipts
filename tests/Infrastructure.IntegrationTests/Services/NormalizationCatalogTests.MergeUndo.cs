using Application.Interfaces.Services;
using Application.Normalization;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.IntegrationTests.Services;

public sealed partial class NormalizationCatalogTests
{
	private const string MergedDuringUndoDetail =
		"The target was merged while this undo was running. Purchases the undo had not reached now belong to the surviving identity; review them there.";

	[Theory]
	[InlineData("undoing")]
	[InlineData("undo_paused")]
	public async Task CanonicalMergeDuringUndo_CancelsTheUndoLikeEveryOtherNonTerminalOperation(string undoState)
	{
		// RECEIPTS-1163: merge cancelled preview/applying/paused history but left an undo of the
		// merged target running, while a backup restore fences all five non-terminal states.
		var merged = await MergeDuringUndoAsync(undoState);
		var service = merged.Service;

		var cancelled = (await service.GetOperationAsync(Actor, merged.Operation.Id, CancellationToken.None))!;
		cancelled.State.Should().Be("cancelled");
		cancelled.ErrorCode.Should().Be("target_changed");
		cancelled.ErrorDetail.Should().Be(MergedDuringUndoDetail);
		cancelled.Revision.Should().NotBe(merged.Operation.Revision);
		Func<Task> staleResume = () => service.ResumeAsync(Actor, merged.Operation.Id, CancellationToken.None);
		(await staleResume.Should().ThrowAsync<Application.Normalization.NormalizationCatalogException>()).Which.Status.Should().Be(409);
		var rows = await ReadAsync(merged.Ids);
		rows.Should().NotContain(x => x.NormalizedDescriptionId == merged.Original.Id);
		rows.Count(x => x.NormalizedDescriptionId == null).Should().Be(100, "the undo chunk committed before the merge stays undone");
		rows.Count(x => x.NormalizedDescriptionId == merged.Survivor.Id).Should().Be(105, "the merge relinks what the undo had not reached");
	}

	[Fact]
	public async Task CanonicalMergeDuringUndo_RetriedUndoConflictsRatherThanRevertingTheSurvivor()
	{
		var merged = await MergeDuringUndoAsync("undoing");
		var service = merged.Service;
		var cancelled = (await service.GetOperationAsync(Actor, merged.Operation.Id, CancellationToken.None))!;

		var retried = await service.UndoAsync(Actor, cancelled.Id, cancelled.Revision, CancellationToken.None);
		while (retried.State == "undoing") { retried = await service.ResumeAsync(Actor, retried.Id, CancellationToken.None); }

		retried.State.Should().Be("undone");
		await using (var verify = fixture.CreateDbContext())
		{
			var members = await verify.NormalizationCatalogMembers.AsNoTracking().Where(x => x.OperationId == cancelled.Id).ToListAsync();
			members.Count(x => x.State == "undone").Should().Be(100, "the first undo chunk committed before the merge");
			members.Count(x => x.State == "conflicted").Should().Be(105, "the merge rewrote the purchases the first undo had not reached");
		}
		var rows = await ReadAsync(merged.Ids);
		rows.Count(x => x.NormalizedDescriptionId == merged.Survivor.Id).Should().Be(105, "a retried undo must not pull merged purchases off the survivor");
		rows.Count(x => x.NormalizedDescriptionId == null).Should().Be(100);
	}

	private async Task<MergedUndo> MergeDuringUndoAsync(string undoState)
	{
		await ResetAsync();
		var original = await CanonicalAsync("Original beef franks");
		var survivor = await CanonicalAsync("Surviving beef franks");
		var ids = await ItemsAsync(Source, 205);
		var service = Service();
		var preview = await service.PreviewAsync(Actor, Request(original), CancellationToken.None);
		var operation = await service.ApproveAsync(Actor, preview.Id, preview.Revision, CancellationToken.None);
		while (operation.State == "applying") { operation = await service.ResumeAsync(Actor, operation.Id, CancellationToken.None); }
		operation.State.Should().Be("completed");
		operation = await service.UndoAsync(Actor, operation.Id, operation.Revision, CancellationToken.None);
		operation.State.Should().Be("undoing", "one undo chunk leaves applied members behind");
		if (undoState == "undo_paused")
		{
			await using var pause = fixture.CreateDbContext();
			var row = await pause.NormalizationCatalogOperations.SingleAsync(x => x.Id == operation.Id);
			row.Transition(CatalogOperationEvent.ProcessingFailed);
			await pause.SaveChangesAsync();
		}

		using (var provider = OfflineProvider())
		{
			await provider.GetRequiredService<INormalizedDescriptionService>().MergeAsync(survivor.Id, original.Id, CancellationToken.None);
		}
		return new(service, operation, ids, original, survivor);
	}

	private sealed record MergedUndo(NormalizationCatalogService Service, NormalizationCatalogOperation Operation, Guid[] Ids,
		NormalizedDescriptionEntity Original, NormalizedDescriptionEntity Survivor);
}
