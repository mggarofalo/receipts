import { act, renderHook } from "@testing-library/react";
import {
  isLeaving,
  nextNewReceiptPhase,
  useNewReceiptLifecycle,
  type NewReceiptEvent,
  type NewReceiptPhase,
} from "./newReceiptLifecycle";

const allEvents: NewReceiptEvent[] = [
  "submitStarted",
  "submitSucceeded",
  "submitFailed",
  "discardRequested",
  "discardConfirmed",
  "discardDismissed",
];

describe("nextNewReceiptPhase", () => {
  it.each<[NewReceiptPhase, NewReceiptEvent, NewReceiptPhase]>([
    ["editing", "submitStarted", "submitting"],
    ["editing", "discardRequested", "confirmingDiscard"],
    ["editing", "discardConfirmed", "discarded"],
    ["submitting", "submitSucceeded", "saved"],
    ["submitting", "submitFailed", "editing"],
    ["confirmingDiscard", "discardRequested", "confirmingDiscard"],
    ["confirmingDiscard", "discardConfirmed", "discarded"],
    ["confirmingDiscard", "discardDismissed", "editing"],
  ])("%s + %s -> %s", (phase, event, next) => {
    expect(nextNewReceiptPhase(phase, event)).toBe(next);
  });

  it.each<[NewReceiptPhase, NewReceiptEvent]>([
    // RECEIPTS-1166: a save in flight cannot be doubled or discarded.
    ["submitting", "submitStarted"],
    ["submitting", "discardRequested"],
    ["submitting", "discardConfirmed"],
    ["submitting", "discardDismissed"],
    ["editing", "submitSucceeded"],
    ["editing", "submitFailed"],
    ["editing", "discardDismissed"],
    ["confirmingDiscard", "submitStarted"],
  ])("refuses %s + %s", (phase, event) => {
    expect(nextNewReceiptPhase(phase, event)).toBeNull();
  });

  it.each<NewReceiptPhase>(["saved", "discarded"])(
    "treats %s as terminal",
    (phase) => {
      for (const event of allEvents) {
        expect(nextNewReceiptPhase(phase, event)).toBeNull();
      }
    },
  );
});

describe("isLeaving", () => {
  it.each<[NewReceiptPhase, boolean]>([
    ["editing", false],
    ["confirmingDiscard", false],
    ["submitting", false],
    ["saved", true],
    ["discarded", true],
  ])("%s -> %s", (phase, leaving) => {
    expect(isLeaving(phase)).toBe(leaving);
  });
});

describe("useNewReceiptLifecycle", () => {
  it("starts in editing", () => {
    const { result } = renderHook(() => useNewReceiptLifecycle());
    expect(result.current.phase).toBe("editing");
    expect(result.current.phaseRef.current).toBe("editing");
  });

  it("refuses a second submitStarted sent in the same act()", () => {
    const { result } = renderHook(() => useNewReceiptLifecycle());
    let first: boolean | undefined;
    let second: boolean | undefined;

    act(() => {
      first = result.current.send("submitStarted");
      second = result.current.send("submitStarted");
    });

    expect(first).toBe(true);
    expect(second).toBe(false);
    expect(result.current.phase).toBe("submitting");
  });

  it("updates phaseRef synchronously and phase after render", () => {
    const { result } = renderHook(() => useNewReceiptLifecycle());

    act(() => {
      result.current.send("submitStarted");
      expect(result.current.phaseRef.current).toBe("submitting");
    });
    act(() => {
      result.current.send("submitSucceeded");
    });

    expect(result.current.phase).toBe("saved");
    expect(result.current.phaseRef.current).toBe("saved");
  });

  it("leaves the phase unchanged when an event is refused", () => {
    const { result } = renderHook(() => useNewReceiptLifecycle());
    let accepted: boolean | undefined;

    act(() => {
      accepted = result.current.send("discardDismissed");
    });

    expect(accepted).toBe(false);
    expect(result.current.phase).toBe("editing");
  });

  it("keeps send stable across renders", () => {
    const { result } = renderHook(() => useNewReceiptLifecycle());
    const firstSend = result.current.send;

    act(() => {
      result.current.send("discardRequested");
    });

    expect(result.current.send).toBe(firstSend);
  });
});
