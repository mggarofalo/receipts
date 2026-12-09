using System.Text.Json;
using Application.NormalizationAi;
using Infrastructure.Entities.NormalizationAi;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.NormalizationAi;

public sealed partial class NormalizationAiService
{
	public async Task RecoverExpiredAsync(CancellationToken cancellationToken)
	{
		await using ApplicationDbContext context = await contextFactory.CreateDbContextAsync(cancellationToken);
		await using NormalizationAiStoreLock lease = await NormalizationAiStoreLock.AcquireAsync(context, cancellationToken);
		DateTimeOffset now = timeProvider.GetUtcNow();
		foreach (NormalizationAiRunEntity run in await context.NormalizationAiRuns.Where(run => run.State == NormalizationAiRunState.Running && run.LeaseExpiresAt <= now).ToListAsync(cancellationToken))
		{ Finish(run, NormalizationAiRunState.Unknown, "unknown_outcome", "The worker stopped before a durable result. Usage may have occurred; retry only deliberately."); }
		// Flush the recovered states inside the lock so the retention query sees them as unknown in this pass.
		await context.SaveChangesAsync(cancellationToken);
		await ExpireUnacceptedAsync(context, cancellationToken);
		await context.SaveChangesAsync(cancellationToken);
		await lease.CommitAsync(cancellationToken);
	}

	private async Task ExpireUnacceptedAsync(ApplicationDbContext context, CancellationToken cancellationToken)
	{
		DateTimeOffset cutoff = NormalizationAiDecisionPolicy.UnacceptedRetentionCutoff(timeProvider.GetUtcNow(), Settings.UnacceptedRetentionDays);
		// Accepted provenance survives, but discarded/abstained siblings have no audit retention need.
		foreach (NormalizationAiRunEntity accepted in await context.NormalizationAiRuns.Include(run => run.Proposals)
			.Where(run => run.State == NormalizationAiRunState.Applied && run.CreatedAt < cutoff && run.Proposals.Any(proposal => proposal.State != NormalizationAiProposalState.Applied && proposal.State != NormalizationAiProposalState.Overridden))
			.ToListAsync(cancellationToken))
		{
			NormalizationAiProposalEntity[] discarded = accepted.Proposals.Where(proposal => !IsAccepted(proposal)).ToArray();
			context.NormalizationAiProposals.RemoveRange(discarded);
			foreach (NormalizationAiProposalEntity proposal in discarded) { accepted.Proposals.Remove(proposal); }
			accepted.Revision = Guid.NewGuid();
		}
		foreach (NormalizationAiRunEntity run in await context.NormalizationAiRuns.Include(run => run.Proposals)
			.Where(run => NormalizationAiDecisionPolicy.RetentionSweepStates.Contains(run.State) && run.CreatedAt < cutoff).ToListAsync(cancellationToken))
		{
			// Keep the non-payload request tombstone so a delayed retry of an old HTTP request
			// cannot incur usage again after its source text and candidates have been purged.
			var unaccepted = run.Proposals.Where(proposal => !IsAccepted(proposal)).ToArray();
			context.NormalizationAiProposals.RemoveRange(unaccepted);
			foreach (var proposal in unaccepted) { run.Proposals.Remove(proposal); }
			Finish(run, run.Proposals.Count > 0 ? NormalizationAiRunState.Applied : NormalizationAiRunState.Expired, "expired", "Unaccepted suggestions expired and their item payloads were removed. Accepted decision evidence was retained.");
		}
	}

