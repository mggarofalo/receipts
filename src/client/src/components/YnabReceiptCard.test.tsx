import { screen } from "@testing-library/react";
import { renderWithProviders } from "@/test/test-utils";
import { YnabReceiptCard } from "./YnabReceiptCard";

const mockPushButton = vi.fn((_props: unknown) => (
  <div data-testid="ynab-push">Push</div>
));
const mockMemoCard = vi.fn((_props: unknown) => (
  <div data-testid="ynab-memo">Memo</div>
));
const mockSplitCard = vi.fn((_props: unknown) => (
  <div data-testid="ynab-split">Split</div>
));

vi.mock("@/components/YnabPushButton", () => ({
  YnabPushButton: (props: unknown) => mockPushButton(props),
}));

vi.mock("@/components/YnabMemoSyncContent", () => ({
  YnabMemoSyncContent: (props: unknown) => mockMemoCard(props),
}));

vi.mock("@/components/YnabSplitComparisonContent", () => ({
  YnabSplitComparisonContent: (props: unknown) => mockSplitCard(props),
}));

describe("YnabReceiptCard", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("does not mount YNAB workflows until the receipt owner reports readiness", () => {
    const { container } = renderWithProviders(
      <YnabReceiptCard
        receiptId="receipt-1"
        hasTransactions
        isAvailable={false}
      />,
    );
    expect(container).toBeEmptyDOMElement();
    expect(mockPushButton).not.toHaveBeenCalled();
    expect(mockMemoCard).not.toHaveBeenCalled();
    expect(mockSplitCard).not.toHaveBeenCalled();
  });
  it("combines all receipt-level YNAB workflows in one card", () => {
    renderWithProviders(
      <YnabReceiptCard
        receiptId="receipt-1"
        hasTransactions
        isAvailable
        persistedSyncStatus="synced"
      />,
    );

    expect(screen.getByText("YNAB")).toBeInTheDocument();
    expect(
      screen.getByRole("heading", { name: "Transaction sync" }),
    ).toBeInTheDocument();
    expect(screen.getByTestId("ynab-push")).toBeInTheDocument();
    expect(screen.getByTestId("ynab-memo")).toBeInTheDocument();
    expect(screen.getByTestId("ynab-split")).toBeInTheDocument();
  });

  it("passes receipt state to each embedded workflow", () => {
    renderWithProviders(
      <YnabReceiptCard
        receiptId="receipt-42"
        hasTransactions={false}
        isAvailable
        persistedSyncStatus="failed"
        persistedSyncStatusUpdatedAt={1234}
      />,
    );

    expect(mockPushButton).toHaveBeenCalledWith({
      receiptId: "receipt-42",
      hasTransactions: false,
      persistedSyncStatus: "failed",
      persistedSyncStatusUpdatedAt: 1234,
      syncStatusUnavailable: false,
    });
    expect(mockMemoCard).toHaveBeenCalledWith({
      receiptId: "receipt-42",
      disabled: false,
    });
    expect(mockSplitCard).toHaveBeenCalledWith({
      receiptId: "receipt-42",
    });
  });
});
