import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { renderWithProviders } from "@/test/test-utils";
import { taxonomyFixture } from "@/test/taxonomy-fixture";
import type { CategoryNode, CategoryRevision } from "@/lib/category-paths";
import { mockMutationResult, mockQueryResult } from "@/test/mock-hooks";
import "@/test/setup-combobox-polyfills";
import { NewReceiptPage } from "./NewReceiptPage";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { AuthProvider } from "@/contexts/AuthContext";
import { AppearanceProvider } from "@/contexts/AppearanceContext";
import { TooltipProvider } from "@/components/ui/tooltip";
import { MemoryRouter } from "react-router";
import { createAppQueryClient } from "@/lib/query-client";
import { clearTokens, getAccessToken, setTokens } from "@/lib/auth";
import type { QueryClient } from "@tanstack/react-query";

vi.hoisted(() => vi.stubEnv("VITE_API_URL", "http://new-receipt.session.test"));
afterAll(() => vi.unstubAllEnvs());
beforeAll(() => {
  // Radix Select (the "Paid from" control) needs pointer capture in jsdom.
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.setPointerCapture ??= () => {};
  Element.prototype.releasePointerCapture ??= () => {};
});

vi.mock("@/hooks/usePageTitle", () => ({
  usePageTitle: vi.fn(),
}));

const mockCreateCompleteReceiptAsync = vi.fn();

vi.mock("@/hooks/useReceipts", () => ({
  useCreateCompleteReceipt: vi.fn(() =>
    mockMutationResult({ mutateAsync: mockCreateCompleteReceiptAsync }),
  ),
}));

// The tree the save reads to re-pin item types. Only items carrying a category
// choice make the page ask for it.
const mockRefetchTaxonomy = vi.fn();

vi.mock("@/hooks/useCategoryTaxonomy", () => ({
  useRefetchCurrentTaxonomy: vi.fn(() => mockRefetchTaxonomy),
}));

vi.mock("@/hooks/useLocationHistory", () => ({
  useLocationHistory: vi.fn(() => ({
    locations: [],
    options: [{ value: "Walmart", label: "Walmart" }],
    add: vi.fn(),
    clear: vi.fn(),
  })),
}));

// The page's budget choices read these lists; empty by default so the header
// shows only the location combobox, as when no envelopes or occasions exist.
vi.mock("@/hooks/useEnvelopes", () => ({
  useEnvelopes: vi.fn(() => ({
    ...mockQueryResult({
      data: { data: [] },
      isSuccess: true,
      isLoading: false,
    }),
    envelopes: [],
  })),
  useOccasions: vi.fn(() => ({
    ...mockQueryResult({
      data: { data: [] },
      isSuccess: true,
      isLoading: false,
    }),
    occasions: [],
  })),
}));

const mockNavigate = vi.fn();

type BlockerLike = {
  state: "unblocked" | "blocked" | "proceeding";
  proceed: ReturnType<typeof vi.fn>;
  reset: ReturnType<typeof vi.fn>;
};
const mockBlocker: BlockerLike = {
  state: "unblocked",
  proceed: vi.fn(),
  reset: vi.fn(),
};
type ShouldBlock = (args: {
  currentLocation: { pathname: string };
  nextLocation: { pathname: string };
}) => boolean;
let capturedShouldBlock: ShouldBlock | undefined;
// The real useBlocker hands back a new object whenever its state changes, so
// effects keyed on the blocker re-run. Mirror that: same object while the
// state is unchanged, a fresh snapshot (sharing proceed/reset) when it moves.
let lastBlocker: BlockerLike | undefined;
function currentBlocker(): BlockerLike {
  if (lastBlocker?.state !== mockBlocker.state) {
    lastBlocker = { ...mockBlocker };
  }
  return lastBlocker;
}

vi.mock("react-router", async (importOriginal) => {
  const actual = await importOriginal<typeof import("react-router")>();
  return {
    ...actual,
    useNavigate: vi.fn(() => mockNavigate),
    // MemoryRouter (used by the test wrapper) is not a data router, so the real
    // useBlocker would throw. Capture the predicate so tests can exercise the
    // "has unsaved data" gate directly, and return a controllable blocker.
    useBlocker: (shouldBlock: ShouldBlock) => {
      capturedShouldBlock = shouldBlock;
      return currentBlocker();
    },
  };
});

// Wrap useForm so a test can make the header form's own validation throw —
// a failure outside saveReceipt's try/catch. Only the page calls useForm here;
// the sections that build their own forms are mocked below.
let lastHeaderForm: { trigger: (...args: never[]) => Promise<boolean> } | null =
  null;
vi.mock("react-hook-form", async (importOriginal) => {
  const actual = await importOriginal<typeof import("react-hook-form")>();
  return {
    ...actual,
    useForm: ((...args: Parameters<typeof actual.useForm>) => {
      const form = actual.useForm(...args);
      lastHeaderForm = form;
      return form;
    }) as typeof actual.useForm,
  };
});

vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn() },
}));

// Mock child sections to isolate page logic
vi.mock("./TransactionsSection", () => ({
  TransactionsSection: ({
    onChange,
  }: {
    transactions: unknown[];
    receiptDate: string;
    onChange: (data: unknown[]) => void;
  }) => (
    <div data-testid="transactions-section">
      <button
        onClick={() =>
          onChange([
            {
              id: "t1",
              cardId: "card-1",
              accountId: "acct-1",
              amount: 55,
              date: "2024-01-15",
            },
          ])
        }
      >
        Add Transaction
      </button>
    </div>
  ),
}));

