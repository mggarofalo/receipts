import { describe, expect, it } from "vitest";
import {
  classificationChange,
  categoryPaths,
  currentCategoryChoice,
  rebaseCategoryChoice,
  type CategoryChoice,
  type CategoryNode,
  type CategoryRevision,
} from "./category-paths";

describe("categoryPaths", () => {
  it("retains parent choices and arbitrary-depth paths with repeated leaf names", () => {
    const nodes: CategoryNode[] = Array.from({ length: 120 }, (_, index) => ({
      id: String(index),
      parentId: index ? String(index - 1) : null,
      name: `Level ${index}`,
      archived: false,
    }));
    nodes.push({ id: "other", name: "Level 119", archived: false });
    const paths = categoryPaths(nodes);
    expect(paths).toHaveLength(121);
    expect(paths.find((row) => row.node.id === "119")?.path).toHaveLength(120);
    expect(paths.find((row) => row.node.id === "0")?.label).toBe("Level 0");
    expect(paths.find((row) => row.node.id === "other")?.path).toHaveLength(1);
  });

  it("excludes archived, orphaned and cyclic paths", () => {
    expect(
      categoryPaths([
        { id: "archive", name: "Archive", archived: true },
        { id: "child", name: "Child", parentId: "archive", archived: false },
        { id: "orphan", name: "Orphan", parentId: "missing", archived: false },
        { id: "cycle", name: "Cycle", parentId: "cycle", archived: false },
      ]),
    ).toEqual([]);
  });
});

it("preserves an existing explicit Unclassified assignment when nullable categoryId is omitted", () => {
  expect(
    classificationChange(
      { categoryId: null, taxonomyRevisionId: "r1", path: [] },
      { assignmentId: "a1", taxonomyRevisionId: "r1", recordedPath: [] },
      "op1",
    ),
  ).toBeUndefined();
});

describe("currentCategoryChoice", () => {
  const revision = (id: string, nodes: CategoryNode[]): CategoryRevision => ({
    id,
    sequence: 1,
    recordedAt: "2026-10-23T00:00:00Z",
    actor: "fixture",
    reason: "fixture",
    operationId: "op",
    affectedCount: 0,
    nodes,
  });
  const tree = (): CategoryNode[] => [
    { id: "food", name: "Food", parentId: null, archived: false },
    { id: "fruit", name: "Fruit", parentId: "food", archived: false },
    { id: "old", name: "Old", parentId: null, archived: true },
    { id: "old-child", name: "Old child", parentId: "old", archived: false },
  ];

  it("pins a live category to the given revision with its full path", () => {
    const current = revision("revision-2", tree());
    expect(currentCategoryChoice(current, "fruit")).toEqual({
      categoryId: "fruit",
      taxonomyRevisionId: "revision-2",
      path: [current.nodes[0], current.nodes[1]],
    });
  });

  it.each([
    ["an archived category", "old"],
    ["a category under an archived parent", "old-child"],
    ["an id the tree does not hold", "missing"],
    ["a null id", null],
    ["an undefined id", undefined],
  ])("returns undefined for %s", (_, categoryId) => {
    expect(
      currentCategoryChoice(revision("revision-1", tree()), categoryId),
    ).toBeUndefined();
  });

  it("returns undefined while no revision is loaded", () => {
    expect(currentCategoryChoice(undefined, "fruit")).toBeUndefined();
  });

  it("indexes each nodes array once and re-indexes a new one", () => {
    const nodes = tree();
    const first = revision("revision-1", nodes);
    expect(currentCategoryChoice(first, "fruit")).toBeDefined();
    // The index is keyed by the nodes array, so a node added to the same
    // array afterwards is not seen: revisions are immutable snapshots.
    nodes.push({ id: "late", name: "Late", parentId: null, archived: false });
    expect(currentCategoryChoice(first, "late")).toBeUndefined();
    expect(
      currentCategoryChoice(revision("revision-2", [...nodes]), "late"),
    ).toMatchObject({ categoryId: "late", taxonomyRevisionId: "revision-2" });
  });
});

describe("rebaseCategoryChoice", () => {
  const revision = (id: string, nodes: CategoryNode[]): CategoryRevision => ({
    id,
    sequence: 1,
    recordedAt: "2026-10-23T00:00:00Z",
    actor: "fixture",
    reason: "fixture",
    operationId: "op",
    affectedCount: 0,
    nodes,
  });
  const food: CategoryNode = {
    id: "food",
    name: "Food",
    parentId: null,
    archived: false,
  };
  const fruit: CategoryNode = {
    id: "fruit",
    name: "Fruit",
    parentId: "food",
    archived: false,
  };
  const drinks: CategoryNode = {
    id: "drinks",
    name: "Drinks",
    parentId: null,
    archived: false,
  };
  // Fruit as it was picked from revision-1, under Food.
  const picked: CategoryChoice = {
    categoryId: "fruit",
    taxonomyRevisionId: "revision-1",
    path: [food, fruit],
  };

  it("returns the same choice when it is already on the revision", () => {
    // The tree is deliberately different: nothing is compared on a matching id.
    expect(rebaseCategoryChoice(picked, revision("revision-1", []))).toBe(
      picked,
    );
  });

  it("re-pins an unchanged category to the newer revision", () => {
    // A sibling was created, which is what publishes a new revision mid-entry.
    const current = revision("revision-2", [{ ...food }, { ...fruit }, drinks]);
    expect(rebaseCategoryChoice(picked, current)).toEqual({
      categoryId: "fruit",
      taxonomyRevisionId: "revision-2",
      path: [food, fruit],
    });
  });

  it("re-pins Unclassified, which no tree change can alter", () => {
    expect(
      rebaseCategoryChoice(
        { categoryId: null, taxonomyRevisionId: "revision-1", path: [] },
        revision("revision-2", [drinks]),
      ),
    ).toEqual({ categoryId: null, taxonomyRevisionId: "revision-2", path: [] });
  });

  it.each<[string, CategoryNode[]]>([
    ["the category was renamed", [food, { ...fruit, name: "Fresh fruit" }]],
    ["an ancestor was renamed", [{ ...food, name: "Groceries" }, fruit]],
    [
      "the category moved to another parent",
      [food, drinks, { ...fruit, parentId: "drinks" }],
    ],
    ["the category moved to the root", [food, { ...fruit, parentId: null }]],
    ["the category was archived", [food, { ...fruit, archived: true }]],
    ["an ancestor was archived", [{ ...food, archived: true }, fruit]],
    ["the category is no longer in the tree", [food]],
  ])("returns undefined when %s", (_, nodes) => {
    expect(
      rebaseCategoryChoice(picked, revision("revision-2", nodes)),
    ).toBeUndefined();
  });
});
