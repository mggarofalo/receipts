import type { components } from "@/generated/api";

type AssistanceStatus =
  components["schemas"]["CategoryAssistanceStatusResponse"];

/**
 * Whether category suggestions can be offered right now: the provider is
 * ready, suggestions are on, and the actor has consented. A failed status
 * read counts as unavailable even when an earlier read left data cached.
 */
export function suggestionsAvailable(status: {
  data?: AssistanceStatus;
  isError: boolean;
}): boolean {
  return (
    !status.isError &&
    status.data?.capability === "ready" &&
    status.data.suggestionsAvailable === true &&
    status.data.consentEnabled === true
  );
}
