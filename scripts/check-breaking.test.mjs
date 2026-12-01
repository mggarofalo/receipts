import assert from "node:assert/strict";
import test from "node:test";
import { findBreakingChanges } from "./check-breaking.mjs";

const doc = (schemas, paths = {}) => ({ paths, components: { schemas } });

test("reports nothing for identical documents", () => {
  const spec = doc({ ItemResponse: { type: "object", properties: { name: { type: "string" } } } });
  assert.deepEqual(findBreakingChanges(spec, structuredClone(spec)), []);
});

test("reports a removed endpoint, schema and property", () => {
  const base = doc(
    { Gone: { type: "object" }, ItemResponse: { type: "object", properties: { name: { type: "string" } } } },
    { "/api/items/{id}": { get: {} } },
  );
  const current = doc({ ItemResponse: { type: "object", properties: {} } });
  assert.deepEqual(findBreakingChanges(base, current), [
    "Endpoint removed: GET /api/items/{_}",
    'Schema removed: "Gone"',
    'Schema "ItemResponse": property "name" removed',
  ]);
});

test("reports a type change and a changed object $ref", () => {
  const base = doc({ ItemResponse: { type: "object", properties: { count: { type: "integer" }, owner: { $ref: "#/components/schemas/A" } } }, A: { type: "object" }, B: { type: "object" } });
  const current = structuredClone(base);
  current.components.schemas.ItemResponse.properties = { count: { type: "string" }, owner: { $ref: "#/components/schemas/B" } };
  assert.deepEqual(findBreakingChanges(base, current), [
    'Schema "ItemResponse" property "count": type changed from "integer" to "string"',
    'Schema "ItemResponse" property "owner": $ref changed from "A" to "B"',
  ]);
});

test("reports narrowed nullability and a new required request field", () => {
  const base = doc({ CreateItemRequest: { type: "object", properties: { note: { type: ["string", "null"] } } } });
  const current = doc({ CreateItemRequest: { type: "object", required: ["note"], properties: { note: { type: "string" } } } });
  assert.deepEqual(findBreakingChanges(base, current), [
    'Schema "CreateItemRequest" property "note": type changed from "null|string" to "string"',
    'Schema "CreateItemRequest" property "note": nullability narrowed (was nullable, now non-nullable)',
    'Schema "CreateItemRequest": new required field "note" added (breaks existing clients)',
  ]);
});
