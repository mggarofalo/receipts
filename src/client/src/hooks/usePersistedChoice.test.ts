import { describe, it, expect, beforeEach, afterEach, vi } from "vitest";
import { act, renderHook } from "@testing-library/react";
import { findStorageMethodOwner } from "@/test/storage-spy";
import { usePersistedChoice } from "./usePersistedChoice";

const KEY = "things-status-filter";
const CHOICES = ["all", "true", "false"] as const;

function render() {
  return renderHook(() => usePersistedChoice(KEY, CHOICES, "true"));
}

describe("usePersistedChoice", () => {
  beforeEach(() => {
    window.localStorage.clear();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it("uses the default when nothing is stored", () => {
    const { result } = render();
    expect(result.current[0]).toBe("true");
  });

  it("restores a stored allowed value", () => {
    window.localStorage.setItem(KEY, "all");
    const { result } = render();
    expect(result.current[0]).toBe("all");
  });

  it("ignores a stored value outside the allowed set", () => {
    window.localStorage.setItem(KEY, "archived");
    const { result } = render();
    expect(result.current[0]).toBe("true");
  });

  it("stores the raw value on change", () => {
    const { result } = render();
    act(() => {
      result.current[1]("false");
    });
    expect(result.current[0]).toBe("false");
    expect(window.localStorage.getItem(KEY)).toBe("false");
  });

  it("falls back to the default when reading storage throws", () => {
    vi.spyOn(
      findStorageMethodOwner(window.localStorage, "getItem"),
      "getItem",
    ).mockImplementation(() => {
      throw new Error("denied");
    });
    const { result } = render();
    expect(result.current[0]).toBe("true");
  });

  it("still changes the choice when writing storage throws", () => {
    vi.spyOn(
      findStorageMethodOwner(window.localStorage, "setItem"),
      "setItem",
    ).mockImplementation(() => {
      throw new Error("quota");
    });
    const { result } = render();
    expect(() => {
      act(() => {
        result.current[1]("all");
      });
    }).not.toThrow();
    expect(result.current[0]).toBe("all");
  });

  it("keeps the tuple and setter stable across unrelated renders", () => {
    const { result, rerender } = render();
    const first = result.current;
    rerender();
    expect(result.current).toBe(first);
  });
});
