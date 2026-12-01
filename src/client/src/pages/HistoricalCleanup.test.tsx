import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { renderWithQueryClient } from "@/test/test-utils";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { useLocation } from "react-router";
import { HistoricalCleanup } from "./HistoricalCleanup";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));
vi.mock("@/components/categories/CategoryPathPicker", () => ({
  CategoryPathPicker: ({
    onValueChange,
    ...props
  }: {
    onValueChange: (value: unknown) => void;
    "aria-label"?: string;
  }) => (
    <button
      aria-label={props["aria-label"] ?? "Bulk destination"}
      onClick={() =>
        onValueChange({
          categoryId: "milk",
          taxonomyRevisionId: "rev",
          path: [{ id: "milk", name: "Milk" }],
        })
      }
    >
      Choose Milk
    </button>
  ),
}));

const row = (name: string) => ({
  group: { store: "Shop", rawDescription: name, itemCode: null },
  purchaseCount: 3,
  impactAmount: 12.5,
  impactCurrency: "USD",
  conflict: false,
  migratedBroad: true,
  unresolved: false,
  unassigned: false,
  currentCategories: [
    { categoryId: "dairy", path: "Grocery / Dairy", purchaseCount: 3 },
  ],
  disposition: null,
  dispositionVersion: 0,
});
const progress = (state = "preview", pending = 3) => ({
  operationId: "op-1",
  state,
  total: 3,
  applied: 3 - pending,
  conflicted: 0,
  skipped: 0,
  pending,
  undone: 0,
  undoConflicted: 0,
  undoSkipped: 0,
});
const summary = (state = "preview", pending = 3) => ({
  operationId: "op-1",
  state,
  source: "manual",
  capturedAt: "2026-10-26T00:00:00Z",
  taxonomyRevisionId: "rev",
  reason: "Saved reason",
  groups: [{ group: row("Dairy").group, targetCategoryId: "milk" }],
  progress: progress(state, pending),
});
const success = (data: unknown) => ({
  data,
  error: undefined,
  response: new Response(null, { status: 200 }),
});
/** The RFC 9457 problem document ApiProblem writes, as openapi-fetch delivers it. */
const problemMeta: Record<number, { title: string; section: string }> = {
  409: { title: "Conflict", section: "15.5.10" },
  503: { title: "Service Unavailable", section: "15.6.4" },
};
const failure = (
  detail: string,
  status = 503,
  extensions: Record<string, unknown> = {},
) => {
  const { title, section } = problemMeta[status];
  const error = {
    type: `https://tools.ietf.org/html/rfc9110#section-${section}`,
    title,
    status,
    detail,
    ...extensions,
  };
  return {
    data: undefined,
    error,
    response: new Response(JSON.stringify(error), {
      status,
      headers: { "content-type": "application/problem+json" },
    }),
  };
};

beforeEach(() => {
  resetMockClient();
  mockClient.GET.mockImplementation(
    async (
      path: string,
      options?: { params?: { query?: { offset?: number } } },
    ) => {
      if (path === "/api/taxonomy") return success({ id: "rev", nodes: [] });
      if (path === "/api/historical-reclassifications/groups") {
        const offset = options?.params?.query?.offset ?? 0;
        return success(
          offset === 0
            ? {
                items: [row("Dairy"), row("Bread")],
                totalGroups: 3,
                nextOffset: 25,
              }
            : { items: [row("Eggs")], totalGroups: 3, nextOffset: null },
        );
      }
      if (path === "/api/historical-reclassifications")
        return success({ items: [], nextOffset: null });
      if (path === "/api/historical-reclassifications/{id}")
        return success(progress());
      if (path === "/api/historical-reclassifications/{id}/summary")
        return success(summary());
      if (path === "/api/historical-reclassifications/{id}/items")
        return success({ items: [], undoItems: [], nextOffset: null });
      throw Error(path);
    },
  );
  mockClient.POST.mockResolvedValue(success(progress()));
});

