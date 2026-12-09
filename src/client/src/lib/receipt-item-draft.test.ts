import { describe, expect, it } from "vitest";
import { receiptItemDraftSchema } from "./receipt-item-draft";

const valid = {
  receiptItemCode: " X ",
  description: " Milk ",
  quantity: 1,
  unitPrice: 2.5,
};

describe("receipt item draft", () => {
  it("trims text once and preserves fractional quantities and prices", () => {
    expect(
      receiptItemDraftSchema.parse({ ...valid, quantity: 0.5, unitPrice: 0.0001 }),
    ).toEqual({
      receiptItemCode: "X",
      description: "Milk",
      quantity: 0.5,
      unitPrice: 0.0001,
    });
  });
  it.each(["description"])("rejects whitespace-only %s", (field) => {
    expect(
      receiptItemDraftSchema.safeParse({ ...valid, [field]: " \t " }).success,
    ).toBe(false);
  });
  it.each([0, -1, NaN, Infinity, -Infinity])(
    "rejects quantity %s",
    (quantity) => {
      expect(
        receiptItemDraftSchema.safeParse({ ...valid, quantity }).success,
      ).toBe(false);
    },
  );
  it.each([0, -1, NaN, Infinity, -Infinity])("rejects price %s", (unitPrice) => {
    expect(
      receiptItemDraftSchema.safeParse({ ...valid, unitPrice }).success,
    ).toBe(false);
  });
  it("refuses a zero price with the server's message", () => {
    const result = receiptItemDraftSchema.safeParse({ ...valid, unitPrice: 0 });
    expect(result.success).toBe(false);
    expect(result.error?.issues[0]?.message).toBe("Unit price must be positive.");
  });
  it("defaults optional wizard fields without weakening required text", () => {
    expect(
      receiptItemDraftSchema.parse({
        description: "Milk",
        quantity: 1,
        unitPrice: 1,
      }),
    ).toEqual({
      receiptItemCode: "",
      description: "Milk",
      quantity: 1,
      unitPrice: 1,
    });
  });
});

it("drops retired legacy labels instead of carrying them in the draft", () => {
  const parsed = receiptItemDraftSchema.parse({
    ...valid,
    category: "Food",
    subcategory: "Dairy",
  });
  expect(parsed).not.toHaveProperty("category");
  expect(parsed).not.toHaveProperty("subcategory");
});
