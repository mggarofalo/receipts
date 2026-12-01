#!/usr/bin/env node

/**
 * Breaking change detection: compares the current openapi/spec.yaml against
 * a base branch version to detect backwards-incompatible API changes.
 *
 * Usage:
 *   node scripts/check-breaking.mjs <git-ref>
 *   node scripts/check-breaking.mjs origin/main
 *
 * The script reads the base spec via `git show <ref>:openapi/spec.yaml`
 * and compares it against the current working copy.
 *
 * Breaking changes detected:
 * - Removed endpoints (method + path)
 * - Removed schemas
 * - Removed properties from existing schemas
 * - Property type changes
 * - Property format changes
 * - New required fields in request schemas (Create*Request, Update*Request)
 * - Changed $ref targets (a $ref to a scalar schema, such as a string enum,
 *   is read through: its type, format, nullability, values and constraints
 *   are compared instead of its name)
 * - Nullability narrowing (nullable → non-nullable)
 * - Enum changes, judged by which way the schema travels. Request schemas are
 *   those reached from an operation's parameters or request body; response
 *   schemas are those reached from its responses; a schema reached both ways
 *   gets both rules; an unreached schema is a request when named "*Request".
 *     Responses (clients receive them): adding an enum to a string, or a $ref
 *     to a string enum schema, removing values and adding values all pass.
 *     Dropping the enum altogether is reported.
 *     Requests (clients send them): widening is safe. Adding values or
 *     dropping the enum passes. Adding an enum or removing values is reported,
 *     because values clients send today may be rejected.
 * - Tightened constraints in requests, for a property that is or was a $ref
 *   to a scalar schema, and for a scalar schema edited in place: a lower
 *   maxLength, maximum or exclusiveMaximum, a higher minLength, minimum or
 *   exclusiveMinimum, or a new or changed pattern, because values clients
 *   send today may be rejected. Responses may tighten freely. Constraints
 *   written inline on a property are not compared.
 *
 * Exits non-zero if any breaking changes are found.
 */

import { readFileSync } from "node:fs";
import { execSync } from "node:child_process";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";
import yaml from "js-yaml";

const ROOT = resolve(import.meta.dirname, "..");
const SPEC_PATH = resolve(ROOT, "openapi/spec.yaml");

function usage() {
  console.error(
    "Usage: node scripts/check-breaking.mjs <git-ref>\n" +
      "Example: node scripts/check-breaking.mjs origin/main",
  );
  process.exit(2);
}

function loadBaseSpec(gitRef) {
  try {
    // Sanitize gitRef to prevent command injection - only allow safe characters
    if (!/^[\w\/\-\.]+$/.test(gitRef)) {
      throw new Error(`Invalid git reference: ${gitRef}`);
    }

    const content = execSync(`git show "${gitRef}:openapi/spec.yaml"`, {
      cwd: ROOT,
      encoding: "utf8",
      stdio: ["pipe", "pipe", "pipe"],
    });
    return yaml.load(content);
  } catch {
    console.error(
      `Could not read openapi/spec.yaml from ref "${gitRef}".\n` +
        "Make sure the ref exists and the file is present on that branch.",
    );
    process.exit(2);
  }
}

function loadCurrentSpec() {
  try {
    return yaml.load(readFileSync(SPEC_PATH, "utf8"));
  } catch (err) {
    console.error(`Failed to load current spec: ${SPEC_PATH}`);
    console.error(err.message);
    process.exit(1);
  }
}

/**
 * Normalize path for comparison: lowercase, replace param names with {_}.
 */
function normalizePath(path) {
  return path.toLowerCase().replace(/\{[^}]+\}/g, "{_}");
}

const HTTP_METHODS = ["get", "post", "put", "delete", "patch", "options", "head"];

/**
 * Extract operations as "METHOD /normalized-path" strings.
 */
function extractOperations(doc) {
  const ops = new Set();
  for (const [path, methods] of Object.entries(doc.paths || {})) {
    for (const method of Object.keys(methods)) {
      if (HTTP_METHODS.includes(method)) {
        ops.add(`${method.toUpperCase()} ${normalizePath(path)}`);
      }
    }
  }
  return ops;
}

/**
 * Normalize a type value for comparison.
 */
function normalizeType(typeValue) {
  if (typeValue === undefined || typeValue === null) return null;
  if (Array.isArray(typeValue)) return [...typeValue].sort().join("|");
  return String(typeValue);
}

/**
 * Extract $ref target name from a schema.
 */
function extractRef(schema) {
  if (!schema) return null;
  if (schema.$ref) return schema.$ref.replace("#/components/schemas/", "");
  if (schema.oneOf) {
    for (const item of schema.oneOf) {
      if (item.$ref) return item.$ref.replace("#/components/schemas/", "");
    }
  }
  return null;
}

