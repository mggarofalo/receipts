import type { AiRun } from "@/hooks/useNormalizationAi";
import {
  hasAiRunProducedSuggestions,
  isAiProposalSettled,
} from "@/lib/normalization-ai-run-state";

export function visibleAiProposals(run: AiRun) {
  if (!hasAiRunProducedSuggestions(run.state)) {
    return run.proposals.filter((proposal) =>
      isAiProposalSettled(proposal.state),
    );
  }
  return run.proposals.filter(
    (proposal) =>
      proposal.action === "abstain" ||
      (proposal.action === "reuse" && !!proposal.targetId) ||
      (proposal.action === "create" && !!proposal.canonicalName) ||
      (proposal.labelOnly && !!proposal.suggestedDisplayLabel) ||
      isAiProposalSettled(proposal.state),
  );
}