it("orders groups by USD impact and clears a prior page selection", async () => {
  const user = userEvent.setup();
  renderWithQueryClient(<HistoricalCleanup />);
  await screen.findByText("Dairy");
  expect(screen.getAllByText("USD impact: $12.50")).toHaveLength(2);
  await user.click(
    screen.getByRole("checkbox", { name: "Select Dairy at Shop" }),
  );
  expect(screen.getByText("Selected groups (1/25)")).toBeInTheDocument();
  await user.click(screen.getByRole("button", { name: "Next" }));
  await screen.findByText("Eggs");
  await user.selectOptions(
    screen.getByRole("combobox", { name: "Order groups" }),
    "largestAmount",
  );
  await screen.findByText("Dairy");
  expect(screen.queryByText("Selected groups (1/25)")).not.toBeInTheDocument();
  expect(mockClient.GET).toHaveBeenCalledWith(
    "/api/historical-reclassifications/groups",
    expect.objectContaining({
      params: {
        query: expect.objectContaining({
          offset: 0,
          sort: "largestAmount",
          impactCurrency: "USD",
        }),
      },
    }),
  );
});

it("shows loading, a local error, and retry for groups", async () => {
  const original = mockClient.GET.getMockImplementation()!;
  let first = true;
  mockClient.GET.mockImplementation((path: string, options: unknown) => {
    if (path === "/api/historical-reclassifications/groups" && first) {
      first = false;
      return Promise.resolve(failure("Groups unavailable"));
    }
    return original(path, options);
  });
  renderWithQueryClient(<HistoricalCleanup />);
  expect(screen.getByText("Loading purchase groups…")).toBeInTheDocument();
  expect(await screen.findByRole("alert")).toHaveTextContent(
    "Groups unavailable",
  );
  await userEvent.click(screen.getByRole("button", { name: "Retry groups" }));
  expect(await screen.findByText("Dairy")).toBeInTheDocument();
});

it("selects only the visible page and sends explicit choices to preview", async () => {
  renderWithQueryClient(<HistoricalCleanup />);
  await screen.findByText("Dairy");
  await userEvent.click(
    screen.getByRole("checkbox", { name: "Select visible page" }),
  );
  expect(screen.getByText("Selected groups (2/25)")).toBeInTheDocument();
  await userEvent.click(screen.getByRole("button", { name: "Next" }));
  await screen.findByText("Eggs");
  expect(screen.queryByText("Selected groups (2/25)")).not.toBeInTheDocument();
  await userEvent.click(screen.getByRole("button", { name: "Previous" }));
  await screen.findByText("Dairy");
  expect(
    screen.getByRole("checkbox", { name: "Select Dairy at Shop" }),
  ).not.toBeChecked();
  await userEvent.click(screen.getByRole("button", { name: "Next" }));
  await screen.findByText("Eggs");
  await userEvent.click(
    screen.getByRole("checkbox", { name: "Select Eggs at Shop" }),
  );
  expect(screen.getByText("Selected groups (1/25)")).toBeInTheDocument();
  await userEvent.click(
    screen.getByRole("button", { name: "Bulk destination" }),
  );
  await userEvent.type(
    screen.getByRole("textbox", { name: "Reason for reclassification" }),
    "Refine old groceries",
  );
  await userEvent.click(
    screen.getByRole("button", { name: "Capture server preview" }),
  );
  await waitFor(() =>
    expect(mockClient.POST).toHaveBeenCalledWith(
      "/api/historical-reclassifications",
      expect.objectContaining({
        body: expect.objectContaining({
          reason: "Refine old groceries",
          groups: [
            expect.objectContaining({
              group: expect.objectContaining({ rawDescription: "Eggs" }),
              targetCategoryId: "milk",
            }),
          ],
        }),
      }),
    ),
  );
  expect(await screen.findByText("Captured operation")).toBeInTheDocument();
});

