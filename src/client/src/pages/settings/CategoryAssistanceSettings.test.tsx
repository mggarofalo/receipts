import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { renderWithQueryClient } from "@/test/test-utils";
import { mockClient, resetMockClient } from "@/test/mock-api-client";
import { CategoryAssistanceSettings } from "./CategoryAssistanceSettings";

vi.mock("@/lib/api-client", () => ({ client: mockClient }));

const current = {
  enabled: false,
  provider: null,
  model: null,
  dailyLimit: 10,
  pendingLimit: 3,
  autoApply: false,
  revision: "11111111-1111-4111-8111-111111111111",
};
const ready = {
  capability: "ready",
  consentEnabled: false,
  suggestionsAvailable: false,
  provider: "jev",
  models: ["jev-1.14.0"],
};
const ok = (data: unknown) => ({
  data,
  error: undefined,
  response: { status: 200 },
});

beforeEach(() => {
  resetMockClient();
  mockClient.GET.mockImplementation(async (path: string) => {
    if (path.endsWith("/status")) return ok(ready);
    if (path.endsWith("/settings")) return ok(current);
    if (path.endsWith("/activity"))
      return ok({
        todayAttempts: 9,
        queued: 1,
        dispatching: 2,
        suggested: 3,
        applied: 8,
        abstained: 4,
        failed: 5,
        stale: 6,
        indeterminate: 7,
        recentFailures: [],
      });
    throw new Error(path);
  });
  mockClient.PUT.mockResolvedValue(
    ok({
      ...current,
      enabled: true,
      provider: "jev",
      model: "jev-1.14.0",
      revision: "22222222-2222-4222-8222-222222222222",
    }),
  );
});

it("keeps settings discoverable without capability and hides provider controls", async () => {
  mockClient.GET.mockImplementation(async (path: string) => {
    if (path.endsWith("/status"))
      return ok({ ...ready, capability: "unavailable", models: [] });
    if (path.endsWith("/settings")) return ok(current);
    throw new Error(path);
  });
  renderWithQueryClient(<CategoryAssistanceSettings />);
  expect(
    await screen.findByText(/provider is unavailable/i),
  ).toBeInTheDocument();
  const guidance = screen.getByText("TYPESAFE_API_KEY").parentElement!;
  expect(guidance).toHaveTextContent(/Create a Jev API key/);
  expect(guidance).toHaveTextContent(/API server environment/);
  expect(guidance).toHaveTextContent(
    /restart the API and check the connection/i,
  );
  expect(guidance).not.toHaveTextContent(
    /User Secrets|local development|dotnet/i,
  );
  expect(within(guidance).getByRole("link")).toHaveAttribute(
    "href",
    "https://github.com/mggarofalo/Receipts/blob/main/docs/jev-setup.md",
  );
  expect(
    screen.getByRole("link", { name: "Back to classification" }),
  ).toHaveAttribute("href", "/classification");
  expect(screen.queryByLabelText("Model")).not.toBeInTheDocument();
  expect(
    screen.getByRole("checkbox", { name: /enable automatic/i }),
  ).toBeDisabled();
  expect(mockClient.GET).not.toHaveBeenCalledWith(
    "/api/category-assistance/activity",
    expect.anything(),
  );
});

it("requires explicit consent, available model, and bounded limits before saving with revision", async () => {
  const user = userEvent.setup();
  renderWithQueryClient(<CategoryAssistanceSettings />);
  const consent = await screen.findByRole("checkbox", {
    name: /enable automatic/i,
  });
  await user.click(consent);
  expect(screen.getByRole("button", { name: "Save settings" })).toBeDisabled();
  await user.selectOptions(screen.getByLabelText("Provider"), "jev");
  await user.selectOptions(screen.getByLabelText("Model"), "jev-1.14.0");
  await user.clear(screen.getByLabelText(/daily request limit/i));
  await user.type(screen.getByLabelText(/daily request limit/i), "5001");
  expect(screen.getByRole("button", { name: "Save settings" })).toBeDisabled();
  await user.clear(screen.getByLabelText(/daily request limit/i));
  await user.type(screen.getByLabelText(/daily request limit/i), "5000");
  await user.click(screen.getByRole("button", { name: "Save settings" }));
  await waitFor(() =>
    expect(mockClient.PUT).toHaveBeenCalledWith(
      "/api/category-assistance/settings",
      expect.objectContaining({
        body: {
          enabled: true,
          provider: "jev",
          model: "jev-1.14.0",
          dailyLimit: 5000,
          pendingLimit: 3,
          autoApply: false,
          expectedRevision: current.revision,
        },
      }),
    ),
  );
  expect(
    await screen.findByText("Assistance settings saved."),
  ).toBeInTheDocument();
});

