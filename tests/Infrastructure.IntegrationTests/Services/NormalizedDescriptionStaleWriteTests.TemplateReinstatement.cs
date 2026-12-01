using Application.Models.NormalizedDescriptions;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Audit;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.IntegrationTests.Services;

public partial class NormalizedDescriptionStaleWriteTests
{
	// A template naming a row and a reviewer rejecting it are two decisions about the same row. Each
	// takes the write gate and the row lock before reading the status, so one always sees the other's
	// committed result instead of deciding from the status both started with.
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ConcurrentTemplateReinstatementAndRejection_ApplyInCommitOrder(bool rejectionWins)
	{
		Seed seed = await SeedAsync();
		TargetAcquiredGate winnerGate = new();
		TargetAttempt loserAttempt = new();
		NormalizedDescriptionService reviewer = CanonicalService(Options(rejectionWins ? winnerGate : loserAttempt));
		NormalizedDescriptionService templates = CanonicalService(Options(rejectionWins ? loserAttempt : winnerGate));
		Task<NormalizedDescriptionStatusChange>? rejection = null;
		Task<NormalizedDescription>? reinstatement = null;
		try
		{
			if (rejectionWins)
			{
				rejection = reviewer.UpdateStatusAsync(seed.Milk, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
			}
			else
			{
				reinstatement = templates.GetOrCreateForTemplateAsync("Milk", CancellationToken.None);
			}

			await winnerGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
			if (rejectionWins)
			{
				reinstatement = templates.GetOrCreateForTemplateAsync("Milk", CancellationToken.None);
			}
			else
			{
				rejection = reviewer.UpdateStatusAsync(seed.Milk, NormalizedDescriptionStatus.Active, NormalizedDescriptionStatus.Rejected, CancellationToken.None);
			}

			int pid = await loserAttempt.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
			await WaitForPostgresLockAsync(pid);
		}
		finally { winnerGate.Release.TrySetResult(); }
		await Task.WhenAll(rejection!, reinstatement!).WaitAsync(TimeSpan.FromSeconds(15));

		(await rejection!).Outcome.Should().Be(NormalizedDescriptionStatusChangeOutcome.Changed);
		NormalizedDescription named = await reinstatement!;
		named.Id.Should().Be(seed.Milk);
		await using ApplicationDbContext verify = fixture.CreateDbContext();
		NormalizedDescriptionStatus final = (await verify.NormalizedDescriptions.SingleAsync(row => row.Id == seed.Milk)).Status;
		string milk = seed.Milk.ToString();
		List<AuditLogEntity> audits = await verify.AuditLogs.Where(audit => audit.EntityType == "NormalizedDescription" && audit.EntityId == milk).ToListAsync();
		bool reinstated = audits.Any(audit => audit.GetChanges().Any(change => change.FieldName == "operation" && change.NewValue == "ReinstateForTemplate"));
		if (rejectionWins)
		{
			// The template saw the tombstone the reviewer committed, and its later declaration won.
			named.Status.Should().Be(NormalizedDescriptionStatus.Active);
			final.Should().Be(NormalizedDescriptionStatus.Active);
			reinstated.Should().BeTrue();
		}
		else
		{
			// The template found a live row and changed nothing; the reviewer's rejection came after.
			named.Status.Should().Be(NormalizedDescriptionStatus.Active);
			final.Should().Be(NormalizedDescriptionStatus.Rejected);
			reinstated.Should().BeFalse();
		}
	}
}