// The items "Add Categorised Items" hands the page; a test sets them first.
let categorisedItems: unknown[] = [];

vi.mock("./LineItemsSection", () => ({
  LineItemsSection: ({
    items,
    onChange,
  }: {
    items: { id: string; description: string }[];
    onChange: (data: unknown[]) => void;
  }) => (
    <div data-testid="line-items-section">
      <ul aria-label="Entered items">
        {items.map((item) => (
          <li key={item.id}>{item.description}</li>
        ))}
      </ul>
      <button onClick={() => onChange(categorisedItems)}>
        Add Categorised Items
      </button>
      <button
        onClick={() =>
          onChange([
            {
              id: "i1",
              receiptItemCode: "",
              description: "Milk",
              quantity: 1,
              unitPrice: 50,
            },
          ])
        }
      >
        Add Item
      </button>
      <button
        onClick={() =>
          onChange([
            {
              id: "i2",
              receiptItemCode: "",
              description: "Gift wrap",
              quantity: 1,
              unitPrice: 50,
              envelopeId: "env-gifts",
            },
          ])
        }
      >
        Add Overridden Item
      </button>
    </div>
  ),
}));

vi.mock("./AdjustmentsSection", () => ({
  AdjustmentsSection: ({
    onChange,
  }: {
    adjustments: unknown[];
    onChange: (data: unknown[]) => void;
  }) => (
    <div data-testid="adjustments-section">
      <button
        onClick={() =>
          onChange([
            {
              id: "a1",
              type: "Other",
              amount: 5,
              description: "Delivery fee",
            },
          ])
        }
      >
        Add Adjustment
      </button>
    </div>
  ),
}));

// The page's submit handler, so a test can await a submit that rejects
// instead of leaving the rejection unhandled behind a click.
let capturedOnSubmit: (() => void) | undefined;
vi.mock("./BalanceSidebar", () => ({
  BalanceSidebar: ({
    onSubmit,
    onCancel,
    isSubmitting,
    subtotal,
    taxAmount,
    adjustmentTotal,
    transactionTotal,
  }: {
    subtotal: number;
    taxAmount: number;
    adjustmentTotal: number;
    transactionTotal: number;
    isSubmitting: boolean;
    onSubmit: () => void;
    onCancel: () => void;
  }) => {
    capturedOnSubmit = onSubmit;
    return (
      <div data-testid="balance-sidebar">
        <span>Balance details</span>
        <span data-testid="sidebar-adjustment-total">{adjustmentTotal}</span>
        <span data-testid="sidebar-subtotal">{subtotal}</span>
        <span data-testid="sidebar-payment-total">{transactionTotal}</span>
        <span data-testid="sidebar-tax">{taxAmount}</span>
        <button onClick={onSubmit} disabled={isSubmitting}>
          {isSubmitting ? "Submitting..." : "Submit Receipt"}
        </button>
        <button onClick={onCancel}>Cancel</button>
      </div>
    );
  },
}));

