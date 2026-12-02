import { describe, it, expect } from "vitest";
import { renderHook, act } from "@testing-library/react";
import { useDialogState } from "./useDialogState";

type TestDialog =
  | { kind: "create" }
  | { kind: "edit"; id: string }
  | { kind: "delete" };

function setup() {
  return renderHook(() => useDialogState<TestDialog>());
}

describe("useDialogState", () => {
  it("starts closed", () => {
    const { result } = setup();
    expect(result.current.dialog).toBeNull();
  });

  it("opens a dialog with its target", () => {
    const { result } = setup();
    act(() => result.current.open({ kind: "edit", id: "a" }));
    expect(result.current.dialog).toEqual({ kind: "edit", id: "a" });
  });

  it("ignores open while another dialog is open", () => {
    const { result } = setup();
    act(() => result.current.open({ kind: "edit", id: "a" }));
    act(() => result.current.open({ kind: "create" }));
    expect(result.current.dialog).toEqual({ kind: "edit", id: "a" });
  });

  it("replace swaps the open dialog", () => {
    const { result } = setup();
    act(() => result.current.open({ kind: "create" }));
    act(() => result.current.replace({ kind: "delete" }));
    expect(result.current.dialog).toEqual({ kind: "delete" });
  });

  it("close without a kind closes whatever is open", () => {
    const { result } = setup();
    act(() => result.current.open({ kind: "delete" }));
    act(() => result.current.close());
    expect(result.current.dialog).toBeNull();
  });

  it("close with the open kind closes it", () => {
    const { result } = setup();
    act(() => result.current.open({ kind: "create" }));
    act(() => result.current.close("create"));
    expect(result.current.dialog).toBeNull();
  });

  it("close with a different kind leaves the open dialog alone", () => {
    const { result } = setup();
    act(() => result.current.open({ kind: "edit", id: "a" }));
    act(() => result.current.close("create"));
    expect(result.current.dialog).toEqual({ kind: "edit", id: "a" });
  });

  it("keeps its callbacks stable across renders", () => {
    const { result, rerender } = setup();
    const { open, replace, close } = result.current;
    act(() => result.current.open({ kind: "create" }));
    rerender();
    expect(result.current.open).toBe(open);
    expect(result.current.replace).toBe(replace);
    expect(result.current.close).toBe(close);
  });
});
