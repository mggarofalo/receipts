import { describe, it, expect } from "vitest";
import { act, renderHook } from "@testing-library/react";
import { useSuggestionCardMachine } from "./useSuggestionCardMachine";
import type { SuggestionDecision } from "./useCategoryAssistance";

const dismiss: SuggestionDecision = {
  kind: "dismiss",
  body: { operationId: "op-1" },
};

describe("useSuggestionCardMachine", () => {
  it("reports an accepted action and renders the new state", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    let accepted: boolean | undefined;

    act(() => {
      accepted = result.current[1]({ type: "refreshStarted" });
    });

    expect(accepted).toBe(true);
    expect(result.current[0].refresh.phase).toBe("refreshing");
  });

  it("reports a rejected action and keeps the state object", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    const before = result.current[0];
    let accepted: boolean | undefined;

    act(() => {
      accepted = result.current[1]({ type: "refreshSucceeded" });
    });

    expect(accepted).toBe(false);
    expect(result.current[0]).toBe(before);
  });

  it("rejects a second start sent before a re-render", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    const send = result.current[1];
    const outcomes: boolean[] = [];

    act(() => {
      outcomes.push(send({ type: "decisionStarted", request: dismiss }));
      outcomes.push(send({ type: "decisionStarted", request: dismiss }));
      outcomes.push(send({ type: "refreshStarted" }));
    });

    expect(outcomes).toEqual([true, false, false]);
    expect(result.current[0].decision).toEqual({
      phase: "submitting",
      request: dismiss,
    });
  });

  it("keeps send stable across renders", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    const send = result.current[1];

    act(() => {
      send({ type: "selectionChanged", selected: ["item-1"] });
    });

    expect(result.current[1]).toBe(send);
    expect(result.current[0].selected).toEqual(["item-1"]);
  });
});
