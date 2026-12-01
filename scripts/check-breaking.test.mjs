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

// --- Enum rules -----------------------------------------------------------

const ref = (name) => ({ $ref: `#/components/schemas/${name}` });
const json = (name) => ({ content: { "application/json": { schema: ref(name) } } });
const responds = (name) => ({ "/api/items": { get: { responses: { 200: json(name) } } } });
const accepts = (name) => ({ "/api/items": { post: { requestBody: json(name), responses: { 204: {} } } } });
const holder = (state) => ({ type: "object", properties: { state } });
const stateEnum = (...values) => ({ type: "string", enum: values });

test("response: string to a $ref to a string enum is a non-breaking narrowing", () => {
  const base = doc({ Item: holder({ type: "string" }) }, responds("Item"));
  const current = doc({ Item: holder(ref("ItemState")), ItemState: stateEnum("open", "closed") }, responds("Item"));
  assert.deepEqual(findBreakingChanges(base, current), []);
});

test("response: string to an inline enum is a non-breaking narrowing", () => {
  const base = doc({ Item: holder({ type: "string" }) }, responds("Item"));
  const current = doc({ Item: holder(stateEnum("open", "closed")) }, responds("Item"));
  assert.deepEqual(findBreakingChanges(base, current), []);
});

test("response: nullable string to a nullable enum $ref is a non-breaking narrowing", () => {
  const base = doc({ Item: holder({ type: ["string", "null"] }) }, responds("Item"));
  const current = doc(
    { Item: holder({ oneOf: [ref("ItemState"), { type: "null" }] }), ItemState: stateEnum("open") },
    responds("Item"),
  );
  assert.deepEqual(findBreakingChanges(base, current), []);
});

test("request: string to a $ref to a string enum is breaking", () => {
  const base = doc({ Item: holder({ type: "string" }) }, accepts("Item"));
  const current = doc({ Item: holder(ref("ItemState")), ItemState: stateEnum("open") }, accepts("Item"));
  assert.deepEqual(findBreakingChanges(base, current), [
    'Schema "Item" property "state": enum added to a request (values clients send today may now be rejected)',
  ]);
});

test("request: string to an inline enum is breaking, also when only the name marks it a request", () => {
  const base = doc({ CreateItemRequest: holder({ type: "string" }) });
  const current = doc({ CreateItemRequest: holder(stateEnum("open")) });
  assert.equal(findBreakingChanges(base, current).length, 1);
});

test("response: removing or adding an enum value is not reported", () => {
  const base = doc({ Item: holder(stateEnum("open", "closed")) }, responds("Item"));
  const removed = doc({ Item: holder(stateEnum("open")) }, responds("Item"));
  const added = doc({ Item: holder(stateEnum("open", "closed", "archived")) }, responds("Item"));
  assert.deepEqual(findBreakingChanges(base, removed), []);
  assert.deepEqual(findBreakingChanges(base, added), []);
});

test("response: dropping the enum is reported", () => {
  const base = doc({ Item: holder(stateEnum("open")) }, responds("Item"));
  const current = doc({ Item: holder({ type: "string" }) }, responds("Item"));
  assert.deepEqual(findBreakingChanges(base, current), [
    'Schema "Item" property "state": enum removed from a response (any value may now be returned)',
  ]);
});

test("request: removing an enum value is breaking, adding one or dropping the enum is not", () => {
  const base = doc({ Item: holder(stateEnum("open", "closed")) }, accepts("Item"));
  assert.deepEqual(findBreakingChanges(base, doc({ Item: holder(stateEnum("open")) }, accepts("Item"))), [
    'Schema "Item" property "state": enum value(s) "closed" removed from a request (clients may still send them)',
  ]);
  assert.deepEqual(findBreakingChanges(base, doc({ Item: holder(stateEnum("open", "closed", "x")) }, accepts("Item"))), []);
  assert.deepEqual(findBreakingChanges(base, doc({ Item: holder({ type: "string" }) }, accepts("Item"))), []);
});

test("an enum component edited in place is judged once, by where it travels", () => {
  const schemas = (...values) => ({ Item: holder(ref("ItemState")), Other: holder(ref("ItemState")), ItemState: values.length ? stateEnum(...values) : { type: "string" } });
  const paths = { ...responds("Item"), "/api/other": { get: { responses: { 200: json("Other") } } } };
  assert.deepEqual(findBreakingChanges(doc(schemas("open"), paths), doc(schemas("open", "closed"), paths)), []);
  assert.deepEqual(findBreakingChanges(doc(schemas("open"), paths), doc(schemas(), paths)), [
    'Schema "ItemState": enum removed from a response (any value may now be returned)',
  ]);
});

test("a schema sent both ways gets both rule sets", () => {
  const paths = { ...responds("Item"), "/api/items/{id}": { put: { requestBody: json("Item"), responses: { 204: {} } } } };
  const base = doc({ Item: holder({ type: "string" }) }, paths);
  const current = doc({ Item: holder(stateEnum("open")) }, paths);
  assert.equal(findBreakingChanges(base, current).length, 1);
});

test("request direction follows parameter and request-body component references", () => {
  const base = {
    paths: { "/api/items": { get: { parameters: [{ $ref: "#/components/parameters/Filter" }], responses: { 200: {} } } } },
    components: { parameters: { Filter: { name: "f", in: "query", schema: ref("Filter") } }, schemas: { Filter: stateEnum("a", "b") } },
  };
  const current = structuredClone(base);
  current.components.schemas.Filter = stateEnum("a");
  assert.deepEqual(findBreakingChanges(base, current), [
    'Schema "Filter": enum value(s) "b" removed from a request (clients may still send them)',
  ]);
});

