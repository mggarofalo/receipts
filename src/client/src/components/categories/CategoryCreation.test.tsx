import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { components } from "@/generated/api";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { renderWithQueryClient } from "@/test/test-utils";
import { taxonomyFixture } from "@/test/taxonomy-fixture";
import { CategoryCreation } from "./CategoryCreation";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

type Revision = components["schemas"]["TaxonomyRevisionResponse"];
type Request = components["schemas"]["TaxonomyChangeRequest"];
type CreateChange = Request["changes"][number];

const food = taxonomyFixture.nodes[0];
const refreshed: Revision = {
  ...taxonomyFixture,
  id: "95000000-0000-4000-8000-000000000099",
  sequence: 2,
  nodes: [
    ...taxonomyFixture.nodes,
    { id: "drinks", name: "Drinks", parentId: null, archived: false },
  ],
};

const writes = () =>
  mockClient.POST.mock.calls
    .filter(([path]) => path === "/api/taxonomy/changes")
    .map(([, options]) => (options as { body: Request }).body);

/** Answers a change with a revision containing the created category. */
function savedFor(body: Request) {
  const change = body.changes[0] as CreateChange;
  return {
    data: {
      ...taxonomyFixture,
      id: "saved-revision",
      sequence: 9,
      nodes: [
        ...taxonomyFixture.nodes,
        {
          id: change.categoryId,
          name: change.name ?? "",
          parentId: change.parentId ?? null,
          archived: false,
        },
      ],
    } satisfies Revision,
    error: undefined,
    response: new Response(null, { status: 200 }),
  };
}

function rejectWith(status: number, detail: string) {
  return {
    data: undefined,
    error: { status, detail },
    response: new Response(null, { status }),
  };
}

function renderForm(onCreated = vi.fn()) {
  renderWithQueryClient(
    <CategoryCreation
      revision={taxonomyFixture}
      suggestedParentId={food.id}
      initialName="Cheese"
      onCreated={onCreated}
      onCancel={vi.fn()}
    />,
  );
  return onCreated;
}

const createButton = () =>
  screen.getByRole("button", { name: "Create and select" });

beforeEach(() => {
  resetMockClient();
});