it("resumes a saved operation and shows partial progress before another bounded chunk", async () => {
  mockClient.GET.mockImplementation(async (path: string) => {
    if (path === "/api/taxonomy") return success({ id: "rev", nodes: [] });
    if (path === "/api/historical-reclassifications/groups")
      return success({ items: [], totalGroups: 0, nextOffset: null });
    if (path === "/api/historical-reclassifications")
      return success({ items: [], nextOffset: null });
    if (path === "/api/historical-reclassifications/{id}")
      return success(progress("applying", 2));
    if (path === "/api/historical-reclassifications/{id}/summary")
      return success(summary("applying", 2));
    if (path === "/api/historical-reclassifications/{id}/items")
      return success({ items: [], undoItems: [], nextOffset: null });
    throw Error(path);
  });
  mockClient.POST.mockResolvedValue(success(progress("completed", 0)));
  renderWithQueryClient(<HistoricalCleanup />, {
    route: "/categories/cleanup?operation=op-1",
  });
  const current = within(
    await screen.findByRole("region", { name: "Current operation" }),
  );
  expect(
    await current.findByText(/1 applied.*2 pending of 3/),
  ).toBeInTheDocument();
  expect(
    current.getByText(/Dairy.*milk.*current label unavailable/),
  ).toBeInTheDocument();
  await userEvent.click(
    current.getByRole("button", { name: "Apply next 100" }),
  );
  await waitFor(() =>
    expect(mockClient.POST).toHaveBeenCalledWith(
      "/api/historical-reclassifications/{id}/apply",
      expect.objectContaining({
        body: { limit: 100 },
        params: { path: { id: "op-1" } },
      }),
    ),
  );
});

it("blocks apply on an older deep link until captured choices load", async () => {
  const original = mockClient.GET.getMockImplementation()!;
  let finishSummary!: (value: ReturnType<typeof success>) => void;
  const pendingSummary = new Promise<ReturnType<typeof success>>((resolve) => {
    finishSummary = resolve;
  });
  mockClient.GET.mockImplementation((path: string, options: unknown) =>
    path === "/api/historical-reclassifications/{id}/summary"
      ? pendingSummary
      : original(path, options),
  );
  renderWithQueryClient(<HistoricalCleanup />, {
    route: "/categories/cleanup?operation=op-1",
  });
  const current = within(
    await screen.findByRole("region", { name: "Current operation" }),
  );
  expect(
    await current.findByRole("button", { name: "Apply next 100" }),
  ).toBeDisabled();
  expect(current.getByText("Loading captured choices…")).toBeInTheDocument();
  finishSummary(success(summary()));
  expect(
    await current.findByText(/Dairy.*milk.*current label unavailable/),
  ).toBeInTheDocument();
  expect(current.getByRole("button", { name: "Apply next 100" })).toBeEnabled();
  expect(mockClient.GET).toHaveBeenCalledWith(
    "/api/historical-reclassifications/{id}/summary",
    expect.objectContaining({ params: { path: { id: "op-1" } } }),
  );
});

it("retries a disposition with its original CAS version and operation ID", async () => {
  mockClient.PUT.mockResolvedValueOnce(
    failure("Connection lost"),
  ).mockResolvedValueOnce(
    success({
      group: row("Dairy").group,
      disposition: "later",
      version: 1,
      operationId: "saved",
      updatedAt: "2026-10-26T00:00:00Z",
    }),
  );
  renderWithQueryClient(<HistoricalCleanup />);
  const dairy = within((await screen.findByText("Dairy")).closest("li")!);
  await userEvent.click(dairy.getByRole("button", { name: "Later" }));
  expect(
    await dairy.findByRole("button", { name: "Retry Later" }),
  ).toBeInTheDocument();
  await userEvent.click(dairy.getByRole("button", { name: "Retry Later" }));
  await waitFor(() => expect(mockClient.PUT).toHaveBeenCalledTimes(2));
  const first = mockClient.PUT.mock.calls[0][1].body;
  const second = mockClient.PUT.mock.calls[1][1].body;
  expect(second).toEqual(first);
  expect(first.expectedVersion).toBe(0);
  expect(first.operationId).toBeTruthy();
});

