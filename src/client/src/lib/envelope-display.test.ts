import { describe, it, expect } from "vitest";
import { previewItemEnvelope } from "./envelope-display";

const food = { id: "food", name: "Food", archived: false };
const produce = {
  id: "produce",
  name: "Produce",
  parentId: "food",
  archived: false,
};
const path = [food, produce];

const envelopes = [
  { id: "env-groceries", isActive: true },
  { id: "env-produce", isActive: true },
  { id: "env-gifts", isActive: true },
  { id: "env-old", isActive: false },
];

describe("previewItemEnvelope", () => {
  const defaults = [
    { categoryId: "food", envelopeId: "env-groceries" },
    { categoryId: "produce", envelopeId: "env-produce" },
  ];

  it("prefers the item's own override over the item-type default", () => {
    expect(
      previewItemEnvelope(
        { envelopeId: "env-gifts", typePath: path },
        defaults,
        envelopes,
      ),
    ).toBe("env-gifts");
  });

  it("keeps an override even before an item type is chosen", () => {
    expect(
      previewItemEnvelope({ envelopeId: "env-gifts" }, defaults, envelopes),
    ).toBe("env-gifts");
  });

  it("is unknown when there is no override and no item type is chosen", () => {
    expect(previewItemEnvelope({}, defaults, envelopes)).toBeUndefined();
    expect(
      previewItemEnvelope({ typePath: [] }, defaults, envelopes),
    ).toBeUndefined();
  });

  it("uses the nearest mapped item type on the path", () => {
    expect(previewItemEnvelope({ typePath: path }, defaults, envelopes)).toBe(
      "env-produce",
    );
  });

  it("falls back to an ancestor's default when the leaf has none", () => {
    expect(
      previewItemEnvelope(
        { typePath: path },
        [{ categoryId: "food", envelopeId: "env-groceries" }],
        envelopes,
      ),
    ).toBe("env-groceries");
  });

  it("skips a default whose envelope is archived", () => {
    expect(
      previewItemEnvelope(
        { typePath: path },
        [
          { categoryId: "food", envelopeId: "env-groceries" },
          { categoryId: "produce", envelopeId: "env-old" },
        ],
        envelopes,
      ),
    ).toBe("env-groceries");
  });

  it("is null when a typed item has no usable default", () => {
    expect(previewItemEnvelope({ typePath: path }, [], envelopes)).toBe(null);
    expect(
      previewItemEnvelope(
        { typePath: path },
        [{ categoryId: "produce", envelopeId: "env-old" }],
        envelopes,
      ),
    ).toBe(null);
  });

  it("treats a null override as automatic", () => {
    expect(
      previewItemEnvelope(
        { envelopeId: null, typePath: path },
        defaults,
        envelopes,
      ),
    ).toBe("env-produce");
  });
});
