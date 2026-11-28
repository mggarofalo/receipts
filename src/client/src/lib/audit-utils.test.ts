import { parseChanges, actionBadgeVariant, truncateId } from "./audit-utils";

describe("parseChanges", () => {
  it("parses valid JSON array of FieldChange objects", () => {
    const json = JSON.stringify([
      { field: "name", oldValue: "A", newValue: "B" },
      { field: "code", oldValue: null, newValue: "123" },
    ]);
    const result = parseChanges(json);
    expect(result).toHaveLength(2);
    expect(result[0]).toEqual({ field: "name", oldValue: "A", newValue: "B" });
  });

  it("parses PascalCase FieldChange objects from the backend serializer", () => {
    const json = JSON.stringify([
      { FieldName: "Location", OldValue: "Target", NewValue: "Costco" },
      { FieldName: "TaxAmount", OldValue: null, NewValue: "1.50" },
    ]);
    const result = parseChanges(json);
    expect(result).toEqual([
      { field: "Location", oldValue: "Target", newValue: "Costco" },
      { field: "TaxAmount", oldValue: null, newValue: "1.50" },
    ]);
  });

  it("filters out invalid entries", () => {
    const json = JSON.stringify([
      { field: "name", oldValue: "A", newValue: "B" },
      { notAField: true },
      "string-entry",
      null,
    ]);
    const result = parseChanges(json);
    expect(result).toHaveLength(1);
  });

  it("returns empty array for non-array JSON", () => {
    expect(parseChanges('{"field":"name"}')).toEqual([]);
  });

  it("returns empty array for invalid JSON", () => {
    expect(parseChanges("not json")).toEqual([]);
  });

  it("returns empty array for empty array", () => {
    expect(parseChanges("[]")).toEqual([]);
  });
});

describe("actionBadgeVariant", () => {
  it("returns default for Created", () => {
    expect(actionBadgeVariant("Created")).toBe("default");
  });

  it("returns secondary for Updated", () => {
    expect(actionBadgeVariant("Updated")).toBe("secondary");
  });

  it("returns destructive for Deleted", () => {
    expect(actionBadgeVariant("Deleted")).toBe("destructive");
  });

  it("returns outline for Restored", () => {
    expect(actionBadgeVariant("Restored")).toBe("outline");
  });

  // The API sends the raw enum name, not the past-tense label: AuditService projects
  // `entity.Action.ToString()`. Only the past-tense forms were handled, so every real response
  // fell through to the neutral default and a deletion never rendered destructive
  // (RECEIPTS-890). These are the values that actually arrive over the wire.
  it.each([
    ["Create", "default"],
    ["Update", "secondary"],
    ["Delete", "destructive"],
    ["Restore", "outline"],
  ])("maps the raw enum name %s to %s", (action, expected) => {
    expect(actionBadgeVariant(action)).toBe(expected);
  });

  it("returns outline for Merge and Split", () => {
    expect(actionBadgeVariant("Merge")).toBe("outline");
    expect(actionBadgeVariant("Merged")).toBe("outline");
    expect(actionBadgeVariant("Split")).toBe("outline");
  });

  it("returns secondary for unknown action", () => {
    expect(actionBadgeVariant("Unknown")).toBe("secondary");
  });
});

describe("truncateId", () => {
  it("truncates long IDs", () => {
    expect(truncateId("abcdefghijklmnop")).toBe("abcdefgh...");
  });

  it("does not truncate short IDs", () => {
    expect(truncateId("abcd")).toBe("abcd");
  });

  it("does not truncate IDs at exactly the limit", () => {
    expect(truncateId("abcdefgh")).toBe("abcdefgh");
  });

  it("respects custom length", () => {
    expect(truncateId("abcdefghijklmnop", 4)).toBe("abcd...");
  });
});