/**
 * Check if a schema is nullable.
 */
function isNullable(schema) {
  if (!schema) return false;
  if (Array.isArray(schema.type) && schema.type.includes("null")) return true;
  if (schema.oneOf) {
    return schema.oneOf.some((item) => item.type === "null" || item.type === null);
  }
  return false;
}

/**
 * Whether a schema name is a request schema (sent by clients).
 */
function isRequestSchema(name) {
  return name.endsWith("Request");
}

const SCHEMA_REF_PREFIX = "#/components/schemas/";

/**
 * Follow a local "#/components/<section>/<name>" reference.
 */
function resolveLocalRef(doc, ref) {
  if (typeof ref !== "string" || !ref.startsWith("#/components/")) return undefined;
  const [section, name] = ref.slice("#/components/".length).split("/");
  return doc.components?.[section]?.[name];
}

/**
 * Add the name of every component schema referenced anywhere inside `value`
 * to `into`. References to other components (parameters, request bodies,
 * responses) are followed, because the schemas they carry travel the same way.
 */
function collectSchemaRefs(doc, value, into, seen = new Set()) {
  if (Array.isArray(value)) {
    for (const item of value) collectSchemaRefs(doc, item, into, seen);
  } else if (value && typeof value === "object") {
    const ref = value.$ref;
    if (typeof ref === "string" && !seen.has(ref)) {
      seen.add(ref);
      if (ref.startsWith(SCHEMA_REF_PREFIX)) into.add(ref.slice(SCHEMA_REF_PREFIX.length));
      else collectSchemaRefs(doc, resolveLocalRef(doc, ref), into, seen);
    }
    for (const child of Object.values(value)) collectSchemaRefs(doc, child, into, seen);
  }
  return into;
}

/**
 * Add every schema reachable from the named ones to the set.
 */
function closeOverSchemas(doc, names) {
  const queue = [...names];
  while (queue.length > 0) {
    const schema = doc.components?.schemas?.[queue.pop()];
    for (const name of collectSchemaRefs(doc, schema, new Set())) {
      if (!names.has(name)) {
        names.add(name);
        queue.push(name);
      }
    }
  }
  return names;
}

/**
 * Which schemas clients send (request bodies and parameters) and which they
 * receive (responses), found by walking every operation. A schema can be both.
 */
function schemaDirections(doc) {
  const request = new Set();
  const response = new Set();
  for (const item of Object.values(doc.paths || {})) {
    collectSchemaRefs(doc, item.parameters, request);
    for (const method of HTTP_METHODS) {
      const op = item[method];
      if (!op) continue;
      collectSchemaRefs(doc, [op.parameters, op.requestBody], request);
      collectSchemaRefs(doc, op.responses, response);
    }
  }
  return { request: closeOverSchemas(doc, request), response: closeOverSchemas(doc, response) };
}

/**
 * Which ways a schema travels. Schemas no operation reaches fall back to the
 * name rule: "*Request" is sent by clients, anything else is received.
 */
function directionOf(name, ...directionMaps) {
  const request = directionMaps.some((d) => d.request.has(name));
  const response = directionMaps.some((d) => d.response.has(name));
  if (request || response) return { request, response };
  return isRequestSchema(name) ? { request: true, response: false } : { request: false, response: true };
}

/**
 * A scalar enum: a schema that lists its values and has no properties.
 */
function isScalarEnum(schema) {
  return Boolean(schema) && Array.isArray(schema.enum) && !schema.properties;
}

const SCALAR_TYPES = new Set(["string", "integer", "number", "boolean", "null"]);

/**
 * A scalar component: an enum, or a schema whose only types are primitives,
 * with no structure of its own. A $ref to one is read through.
 */
function isScalarSchema(schema) {
  if (!schema || schema.properties || schema.items || schema.$ref) return false;
  if (schema.oneOf || schema.anyOf || schema.allOf) return false;
  if (Array.isArray(schema.enum)) return true;
  const types = [schema.type ?? []].flat();
  return types.length > 0 && types.every((type) => SCALAR_TYPES.has(type));
}

function enumValues(schema) {
  return schema.enum.filter((value) => value !== null);
}

/**
 * A scalar schema's declared type, or the type its enum values imply when it
 * declares none ("enum: [a, b]" and "type: string, enum: [a, b]" send the
 * same strings).
 */
function scalarTypes(schema) {
  if (schema.type !== undefined || !Array.isArray(schema.enum)) return [schema.type ?? []].flat();
  const types = schema.enum.map((value) =>
    value === null ? "null" : Number.isInteger(value) ? "integer" : typeof value,
  );
  return [...new Set(types)];
}

