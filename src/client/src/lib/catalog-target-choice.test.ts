import { describe, expect, it } from "vitest";
import { decideCatalogChange, initialChoice } from "./catalog-target-choice";

describe("decideCatalogChange", () => {
  it("excludes regardless of the target choice", () => {
    expect(
      decideCatalogChange(true, { kind: "existing", id: "t", revision: "r" }),
    ).toEqual({ kind: "exclude" });
    expect(decideCatalogChange(true, { kind: "none" })).toEqual({
      kind: "exclude",
    });
  });

  it("asks for nothing when an existing target has no reviewed revision", () => {
    expect(
      decideCatalogChange(false, { kind: "existing", id: "t", revision: null }),
    ).toBeNull();
  });

  it("targets the existing entry at the reviewed revision", () => {
    expect(
      decideCatalogChange(false, { kind: "existing", id: "t", revision: "r" }),
    ).toEqual({ kind: "existing", id: "t", revision: "r" });
  });

  it("asks for nothing when a new name is only whitespace", () => {
    expect(decideCatalogChange(false, { kind: "new", name: "   " })).toBeNull();
  });

  it("trims a new name", () => {
    expect(
      decideCatalogChange(false, { kind: "new", name: "  Whole milk  " }),
    ).toEqual({ kind: "new", name: "Whole milk" });
  });

  it("asks for nothing when no target is chosen", () => {
    expect(decideCatalogChange(false, { kind: "none" })).toBeNull();
  });
});

describe("initialChoice", () => {
  it("prefers a suggested target with a revision over a suggested new name", () => {
    expect(
      initialChoice({
        targetId: "t",
        targetRevision: "r",
        newCanonicalName: "Milk",
      }),
    ).toEqual({ kind: "existing", id: "t", revision: "r" });
  });

  it("starts from the suggested new name when the suggested target has no revision", () => {
    expect(
      initialChoice({
        targetId: "t",
        targetRevision: null,
        newCanonicalName: "Milk",
      }),
    ).toEqual({ kind: "new", name: "Milk" });
  });

  it("keeps a missing revision null when the suggested target has no name to fall back on", () => {
    expect(initialChoice({ targetId: "t", targetRevision: null })).toEqual({
      kind: "existing",
      id: "t",
      revision: null,
    });
  });

  it("carries the suggested revision with the target", () => {
    expect(initialChoice({ targetId: "t", targetRevision: "r" })).toEqual({
      kind: "existing",
      id: "t",
      revision: "r",
    });
  });

  it("falls back to the suggested new name", () => {
    expect(initialChoice({ targetId: null, newCanonicalName: "Milk" })).toEqual(
      { kind: "new", name: "Milk" },
    );
  });

  it("chooses nothing without a suggestion", () => {
    expect(initialChoice()).toEqual({ kind: "none" });
    expect(initialChoice({})).toEqual({ kind: "none" });
  });
});
