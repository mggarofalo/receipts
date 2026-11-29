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
    expect(suggestionsAvailable({ data: ready, isError: false })).toBe(true);
  });

  it.each([
    ["capability is not ready", { capability: "unavailable" }],
    ["suggestions are off", { suggestionsAvailable: false }],
    ["consent is missing", { consentEnabled: false }],
  ])("is false when %s", (_label, change) => {
    expect(
      suggestionsAvailable({
        data: { ...ready, ...change } as AssistanceStatus,
        isError: false,
      }),
    ).toBe(false);
  });

  it("is false while the status has not loaded", () => {
    expect(suggestionsAvailable({ data: undefined, isError: false })).toBe(
      false,
    );
  });

  it("is false when the latest status read failed, even with cached data", () => {
    expect(suggestionsAvailable({ data: ready, isError: true })).toBe(false);
  });
});