	public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
	{
		if (!Settings.Enabled || string.IsNullOrWhiteSpace(Settings.OwnerUserId)) { return false; }
		await RecoverExpiredAsync(cancellationToken);
		NormalizationAiRunEntity? claimed;
		Guid claim = Guid.NewGuid();
		await using (ApplicationDbContext context = await contextFactory.CreateDbContextAsync(cancellationToken))
		await using (NormalizationAiStoreLock lease = await NormalizationAiStoreLock.AcquireAsync(context, cancellationToken))
		{
			// One bounded inference at a time per deployment/connection, even with API replicas.
			if (await context.NormalizationAiRuns.AnyAsync(run => run.State == NormalizationAiRunState.Running, cancellationToken)) { return false; }
			// A sign-in pause keeps queued runs; they start once it lifts or are fenced if it ends in a change.
			if ((await ConnectionAsync(context, cancellationToken)).Changing) { return false; }
			DateTimeOffset now = timeProvider.GetUtcNow();
			// NotBefore is a durable back-off after confirmed local contention.
			claimed = await context.NormalizationAiRuns.Include(run => run.Proposals)
				.Where(run => run.State == NormalizationAiRunState.Queued && (run.NotBefore == null || run.NotBefore <= now))
				.OrderBy(run => run.CreatedAt).FirstOrDefaultAsync(cancellationToken);
			if (claimed is null) { return false; }
			if (IsPerPurchase(claimed))
			{
				Finish(claimed, NormalizationAiRunState.Failed, "workflow_retired", WorkflowRetired().Message);
				await context.SaveChangesAsync(cancellationToken); await lease.CommitAsync(cancellationToken); return true;
			}
			if (claimed.PromptVersion != NormalizationCatalogAiPolicy.Version)
			{
				Finish(claimed, NormalizationAiRunState.Failed, "unsupported_protocol", "This saved request uses an unsupported protocol. Create a new request.");
				await context.SaveChangesAsync(cancellationToken); await lease.CommitAsync(cancellationToken); return true;
			}
			if (!await EnsureBoundAsync(context, await ConnectionAsync(context, cancellationToken), cancellationToken) || claimed.OwnerUserId != Settings.OwnerUserId || await ConnectionUnavailableAsync(context, claimed.ConnectionGeneration, cancellationToken)
				|| !await OwnerAuthorizedAsync(context, claimed.OwnerUserId, cancellationToken))
			{
				// A binding mismatch runs the fence in this context, which has already cancelled the tracked run.
				if (claimed.State == NormalizationAiRunState.Queued)
				{ Finish(claimed, NormalizationAiRunState.Cancelled, "connection_changed", "The connection owner or generation changed."); }
				await context.SaveChangesAsync(cancellationToken); await lease.CommitAsync(cancellationToken); return true;
			}
			if (await context.NormalizationAssistanceAttempts.AnyAsync(attempt => attempt.RunId == claimed.Id, cancellationToken))
			{
				bool stale = false;
				foreach (var proposal in claimed.Proposals)
				{
					if (!await context.ReceiptItems.AnyAsync(item => item.Id == proposal.ReceiptItemId && item.DeletedAt == null
						&& item.NormalizationRevision == proposal.SourceRevision && item.NormalizationReviewState == Domain.NormalizedDescriptions.NormalizationReviewState.NeedsReview, cancellationToken)
						|| !await context.Receipts.AnyAsync(receipt => receipt.Id == proposal.ReceiptId && receipt.DeletedAt == null && receipt.NormalizationRevision == proposal.SourceReceiptRevision, cancellationToken))
					{ stale = true; break; }
				}
				if (stale)
				{
					Finish(claimed, NormalizationAiRunState.Cancelled, "source_changed", "The saved purchase changed before suggestions started. Review the current source.");
					await context.SaveChangesAsync(cancellationToken); await lease.CommitAsync(cancellationToken); return true;
				}
			}
			claimed.Claim(claim, timeProvider.GetUtcNow() + Settings.LeaseDuration);
			await context.SaveChangesAsync(cancellationToken);
			await lease.CommitAsync(cancellationToken);
		}
		IReadOnlyList<NormalizationAiDecision>? decisions = null;
		ChatGptUsage? usage = null;
		NormalizationAiRunState outcome = NormalizationAiRunState.Ready;
		string? code = null;
		string? detail = null;
		Task<ChatGptInferenceResult>? inference = null;
		using CancellationTokenSource inferenceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		inferenceCancellation.CancelAfter(Settings.LeaseDuration);
		try
		{
			IReadOnlyList<NormalizationAiInput> inputs = Inputs(claimed);
			inference = runner.InferAsync(new(claimed.Model, NormalizationCatalogAiPolicy.Instructions,
				NormalizationCatalogAiPolicy.BuildPrompt(inputs), NormalizationCatalogAiPolicy.Schema), inferenceCancellation.Token);
			while (!inference.IsCompleted)
			{
				await Task.WhenAny(inference, Task.Delay(TimeSpan.FromMilliseconds(250), inferenceCancellation.Token));
				if (inference.IsCompleted) { break; }
				await using ApplicationDbContext polling = await contextFactory.CreateDbContextAsync(inferenceCancellation.Token);
				bool active = await polling.NormalizationAiRuns.AsNoTracking().AnyAsync(run => run.Id == claimed.Id && run.State == NormalizationAiRunState.Running && run.ClaimToken == claim, inferenceCancellation.Token);
				if (!active || claimed.OwnerUserId != Settings.OwnerUserId || await ConnectionUnavailableAsync(polling, claimed.ConnectionGeneration, inferenceCancellation.Token)) { inferenceCancellation.Cancel(); break; }
			}
			ChatGptInferenceResult response = await inference;
			usage = response.Usage;
			decisions = NormalizationCatalogAiPolicy.Validate(response.Text, inputs);
		}
		catch (NormalizationAiException exception) { outcome = NormalizationAiRunState.Failed; code = exception.Code; detail = exception.Message; }
		catch (ChatGptRunnerException exception)
		{
			if (!exception.RequestMayHaveStarted)
			{
				bool busy = exception.Code == "busy";
				bool retry = busy && timeProvider.GetUtcNow() < claimed.CreatedAt + TimeSpan.FromMinutes(5);
				outcome = retry ? NormalizationAiRunState.Queued : NormalizationAiRunState.Failed;
				code = busy ? retry ? "runner_busy" : "runner_busy_timeout" : SafeCode(exception.Code);
				detail = retry ? "Waiting for another local ChatGPT operation. No inference was started."
					: busy ? "The local ChatGPT runtime stayed busy. Finish the other operation and retry. No inference was started."
					: "The local ChatGPT runtime could not start (" + SafeCode(exception.Code) + "). Check the runtime configuration and retry. No inference was started.";
			}
			else
			{
				// A provider error does not prove that a request incurred no usage. Never replay automatically.
				outcome = NormalizationAiRunState.Unknown; code = "unknown_outcome";
				detail = "The provider did not return a validated result (" + SafeCode(exception.Code) + "). Usage may have occurred.";
			}
		}
		catch (OperationCanceledException) { outcome = NormalizationAiRunState.Unknown; code = "unknown_outcome"; detail = "Inference was interrupted. Usage may have occurred; retry only deliberately."; }
		catch (Exception) { outcome = NormalizationAiRunState.Unknown; code = "unknown_outcome"; detail = "The runtime stopped before a validated result. Usage may have occurred."; }
		finally
		{
			// A polling/database failure must stop and observe the provider process before releasing this worker.
			await inferenceCancellation.CancelAsync();
			if (inference is not null) { try { await inference; } catch (Exception) { /* Outcome is classified above. */ } }
		}
		// This short finalization survives host cancellation; a claim/generation fence prevents
		// a cancelled, restored, switched or expired run from publishing its late result.
		using CancellationTokenSource completionTimeout = new(TimeSpan.FromSeconds(10));
		CancellationToken completionToken = completionTimeout.Token;
		await using ApplicationDbContext final = await contextFactory.CreateDbContextAsync(completionToken);
		await using NormalizationAiStoreLock finalLease = await NormalizationAiStoreLock.AcquireAsync(final, completionToken);
		NormalizationAiRunEntity? runResult = await final.NormalizationAiRuns.Include(run => run.Proposals).SingleOrDefaultAsync(run => run.Id == claimed.Id, completionToken);
		if (runResult is null || runResult.State != NormalizationAiRunState.Running || runResult.ClaimToken != claim || runResult.LeaseExpiresAt <= timeProvider.GetUtcNow()
			|| await ConnectionUnavailableAsync(final, runResult.ConnectionGeneration, completionToken)) { return true; }
		if (!await OwnerAuthorizedAsync(final, runResult.OwnerUserId, completionToken))
		{
			Finish(runResult, NormalizationAiRunState.Cancelled, "owner_changed", "The connection owner is no longer an enabled administrator.");
			await final.SaveChangesAsync(completionToken);
			await finalLease.CommitAsync(completionToken);
			return true;
		}
		if (decisions is not null)
		{
			foreach (NormalizationAiDecision decision in decisions)
			{
				NormalizationAiProposalEntity proposal = runResult.Proposals.Single(value => value.Id == decision.Id);
				proposal.SuggestedDisplayLabel = decision.SuggestedDisplayLabel;
				proposal.Action = decision.Action; proposal.Reason = decision.Reason; proposal.TargetId = decision.TargetId;
				if (decision.Action == "reuse")
				{
					NormalizationAiTarget target = JsonSerializer.Deserialize<List<NormalizationAiTarget>>(proposal.CandidatesJson)!.Single(value => value.Id == decision.TargetId);
					proposal.TargetRevision = target.Revision; proposal.CanonicalName = target.Name; proposal.DisplayLabel = target.DisplayLabel;
					if (proposal.LabelOnly && (decision.SuggestedDisplayLabel is null
						|| string.Equals(decision.SuggestedDisplayLabel, target.DisplayLabel ?? target.Name, StringComparison.OrdinalIgnoreCase)))
					{ proposal.Decide(NormalizationAiProposalState.NoChange); }
				}
				else if (decision.Action == "create") { proposal.CanonicalName = decision.DisplayLabel; }
				else { proposal.Decide(NormalizationAiProposalState.Abstained); }
			}
		}
		runResult.UsageJson = usage is null ? null : JsonSerializer.Serialize(usage);
		if (outcome == NormalizationAiRunState.Queued) { runResult.Requeue(timeProvider.GetUtcNow() + TimeSpan.FromSeconds(5), code!, detail!); }
		else { Finish(runResult, outcome, code, detail); }
		await final.SaveChangesAsync(completionToken);
		await finalLease.CommitAsync(completionToken);
		return true;
	}
	private static bool IsAccepted(NormalizationAiProposalEntity proposal)
		=> proposal.State is NormalizationAiProposalState.Applied or NormalizationAiProposalState.Overridden;
	private static string SafeCode(string code) => code.Length <= 64 && code.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') ? code : "provider_error";
}