it("preserves edits on conflict until an explicit revision refresh", async () => {
  const user = userEvent.setup();
  let settingsReads = 0;
  mockClient.GET.mockImplementation(async (path: string) => {
    if (path.endsWith("/status")) return ok(ready);
    if (path.endsWith("/settings"))
      return ok({
        ...current,
        revision: settingsReads++
          ? "33333333-3333-4333-8333-333333333333"
          : current.revision,
      });
    throw new Error(path);
  });
  mockClient.PUT.mockImplementationOnce(async () => ({
    data: undefined,
    error: { detail: "Changed" },
    response: { status: 409 },
  }));
  renderWithQueryClient(<CategoryAssistanceSettings />);
  await screen.findByRole("checkbox", { name: /enable automatic/i });
  await user.clear(screen.getByLabelText(/daily request limit/i));
  await user.type(screen.getByLabelText(/daily request limit/i), "15");
  await user.click(screen.getByRole("button", { name: "Save settings" }));
  expect(
    await screen.findByText(/settings changed elsewhere/i),
  ).toBeInTheDocument();
  expect(screen.getByRole("button", { name: "Save settings" })).toBeDisabled();
  await user.click(screen.getByRole("button", { name: "Refresh revision" }));
  expect(screen.getByLabelText(/daily request limit/i)).toHaveValue(15);
  await user.click(screen.getByRole("button", { name: "Save settings" }));
  await waitFor(() =>
    expect(mockClient.PUT).toHaveBeenLastCalledWith(
      "/api/category-assistance/settings",
      expect.objectContaining({
        body: expect.objectContaining({
          dailyLimit: 15,
          expectedRevision: "33333333-3333-4333-8333-333333333333",
        }),
      }),
    ),
  );
});

it("loads aggregate technical activity only when expanded and distinguishes abstentions from failures", async () => {
  const user = userEvent.setup();
  renderWithQueryClient(<CategoryAssistanceSettings />);
  await screen.findByRole("checkbox", { name: /enable automatic/i });
  expect(mockClient.GET).not.toHaveBeenCalledWith(
    "/api/category-assistance/activity",
    expect.anything(),
  );
  await user.click(
    screen.getByRole("button", { name: "Show technical activity" }),
  );
  const technical = await screen.findByRole("heading", {
    name: "Technical activity",
  });
  const activity = technical.parentElement!;
  expect(
    within(activity).getByText("Abstained (no suggestion)"),
  ).toBeInTheDocument();
  expect(
    within(activity).getByText("Failed (request error)"),
  ).toBeInTheDocument();
  expect(within(activity).getByText("4")).toBeInTheDocument();
  expect(within(activity).getByText("5")).toBeInTheDocument();
  expect(
    within(activity).queryByText("Recent request failures"),
  ).not.toBeInTheDocument();
});

it("shows only safe failure copy in activity", async () => {
  const get = mockClient.GET.getMockImplementation()!;
  mockClient.GET.mockImplementation(async (path: string, options: unknown) =>
    path.endsWith("/activity")
      ? ok({
          todayAttempts: 2,
          queued: 0,
          dispatching: 0,
          suggested: 0,
          applied: 0,
          abstained: 0,
          failed: 2,
          stale: 0,
          indeterminate: 0,
          recentFailures: [
            {
              attemptId: "one",
              failure: "InvalidInput",
              completedAt: "2026-10-26T12:00:00Z",
            },
            {
              attemptId: "two",
              failure: "provider secret detail",
              completedAt: "2026-10-26T12:01:00Z",
            },
          ],
        })
      : get(path, options),
  );
  renderWithQueryClient(<CategoryAssistanceSettings />);
  await userEvent.click(
    screen.getByRole("button", { name: "Show technical activity" }),
  );
  expect(
    await screen.findByText(
      "Category setup could not be used for this request.",
    ),
  ).toBeInTheDocument();
  expect(
    screen.getByText("Category assistance could not complete this request."),
  ).toBeInTheDocument();
  expect(screen.queryByText("provider secret detail")).not.toBeInTheDocument();
});

it.each([true, false])(
  "renders the automatic apply toggle from the server value %s",
  async (autoApply) => {
    const get = mockClient.GET.getMockImplementation()!;
    mockClient.GET.mockImplementation(async (path: string, options: unknown) =>
      path.endsWith("/settings")
        ? ok({ ...current, autoApply })
        : get(path, options),
    );
    renderWithQueryClient(<CategoryAssistanceSettings />);
    const toggle = await screen.findByRole("checkbox", {
      name: /apply strong matches automatically/i,
    });
    if (autoApply) expect(toggle).toBeChecked();
    else expect(toggle).not.toBeChecked();
  },
);

