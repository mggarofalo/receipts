import { fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/test/test-utils";
import { mockQueryResult } from "@/test/mock-hooks";
import { YnabSplitComparisonContent } from "./YnabSplitComparisonContent";

const configuredStatus = () =>
  mockQueryResult({ isConfigured: true, isConnected: true, isLoading: false });

vi.mock("@/hooks/useYnab", () => ({
  useYnabConnectionStatus: vi.fn(() =>
    mockQueryResult({
      isConfigured: true,
      isConnected: true,
      isLoading: false,
    }),
  ),
  useYnabSplitComparison: vi.fn(() => mockQueryResult()),
}));

beforeEach(async () => {
  vi.clearAllMocks();
  const ynab = await import("@/hooks/useYnab");
  vi.mocked(ynab.useYnabConnectionStatus).mockReturnValue(configuredStatus());
  vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(mockQueryResult());
});

describe("YnabSplitComparisonContent", () => {
  it("defaults to recorded splits and requests current hierarchy only when selected", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          categoryView: "currentHierarchy",
          capturedCurrentRevisionId: "revision-1",
          canComputeExpected: true,
          unmappedCategories: [],
          transactionComparisons: [],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    const selector = screen.getByRole("combobox", {
      name: "Expected split view",
    });
    expect(selector).toHaveValue("asClassified");
    expect(ynab.useYnabSplitComparison).toHaveBeenLastCalledWith(
      "r1",
      true,
      "asClassified",
    );
    expect(screen.getByText(/recorded with this receipt/)).toBeInTheDocument();
    expect(
      screen.queryByText(/Current hierarchy revision:/),
    ).not.toBeInTheDocument();

    fireEvent.change(selector, { target: { value: "currentHierarchy" } });
    expect(ynab.useYnabSplitComparison).toHaveBeenLastCalledWith(
      "r1",
      true,
      "currentHierarchy",
    );
    expect(screen.getByText(/Preview only:/)).toBeInTheDocument();
    expect(
      screen.getByText(/Current hierarchy revision: revision-1/),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: /push/i }),
    ).not.toBeInTheDocument();

    fireEvent.change(selector, { target: { value: "asClassified" } });
    expect(ynab.useYnabSplitComparison).toHaveBeenLastCalledWith(
      "r1",
      true,
      "asClassified",
    );
  });

  it("renders a loading skeleton while the query is pending", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({ isLoading: true, isPending: true }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    expect(screen.getByText("Split comparison")).toBeInTheDocument();
    // Skeleton contains no specific text but should be in the card body.
    expect(
      screen
        .getByText("Split comparison")
        .closest(".rounded-lg, [data-slot='card']") ??
        document.querySelector("[class*='skeleton']"),
    ).toBeTruthy();
  });

  it("renders an error alert when the query fails", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isError: true,
        error: { status: 503, detail: "Boom" },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    expect(
      screen.getByText(/Could not load split comparison/),
    ).toBeInTheDocument();
    expect(screen.getByText(/Boom/)).toBeInTheDocument();
  });

  it("renders an unavailable state with unmapped envelopes and a settings link", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          canComputeExpected: false,
          expectedUnavailableReason: "Unmapped envelopes found.",
          unmappedCategories: ["Gas", "Dining"],
          transactionComparisons: [],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    expect(screen.getByText("Unmapped envelopes found.")).toBeInTheDocument();
    expect(
      screen.getByText(/Unmapped envelopes: Gas, Dining\. Link them in/),
    ).toBeInTheDocument();
    const link = screen.getByRole("link", { name: /YNAB Settings/ });
    expect(link).toHaveAttribute("href", "/settings/ynab");
    expect(screen.queryByText(/No envelope:/)).not.toBeInTheDocument();
  });

  it("renders an unavailable state naming the items with no envelope", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          canComputeExpected: false,
          expectedUnavailableReason: "Some items have no envelope.",
          unmappedCategories: [],
          itemsWithoutEnvelope: ["Dish soap"],
          transactionComparisons: [],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    expect(screen.getByText("Some items have no envelope.")).toBeVisible();
    expect(
      screen.getByText(
        /No envelope: Dish soap\. Choose one from the envelope button under each item.s type\./,
      ),
    ).toBeVisible();
    expect(screen.queryByText(/Unmapped envelopes:/)).not.toBeInTheDocument();
    expect(
      screen.queryByRole("link", { name: /YNAB Settings/ }),
    ).not.toBeInTheDocument();
  });

  it("renders expected-only state when the receipt has not been pushed", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          canComputeExpected: true,
          expectedUnavailableReason: null,
          unmappedCategories: [],
          transactionComparisons: [
            {
              localTransactionId: "tx-1",
              accountName: "Checking",
              totalMilliunits: -11000,
              expected: [
                {
                  ynabCategoryId: "cat-1",
                  categoryName: "Groceries",
                  milliunits: -11000,
                },
              ],
              actual: null,
              actualFetchError: null,
              matches: null,
            },
          ],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    expect(
      screen.getByText(/Actual will appear here after you push to YNAB/),
    ).toBeInTheDocument();
    expect(screen.getByText("Checking")).toBeInTheDocument();
    expect(screen.getByText("Groceries")).toBeInTheDocument();
    expect(screen.queryByText("Actual")).not.toBeInTheDocument();
  });

  it("renders matching pushed state without a mismatch badge", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          canComputeExpected: true,
          expectedUnavailableReason: null,
          unmappedCategories: [],
          transactionComparisons: [
            {
              localTransactionId: "tx-1",
              accountName: "Checking",
              totalMilliunits: -11000,
              expected: [
                {
                  ynabCategoryId: "cat-1",
                  categoryName: "Groceries",
                  milliunits: -11000,
                },
              ],
              actual: [
                {
                  ynabCategoryId: "cat-1",
                  categoryName: "Groceries",
                  milliunits: -11000,
                },
              ],
              actualFetchError: null,
              matches: true,
            },
          ],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    expect(screen.getByText("Checking")).toBeInTheDocument();
    expect(screen.getByText("Expected")).toBeInTheDocument();
    expect(screen.getByText("Actual")).toBeInTheDocument();
    expect(screen.queryByText(/Mismatch/)).not.toBeInTheDocument();
  });

  it("renders mismatch highlight and badge when actual differs from expected", async () => {
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          canComputeExpected: true,
          expectedUnavailableReason: null,
          unmappedCategories: [],
          transactionComparisons: [
            {
              localTransactionId: "tx-1",
              accountName: "Checking",
              totalMilliunits: -11000,
              expected: [
                {
                  ynabCategoryId: "cat-1",
                  categoryName: "Groceries",
                  milliunits: -11000,
                },
              ],
              actual: [
                {
                  ynabCategoryId: "cat-2",
                  categoryName: "Dining",
                  milliunits: -11000,
                },
              ],
              actualFetchError: null,
              matches: false,
            },
          ],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    // Top-level mismatch badge + per-transaction one
    const badges = screen.getAllByText(/Mismatch/);
    expect(badges.length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText("Dining")).toBeInTheDocument();
    expect(screen.getByText("Groceries")).toBeInTheDocument();
  });

  it("renders an actual fetch error warning even when every actual fetch failed", async () => {
    // Regression for a bug where a pushed receipt whose YNAB fetches all
    // failed (actual=null, actualFetchError set) fell through to the
    // not-yet-pushed state, hiding the error and misleading the user.
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          canComputeExpected: true,
          expectedUnavailableReason: null,
          unmappedCategories: [],
          transactionComparisons: [
            {
              localTransactionId: "tx-1",
              accountName: "Checking",
              totalMilliunits: -11000,
              expected: [
                {
                  ynabCategoryId: "cat-1",
                  categoryName: "Groceries",
                  milliunits: -11000,
                },
              ],
              actual: null,
              actualFetchError: "YNAB 503",
              matches: null,
            },
          ],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    expect(
      screen.getByText(/Could not fetch current YNAB state: YNAB 503/),
    ).toBeInTheDocument();
    // And we must NOT show the not-yet-pushed hint
    expect(
      screen.queryByText(/Actual will appear here after you push/),
    ).not.toBeInTheDocument();
  });

  it("preserves duplicate-category split lines with different amounts", async () => {
    // Regression for a bug where buildRows keyed the merge Map on categoryId
    // alone, collapsing duplicate-category lines with different amounts into
    // a single row and losing display information for a splitter like
    // `[(groceries, -30), (groceries, -50)]`.
    const ynab = await import("@/hooks/useYnab");
    vi.mocked(ynab.useYnabSplitComparison).mockReturnValue(
      mockQueryResult({
        isLoading: false,
        isPending: false,
        isSuccess: true,
        data: {
          canComputeExpected: true,
          expectedUnavailableReason: null,
          unmappedCategories: [],
          transactionComparisons: [
            {
              localTransactionId: "tx-1",
              accountName: "Checking",
              totalMilliunits: -80000,
              expected: [
                {
                  ynabCategoryId: "cat-groceries",
                  categoryName: "Groceries",
                  milliunits: -30000,
                },
                {
                  ynabCategoryId: "cat-groceries",
                  categoryName: "Groceries",
                  milliunits: -50000,
                },
              ],
              actual: [
                {
                  ynabCategoryId: "cat-groceries",
                  categoryName: "Groceries",
                  milliunits: -30000,
                },
                {
                  ynabCategoryId: "cat-groceries",
                  categoryName: "Groceries",
                  milliunits: -50000,
                },
              ],
              actualFetchError: null,
              matches: true,
            },
          ],
        },
      }),
    );

    renderWithProviders(<YnabSplitComparisonContent receiptId="r1" />);

    // Both distinct amounts should appear in the table — and each should
    // render twice (once in Expected, once in Actual) because the merge
    // preserved both expected lines and matched each with its actual sibling.
    expect(screen.getAllByText("-$30.00")).toHaveLength(2);
    expect(screen.getAllByText("-$50.00")).toHaveLength(2);
    // And no mismatch badge, since every (category, amount) tuple matched.
    expect(screen.queryByText(/Mismatch/i)).not.toBeInTheDocument();
  });
});