it("shows the group buttons again after a disposition is rejected with 409", async () => {
  mockClient.PUT.mockResolvedValueOnce(
    failure("Disposition changed elsewhere", 409),
  );
  renderWithQueryClient(<HistoricalCleanup />);
  const dairy = within((await screen.findByText("Dairy")).closest("li")!);
  await userEvent.click(dairy.getByRole("button", { name: "Later" }));
  expect(
    await screen.findByText(/Disposition changed elsewhere/),
  ).toBeInTheDocument();
  expect(dairy.getByRole("button", { name: "Later" })).toBeEnabled();
  expect(dairy.getByRole("button", { name: "Leave as is" })).toBeEnabled();
  expect(
    dairy.queryByRole("button", { name: "Retry Later" }),
  ).not.toBeInTheDocument();
});

describe("a failed preview", () => {
  async function capturePreview() {
    renderWithQueryClient(<HistoricalCleanup />);
    await screen.findByText("Dairy");
    await userEvent.click(
      screen.getByRole("checkbox", { name: "Select Dairy at Shop" }),
    );
    await userEvent.click(
      screen.getByRole("button", { name: "Bulk destination" }),
    );
    await userEvent.type(
      screen.getByRole("textbox", { name: "Reason for reclassification" }),
      "Refine",
    );
    await userEvent.click(
      screen.getByRole("button", { name: "Capture server preview" }),
    );
  }

  it("keeps the frozen preview for retry and locks paging after a 503", async () => {
    mockClient.POST.mockResolvedValueOnce(failure("Preview timed out"));
    await capturePreview();
    expect(
      await screen.findByRole("button", { name: "Retry server preview" }),
    ).toBeEnabled();
    expect(screen.getByText(/Preview timed out/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Next" })).toBeDisabled();
    expect(
      screen.getByRole("checkbox", { name: "Select Dairy at Shop" }),
    ).toBeDisabled();
  });

  it("unfreezes the choices after a 409 so a fresh preview can be built", async () => {
    mockClient.POST.mockResolvedValueOnce(
      failure("Taxonomy changed since you chose", 409),
    );
    await capturePreview();
    expect(
      await screen.findByText(/Taxonomy changed since you chose/),
    ).toBeInTheDocument();
    expect(
      screen.getByRole("button", { name: "Capture server preview" }),
    ).toBeEnabled();
    expect(
      screen.queryByRole("button", { name: "Retry server preview" }),
    ).not.toBeInTheDocument();
    const dairy = screen.getByRole("checkbox", { name: "Select Dairy at Shop" });
    expect(dairy).toBeEnabled();
    expect(dairy).toBeChecked();
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
  });

  it("disables every group's disposition buttons while the preview awaits retry", async () => {
    mockClient.POST.mockResolvedValueOnce(failure("Preview timed out"));
    await capturePreview();
    await screen.findByRole("button", { name: "Retry server preview" });
    expect(
      screen.getByRole("button", { name: "Discard preview" }),
    ).toBeEnabled();
    for (const name of ["Dairy", "Bread"]) {
      const group = within(screen.getByText(name).closest("li")!);
      expect(group.getByRole("button", { name: "Later" })).toBeDisabled();
      expect(group.getByRole("button", { name: "Leave as is" })).toBeDisabled();
    }
  });

  it("restores capture and paging when a retryable preview is discarded", async () => {
    mockClient.POST.mockResolvedValueOnce(failure("Preview timed out"));
    await capturePreview();
    await userEvent.click(
      await screen.findByRole("button", { name: "Discard preview" }),
    );
    expect(
      screen.getByRole("button", { name: "Capture server preview" }),
    ).toBeEnabled();
    expect(
      screen.queryByRole("button", { name: "Discard preview" }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
    const dairy = screen.getByRole("checkbox", { name: "Select Dairy at Shop" });
    expect(dairy).toBeEnabled();
    expect(dairy).toBeChecked();
  });

  it("refuses to retry a preview whose captured group left the page", async () => {
    mockClient.POST.mockResolvedValueOnce(failure("Preview timed out"));
    await capturePreview();
    await screen.findByRole("button", { name: "Retry server preview" });
    const original = mockClient.GET.getMockImplementation()!;
    mockClient.GET.mockImplementation((path: string, options: unknown) =>
      path === "/api/historical-reclassifications/groups"
        ? Promise.resolve(
            success({ items: [row("Bread")], totalGroups: 2, nextOffset: 25 }),
          )
        : original(path, options),
    );
    const banner = within(
      screen.getByText(/Preview timed out/).closest("[role=alert]")!,
    );
    await userEvent.click(banner.getByRole("button", { name: "Refresh" }));
    await waitFor(() => expect(screen.queryByText("Dairy")).toBeNull());

    expect(
      screen.getByText(/changed or left this page, so it cannot be retried/),
    ).toBeInTheDocument();
    expect(
      screen.getByRole("button", { name: "Retry server preview" }),
    ).toBeDisabled();
    // The panel stays so the preview can still be discarded.
    expect(screen.getByText("Selected groups (0/25)")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Next" })).toBeDisabled();
    expect(
      screen.getByRole("checkbox", { name: "Select Bread at Shop" }),
    ).toBeDisabled();

    await userEvent.click(
      screen.getByRole("button", { name: "Discard preview" }),
    );
    expect(
      screen.queryByText(/changed or left this page/),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole("checkbox", { name: "Select Bread at Shop" }),
    ).toBeEnabled();
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
  });
});

it("replays a disposition that failed on the network and then shows the saved state", async () => {
  let saved = false;
  const original = mockClient.GET.getMockImplementation()!;
  mockClient.GET.mockImplementation((path: string, options: unknown) =>
    path === "/api/historical-reclassifications/groups" && saved
      ? Promise.resolve(
          success({
            items: [
              { ...row("Dairy"), disposition: "later", dispositionVersion: 1 },
              row("Bread"),
            ],
            totalGroups: 2,
            nextOffset: null,
          }),
        )
      : original(path, options),
  );
  mockClient.PUT.mockRejectedValueOnce(
    new TypeError("Failed to fetch"),
  ).mockImplementationOnce(async () => {
    saved = true;
    return success({
      group: row("Dairy").group,
      disposition: "later",
      version: 1,
      operationId: "saved",
      updatedAt: "2026-10-26T00:00:00Z",
    });
  });
  renderWithQueryClient(<HistoricalCleanup />);
  const dairy = within((await screen.findByText("Dairy")).closest("li")!);
  await userEvent.click(dairy.getByRole("button", { name: "Later" }));
  await userEvent.click(
    await dairy.findByRole("button", { name: "Retry Later" }),
  );
  expect(
    await dairy.findByRole("button", { name: "Reopen" }),
  ).toBeEnabled();
  expect(
    dairy.queryByRole("button", { name: "Retry Later" }),
  ).not.toBeInTheDocument();
  expect(mockClient.PUT).toHaveBeenCalledTimes(2);
  expect(mockClient.PUT.mock.calls[1][1].body).toEqual(
    mockClient.PUT.mock.calls[0][1].body,
  );
});

describe("undo against a stale taxonomy", () => {
  function completedOperation() {
    const original = mockClient.GET.getMockImplementation()!;
    let taxonomyReads = 0;
    mockClient.GET.mockImplementation((path: string, options: unknown) => {
      if (path === "/api/taxonomy")
        return Promise.resolve(
          success({ id: ++taxonomyReads === 1 ? "rev" : "rev-2", nodes: [] }),
        );
      if (path === "/api/historical-reclassifications/{id}")
        return Promise.resolve(success(progress("completed", 0)));
      if (path === "/api/historical-reclassifications/{id}/summary")
        return Promise.resolve(success(summary("completed", 0)));
      return original(path, options);
    });
    renderWithQueryClient(<HistoricalCleanup />, {
      route: "/categories/cleanup?operation=op-1",
    });
    return () => taxonomyReads;
  }
  const undoBodies = () =>
    mockClient.POST.mock.calls
      .filter(([path]) => path === "/api/historical-reclassifications/{id}/undo")
      .map(([, options]) => options.body);

  async function sendUndo() {
    await userEvent.type(
      await screen.findByRole("textbox", { name: "Undo reason" }),
      "Wrong label",
    );
    await userEvent.click(
      screen.getByRole("button", { name: "Undo next 100 conditionally" }),
    );
  }

  it("rebuilds the undo with the current revision after stale-undo-taxonomy", async () => {
    const taxonomyReads = completedOperation();
    mockClient.POST.mockResolvedValueOnce(
      failure("The taxonomy changed before undo started", 409, {
        code: "stale-undo-taxonomy",
      }),
    ).mockResolvedValueOnce(success(progress("undoing", 0)));
    await sendUndo();
    expect(
      await screen.findByText(/taxonomy changed before undo started/),
    ).toBeInTheDocument();
    const field = screen.getByRole("textbox", { name: "Undo reason" });
    expect(field).toBeEnabled();
    expect(field).toHaveValue("Wrong label");
    await waitFor(() => expect(taxonomyReads()).toBe(2));
    // Let the refetched revision reach the page before the next undo reads it.
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));

    await userEvent.click(
      screen.getByRole("button", { name: "Undo next 100 conditionally" }),
    );
    await waitFor(() => expect(undoBodies()).toHaveLength(2));
    expect(undoBodies()[0]).toEqual(
      expect.objectContaining({ taxonomyRevisionId: "rev", reason: "Wrong label" }),
    );
    expect(undoBodies()[1]).toEqual(
      expect.objectContaining({
        taxonomyRevisionId: "rev-2",
        reason: "Wrong label",
      }),
    );
  });

  it("keeps the frozen undo after a 409 without that code", async () => {
    const taxonomyReads = completedOperation();
    mockClient.POST.mockResolvedValueOnce(
      failure("Some items changed", 409),
    );
    await sendUndo();
    expect(await screen.findByText(/Some items changed/)).toBeInTheDocument();
    const field = screen.getByRole("textbox", { name: "Undo reason" });
    expect(field).toBeDisabled();
    expect(field).toHaveValue("Wrong label");
    expect(taxonomyReads()).toBe(1);
  });
});

it("allows a new selection after returning from a captured preview", async () => {
  renderWithQueryClient(<HistoricalCleanup />);
  await screen.findByText("Dairy");
  await userEvent.click(
    screen.getByRole("checkbox", { name: "Select Dairy at Shop" }),
  );
  await userEvent.click(
    screen.getByRole("button", { name: "Bulk destination" }),
  );
  await userEvent.type(
    screen.getByRole("textbox", { name: "Reason for reclassification" }),
    "First batch",
  );
  await userEvent.click(
    screen.getByRole("button", { name: "Capture server preview" }),
  );
  await screen.findByText("Captured operation");
  await userEvent.click(screen.getByRole("button", { name: "Back to groups" }));
  expect(
    screen.getByRole("checkbox", { name: "Select Bread at Shop" }),
  ).toBeEnabled();
});

it("keeps manual historical category selection and preview without configured Jev", async () => {
  const original = mockClient.GET.getMockImplementation()!;
  mockClient.GET.mockImplementation((path: string, options: unknown) =>
    path === "/api/category-assistance/status"
      ? Promise.resolve(
          success({
            capability: "unavailable",
            suggestionsAvailable: false,
            consentEnabled: false,
          }),
        )
      : original(path, options),
  );
  renderWithQueryClient(<HistoricalCleanup />, {
    auth: {
      user: {
        userId: "manual-user",
        email: "manual@example.test",
        roles: [],
        mustResetPassword: false,
      },
    },
  });
  await screen.findByText("Dairy");
  await waitFor(() =>
    expect(mockClient.GET).toHaveBeenCalledWith(
      "/api/category-assistance/status",
      expect.anything(),
    ),
  );
  expect(
    screen.queryByRole("region", { name: "Historical suggestions" }),
  ).not.toBeInTheDocument();
  expect(
    screen.getByRole("heading", { name: "Recent operations" }),
  ).toBeInTheDocument();
  expect(mockClient.POST).not.toHaveBeenCalled();
  await userEvent.click(
    screen.getByRole("checkbox", { name: "Select Dairy at Shop" }),
  );
  await userEvent.click(
    screen.getByRole("button", { name: "Bulk destination" }),
  );
  await userEvent.type(
    screen.getByRole("textbox", { name: "Reason for reclassification" }),
    "Manual refinement",
  );
  await userEvent.click(
    screen.getByRole("button", { name: "Capture server preview" }),
  );
  await waitFor(() =>
    expect(mockClient.POST).toHaveBeenCalledWith(
      "/api/historical-reclassifications",
      expect.objectContaining({
        body: expect.objectContaining({
          reason: "Manual refinement",
          groups: [expect.objectContaining({ targetCategoryId: "milk" })],
        }),
      }),
    ),
  );
  expect(mockClient.POST).toHaveBeenCalledTimes(1);
});

describe("current operation controls by state", () => {
  function openOperation(state: string, pending: number) {
    const original = mockClient.GET.getMockImplementation()!;
    mockClient.GET.mockImplementation((path: string, options: unknown) => {
      if (path === "/api/historical-reclassifications/{id}")
        return Promise.resolve(success(progress(state, pending)));
      if (path === "/api/historical-reclassifications/{id}/summary")
        return Promise.resolve(success(summary(state, pending)));
      return original(path, options);
    });
    renderWithQueryClient(<HistoricalCleanup />, {
      route: "/categories/cleanup?operation=op-1",
    });
    return screen.findByRole("region", { name: "Current operation" });
  }

  it("says a fully undone operation has nothing left and offers neither apply nor undo", async () => {
    const current = within(await openOperation("undone", 0));
    expect(
      await current.findByText(
        "This operation is fully undone. Nothing is left to apply or undo.",
      ),
    ).toBeInTheDocument();
    expect(
      current.queryByRole("button", { name: "Apply next 100" }),
    ).not.toBeInTheDocument();
    expect(
      current.queryByRole("button", { name: "Cancel remaining" }),
    ).not.toBeInTheDocument();
    expect(
      current.queryByRole("button", { name: "Undo next 100 conditionally" }),
    ).not.toBeInTheDocument();
    expect(
      current.getByRole("button", { name: "Refresh progress" }),
    ).toBeInTheDocument();
  });

  it.each(["completed", "cancelled", "undoing"])(
    "offers undo, not apply, for a %s operation",
    async (state) => {
      const current = within(await openOperation(state, 0));
      expect(
        await current.findByRole("button", {
          name: "Undo next 100 conditionally",
        }),
      ).toBeInTheDocument();
      expect(
        current.queryByRole("button", { name: "Apply next 100" }),
      ).not.toBeInTheDocument();
      expect(current.queryByText(/fully undone/)).not.toBeInTheDocument();
    },
  );

  it.each(["preview", "applying"])(
    "offers apply and cancel, not undo, for a %s operation",
    async (state) => {
      const current = within(await openOperation(state, 2));
      expect(
        await current.findByRole("button", { name: "Apply next 100" }),
      ).toBeInTheDocument();
      expect(
        current.getByRole("button", { name: "Cancel remaining" }),
      ).toBeInTheDocument();
      expect(
        current.queryByRole("button", { name: "Undo next 100 conditionally" }),
      ).not.toBeInTheDocument();
      expect(current.queryByText(/fully undone/)).not.toBeInTheDocument();
    },
  );
});

describe("state scoped to one operation", () => {
  const itemResult = (id: string, name: string) => ({
    item: {
      itemId: id,
      receiptId: `receipt-${id}`,
      group: { store: "Shop", rawDescription: name, itemCode: null },
      itemRevision: `item-rev-${id}`,
      receiptRevision: `receipt-rev-${id}`,
      expectedAssignmentId: null,
      previousCategoryId: "dairy",
      targetCategoryId: "milk",
      applyOperationId: `apply-${id}`,
      undoOperationId: `undo-${id}`,
    },
    state: "pending",
    appliedAssignmentId: null,
    reason: null,
  });
  const forOperation = (id: string, state: string, pending: number) => ({
    ...summary(state, pending),
    operationId: id,
    progress: { ...progress(state, pending), operationId: id },
  });
  type GetOptions = {
    params?: {
      path?: { id?: string };
      query?: { offset?: number | string };
    };
  };

  /** Two operations in the recent list; op-1 has a second page of item evidence. */
  function twoOperations(state: string, pending: number) {
    const original = mockClient.GET.getMockImplementation()!;
    mockClient.GET.mockImplementation((path: string, options?: GetOptions) => {
      const id = options?.params?.path?.id ?? "";
      if (path === "/api/historical-reclassifications")
        return Promise.resolve(
          success({
            items: [
              forOperation("op-1", state, pending),
              forOperation("op-2", state, pending),
            ],
            nextOffset: null,
          }),
        );
      if (path === "/api/historical-reclassifications/{id}")
        return Promise.resolve(
          success({ ...progress(state, pending), operationId: id }),
        );
      if (path === "/api/historical-reclassifications/{id}/summary")
        return Promise.resolve(success(forOperation(id, state, pending)));
      if (path === "/api/historical-reclassifications/{id}/items") {
        const offset = options?.params?.query?.offset ?? 0;
        return Promise.resolve(
          success(
            id === "op-1" && offset === 0
              ? {
                  items: [itemResult("i-1", "First page item")],
                  undoItems: [],
                  nextOffset: 100,
                }
              : {
                  items: [
                    itemResult(`i-${id}-${offset}`, `${id} item at ${offset}`),
                  ],
                  undoItems: [],
                  nextOffset: null,
                },
          ),
        );
      }
      return original(path, options);
    });
  }

  const itemOffsetsRequested = (id: string) =>
    mockClient.GET.mock.calls
      .filter(
        ([path, options]) =>
          path === "/api/historical-reclassifications/{id}/items" &&
          (options as GetOptions | undefined)?.params?.path?.id === id,
      )
      .map(([, options]) => (options as GetOptions).params?.query?.offset);

  it("reads another operation's items from the first page after paging one", async () => {
    twoOperations("preview", 3);
    renderWithQueryClient(<HistoricalCleanup />, {
      route: "/categories/cleanup?operation=op-1",
    });
    const current = within(
      await screen.findByRole("region", { name: "Current operation" }),
    );
    expect(await current.findByText(/First page item/)).toBeInTheDocument();
    await userEvent.click(current.getByRole("button", { name: "Next items" }));
    expect(await current.findByText(/op-1 item at 100/)).toBeInTheDocument();
    expect(itemOffsetsRequested("op-1")).toEqual([0, 100]);

    await userEvent.click(await screen.findByRole("button", { name: /op-2/ }));
    expect(await screen.findByText("Operation ID: op-2")).toBeInTheDocument();
    expect(await screen.findByText(/op-2 item at 0/)).toBeInTheDocument();
    expect(itemOffsetsRequested("op-2")).toEqual([0]);
  });

  it("does not carry an undo reason typed for one operation to another", async () => {
    twoOperations("completed", 0);
    renderWithQueryClient(<HistoricalCleanup />, {
      route: "/categories/cleanup?operation=op-1",
    });
    await userEvent.type(
      await screen.findByRole("textbox", { name: "Undo reason" }),
      "Wrong label",
    );
    expect(screen.getByRole("textbox", { name: "Undo reason" })).toHaveValue(
      "Wrong label",
    );

    await userEvent.click(await screen.findByRole("button", { name: /op-2/ }));
    await screen.findByText("Operation ID: op-2");
    expect(
      await screen.findByRole("textbox", { name: "Undo reason" }),
    ).toHaveValue("");
    expect(
      screen.getByRole("button", { name: "Undo next 100 conditionally" }),
    ).toBeDisabled();
  });
});

it("Back to groups removes only the operation from the URL", async () => {
  function LocationProbe() {
    const location = useLocation();
    return <output aria-label="Location">{location.search}</output>;
  }
  renderWithQueryClient(
    <>
      <HistoricalCleanup />
      <LocationProbe />
    </>,
    { route: "/categories/cleanup?operation=op-1&view=compact" },
  );
  await screen.findByRole("region", { name: "Current operation" });
  expect(screen.getByLabelText("Location")).toHaveTextContent(
    "?operation=op-1&view=compact",
  );
  await userEvent.click(screen.getByRole("button", { name: "Back to groups" }));
  expect(screen.getByLabelText("Location")).toHaveTextContent("?view=compact");
  expect(
    screen.queryByRole("region", { name: "Current operation" }),
  ).not.toBeInTheDocument();
});