it("sends the automatic apply choice when saving", async () => {
  const user = userEvent.setup();
  renderWithQueryClient(<CategoryAssistanceSettings />);
  const toggle = await screen.findByRole("checkbox", {
    name: /apply strong matches automatically/i,
  });
  expect(
    screen.getByText(/only fills items that have no category/i),
  ).toBeInTheDocument();
  await user.click(toggle);
  expect(toggle).toBeChecked();
  await user.click(screen.getByRole("button", { name: "Save settings" }));
  await waitFor(() =>
    expect(mockClient.PUT).toHaveBeenCalledWith(
      "/api/category-assistance/settings",
      expect.objectContaining({
        body: {
          enabled: false,
          provider: null,
          model: null,
          dailyLimit: 10,
          pendingLimit: 3,
          autoApply: true,
          expectedRevision: current.revision,
        },
      }),
    ),
  );
});

it("shows the automatically applied count in technical activity", async () => {
  const user = userEvent.setup();
  renderWithQueryClient(<CategoryAssistanceSettings />);
  await user.click(
    await screen.findByRole("button", { name: "Show technical activity" }),
  );
  const technical = await screen.findByRole("heading", {
    name: "Technical activity",
  });
  const label = within(technical.parentElement!).getByText(
    "Applied automatically",
  );
  expect(label.nextElementSibling).toHaveTextContent("8");
});

describe("save outcome messages", () => {
  const newer = "33333333-3333-4333-8333-333333333333";

  async function editAndSave(user: ReturnType<typeof userEvent.setup>) {
    await screen.findByRole("checkbox", { name: /enable automatic/i });
    await user.clear(screen.getByLabelText(/daily request limit/i));
    await user.type(screen.getByLabelText(/daily request limit/i), "15");
    await user.click(screen.getByRole("button", { name: "Save settings" }));
  }

  function conflictOnce() {
    mockClient.PUT.mockImplementationOnce(async () => ({
      data: undefined,
      error: { status: 409, detail: "Changed" },
      response: { status: 409 },
    }));
  }

  it("announces a successful save as a status", async () => {
    const user = userEvent.setup();
    renderWithQueryClient(<CategoryAssistanceSettings />);
    await editAndSave(user);
    expect(await screen.findByRole("status")).toHaveTextContent(
      "Assistance settings saved.",
    );
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("raises a failed save as an alert", async () => {
    mockClient.PUT.mockResolvedValueOnce({
      data: undefined,
      error: { status: 400, detail: "Daily limit is too high." },
      response: { status: 400 },
    });
    const user = userEvent.setup();
    renderWithQueryClient(<CategoryAssistanceSettings />);
    await editAndSave(user);
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Daily limit is too high.",
    );
    expect(screen.getByRole("button", { name: "Save settings" })).toBeEnabled();
  });

  it("keeps the refresh action and alerts when refreshing after a conflict fails", async () => {
    let settingsReads = 0;
    mockClient.GET.mockImplementation(async (path: string) => {
      if (path.endsWith("/status")) return ok(ready);
      if (path.endsWith("/settings")) {
        if (settingsReads++ === 0) return ok(current);
        return {
          data: undefined,
          error: { status: 503, detail: "Settings are unavailable." },
          response: { status: 503 },
        };
      }
      throw new Error(path);
    });
    conflictOnce();
    const user = userEvent.setup();
    renderWithQueryClient(<CategoryAssistanceSettings />);
    await editAndSave(user);
    await user.click(
      await screen.findByRole("button", { name: "Refresh revision" }),
    );

    expect(
      await screen.findByText("Settings are unavailable."),
    ).toHaveAttribute("role", "alert");
    expect(
      screen.queryByText(/Current settings loaded/),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole("button", { name: "Refresh revision" }),
    ).toBeEnabled();
    expect(
      screen.getByRole("button", { name: "Save settings" }),
    ).toBeDisabled();
    expect(mockClient.PUT).toHaveBeenCalledTimes(1);
  });

  it("loads the current settings after a conflict and re-enables save", async () => {
    let settingsReads = 0;
    mockClient.GET.mockImplementation(async (path: string) => {
      if (path.endsWith("/status")) return ok(ready);
      if (path.endsWith("/settings"))
        return ok({
          ...current,
          revision: settingsReads++ ? newer : current.revision,
        });
      throw new Error(path);
    });
    conflictOnce();
    const user = userEvent.setup();
    renderWithQueryClient(<CategoryAssistanceSettings />);
    await editAndSave(user);
    await user.click(
      await screen.findByRole("button", { name: "Refresh revision" }),
    );

    expect(
      await screen.findByText(/Current settings loaded/),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: "Refresh revision" }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save settings" })).toBeEnabled();
  });
});
