using Application.Normalization;
using FluentAssertions;
using Infrastructure.Entities.Audit;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Infrastructure.IntegrationTests.Services;

public sealed partial class NormalizationCatalogTests
{
	[Fact]
	public async Task OperationState_DatabaseRejectsANameOutsideTheLifecycle()
	{
		// RECEIPTS-1168: the typed lifecycle guards the application; the check constraint guards every other writer.
		await ResetAsync();
		var target = await CanonicalAsync("Beef franks");
		await ItemsAsync(Source, 1);
		var preview = await Service().PreviewAsync(Actor, Request(target), CancellationToken.None);

		await using var context = fixture.CreateDbContext();
		Func<Task> update = () => context.Database.ExecuteSqlInterpolatedAsync(
			$"""UPDATE matching."NormalizationCatalogOperations" SET "State" = 'applied' WHERE "Id" = {preview.Id}""");

		PostgresException violation = (await update.Should().ThrowAsync<PostgresException>()).Which;
		violation.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
		violation.ConstraintName.Should().Be("CK_NormalizationCatalogOperation_State");
		(await Service().GetOperationAsync(Actor, preview.Id, CancellationToken.None))!.State.Should().Be("preview");
	}

	[Fact]
	public async Task OperationState_StaleWriterCannotOverwriteANewerTransition()
	{
		await ResetAsync();
		var target = await CanonicalAsync("Beef franks");
		await ItemsAsync(Source, 1);
		var preview = await Service().PreviewAsync(Actor, Request(target), CancellationToken.None);

		await using var first = fixture.CreateDbContext();
		await using var second = fixture.CreateDbContext();
		var firstRow = await first.NormalizationCatalogOperations.SingleAsync(x => x.Id == preview.Id);
		var staleRow = await second.NormalizationCatalogOperations.SingleAsync(x => x.Id == preview.Id);

		firstRow.Transition(CatalogOperationEvent.Cancel);
		await first.SaveChangesAsync();
		staleRow.Transition(CatalogOperationEvent.Approve);
		Func<Task> staleSave = () => second.SaveChangesAsync();

		await staleSave.Should().ThrowAsync<DbUpdateConcurrencyException>();
		await using var verify = fixture.CreateDbContext();
		var stored = await verify.NormalizationCatalogOperations.AsNoTracking().SingleAsync(x => x.Id == preview.Id);
		stored.State.Should().Be(CatalogOperationState.Cancelled);
		stored.Revision.Should().Be(firstRow.Revision);
	}

	[Fact]
	public async Task OperationState_AuditLogRecordsWireNamesWithoutJsonQuotes()
	{
		// RECEIPTS-1168: State is an enum now; the automatic audit must keep storing the bare wire name, not "\"applying\"".
		await ResetAsync();
		var target = await CanonicalAsync("Beef franks");
		await ItemsAsync(Source, 1);
		var preview = await Service().PreviewAsync(Actor, Request(target), CancellationToken.None);
		await Service().ApproveAsync(Actor, preview.Id, preview.Revision, CancellationToken.None);

		await using var read = fixture.CreateDbContext();
		List<AuditLogEntity> audits = await read.AuditLogs.AsNoTracking()
			.Where(row => row.EntityType == "NormalizationCatalogOperation" && row.EntityId == preview.Id.ToString())
			.ToListAsync();
		audits.Single(row => row.Action == AuditAction.Create).GetChanges()
			.Should().ContainSingle(change => change.FieldName == "State")
			.Which.NewValue.Should().Be("preview");
		List<FieldChange> stateChanges = [.. audits.Where(row => row.Action == AuditAction.Update)
			.SelectMany(row => row.GetChanges())
			.Where(change => change.FieldName == "State")];
		stateChanges.Should().Contain(change => change.OldValue == "preview" && change.NewValue == "applying");
		stateChanges.Should().OnlyContain(change => !change.OldValue!.Contains('"') && !change.NewValue!.Contains('"'));
	}
}