/**
 * The wire shape of a property. A $ref to a scalar component (alone, or in a
 * oneOf with null) is read through, so a property that moves from an inline
 * string to a named enum keeps its type and format, and a component that
 * gains or loses its enum in place keeps the type of every property using it.
 */
function propertyShape(prop, schemas) {
  const ref = extractRef(prop);
  const target = ref ? schemas[ref] : undefined;
  const nullableRef =
    Array.isArray(prop.oneOf) &&
    prop.oneOf.every((item) => item.$ref || item.type === "null") &&
    prop.oneOf.some((item) => item.type === "null");
  if (isScalarSchema(target) && (prop.$ref || nullableRef)) {
    const types = scalarTypes(target);
    return {
      type: normalizeType(nullableRef ? [...new Set([...types, "null"])] : types),
      format: target.format || null,
      objectRef: null,
      scalarRef: ref,
      values: Array.isArray(target.enum) ? enumValues(target) : null,
      constraints: constraintsOf(target),
    };
  }
  return {
    type: normalizeType(prop.type),
    format: prop.format || null,
    objectRef: ref,
    scalarRef: null,
    values: Array.isArray(prop.enum) ? enumValues(prop) : null,
    constraints: constraintsOf(prop),
  };
}

const UPPER_BOUNDS = ["maxLength", "maximum", "exclusiveMaximum"];
const LOWER_BOUNDS = ["minLength", "minimum", "exclusiveMinimum"];

/**
 * The value constraints of a scalar schema. Only numeric bounds are kept, so
 * OpenAPI 3.0 boolean exclusiveMaximum/exclusiveMinimum flags are ignored.
 */
function constraintsOf(schema) {
  const constraints = {};
  for (const key of [...UPPER_BOUNDS, ...LOWER_BOUNDS]) {
    if (typeof schema[key] === "number") constraints[key] = schema[key];
  }
  if (typeof schema.pattern === "string") constraints.pattern = schema.pattern;
  return constraints;
}

/**
 * Constraint rules. Only requests are judged: a tighter bound or a new or
 * changed pattern may reject values clients send today. A response that
 * tightens only narrows what clients receive.
 */
function compareConstraints(label, base, current, direction, flag) {
  if (!direction.request) return;
  for (const key of UPPER_BOUNDS) {
    if (current[key] !== undefined && (base[key] === undefined || current[key] < base[key])) {
      flag(`${label}: ${key} tightened from ${base[key] ?? "none"} to ${current[key]} in a request`);
    }
  }
  for (const key of LOWER_BOUNDS) {
    if (current[key] !== undefined && (base[key] === undefined || current[key] > base[key])) {
      flag(`${label}: ${key} tightened from ${base[key] ?? "none"} to ${current[key]} in a request`);
    }
  }
  if (current.pattern !== undefined && current.pattern !== base.pattern) {
    flag(`${label}: pattern changed from ${JSON.stringify(base.pattern ?? null)} to ${JSON.stringify(current.pattern)} in a request`);
  }
}

function isNullableShape(shape) {
  return shape.type?.split("|").includes("null") ?? false;
}

function quoteAll(values) {
  return values.map((value) => JSON.stringify(value)).join(", ");
}

/**
 * Enum rules. `base` and `current` are value lists, or null for "any value".
 * Clients send requests, so a request may widen (add values, drop the enum)
 * but not narrow. A response may narrow, and may also add values; only
 * dropping its enum altogether is reported.
 */
function compareEnums(label, base, current, direction, flag) {
  if (base === null && current === null) return;
  if (direction.response && base !== null && current === null) {
    flag(`${label}: enum removed from a response (any value may now be returned)`);
  }
  if (direction.request) {
    if (base === null && current !== null) {
      flag(`${label}: enum added to a request (values clients send today may now be rejected)`);
    } else if (current !== null) {
      const removed = base.filter((value) => !current.includes(value));
      if (removed.length > 0) {
        flag(`${label}: enum value(s) ${quoteAll(removed)} removed from a request (clients may still send them)`);
      }
    }
  }
}

/**
 * Compare schemas between base and current to detect breaking changes.
 */
