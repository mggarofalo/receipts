import { describe, it, expect } from "vitest";
import { act, renderHook } from "@testing-library/react";
import { useSuggestionCardMachine } from "./useSuggestionCardMachine";
import type { SuggestionDecision } from "./useCategoryAssistance";
import type { SuggestionCardState } from "@/lib/suggestion-card-state";

const dismiss: SuggestionDecision = {
  kind: "dismiss",
  body: { operationId: "op-1" },
};

describe("useSuggestionCardMachine", () => {
  it("returns the accepted state and renders it", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    let accepted: SuggestionCardState | undefined;

    act(() => {
      accepted = result.current[1]({ type: "refreshStarted" });
    });

    expect(accepted?.refresh.phase).toBe("refreshing");
    expect(result.current[0]).toBe(accepted);
  });

  it("returns undefined for a rejected action and keeps the state object", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    const before = result.current[0];
    let accepted: SuggestionCardState | undefined = before;

    act(() => {
      accepted = result.current[1]({ type: "refreshSucceeded" });
    });

    expect(accepted).toBeUndefined();
    expect(result.current[0]).toBe(before);
  });

  it("rejects a second start sent before a re-render", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    const send = result.current[1];
    const outcomes: (SuggestionCardState | undefined)[] = [];
    const start = {
      type: "decisionStarted",
      kind: "dismiss",
      operationId: "op-1",
    } as const;

    act(() => {
      outcomes.push(send(start));
      outcomes.push(send({ ...start, operationId: "op-2" }));
      outcomes.push(send({ type: "refreshStarted" }));
    });

    expect(outcomes[0]?.decision).toEqual({
      phase: "submitting",
      request: dismiss,
    });
    expect(outcomes.slice(1)).toEqual([undefined, undefined]);
    expect(result.current[0].decision).toEqual({
      phase: "submitting",
      request: dismiss,
    });
  });

  it("keeps send stable across renders", () => {
    const { result } = renderHook(() => useSuggestionCardMachine());
    const send = result.current[1];

    act(() => {
      send({ type: "itemToggled", itemId: "item-1", checked: true });
    });

    expect(result.current[1]).toBe(send);
    expect(result.current[0].selected).toEqual(["item-1"]);
  });
});