describe("CategoryCreation", () => {
  it("creates the category under the chosen parent and selects it", async () => {
    mockClient.POST.mockImplementation(async (_path, { body }) =>
      savedFor(body),
    );
    const onCreated = renderForm();

    await userEvent.click(createButton());

    await waitFor(() => expect(onCreated).toHaveBeenCalledTimes(1));
    const body = writes()[0];
    expect(body).toMatchObject({
      expectedRevisionId: taxonomyFixture.id,
      changes: [{ kind: "create", name: "Cheese", parentId: food.id }],
    });
    const created = body.changes[0] as CreateChange;
    expect(onCreated).toHaveBeenCalledWith({
      categoryId: created.categoryId,
      taxonomyRevisionId: "saved-revision",
      path: [
        expect.objectContaining({ id: food.id }),
        expect.objectContaining({ id: created.categoryId, name: "Cheese" }),
      ],
    });
  });

  it("disables the name and parent while the request is in flight", async () => {
    mockClient.POST.mockReturnValue(new Promise(() => {}));
    renderForm();

    await userEvent.click(createButton());

    expect(
      await screen.findByRole("button", { name: "Creating…" }),
    ).toBeDisabled();
    expect(screen.getByLabelText("New category")).toBeDisabled();
    expect(screen.getByLabelText("Parent")).toBeDisabled();
  });

  it("resends the same request after a network failure", async () => {
    mockClient.POST.mockRejectedValueOnce(new TypeError("Failed to fetch"));
    mockClient.POST.mockImplementation(async (_path, { body }) =>
      savedFor(body),
    );
    const onCreated = renderForm();

    await userEvent.click(createButton());
    await userEvent.click(
      await screen.findByRole("button", { name: "Retry creation" }),
    );

    await waitFor(() => expect(onCreated).toHaveBeenCalledTimes(1));
    expect(writes()).toHaveLength(2);
    expect(writes()[1]).toEqual(writes()[0]);
  });

  it("builds a new operation after a rejection", async () => {
    mockClient.POST.mockResolvedValueOnce(
      rejectWith(400, "Name already used."),
    );
    mockClient.POST.mockImplementation(async (_path, { body }) =>
      savedFor(body),
    );
    const onCreated = renderForm();

    await userEvent.click(createButton());
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Name already used.",
    );
    expect(screen.getByLabelText("New category")).toBeEnabled();
    await userEvent.click(createButton());

    await waitFor(() => expect(onCreated).toHaveBeenCalledTimes(1));
    expect(writes()[1].operationId).not.toBe(writes()[0].operationId);
  });

  it("refreshes the tree after a conflict and saves against the new revision", async () => {
    mockClient.POST.mockResolvedValueOnce(rejectWith(409, "The tree changed."));
    mockClient.POST.mockImplementation(async (_path, { body }) =>
      savedFor(body),
    );
    mockClient.GET.mockResolvedValue({
      data: refreshed,
      error: undefined,
      response: new Response(null, { status: 200 }),
    });
    const onCreated = renderForm();

    await userEvent.click(createButton());
    await userEvent.click(
      await screen.findByRole("button", { name: "Refresh tree" }),
    );

    expect(
      await screen.findByText("Tree refreshed. Review the parent, then save."),
    ).toHaveAttribute("role", "status");
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/taxonomy",
      expect.anything(),
    );
    expect(screen.getByRole("option", { name: "Drinks" })).toBeInTheDocument();
    await userEvent.click(createButton());

    await waitFor(() => expect(onCreated).toHaveBeenCalledTimes(1));
    expect(writes()[1].expectedRevisionId).toBe(refreshed.id);
    expect(writes()[1].operationId).not.toBe(writes()[0].operationId);
  });

  it("keeps the conflict while the draft is edited and saves the edit after a refresh", async () => {
    mockClient.POST.mockResolvedValueOnce(rejectWith(409, "The tree changed."));
    mockClient.POST.mockImplementation(async (_path, { body }) =>
      savedFor(body),
    );
    mockClient.GET.mockResolvedValue({
      data: refreshed,
      error: undefined,
      response: new Response(null, { status: 200 }),
    });
    const onCreated = renderForm();

    await userEvent.click(createButton());
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "The tree changed.",
    );
    await userEvent.type(screen.getByLabelText("New category"), "s");

    expect(screen.getByRole("alert")).toHaveTextContent("The tree changed.");
    expect(screen.getByRole("button", { name: "Refresh tree" })).toBeEnabled();
    expect(
      screen.getByRole("button", { name: "Retry creation" }),
    ).toBeDisabled();
    expect(screen.getByLabelText("New category")).toHaveValue("Cheeses");
    expect(writes()).toHaveLength(1);

    await userEvent.click(screen.getByRole("button", { name: "Refresh tree" }));
    await screen.findByText("Tree refreshed. Review the parent, then save.");
    expect(screen.getByLabelText("New category")).toHaveValue("Cheeses");
    await userEvent.click(createButton());

    await waitFor(() => expect(onCreated).toHaveBeenCalledTimes(1));
    expect(writes()).toHaveLength(2);
    expect(writes()[1]).toMatchObject({
      expectedRevisionId: refreshed.id,
      changes: [{ kind: "create", name: "Cheeses", parentId: food.id }],
    });
  });

  it("reports a failed refresh and keeps the refresh action", async () => {
    mockClient.POST.mockResolvedValueOnce(rejectWith(409, "The tree changed."));
    mockClient.GET.mockRejectedValue(new TypeError("Failed to fetch"));
    renderForm();

    await userEvent.click(createButton());
    await userEvent.click(
      await screen.findByRole("button", { name: "Refresh tree" }),
    );

    expect(
      await screen.findByText("Refresh failed. Try again."),
    ).toHaveAttribute("role", "alert");
    expect(screen.getByRole("button", { name: "Refresh tree" })).toBeEnabled();
    expect(writes()).toHaveLength(1);
  });
});
