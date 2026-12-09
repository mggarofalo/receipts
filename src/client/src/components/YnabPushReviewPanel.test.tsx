import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { renderWithProviders } from "@/test/test-utils";
import { mockMutationResult, mockQueryResult } from "@/test/mock-hooks";
import { YnabPushReviewPanel } from "./YnabPushReviewPanel";

const mockInYnab = vi.fn();
const mockNotInYnab = vi.fn();
const mockInYnabReset = vi.fn();
const mockNotInYnabReset = vi.fn();

vi.mock("@/hooks/useYnab", () => ({
  useYnabPushReviews: vi.fn(),
  useMarkYnabPushInYnab: vi.fn(),
  useMarkYnabPushNotInYnab: vi.fn(),
}));

const review = {
  localTransactionId: "tx-1",
  date: "2026-11-20",
  amount: -12000,
  ynabAccountId: "acc-1",
  error: "The earlier send could not be found by its saved reference.",
  candidates: [
    {
      id: "yt-1",
      date: "2026-11-20",
      amount: -12000,
      accountId: "acc-1",
      payeeName: "Costco",
    },
  ],
};

async function setup(overrides: {
  reviews?: Parameters<typeof mockQueryResult>[0];
  inYnab?: Parameters<typeof mockMutationResult>[0];
} = {}) {
  const ynab = await import("@/hooks/useYnab");
  vi.mocked(ynab.useYnabPushReviews).mockReturnValue(
    mockQueryResult({
      data: [review],
      isLoading: false,
      isPending: false,
      isSuccess: true,
      ...overrides.reviews,
    }),
  );
  vi.mocked(ynab.useMarkYnabPushInYnab).mockReturnValue(
    mockMutationResult({
      mutate: mockInYnab,
      reset: mockInYnabReset,
      ...overrides.inYnab,
    }),
  );
  vi.mocked(ynab.useMarkYnabPushNotInYnab).mockReturnValue(
    mockMutationResult({ mutate: mockNotInYnab, reset: mockNotInYnabReset }),
  );
  renderWithProviders(<YnabPushReviewPanel receiptId="r-1" />);
}

beforeEach(() => vi.clearAllMocks());

describe("YnabPushReviewPanel", () => {
  it("lists a payment needing review with its amount, error and candidate", async () => {
    await setup();

    expect(screen.getByText("Needs review")).toBeInTheDocument();
    expect(screen.getByText("-$12.00")).toBeInTheDocument();
    expect(screen.getByText(review.error)).toBeInTheDocument();
    expect(screen.getByText(/Costco/)).toBeInTheDocument();
  });

  it("binds the payment to a candidate", async () => {
    await setup();
    const candidate = screen.getByText(/Costco/).closest("li")!;

    await userEvent.click(
      within(candidate).getByRole("button", { name: "It's in YNAB" }),
    );

    expect(mockInYnab).toHaveBeenCalledWith({
      localTransactionId: "tx-1",
      ynabTransactionId: "yt-1",
    });
  });

  it("binds the payment to a typed YNAB transaction ID", async () => {
    await setup({ reviews: { data: [{ ...review, candidates: [] }] } });
    expect(
      screen.getByText("No matching YNAB transaction found."),
    ).toBeInTheDocument();

    await userEvent.type(
      screen.getByLabelText("YNAB transaction ID"),
      " yt-typed ",
    );
    await userEvent.click(screen.getByRole("button", { name: "It's in YNAB" }));

    expect(mockInYnab).toHaveBeenCalledWith({
      localTransactionId: "tx-1",
      ynabTransactionId: "yt-typed",
    });
  });

  it("asks for confirmation before marking a payment not in YNAB", async () => {
    await setup();

    await userEvent.click(screen.getByRole("button", { name: "Not in YNAB" }));
    expect(mockNotInYnab).not.toHaveBeenCalled();
    const dialog = screen.getByRole("alertdialog");
    expect(dialog).toHaveTextContent(/checked for the earlier send first/);

    await userEvent.click(
      within(dialog).getByRole("button", { name: "Not in YNAB" }),
    );
    expect(mockNotInYnab).toHaveBeenCalledWith({ localTransactionId: "tx-1" });
    expect(mockInYnabReset).toHaveBeenCalled();
  });

  it("clears the other action's outcome when binding", async () => {
    await setup();
    const candidate = screen.getByText(/Costco/).closest("li")!;

    await userEvent.click(
      within(candidate).getByRole("button", { name: "It's in YNAB" }),
    );

    expect(mockNotInYnabReset).toHaveBeenCalled();
  });

  it("shows the server's refusal", async () => {
    await setup({
      inYnab: {
        data: {
          localTransactionId: "tx-1",
          resolved: false,
          error: "The YNAB transaction's amount does not match the payment.",
        },
      },
    });

    expect(screen.getByRole("alert")).toHaveTextContent(
      "The YNAB transaction's amount does not match the payment.",
    );
  });

  it("says when YNAB could not be read for candidates", async () => {
    await setup({ reviews: { data: [{ ...review, candidates: null }] } });

    expect(
      screen.getByText("YNAB could not be read for matching transactions."),
    ).toBeInTheDocument();
  });

  it("renders nothing when no payment needs review", async () => {
    await setup({ reviews: { data: [] } });

    expect(screen.queryByText("Needs review")).not.toBeInTheDocument();
  });

  it("shows a load failure", async () => {
    await setup({
      reviews: {
        data: undefined,
        isError: true,
        error: { title: "Bad Gateway", detail: "YNAB is down", status: 502 },
      },
    });

    expect(screen.getByRole("alert")).toHaveTextContent("YNAB is down");
  });
});
