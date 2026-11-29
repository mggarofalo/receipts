import type { components } from "@/generated/api";

type AssistanceStatus =
  components["schemas"]["CategoryAssistanceStatusResponse"];

/**
 * Whether a status read says category suggestions can be offered: the
 * provider is ready, suggestions are on, and the actor has consented.
 *
 * Callers decide what a failed refetch means. Pages that only start new work
 * also require `!status.isError`; the classification workspace keeps showing
 * cached-ready suggestions so in-progress cards keep their retry state.
 */
export function suggestionsAvailable(status?: AssistanceStatus): boolean {
  return (
    status?.capability === "ready" &&
    status.suggestionsAvailable === true &&
    status.consentEnabled === true
  );
}