test("switching a property from an object $ref to an enum $ref is still breaking", () => {
  const base = doc({ Item: holder(ref("Obj")), Obj: { type: "object" } }, responds("Item"));
  const current = doc({ Item: holder(ref("ItemState")), Obj: { type: "object" }, ItemState: stateEnum("a") }, responds("Item"));
  assert.deepEqual(findBreakingChanges(base, current), [
    'Schema "Item" property "state": type changed from "null" to "string"',
    'Schema "Item" property "state": $ref changed from "Obj" to "ItemState"',
  ]);
});

test("an enum schema without a type is read as the type of its values", () => {
  const schemas = (state) => ({ Item: holder(ref("ItemState")), ItemState: state });
  const base = doc(schemas({ enum: ["open"] }), responds("Item"));
  const current = doc(schemas(stateEnum("open")), responds("Item"));
  assert.deepEqual(findBreakingChanges(base, current), []);
  assert.deepEqual(findBreakingChanges(doc({ Item: holder({ type: "string" }) }, responds("Item")), base), []);
});

test("a referenced scalar component that gains or loses its enum in place is judged once, by direction", () => {
  const schemas = (state) => ({ Item: holder(ref("ItemState")), ItemState: state });
  const plain = { type: "string" };
  const listed = stateEnum("open");
  assert.deepEqual(findBreakingChanges(doc(schemas(plain), responds("Item")), doc(schemas(listed), responds("Item"))), []);
  assert.deepEqual(findBreakingChanges(doc(schemas(listed), accepts("Item")), doc(schemas(plain), accepts("Item"))), []);
  assert.deepEqual(findBreakingChanges(doc(schemas(plain), accepts("Item")), doc(schemas(listed), accepts("Item"))), [
    'Schema "ItemState": enum added to a request (values clients send today may now be rejected)',
  ]);
  assert.deepEqual(findBreakingChanges(doc(schemas(listed), responds("Item")), doc(schemas(plain), responds("Item"))), [
    'Schema "ItemState": enum removed from a response (any value may now be returned)',
  ]);
});

test("a nullable string moved to a bare $ref to a nullable enum keeps its nullability", () => {
  const base = doc({ Item: holder({ type: ["string", "null"] }) }, responds("Item"));
  const current = doc({ Item: holder(ref("ItemState")), ItemState: { type: ["string", "null"], enum: ["open", null] } }, responds("Item"));
  assert.deepEqual(findBreakingChanges(base, current), []);
  const narrowed = doc({ Item: holder(ref("ItemState")), ItemState: stateEnum("open") }, responds("Item"));
  assert.deepEqual(findBreakingChanges(base, narrowed), [
    'Schema "Item" property "state": type changed from "null|string" to "string"',
    'Schema "Item" property "state": nullability narrowed (was nullable, now non-nullable)',
  ]);
});

test("request: a $ref to a scalar with a tighter constraint is breaking; a response may tighten", () => {
  const schemas = (target) => ({ Item: holder(ref(target)), Long: { type: "string", maxLength: 50 }, Short: { type: "string", maxLength: 10 } });
  assert.deepEqual(findBreakingChanges(doc(schemas("Long"), accepts("Item")), doc(schemas("Short"), accepts("Item"))), [
    'Schema "Item" property "state": maxLength tightened from 50 to 10 in a request',
  ]);
  assert.deepEqual(findBreakingChanges(doc(schemas("Short"), accepts("Item")), doc(schemas("Long"), accepts("Item"))), []);
  assert.deepEqual(findBreakingChanges(doc(schemas("Long"), responds("Item")), doc(schemas("Short"), responds("Item"))), []);
});

test("request: new or tighter bounds and patterns through a scalar $ref are breaking, looser ones are not", () => {
  const schemas = (name) => ({ Item: holder(ref("Name")), Name: name });
  const base = doc(schemas({ type: "string", minLength: 1, maximum: 9 }), accepts("Item"));
  const tighter = doc({ ...schemas({ type: "string" }), Item: holder(ref("Tight")), Tight: { type: "string", minLength: 2, maximum: 5, pattern: "^a" } }, accepts("Item"));
  const looser = doc({ ...schemas({ type: "string" }), Item: holder(ref("Loose")), Loose: { type: "string", maximum: 10 } }, accepts("Item"));
  assert.deepEqual(findBreakingChanges(base, tighter), [
    'Schema "Item" property "state": maximum tightened from 9 to 5 in a request',
    'Schema "Item" property "state": minLength tightened from 1 to 2 in a request',
    'Schema "Item" property "state": pattern changed from null to "^a" in a request',
  ]);
  assert.deepEqual(findBreakingChanges(base, looser), []);
});

test("a scalar component constraint edited in place is judged once, at the component", () => {
  const schemas = (max) => ({ Item: holder(ref("Name")), Other: holder(ref("Name")), Name: { type: "string", maxLength: max } });
  const paths = { ...accepts("Item"), "/api/other": { post: { requestBody: json("Other"), responses: { 204: {} } } } };
  assert.deepEqual(findBreakingChanges(doc(schemas(50), paths), doc(schemas(10), paths)), [
    'Schema "Name": maxLength tightened from 50 to 10 in a request',
  ]);
});

test("inline constraints on a property are not compared, as before", () => {
  const base = doc({ CreateItemRequest: holder({ type: "string" }) });
  const current = doc({ CreateItemRequest: holder({ type: "string", maxLength: 10 }) });
  assert.deepEqual(findBreakingChanges(base, current), []);
});