function compareSchemas(baseDoc, currentDoc, flag) {
  const baseSchemas = baseDoc.components?.schemas || {};
  const currentSchemas = currentDoc.components?.schemas || {};
  const baseDirections = schemaDirections(baseDoc);
  const currentDirections = schemaDirections(currentDoc);

  // Removed schemas
  for (const name of Object.keys(baseSchemas)) {
    if (!(name in currentSchemas)) {
      flag(`Schema removed: "${name}"`);
      continue;
    }

    const baseSch = baseSchemas[name];
    const currSch = currentSchemas[name];

    // Scalar component values and constraints
    const direction = directionOf(name, baseDirections, currentDirections);
    if (isScalarEnum(baseSch) || isScalarEnum(currSch)) {
      compareEnums(
        `Schema "${name}"`,
        isScalarEnum(baseSch) ? enumValues(baseSch) : null,
        isScalarEnum(currSch) ? enumValues(currSch) : null,
        direction,
        flag,
      );
    }
    if (isScalarSchema(baseSch) && isScalarSchema(currSch)) {
      compareConstraints(`Schema "${name}"`, constraintsOf(baseSch), constraintsOf(currSch), direction, flag);
    }
    const baseProps = baseSch.properties || {};
    const currProps = currSch.properties || {};

    // Removed properties
    for (const prop of Object.keys(baseProps)) {
      if (!(prop in currProps)) {
        flag(`Schema "${name}": property "${prop}" removed`);
        continue;
      }

      const baseProp = baseProps[prop];
      const currProp = currProps[prop];

      const baseShape = propertyShape(baseProp, baseSchemas);
      const currShape = propertyShape(currProp, currentSchemas);

      // Type change
      if (baseShape.type !== currShape.type) {
        flag(
          `Schema "${name}" property "${prop}": type changed from "${baseShape.type}" to "${currShape.type}"`,
        );
      }

      // Format change
      if (baseShape.format !== currShape.format) {
        flag(
          `Schema "${name}" property "${prop}": format changed from "${baseShape.format}" to "${currShape.format}"`,
        );
      }

      // $ref change. A $ref to a scalar schema is read through above, so only
      // references to other schemas are compared by name.
      if ((baseShape.objectRef || currShape.objectRef) && baseShape.objectRef !== currShape.objectRef) {
        flag(
          `Schema "${name}" property "${prop}": $ref changed from "${baseShape.objectRef ?? baseShape.scalarRef}" to "${currShape.objectRef ?? currShape.scalarRef}"`,
        );
      }

      // Enum values and constraints. The same scalar component on both sides
      // is judged once, at the component, rather than once per property.
      if (!(baseShape.scalarRef && baseShape.scalarRef === currShape.scalarRef)) {
        const label = `Schema "${name}" property "${prop}"`;
        compareEnums(label, baseShape.values, currShape.values, direction, flag);
        // Constraints are compared only through a scalar $ref, which used to
        // be caught as a $ref change. Inline constraints were never compared.
        if (baseShape.scalarRef || currShape.scalarRef) {
          compareConstraints(label, baseShape.constraints, currShape.constraints, direction, flag);
        }
      }

      // Nullability narrowing (nullable → non-nullable is breaking)
      const baseNullable = isNullable(baseProp) || isNullableShape(baseShape);
      const currNullable = isNullable(currProp) || isNullableShape(currShape);
      if (baseNullable && !currNullable) {
        flag(
          `Schema "${name}" property "${prop}": nullability narrowed (was nullable, now non-nullable)`,
        );
      }
    }

    // New required fields in request schemas (breaks existing clients)
    if (isRequestSchema(name)) {
      const baseRequired = new Set(baseSch.required || []);
      const currRequired = new Set(currSch.required || []);
      for (const field of currRequired) {
        if (!baseRequired.has(field)) {
          flag(
            `Schema "${name}": new required field "${field}" added (breaks existing clients)`,
          );
        }
      }
    }
  }
}

/**
 * Compare two OpenAPI documents and return one message per breaking change.
 */
export function findBreakingChanges(baseDoc, currentDoc) {
  /** @type {string[]} */
  const breaking = [];
  const flag = (msg) => breaking.push(msg);

  // 1. Removed endpoints
  const baseOps = extractOperations(baseDoc);
  const currentOps = extractOperations(currentDoc);

  for (const op of baseOps) {
    if (!currentOps.has(op)) {
      flag(`Endpoint removed: ${op}`);
    }
  }

  // 2. Schema-level breaking changes
  compareSchemas(baseDoc, currentDoc, flag);

  return breaking;
}

function main() {
  const gitRef = process.argv[2];
  if (!gitRef) {
    usage();
  }

  const breaking = findBreakingChanges(loadBaseSpec(gitRef), loadCurrentSpec());

  if (breaking.length > 0) {
    console.error("Breaking API changes detected:\n");
    for (const b of breaking) {
      console.error(`  - ${b}`);
    }
    console.error(
      `\n${breaking.length} breaking change(s) found.` +
        "\nIf intentional, add the 'breaking-changes-allowed' label to the PR.",
    );
    process.exit(1);
  }

  console.log("No breaking API changes detected.");
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  main();
}
