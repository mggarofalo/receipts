import type { components } from "@/generated/api";
import { suggestionsAvailable } from "./category-assistance-status";

type AssistanceStatus =
  components["schemas"]["CategoryAssistanceStatusResponse"];

const ready = {
  capability: "ready",
  suggestionsAvailable: true,
  consentEnabled: true,
} as AssistanceStatus;

describe("suggestionsAvailable", () => {
  it("is true only when ready, enabled and consented", () => {
    expect(suggestionsAvailable(ready)).toBe(true);
  });

  it.each([
    ["capability is not ready", { capability: "unavailable" }],
    ["suggestions are off", { suggestionsAvailable: false }],
    ["consent is missing", { consentEnabled: false }],
  ])("is false when %s", (_label, change) => {
    expect(
      suggestionsAvailable({ ...ready, ...change } as AssistanceStatus),
    ).toBe(false);
  });

  it("is false while the status has not loaded", () => {
    expect(suggestionsAvailable(undefined)).toBe(false);
  });
});