describe("NewReceiptPage", () => {
  it("does not toast or navigate from a real pending receipt write after the session changes", async () => {
    const { toast } = await import("sonner");
    const mockedHooks = await import("@/hooks/useReceipts");
    const actualHooks = await vi.importActual<
      typeof import("@/hooks/useReceipts")
    >("@/hooks/useReceipts");
    const originalImplementation = vi
      .mocked(mockedHooks.useCreateCompleteReceipt)
      .getMockImplementation()!;
    vi.mocked(mockedHooks.useCreateCompleteReceipt).mockImplementation(
      actualHooks.useCreateCompleteReceipt,
    );
    let finishResponse!: () => void;
    let markStarted!: () => void;
    const responseGate = new Promise<void>((resolve) => {
      finishResponse = resolve;
    });
    const requestStarted = new Promise<void>((resolve) => {
      markStarted = resolve;
    });
    const server = setupServer(
      http.post("*/api/receipts/complete", async () => {
        markStarted();
        await responseGate;
        return HttpResponse.json({
          receipt: { id: "Alice-receipt" },
          items: [],
          transactions: [],
          adjustments: [],
        });
      }),
    );
    server.listen({ onUnhandledRequest: "error" });
    const token = (user: string) =>
      `e30.${btoa(JSON.stringify({ sub: user, email: user, role: "User" }))}.sig`;
    setTokens(token("Alice"), "Alice-refresh");
    const clients: QueryClient[] = [];
    const factory = () => {
      const client = createAppQueryClient();
      clients.push(client);
      return client;
    };
    const view = render(
      <AuthProvider queryClientFactory={factory}>
        <MemoryRouter>
          <AppearanceProvider>
            <TooltipProvider>
              <NewReceiptPage />
            </TooltipProvider>
          </AppearanceProvider>
        </MemoryRouter>
      </AuthProvider>,
    );
    try {
      const user = userEvent.setup();
      await user.click(screen.getByRole("combobox"));
      await user.click(await screen.findByText("Walmart"));
      const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
      await user.click(dateInput);
      await user.type(dateInput, "01/15/2024");
      await user.click(screen.getAllByText("Add Transaction")[0]);
      await user.click(screen.getAllByText("Add Item")[0]);
      await user.click(screen.getAllByText("Submit Receipt")[0]);
      await requestStarted;
      const oldMutation = clients[0].getMutationCache().getAll()[0];

      await act(async () => {
        clearTokens();
        setTokens(token("Bob"), "Bob-refresh");
        finishResponse();
      });
      await waitFor(() => expect(oldMutation.state.status).not.toBe("pending"));

      expect(oldMutation.state.error).toMatchObject({ name: "AbortError" });
      expect(toast.error).not.toHaveBeenCalled();
      expect(toast.success).not.toHaveBeenCalled();
      expect(mockNavigate).not.toHaveBeenCalled();
      expect(getAccessToken()).toBe(token("Bob"));
    } finally {
      view.unmount();
      finishResponse();
      server.close();
      clients.forEach((client) => client.clear());
      clearTokens();
      vi.mocked(mockedHooks.useCreateCompleteReceipt).mockImplementation(
        originalImplementation,
      );
    }
  });

  beforeEach(() => {
    vi.clearAllMocks();
    mockBlocker.state = "unblocked";
    lastBlocker = undefined;
    capturedShouldBlock = undefined;
    categorisedItems = [];
    mockCreateCompleteReceiptAsync.mockResolvedValue({
      receipt: { id: "receipt-123" },
      transactions: [],
      items: [],
    });
  });

  it("renders the page heading", () => {
    renderWithProviders(<NewReceiptPage />);
    expect(
      screen.getByRole("heading", { name: /new receipt/i }),
    ).toBeInTheDocument();
  });

  it("renders receipt header, transactions, line items, and adjustments sections", () => {
    renderWithProviders(<NewReceiptPage />);
    expect(screen.getByText(/^Location/)).toBeInTheDocument();
    expect(screen.getByTestId("transactions-section")).toBeInTheDocument();
    expect(screen.getByTestId("line-items-section")).toBeInTheDocument();
    expect(screen.getByTestId("adjustments-section")).toBeInTheDocument();
  });

  it("treats a newly entered adjustment as unsaved receipt data", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    await user.click(screen.getByRole("button", { name: "Add Adjustment" }));

    expect(
      capturedShouldBlock!({
        currentLocation: { pathname: "/receipts/new" },
        nextLocation: { pathname: "/dashboard" },
      }),
    ).toBe(true);
  });

  it("renders balance sidebar", () => {
    renderWithProviders(<NewReceiptPage />);
    expect(screen.getByText("Balance details")).toBeInTheDocument();
  });

  it("places payments before items with one reachable save action", () => {
    renderWithProviders(<NewReceiptPage />);
    const items = screen.getByTestId("line-items-section");
    const payments = screen.getByTestId("transactions-section");
    expect(
      payments.compareDocumentPosition(items) &
        Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(
      screen.getAllByRole("button", { name: "Submit Receipt" }),
    ).toHaveLength(1);
    expect(screen.getAllByRole("button", { name: "Cancel" })).toHaveLength(1);
    const stickyBar = document.querySelector(".sticky.bottom-0");
    expect(stickyBar).toContainElement(
      screen.getByRole("button", { name: "Submit Receipt" }),
    );
    expect(stickyBar).toContainElement(screen.getByTestId("balance-sidebar"));
    expect(stickyBar?.contains(items)).toBe(false);
  });

  it("leaves focus with the browser when entry opens", () => {
    renderWithProviders(<NewReceiptPage />);
    expect(screen.getByRole("combobox")).not.toHaveFocus();
  });

  it("navigates directly to /receipts when cancel clicked with no data", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Click the first cancel button (there are two — desktop and mobile)
    const cancelButtons = screen.getAllByText("Cancel");
    await user.click(cancelButtons[0]);
    expect(mockNavigate).toHaveBeenCalledWith("/receipts");
  });

  it("shows discard dialog when cancel clicked after entering data", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Add a transaction to make the form dirty
    await user.click(screen.getAllByText("Add Transaction")[0]);

    // Click cancel
    const cancelButtons = screen.getAllByText("Cancel");
    await user.click(cancelButtons[0]);

    expect(screen.getByText("Discard receipt?")).toBeInTheDocument();
  });

  it("discards and navigates when Discard is clicked", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Add data
    await user.click(screen.getAllByText("Add Transaction")[0]);

    // Open discard dialog
    const cancelButtons = screen.getAllByText("Cancel");
    await user.click(cancelButtons[0]);

    // Click Discard
    await user.click(screen.getByText("Discard"));
    expect(mockNavigate).toHaveBeenCalledWith("/receipts");
  });

  it("continues editing when Continue editing is clicked", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Add data
    await user.click(screen.getAllByText("Add Transaction")[0]);

    // Open discard dialog
    const cancelButtons = screen.getAllByText("Cancel");
    await user.click(cancelButtons[0]);

    // Click Continue editing
    await user.click(screen.getByText("Continue editing"));
    expect(screen.queryByText("Discard receipt?")).not.toBeInTheDocument();
  });

  it("shows error toast when submitting without transactions", async () => {
    const { toast } = await import("sonner");
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Fill header (location is a combobox — select Walmart)
    const combobox = screen.getByRole("combobox");
    await user.click(combobox);
    const walmart = await screen.findByText("Walmart");
    await user.click(walmart);

    // Fill date
    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");

    // Add an item but no transaction
    await user.click(screen.getAllByText("Add Item")[0]);

    // Submit
    const submitButtons = screen.getAllByText("Submit Receipt");
    await user.click(submitButtons[0]);

    await vi.waitFor(() => {
      expect(toast.error).toHaveBeenCalledWith("Add at least one transaction.");
    });
  });

  it("shows error toast when submitting without line items", async () => {
    const { toast } = await import("sonner");
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Fill header
    const combobox = screen.getByRole("combobox");
    await user.click(combobox);
    const walmart = await screen.findByText("Walmart");
    await user.click(walmart);

    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");

    // Add a transaction but no items
    await user.click(screen.getAllByText("Add Transaction")[0]);

    // Submit
    const submitButtons = screen.getAllByText("Submit Receipt");
    await user.click(submitButtons[0]);

    await vi.waitFor(() => {
      expect(toast.error).toHaveBeenCalledWith("Add at least one line item.");
    });
  });

  it("submits receipt successfully with all data", async () => {
    const { toast } = await import("sonner");
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Fill header
    const combobox = screen.getByRole("combobox");
    await user.click(combobox);
    const walmart = await screen.findByText("Walmart");
    await user.click(walmart);

    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");

    // Add transaction and item
    await user.click(screen.getAllByText("Add Transaction")[0]);
    await user.click(screen.getAllByText("Add Item")[0]);

    // Submit
    const submitButtons = screen.getAllByText("Submit Receipt");
    await user.click(submitButtons[0]);

    await vi.waitFor(() => {
      expect(mockCreateCompleteReceiptAsync).toHaveBeenCalledWith(
        expect.objectContaining({
          receipt: expect.objectContaining({
            location: "Walmart",
          }),
          transactions: [
            {
              cardId: "card-1",
              amount: 55,
              date: "2024-01-15",
            },
          ],
          items: [
            expect.objectContaining({
              description: "Milk",
            }),
          ],
        }),
      );
    });
    // Legacy labels are retired: complete-receipt items carry none.
    const [request] = mockCreateCompleteReceiptAsync.mock.calls[0];
    expect(request.items[0]).not.toHaveProperty("category");
    expect(request.items[0]).not.toHaveProperty("subcategory");

    expect(toast.success).toHaveBeenCalledWith("Receipt saved");
    expect(mockNavigate).toHaveBeenCalledWith("/receipts/receipt-123");
  });

  it("passes updated amounts to the single sticky balance surface", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    await user.click(screen.getAllByText("Add Transaction")[0]);
    await user.click(screen.getAllByText("Add Item")[0]);
    await user.click(screen.getByRole("button", { name: "Add Adjustment" }));

    const stickyBar = document.querySelector(".sticky.bottom-0");
    expect(stickyBar).toContainElement(screen.getByTestId("balance-sidebar"));
    expect(screen.getByTestId("sidebar-adjustment-total")).toHaveTextContent(
      "5",
    );
    expect(screen.getByTestId("sidebar-subtotal")).toHaveTextContent("50");
    expect(screen.getByTestId("sidebar-payment-total")).toHaveTextContent("55");
  });

  it("includes adjustments in the complete-receipt payload", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    const combobox = screen.getByRole("combobox");
    await user.click(combobox);
    await user.click(await screen.findByText("Walmart"));
    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");
    await user.click(screen.getAllByText("Add Transaction")[0]);
    await user.click(screen.getAllByText("Add Item")[0]);
    await user.click(screen.getByRole("button", { name: "Add Adjustment" }));
    await user.click(screen.getAllByText("Submit Receipt")[0]);

    await vi.waitFor(() =>
      expect(mockCreateCompleteReceiptAsync).toHaveBeenCalledWith(
        expect.objectContaining({
          adjustments: [
            {
              type: "Other",
              amount: 5,
              description: "Delivery fee",
            },
          ],
        }),
      ),
    );
  });

  it("shows error toast when submission fails", async () => {
    const { toast } = await import("sonner");
    mockCreateCompleteReceiptAsync.mockRejectedValueOnce(
      new Error("Server error"),
    );
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Fill header
    const combobox = screen.getByRole("combobox");
    await user.click(combobox);
    const walmart = await screen.findByText("Walmart");
    await user.click(walmart);

    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");

    // Add transaction and item
    await user.click(screen.getAllByText("Add Transaction")[0]);
    await user.click(screen.getAllByText("Add Item")[0]);

    // Submit
    const submitButtons = screen.getAllByText("Submit Receipt");
    await user.click(submitButtons[0]);

    await vi.waitFor(() => {
      expect(toast.error).toHaveBeenCalledWith("Failed to create receipt.");
    });
  });

  it("surfaces the actionable ProblemDetails validation message", async () => {
    const { toast } = await import("sonner");
    mockCreateCompleteReceiptAsync.mockRejectedValueOnce({
      status: 400,
      title: "One or more validation errors occurred.",
      errors: {
        Adjustments: ["Receipt total must equal the transaction total."],
      },
    });
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    const combobox = screen.getByRole("combobox");
    await user.click(combobox);
    await user.click(await screen.findByText("Walmart"));
    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");
    await user.click(screen.getAllByText("Add Transaction")[0]);
    await user.click(screen.getAllByText("Add Item")[0]);
    await user.click(screen.getAllByText("Submit Receipt")[0]);

    await vi.waitFor(() => {
      expect(toast.error).toHaveBeenCalledWith(
        "Receipt total must equal the transaction total.",
      );
      expect(
        document.querySelector("[aria-live='polite'][aria-atomic='true']"),
      ).toHaveTextContent("Receipt total must equal the transaction total.");
    });
  });

  it("moves focus to the first invalid field when submitting with an invalid header", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Leave the header empty (location and date are required)
    // Submit directly — should fail validation
    const submitButtons = screen.getAllByText("Submit Receipt");
    await user.click(submitButtons[0]);

    await vi.waitFor(() => {
      expect(screen.getByRole("combobox")).toHaveFocus();
    });
  });

  it("announces an error summary in the aria-live region when submit fails validation", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Submit with empty header — validation fails
    const submitButtons = screen.getAllByText("Submit Receipt");
    await user.click(submitButtons[0]);

    await vi.waitFor(() => {
      const liveRegion = document.querySelector(
        "[aria-live='polite'][aria-atomic='true']",
      );
      expect(liveRegion).not.toBeNull();
      expect(liveRegion?.textContent?.trim()).toBeTruthy();
    });
  });

  // RECEIPTS-785 — unsaved-work guard (useBlocker + discard dialog).
  it("blocks in-app navigation when there is unsaved data (but not same-path)", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Enter data via the (mocked) transactions section.
    await user.click(screen.getAllByText("Add Transaction")[0]);

    expect(capturedShouldBlock).toBeDefined();
    // Navigating away from /receipts/new is blocked...
    expect(
      capturedShouldBlock!({
        currentLocation: { pathname: "/receipts/new" },
        nextLocation: { pathname: "/dashboard" },
      }),
    ).toBe(true);
    // ...but a same-path navigation is not.
    expect(
      capturedShouldBlock!({
        currentLocation: { pathname: "/receipts/new" },
        nextLocation: { pathname: "/receipts/new" },
      }),
    ).toBe(false);
  });

  it("does not block navigation when the form is empty", () => {
    renderWithProviders(<NewReceiptPage />);
    expect(capturedShouldBlock).toBeDefined();
    expect(
      capturedShouldBlock!({
        currentLocation: { pathname: "/receipts/new" },
        nextLocation: { pathname: "/dashboard" },
      }),
    ).toBe(false);
  });

  it("stops blocking after a successful save", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    // Fill header + add a transaction and an item so the submit succeeds.
    const combobox = screen.getByRole("combobox");
    await user.click(combobox);
    const walmart = await screen.findByText("Walmart");
    await user.click(walmart);
    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");
    await user.click(screen.getAllByText("Add Transaction")[0]);
    await user.click(screen.getAllByText("Add Item")[0]);

    await user.click(screen.getAllByText("Submit Receipt")[0]);
    await vi.waitFor(() => {
      expect(mockNavigate).toHaveBeenCalledWith("/receipts/receipt-123");
    });

    // The guard must not block the post-save redirect.
    expect(
      capturedShouldBlock!({
        currentLocation: { pathname: "/receipts/new" },
        nextLocation: { pathname: "/receipts/receipt-123" },
      }),
    ).toBe(false);
  });

  it("opens the discard dialog when the blocker reports a blocked navigation", () => {
    mockBlocker.state = "blocked";
    renderWithProviders(<NewReceiptPage />);
    expect(screen.getByText("Discard receipt?")).toBeInTheDocument();
  });

  it("proceeds the blocked navigation when Discard is confirmed", async () => {
    const user = userEvent.setup();
    mockBlocker.state = "blocked";
    renderWithProviders(<NewReceiptPage />);

    await user.click(screen.getByText("Discard"));
    expect(mockBlocker.proceed).toHaveBeenCalled();
  });

  it("releases the blocked navigation when Continue editing is chosen", async () => {
    const user = userEvent.setup();
    mockBlocker.state = "blocked";
    renderWithProviders(<NewReceiptPage />);

    await user.click(screen.getByText("Continue editing"));
    expect(mockBlocker.reset).toHaveBeenCalledTimes(1);
    expect(mockBlocker.proceed).not.toHaveBeenCalled();
    expect(screen.queryByText("Discard receipt?")).not.toBeInTheDocument();
  });

  it("keeps one dialog open when a second navigation is blocked while it is showing", async () => {
    const { toast } = await import("sonner");
    mockBlocker.state = "blocked";
    const view = renderWithProviders(<NewReceiptPage />);
    expect(screen.getAllByText("Discard receipt?")).toHaveLength(1);

    // A second blocked navigation (e.g. browser back): the router hands back a
    // new blocked object, so the page's effect runs again.
    lastBlocker = undefined;
    view.rerender(<NewReceiptPage />);

    expect(screen.getAllByText("Discard receipt?")).toHaveLength(1);
    expect(mockBlocker.reset).not.toHaveBeenCalled();
    expect(mockBlocker.proceed).not.toHaveBeenCalled();
    // Accepted as a repeat request, not refused as if a save were running.
    expect(toast.info).not.toHaveBeenCalled();
  });

  it("lets unknown items remain ordinary receipt entries without a review nag", async () => {
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);
    await user.click(screen.getByRole("button", { name: "Add Item" }));
    expect(screen.queryByText(/items? needs? review/)).not.toBeInTheDocument();
    expect(screen.queryByText("Review on save")).not.toBeInTheDocument();
  });

  it("sends the receipt's paid-from envelope, occasion and each item's override", async () => {
    const { useEnvelopes, useOccasions } = await import("@/hooks/useEnvelopes");
    vi.mocked(useEnvelopes).mockReturnValue({
      ...mockQueryResult({ isSuccess: true, isLoading: false }),
      envelopes: [
        { id: "env-groceries", name: "Groceries", isActive: true },
        { id: "env-gifts", name: "Gifts", isActive: true },
      ],
    });
    vi.mocked(useOccasions).mockReturnValue({
      ...mockQueryResult({ isSuccess: true, isLoading: false }),
      occasions: [{ id: "occ-birthday", name: "Birthday", isActive: true }],
    });
    const user = userEvent.setup();
    renderWithProviders(<NewReceiptPage />);

    await user.click(screen.getByRole("combobox", { name: /^Location/ }));
    await user.click(await screen.findByText("Walmart"));
    const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
    await user.click(dateInput);
    await user.type(dateInput, "01/15/2024");
    await user.click(screen.getByRole("combobox", { name: "Paid from" }));
    await user.click(screen.getByRole("option", { name: "Groceries" }));
    await user.click(screen.getByRole("button", { name: "Add occasion" }));
    await user.click(screen.getByRole("menuitemradio", { name: "Birthday" }));
    await user.click(screen.getAllByText("Add Transaction")[0]);
    await user.click(
      screen.getByRole("button", { name: "Add Overridden Item" }),
    );
    await user.click(screen.getAllByText("Submit Receipt")[0]);

    await vi.waitFor(() => {
      expect(mockCreateCompleteReceiptAsync).toHaveBeenCalledWith(
        expect.objectContaining({
          receipt: expect.objectContaining({
            paidFromEnvelopeId: "env-groceries",
            occasionId: "occ-birthday",
          }),
          items: [
            expect.objectContaining({
              description: "Gift wrap",
              envelopeId: "env-gifts",
            }),
          ],
        }),
      );
    });
  });

  // An item type is pinned to the tree it was picked from, and
  // a category created partway through entry publishes a newer tree.
  describe("item types picked before the tree changed", () => {
    const [food, dairy] = taxonomyFixture.nodes;
    const currentRevisionId = "95000000-0000-4000-8000-0000000000ff";
    const currentTaxonomy = (nodes: CategoryNode[]): CategoryRevision => ({
      ...taxonomyFixture,
      id: currentRevisionId,
      sequence: 2,
      nodes,
    });
    const dairyItem = (id: string, description: string) => ({
      id,
      receiptItemCode: "",
      description,
      quantity: 1,
      unitPrice: 50,
      // Picked from the fixture tree, which is no longer the current one.
      categoryChoice: {
        categoryId: dairy.id,
        taxonomyRevisionId: taxonomyFixture.id,
        path: [food, dairy],
      },
      categoryOperationId: `operation-${id}`,
    });

    async function fillAndSubmit(user: ReturnType<typeof userEvent.setup>) {
      await user.click(screen.getByRole("combobox", { name: /^Location/ }));
      await user.click(await screen.findByText("Walmart"));
      const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
      await user.click(dateInput);
      await user.type(dateInput, "01/15/2024");
      await user.click(screen.getByRole("button", { name: "Add Transaction" }));
      await user.click(
        screen.getByRole("button", { name: "Add Categorised Items" }),
      );
      await user.click(screen.getByRole("button", { name: "Submit Receipt" }));
    }

    it("sends each item type pinned to the current tree when its category is unchanged", async () => {
      categorisedItems = [dairyItem("i1", "Milk")];
      mockRefetchTaxonomy.mockResolvedValue(
        currentTaxonomy([
          food,
          dairy,
          { id: "new", name: "Bakery", parentId: food.id, archived: false },
        ]),
      );
      const user = userEvent.setup();
      renderWithProviders(<NewReceiptPage />);
      await fillAndSubmit(user);

      await vi.waitFor(() =>
        expect(mockCreateCompleteReceiptAsync).toHaveBeenCalledTimes(1),
      );
      const [request] = mockCreateCompleteReceiptAsync.mock.calls[0];
      expect(request.items[0].classification).toEqual({
        categoryId: dairy.id,
        taxonomyRevisionId: currentRevisionId,
        expectedAssignmentId: null,
        operationId: "operation-i1",
        reason: "Category selected during receipt entry",
      });
      expect(mockNavigate).toHaveBeenCalledWith("/receipts/receipt-123");
    });

    it.each<[string, CategoryNode[]]>([
      ["renamed", [food, { ...dairy, name: "Milk products" }]],
      ["archived", [food, { ...dairy, archived: true }]],
    ])(
      "keeps the draft and names the items to re-choose when their category was %s",
      async (_, nodes) => {
        const { toast } = await import("sonner");
        categorisedItems = [dairyItem("i1", "Milk"), dairyItem("i2", "Cheese")];
        mockRefetchTaxonomy.mockResolvedValue(currentTaxonomy(nodes));
        const user = userEvent.setup();
        renderWithProviders(<NewReceiptPage />);
        await fillAndSubmit(user);

        const message =
          "Categories changed while you were entering this receipt. Choose the item type again for: Milk, Cheese.";
        await vi.waitFor(() =>
          expect(toast.error).toHaveBeenCalledWith(message),
        );
        expect(
          document.querySelector("[aria-live='polite'][aria-atomic='true']"),
        ).toHaveTextContent(message);
        expect(mockCreateCompleteReceiptAsync).not.toHaveBeenCalled();
        expect(mockNavigate).not.toHaveBeenCalled();
        // The draft is still on the page, ready to be corrected and resubmitted.
        const entered = within(
          screen.getByRole("list", { name: "Entered items" }),
        );
        expect(entered.getByText("Milk")).toBeInTheDocument();
        expect(entered.getByText("Cheese")).toBeInTheDocument();
        expect(
          screen.getByRole("button", { name: "Submit Receipt" }),
        ).toBeEnabled();
      },
    );

    it("does not read the tree when no item carries an item type", async () => {
      const user = userEvent.setup();
      renderWithProviders(<NewReceiptPage />);
      categorisedItems = [
        {
          id: "i1",
          receiptItemCode: "",
          description: "Milk",
          quantity: 1,
          unitPrice: 50,
        },
      ];
      await fillAndSubmit(user);

      await vi.waitFor(() =>
        expect(mockCreateCompleteReceiptAsync).toHaveBeenCalledTimes(1),
      );
      expect(mockRefetchTaxonomy).not.toHaveBeenCalled();
    });
  });

  // One lifecycle owns submit and discard, so a save in flight
  // cannot be doubled, discarded, or raced by a blocked navigation.
  describe("while a save is in flight", () => {
    function deferSave() {
      let resolve!: (value: unknown) => void;
      let reject!: (reason: unknown) => void;
      mockCreateCompleteReceiptAsync.mockImplementation(
        () =>
          new Promise((res, rej) => {
            resolve = res;
            reject = rej;
          }),
      );
      return {
        resolve: () =>
          resolve({
            receipt: { id: "receipt-123" },
            transactions: [],
            items: [],
          }),
        reject: (error: unknown) => reject(error),
      };
    }

    async function fillValidForm(user: ReturnType<typeof userEvent.setup>) {
      // By name: an earlier test leaves envelopes mocked, adding "Paid from".
      await user.click(screen.getByRole("combobox", { name: /^Location/ }));
      await user.click(await screen.findByText("Walmart"));
      const dateInput = screen.getByPlaceholderText("MM/DD/YYYY");
      await user.click(dateInput);
      await user.type(dateInput, "01/15/2024");
      await user.click(screen.getAllByText("Add Transaction")[0]);
      await user.click(screen.getAllByText("Add Item")[0]);
    }

    async function startSave(user: ReturnType<typeof userEvent.setup>) {
      await user.click(screen.getByRole("button", { name: "Submit Receipt" }));
      await vi.waitFor(() => {
        expect(mockCreateCompleteReceiptAsync).toHaveBeenCalledTimes(1);
      });
    }

    it("starts only one save when Submit is invoked twice before it resolves", async () => {
      const save = deferSave();
      const user = userEvent.setup();
      renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);

      // Two submits with no render between them, so the button's disabled
      // state cannot help — only the lifecycle can refuse the second.
      const submit = capturedOnSubmit!;
      act(() => {
        submit();
        submit();
      });

      await vi.waitFor(() => {
        expect(mockCreateCompleteReceiptAsync).toHaveBeenCalled();
      });
      await act(async () => {
        save.resolve();
      });
      await vi.waitFor(() => {
        expect(mockNavigate).toHaveBeenCalledWith("/receipts/receipt-123");
      });
      expect(mockCreateCompleteReceiptAsync).toHaveBeenCalledTimes(1);
      expect(mockNavigate).toHaveBeenCalledTimes(1);
    });

    it("ignores Cancel while saving and navigates only to the saved receipt", async () => {
      const save = deferSave();
      const user = userEvent.setup();
      renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);
      await startSave(user);

      // The mocked sidebar never disables Cancel, so this exercises the
      // page's own guard rather than the button's disabled state.
      await user.click(screen.getByRole("button", { name: "Cancel" }));
      expect(screen.queryByText("Discard receipt?")).not.toBeInTheDocument();
      expect(mockNavigate).not.toHaveBeenCalled();

      await act(async () => {
        save.resolve();
      });
      await vi.waitFor(() => {
        expect(mockNavigate).toHaveBeenCalledWith("/receipts/receipt-123");
      });
      expect(mockNavigate).toHaveBeenCalledTimes(1);
      expect(mockNavigate).not.toHaveBeenCalledWith("/receipts");
    });

    // A sidebar link or browser back arrives mid-save and is blocked.
    function blockNavigationDuringSave(
      view: ReturnType<typeof renderWithProviders>,
    ) {
      expect(
        capturedShouldBlock!({
          currentLocation: { pathname: "/receipts/new" },
          nextLocation: { pathname: "/dashboard" },
        }),
      ).toBe(true);
      mockBlocker.state = "blocked";
      view.rerender(<NewReceiptPage />);
    }

    it("holds a navigation blocked while saving and takes it once the save succeeds", async () => {
      const { toast } = await import("sonner");
      const save = deferSave();
      const user = userEvent.setup();
      const view = renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);
      await startSave(user);

      blockNavigationDuringSave(view);

      // Held: not released, not asked about, but the user is told why.
      expect(mockBlocker.reset).not.toHaveBeenCalled();
      expect(mockBlocker.proceed).not.toHaveBeenCalled();
      expect(screen.queryByText("Discard receipt?")).not.toBeInTheDocument();
      expect(toast.info).toHaveBeenCalledWith(
        "Saving the receipt first. You'll leave once it's saved.",
      );

      await act(async () => {
        save.resolve();
      });
      await vi.waitFor(() => {
        expect(mockBlocker.proceed).toHaveBeenCalledTimes(1);
      });
      expect(toast.success).toHaveBeenCalledWith("Receipt saved");
      expect(mockNavigate).not.toHaveBeenCalledWith("/receipts/receipt-123");
      expect(mockBlocker.reset).not.toHaveBeenCalled();
      expect(screen.queryByText("Discard receipt?")).not.toBeInTheDocument();
    });

    it("asks to discard a held navigation when the save fails, and Discard lets it go", async () => {
      const save = deferSave();
      const user = userEvent.setup();
      const view = renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);
      await startSave(user);
      blockNavigationDuringSave(view);

      await act(async () => {
        save.reject(new Error("Server error"));
      });
      expect(await screen.findByText("Discard receipt?")).toBeInTheDocument();
      expect(mockBlocker.proceed).not.toHaveBeenCalled();

      await user.click(screen.getByText("Discard"));
      expect(mockBlocker.proceed).toHaveBeenCalledTimes(1);
      expect(mockBlocker.reset).not.toHaveBeenCalled();
      expect(mockNavigate).not.toHaveBeenCalled();
    });

    it("asks to discard a held navigation when the save fails, and Continue editing releases it", async () => {
      const save = deferSave();
      const user = userEvent.setup();
      const view = renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);
      await startSave(user);
      blockNavigationDuringSave(view);

      await act(async () => {
        save.reject(new Error("Server error"));
      });
      expect(await screen.findByText("Discard receipt?")).toBeInTheDocument();

      await user.click(screen.getByText("Continue editing"));
      expect(mockBlocker.reset).toHaveBeenCalledTimes(1);
      expect(mockBlocker.proceed).not.toHaveBeenCalled();
      expect(screen.queryByText("Discard receipt?")).not.toBeInTheDocument();
      expect(mockNavigate).not.toHaveBeenCalled();
    });

    it("never blocks the redirect to /login once the session ends mid-save", async () => {
      deferSave();
      const user = userEvent.setup();
      renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);
      await startSave(user);

      const toLogin = {
        currentLocation: { pathname: "/receipts/new" },
        nextLocation: { pathname: "/login" },
      };
      // Same page, same save: blocked while the session it opened in lasts...
      expect(capturedShouldBlock!(toLogin)).toBe(true);

      // ...and let through once logout ends that session.
      act(() => {
        clearTokens();
      });
      expect(capturedShouldBlock!(toLogin)).toBe(false);
      expect(
        capturedShouldBlock!({
          currentLocation: { pathname: "/receipts/new" },
          nextLocation: { pathname: "/dashboard" },
        }),
      ).toBe(false);
    });

    it("returns to editing after a failed save, so Cancel asks to discard again", async () => {
      const { toast } = await import("sonner");
      const save = deferSave();
      const user = userEvent.setup();
      renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);
      await startSave(user);

      await act(async () => {
        save.reject(new Error("Server error"));
      });
      await vi.waitFor(() => {
        expect(toast.error).toHaveBeenCalledWith("Failed to create receipt.");
      });
      expect(
        screen.getByRole("button", { name: "Submit Receipt" }),
      ).toBeEnabled();

      await user.click(screen.getByRole("button", { name: "Cancel" }));
      expect(screen.getByText("Discard receipt?")).toBeInTheDocument();
      expect(mockNavigate).not.toHaveBeenCalled();
    });

    it("returns to editing when validation itself throws, so the page is not stuck submitting", async () => {
      const user = userEvent.setup();
      renderWithProviders(<NewReceiptPage />);
      await fillValidForm(user);

      // A throw from form.trigger escapes saveReceipt's own try/catch, so only
      // handleSubmit's finally can return the lifecycle to editing.
      const trigger = vi
        .spyOn(lastHeaderForm!, "trigger")
        .mockRejectedValueOnce(new Error("validation blew up"));
      await act(async () => {
        await expect(
          (capturedOnSubmit as () => Promise<void>)(),
        ).rejects.toThrow("validation blew up");
      });
      expect(trigger).toHaveBeenCalledTimes(1);
      trigger.mockRestore();

      expect(mockCreateCompleteReceiptAsync).not.toHaveBeenCalled();
      expect(screen.queryByText("Submitting...")).not.toBeInTheDocument();
      expect(
        screen.getByRole("button", { name: "Submit Receipt" }),
      ).toBeEnabled();

      await user.click(screen.getByRole("button", { name: "Cancel" }));
      expect(screen.getByText("Discard receipt?")).toBeInTheDocument();
      expect(mockNavigate).not.toHaveBeenCalled();
    });
  });
});
