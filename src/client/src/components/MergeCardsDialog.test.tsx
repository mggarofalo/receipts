import { describe, it, expect, vi, beforeEach, beforeAll, type Mock } from "vitest";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Profiler, StrictMode, useState, type ProfilerOnRenderCallback } from "react";
import { MergeCardsDialog } from "./MergeCardsDialog";

// jsdom polyfills required by Radix UI Select/Dialog
beforeAll(() => {
  if (!(Element.prototype as unknown as { hasPointerCapture?: unknown }).hasPointerCapture) {
    Element.prototype.hasPointerCapture = () => false;
    Element.prototype.releasePointerCapture = () => {};
    Element.prototype.setPointerCapture = () => {};
  }
  if (!(Element.prototype as unknown as { scrollIntoView?: unknown }).scrollIntoView) {
    Element.prototype.scrollIntoView = () => {};
  }
});

const businessPost = vi.hoisted(() => vi.fn());

vi.mock("@/lib/api-client", async (importOriginal) => ({
  ...await importOriginal<typeof import("@/lib/api-client")>(),
  client: {
    GET: vi.fn(),
    POST: vi.fn((path: string, options: unknown) => path === "/api/cards/merge/preview"
      ? Promise.resolve({ data: DEFAULT_PREVIEW, response: { status: 200, ok: true } })
      : businessPost(path, options)),
    PUT: vi.fn(),
    DELETE: vi.fn(),
  },
}));

vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn() },
}));

// The impact preview (RECEIPTS-889) is its own POST, and letting it share the
// business POST mock with the merge call would make every test's call ordering depend
// on when the preview happened to fire. The hook's own behaviour is covered in
// useCards.test.ts; here it is stubbed, and the tests that care set it explicitly.
// Captured-input revalidation still uses the real query-options factory and query
// client. Its SDK preview response is routed separately from queued business writes.
vi.mock("@/hooks/useCards", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/hooks/useCards")>();
  return {
    ...actual,
    // Mirrors the real hook's `enabled`: no input, no preview. "New account" mode
    // holds submit until a preview arrives (RECEIPTS-902), so a stub that always
    // answered `undefined` would wedge every test that creates an account.
    useMergeCardsPreview: vi.fn((input: unknown) => previewResult(input ? DEFAULT_PREVIEW : undefined)),
  };
});

import { client } from "@/lib/api-client";
import { toast } from "sonner";
import { useMergeCardsPreview } from "@/hooks/useCards";

function renderDialog(overrides: Partial<React.ComponentProps<typeof MergeCardsDialog>> = {}) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false, gcTime: 0 } },
  });
  // Both cards sit on a source account, not on "a1" — the target the tests pick.
  // A merge from here genuinely moves something, which is what most of these
  // tests are about; the no-op guard is exercised explicitly further down.
  const selectedCards = overrides.selectedCards ?? [
    { id: "c1", name: "Primary Visa", cardCode: "1234", accountId: "a-source" },
    { id: "c2", name: "Reissued Visa", cardCode: "5678", accountId: "a-source" },
  ];
  const onOpenChange = vi.fn();
  const props = {
    open: true,
    onOpenChange,
    selectedCards,
    ...overrides,
  };
  const result = render(
    <QueryClientProvider client={queryClient}>
      <MergeCardsDialog {...props} />
    </QueryClientProvider>,
  );
  return { ...result, onOpenChange };
}

const okEmpty = { data: undefined, error: undefined, response: { status: 204, ok: true } };

/**
 * A non-conflict merge rejection — a partial source-account merge, the most common
 * one. It is shaped as the RFC 9457 problem document the API sends for every reasoned
 * 4xx, and it is not a 409, so it never takes the conflict path.
 */
const mergeRejected = {
  error: {
    type: "https://tools.ietf.org/html/rfc9110#section-15.5.1",
    title: "Bad Request",
    status: 400,
    detail: "Source account would be partially merged.",
  },
  response: { status: 400, ok: false },
};

/**
 * Lets an attempt's tail run before asserting that something did *not* happen.
 * Absence cannot be waited for, so this drains several macrotask turns rather than
 * one: TanStack Query batches its notifications on a timer, and the attempt's
 * cleanup runs only after the continuations that follow.
 */
async function letAttemptSettle() {
  for (let turn = 0; turn < 5; turn += 1) {
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

/**
 * Cards belonging to each account, as `GET /api/accounts/{id}/cards` returns them.
 *
 * "a-source" holds exactly the two cards the default selection covers, so the
 * completeness check (RECEIPTS-888) passes and the pre-existing tests are unaffected.
 * Tests about a partial merge override this.
 */
let cardsByAccount: Record<string, { id: string; name: string; cardCode: string }[]> = {};

/** What the preview reports unless a test says otherwise. */
const DEFAULT_PREVIEW = {
  accountsToRemove: [],
  cardsToMove: 1,
  transactionsToRepoint: 0,
  trashedTransactionsToRepoint: 0,
  ynabMappingsToMove: 0,
  survivingYnabMapping: null,
  conflicts: null,
};

function previewResult(data: unknown, isFetching = false) {
  return {
    data, isFetching, isSuccess: data !== undefined, isError: false,
    refetch: vi.fn(async () => ({ data, isSuccess: data !== undefined, isError: false })),
  } as unknown as ReturnType<typeof useMergeCardsPreview>;
}

beforeEach(() => {
  vi.clearAllMocks();
  // clearAllMocks resets recorded calls but keeps implementations, so a mockReturnValue
  // set by one test would follow the next one into a state it never asked for.
  vi.mocked(useMergeCardsPreview).mockImplementation((input) => previewResult(input ? DEFAULT_PREVIEW : undefined));
  cardsByAccount = {
    "a-source": [
      { id: "c1", name: "Primary Visa", cardCode: "1234" },
      { id: "c2", name: "Reissued Visa", cardCode: "5678" },
    ],
    a1: [],
  };
  // The dialog issues two different GETs: the accounts list for the target picker,
  // and one card list per source account in the selection.
  (client.GET as Mock).mockImplementation((path: string, opts?: { params?: { path?: { id?: string } } }) => {
    if (path === "/api/accounts/{id}/cards") {
      const id = opts?.params?.path?.id ?? "";
      return Promise.resolve({ data: cardsByAccount[id] ?? [], error: undefined });
    }
    return Promise.resolve({
      data: {
        data: [
          { id: "a1", name: "Account One", isActive: true },
          // Named so the dialog can show where each selected card lives; the tests
          // that pick a target always name "Account One" explicitly.
          { id: "a-source", name: "Source Account", isActive: true },
        ],
        total: 2,
        offset: 0,
        limit: 500,
      },
      error: undefined,
    });
  });
  (client.DELETE as Mock).mockResolvedValue(okEmpty);
  (client.PUT as Mock).mockResolvedValue(okEmpty);
});

describe("MergeCardsDialog", () => {
  it("renders the selected cards", () => {
    renderDialog();
    expect(screen.getByText("Primary Visa")).toBeInTheDocument();
    expect(screen.getByText("Reissued Visa")).toBeInTheDocument();
    expect(screen.getByText(/merging 2 cards/i)).toBeInTheDocument();
  });

  it("submit button is disabled until target account is selected", () => {
    renderDialog();
    const submit = screen.getByRole("button", { name: /^merge$/i });
    expect(submit).toBeDisabled();
  });

  it("submits merge request with selected target and closes on success", async () => {
    const user = userEvent.setup();
    businessPost.mockResolvedValue({
      data: { accountsRemoved: 1, cardsMoved: 2, transactionsRepointed: 3 },
      error: undefined,
      response: { status: 200, ok: true },
    });

    const { onOpenChange } = renderDialog();

    // Open the Select dropdown and pick the account
    const trigger = screen.getByLabelText("Target account");
    await user.click(trigger);
    const option = await screen.findByRole("option", { name: "Account One" });
    await user.click(option);

    const submit = screen.getByRole("button", { name: /^merge$/i });
    expect(submit).not.toBeDisabled();
    await user.click(submit);

    await vi.waitFor(() => {
      expect(businessPost).toHaveBeenCalledWith("/api/cards/merge", {
      middleware: expect.any(Array),
        body: {
          targetAccountId: "a1",
          sourceCardIds: ["c1", "c2"],
          ynabMappingWinnerAccountId: null,
        },
      });
    });
    await vi.waitFor(() => {
      expect(onOpenChange).toHaveBeenCalledWith(false);
    });
  });

  it("creates new account, hits conflict, cancels — deletes the newly-created account", async () => {
    const user = userEvent.setup();

    // First POST: create account (for target). Second POST: merge → 409 conflict.
    businessPost
      .mockResolvedValueOnce({
        data: { id: "new-acc-1", name: "Fresh Account", isActive: true },
        error: undefined,
        response: { status: 200, ok: true },
      })
      .mockResolvedValueOnce({
        error: {
          message: "conflict",
          conflicts: [
            { accountId: "srcA", accountName: "Src A", ynabBudgetId: "b", ynabAccountId: "y1", ynabAccountName: "YA" },
            { accountId: "srcB", accountName: "Src B", ynabBudgetId: "b", ynabAccountId: "y2", ynabAccountName: "YB" },
          ],
        },
        response: { status: 409, ok: false },
      });

    const { onOpenChange } = renderDialog();

    await user.click(screen.getByLabelText("New account"));
    await user.type(screen.getByLabelText(/new account name/i), "Fresh Account");
    await user.click(screen.getByRole("button", { name: /^merge$/i }));

    expect(await screen.findByText(/ynab mapping conflict/i)).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /cancel/i }));

    await vi.waitFor(() => {
      expect(client.DELETE).toHaveBeenCalledWith("/api/accounts/{id}", {
      middleware: expect.any(Array),
        params: { path: { id: "new-acc-1" } },
      });
    });
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("shows conflict alert on 409 and resubmits with winner", async () => {
    const user = userEvent.setup();
    businessPost.mockResolvedValueOnce({
      error: {
        message: "conflict",
        conflicts: [
          { accountId: "srcA", accountName: "Src A", ynabBudgetId: "b", ynabAccountId: "y1", ynabAccountName: "YA" },
          { accountId: "srcB", accountName: "Src B", ynabBudgetId: "b", ynabAccountId: "y2", ynabAccountName: "YB" },
        ],
      },
      response: { status: 409, ok: false },
    });

    renderDialog();

    const trigger = screen.getByLabelText("Target account");
    await user.click(trigger);
    const option = await screen.findByRole("option", { name: "Account One" });
    await user.click(option);

    await user.click(screen.getByRole("button", { name: /^merge$/i }));

    expect(await screen.findByText(/ynab mapping conflict/i)).toBeInTheDocument();
    expect(screen.getByText(/Src A/)).toBeInTheDocument();
    expect(screen.getByText(/Src B/)).toBeInTheDocument();

    // Resubmit disabled until a winner is picked
    const resubmit = screen.getByRole("button", { name: /resubmit/i });
    expect(resubmit).toBeDisabled();

    await user.click(screen.getByLabelText(/Src A/));
    expect(resubmit).not.toBeDisabled();

    businessPost.mockResolvedValueOnce({
      data: { accountsRemoved: 1, cardsMoved: 2, transactionsRepointed: 3 },
      error: undefined,
      response: { status: 200, ok: true },
    });
    await user.click(resubmit);

    await vi.waitFor(() => {
      expect(businessPost.mock.calls).toHaveLength(2);
    });
    const secondCall = businessPost.mock.calls[1];
    expect(secondCall[1].body.ynabMappingWinnerAccountId).toBe("srcA");
  });

  // RECEIPTS-894. The "reuse the already-created account" branch was written for
  // the conflict-resolution retry but fired after any failure, so a corrected
  // name was silently dropped and the merge landed on the original one.
  describe("new-account target after a failed merge", () => {
    const created = {
      data: { id: "new-acc-1", name: "Fresh Account", isActive: true },
      error: undefined,
      response: { status: 200, ok: true },
    };

    async function createThenFailMerge(user: ReturnType<typeof userEvent.setup>) {
      businessPost
        .mockResolvedValueOnce(created)
        .mockResolvedValueOnce(mergeRejected);

      await user.click(screen.getByLabelText("New account"));
      await user.type(screen.getByLabelText(/new account name/i), "Fresh Account");
      await user.click(screen.getByRole("button", { name: /^merge$/i }));

      // The dialog must stay open on a rejected merge so the user can correct it.
      await vi.waitFor(() => {
        expect(businessPost.mock.calls).toHaveLength(2);
      });
    }

    it("applies an edited name to the already-created account instead of ignoring it", async () => {
      const user = userEvent.setup();
      const { onOpenChange } = renderDialog();
      await createThenFailMerge(user);

      const nameInput = screen.getByLabelText(/new account name/i);
      await user.clear(nameInput);
      await user.type(nameInput, "Corrected Account");

      businessPost.mockResolvedValueOnce({
        data: { accountsRemoved: 1, cardsMoved: 2, transactionsRepointed: 3 },
        error: undefined,
        response: { status: 200, ok: true },
      });
      await user.click(screen.getByRole("button", { name: /^merge$/i }));

      // The correction is applied to the account we already made...
      await vi.waitFor(() => {
        expect(client.PUT).toHaveBeenCalledWith("/api/accounts/{id}", {
      middleware: expect.any(Array),
          params: { path: { id: "new-acc-1" } },
          body: { id: "new-acc-1", name: "Corrected Account", isActive: true },
        });
      });

      // ...rather than leaking a second one.
      const createCalls = businessPost.mock.calls.filter(
        ([url]) => url === "/api/accounts",
      );
      expect(createCalls).toHaveLength(1);

      const merges = businessPost.mock.calls.filter(
        ([url]) => url === "/api/cards/merge",
      );
      expect(merges[merges.length - 1][1].body.targetAccountId).toBe("new-acc-1");
      await vi.waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    });

    it("does not rename when the name is unchanged on retry", async () => {
      const user = userEvent.setup();
      renderDialog();
      await createThenFailMerge(user);

      businessPost.mockResolvedValueOnce({
        data: { accountsRemoved: 1, cardsMoved: 2, transactionsRepointed: 3 },
        error: undefined,
        response: { status: 200, ok: true },
      });
      await user.click(screen.getByRole("button", { name: /^merge$/i }));

      await vi.waitFor(() => {
        const merges = businessPost.mock.calls.filter(
          ([url]) => url === "/api/cards/merge",
        );
        expect(merges).toHaveLength(2);
      });
      expect(client.PUT).not.toHaveBeenCalled();
    });

    it("discards the created account when the merge lands on a different target", async () => {
      const user = userEvent.setup();
      renderDialog();
      await createThenFailMerge(user);

      // Change of mind: use an existing account instead of the one just created.
      await user.click(screen.getByLabelText("Existing account"));
      await user.click(screen.getByLabelText("Target account"));
      await user.click(await screen.findByRole("option", { name: "Account One" }));

      businessPost.mockResolvedValueOnce({
        data: { accountsRemoved: 1, cardsMoved: 2, transactionsRepointed: 3 },
        error: undefined,
        response: { status: 200, ok: true },
      });
      await user.click(screen.getByRole("button", { name: /^merge$/i }));

      // A successful merge used to clear the ref unconditionally, stranding the
      // account the dialog had created but never used.
      await vi.waitFor(() => {
        expect(client.DELETE).toHaveBeenCalledWith("/api/accounts/{id}", {
      middleware: expect.any(Array),
          params: { path: { id: "new-acc-1" } },
        });
      });
    });

    it("reports a cleanup delete that fails rather than leaking silently", async () => {
      const user = userEvent.setup();
      renderDialog();
      await createThenFailMerge(user);

      (client.DELETE as Mock).mockResolvedValue({
        error: { status: 403 },
        response: { status: 403, ok: false },
      });

      await user.click(screen.getByRole("button", { name: /cancel/i }));

      await vi.waitFor(() => {
        expect(toast.error).toHaveBeenCalledWith(
          expect.stringMatching(/couldn't remove the empty account/i),
        );
      });
    });
  });

  // RECEIPTS-893. The server reports a no-op honestly now, but the better fix is
  // for the user never to reach one by accident: if every selected card already
  // sits on the chosen target, say so at the point of choosing.
  describe("target that would change nothing", () => {
    const cardsAlreadyOnA1 = [
      { id: "c1", name: "Primary Visa", cardCode: "1234", accountId: "a1" },
      { id: "c2", name: "Reissued Visa", cardCode: "5678", accountId: "a1" },
    ];

    it("blocks submit and explains why when every card already sits on the target", async () => {
      const user = userEvent.setup();
      renderDialog({ selectedCards: cardsAlreadyOnA1 });

      await user.click(screen.getByLabelText("Target account"));
      await user.click(await screen.findByRole("option", { name: "Account One" }));

      expect(
        await screen.findByText(/every selected card already belongs to this account/i),
      ).toBeInTheDocument();
      expect(screen.getByRole("button", { name: /^merge$/i })).toBeDisabled();
      expect(businessPost).not.toHaveBeenCalled();
    });

    it("still allows the merge when only some of the cards are already on the target", async () => {
      const user = userEvent.setup();
      // Keep the account fixtures consistent with where the cards say they live:
      // c1 sits on a1, so a-source holds only c2.
      cardsByAccount = {
        "a-source": [{ id: "c2", name: "Reissued Visa", cardCode: "5678" }],
        a1: [{ id: "c1", name: "Primary Visa", cardCode: "1234" }],
      };
      renderDialog({
        selectedCards: [
          cardsAlreadyOnA1[0],
          { id: "c2", name: "Reissued Visa", cardCode: "5678", accountId: "a-source" },
        ],
      });

      await user.click(screen.getByLabelText("Target account"));
      await user.click(await screen.findByRole("option", { name: "Account One" }));

      expect(
        screen.queryByText(/every selected card already belongs to this account/i),
      ).not.toBeInTheDocument();
      expect(screen.getByRole("button", { name: /^merge$/i })).not.toBeDisabled();
    });

    it("does not block 'New account' mode, which cannot already hold the cards", async () => {
      const user = userEvent.setup();
      renderDialog({ selectedCards: cardsAlreadyOnA1 });

      await user.click(screen.getByLabelText("New account"));
      await user.type(screen.getByLabelText(/new account name/i), "Fresh Account");

      expect(screen.getByRole("button", { name: /^merge$/i })).not.toBeDisabled();
    });
  });

  // RECEIPTS-888. The server refuses a merge that would leave cards behind on an
  // account it is about to delete. That rule is right, but it used to arrive only
  // after submitting, naming no cards — and the siblings might be on another page
  // of /cards, so the user could not have selected them even if they had known.
  describe("a source account that would only be partly merged", () => {
    const oneOfThree = [
      { id: "c1", name: "Primary Visa", cardCode: "1234", accountId: "a-source" },
    ];

    function withThreeCardSource() {
      cardsByAccount = {
        "a-source": [
          { id: "c1", name: "Primary Visa", cardCode: "1234" },
          { id: "c2", name: "Reissued Visa", cardCode: "5678" },
          { id: "c3", name: "Spare Visa", cardCode: "9012" },
        ],
        a1: [],
      };
    }

    async function chooseTarget(user: ReturnType<typeof userEvent.setup>) {
      await user.click(screen.getByLabelText("Target account"));
      await user.click(await screen.findByRole("option", { name: "Account One" }));
    }

    it("names the account and the cards left out, and blocks submit", async () => {
      const user = userEvent.setup();
      withThreeCardSource();
      renderDialog({ selectedCards: oneOfThree });

      await chooseTarget(user);

      expect(
        await screen.findByText(/one account would be left with cards behind/i),
      ).toBeInTheDocument();
      // The specific cards, not just a count — they may not be on screen to select.
      expect(screen.getByText(/5678 Reissued Visa, 9012 Spare Visa/)).toBeInTheDocument();
      expect(screen.getByRole("button", { name: /^merge$/i })).toBeDisabled();
      expect(businessPost).not.toHaveBeenCalled();
    });

    it("offers to include the remaining cards and hands their ids back to the caller", async () => {
      const user = userEvent.setup();
      withThreeCardSource();
      const onIncludeCards = vi.fn();
      renderDialog({ selectedCards: oneOfThree, onIncludeCards });

      await chooseTarget(user);

      await user.click(await screen.findByRole("button", { name: /include the other 2 cards/i }));

      // The dialog cannot widen the selection itself — it lives on the /cards page.
      expect(onIncludeCards).toHaveBeenCalledWith(["c2", "c3"]);
    });

    it("clears once every card of the account is selected", async () => {
      const user = userEvent.setup();
      withThreeCardSource();
      renderDialog({
        selectedCards: [
          ...oneOfThree,
          { id: "c2", name: "Reissued Visa", cardCode: "5678", accountId: "a-source" },
          { id: "c3", name: "Spare Visa", cardCode: "9012", accountId: "a-source" },
        ],
      });

      await chooseTarget(user);

      expect(
        screen.queryByText(/would be left with cards behind/i),
      ).not.toBeInTheDocument();
      expect(screen.getByRole("button", { name: /^merge$/i })).not.toBeDisabled();
    });

    it("shows which account each selected card belongs to", async () => {
      // Without this the all-or-nothing rule is unintelligible: the dialog listed
      // card codes and names but never said where any of them lived.
      withThreeCardSource();
      renderDialog({ selectedCards: oneOfThree });

      // The card list renders immediately; the account names arrive with the
      // accounts query, so the name appears a tick later.
      const cardRow = await screen.findByText("Primary Visa");
      await vi.waitFor(() => {
        expect(cardRow.closest("li")).toHaveTextContent("Source Account");
      });
    });
  });

  // RECEIPTS-889. Merging deletes the emptied source accounts and repoints all their
  // transactions, trashed ones included, with no undo. The dialog's only warning was
  // one line of prose, so the user committed without knowing the blast radius.
  describe("impact preview", () => {
    const FULL_PREVIEW = {
      accountsToRemove: [{ id: "a-source", name: "Source Account" }],
      cardsToMove: 2,
      transactionsToRepoint: 37,
      trashedTransactionsToRepoint: 4,
      ynabMappingsToMove: 3,
      survivingYnabMapping: {
        fromAccountId: "a-source",
        fromAccountName: "Source Account",
        ynabAccountName: "YNAB Source",
      },
      conflicts: null,
    };

    function stubPreview(data: unknown, isFetching = false) {
      vi.mocked(useMergeCardsPreview).mockReturnValue(previewResult(data, isFetching));
    }

    async function openWithTarget() {
      const user = userEvent.setup();
      renderDialog();
      await user.click(screen.getByLabelText("Target account"));
      await user.click(await screen.findByRole("option", { name: "Account One" }));
      return user;
    }

    it("spells out what would move and what would be destroyed", async () => {
      stubPreview(FULL_PREVIEW);
      await openWithTarget();

      expect(await screen.findByText(/this merge cannot be undone/i)).toBeInTheDocument();
      expect(screen.getByText(/2 cards moved/)).toBeInTheDocument();
      expect(screen.getByText(/37 transactions repointed/)).toBeInTheDocument();
      // Named, not just counted — the account is about to stop existing.
      expect(screen.getByText(/Deleted permanently:/)).toBeInTheDocument();
      expect(screen.getByText(/YNAB Source/)).toBeInTheDocument();
      expect(screen.getByText(/3 destination-scoped YNAB mappings kept/)).toBeInTheDocument();
    });

    it("calls out trashed transactions, which are invisible everywhere else", async () => {
      stubPreview(FULL_PREVIEW);
      await openWithTarget();

      expect(
        await screen.findByText(/4 trashed transactions repointed/),
      ).toBeInTheDocument();
    });

    it("says nothing about trashed transactions when there are none", async () => {
      stubPreview({ ...FULL_PREVIEW, trashedTransactionsToRepoint: 0 });
      await openWithTarget();

      await screen.findByText(/this merge cannot be undone/i);
      expect(screen.queryByText(/trashed transaction/)).not.toBeInTheDocument();
    });

    it("holds submit while the impact is still being worked out", async () => {
      stubPreview(undefined, true);
      await openWithTarget();

      expect(
        await screen.findByText(/working out what this merge would change/i),
      ).toBeInTheDocument();
      // Confirming an impact the user has not been shown is the thing to avoid.
      expect(screen.getByRole("button", { name: /^merge$/i })).toBeDisabled();
    });
  });

  // RECEIPTS-902. "New account" mode creates the target account before submitting the
  // merge, so a merge rejected afterwards leaves an account owning nothing. RECEIPTS-894
  // closed every leak the dialog can clean up after; this closes the ones it cannot, by
  // validating the selection against a target that does not exist yet.
  describe("new account created only once the merge is known to be valid", () => {
    async function chooseNewAccount() {
      const user = userEvent.setup();
      renderDialog();
      await user.click(screen.getByLabelText("New account"));
      await user.type(screen.getByLabelText(/new account name/i), "Fresh Account");
      return user;
    }

    it("previews against a target that does not exist yet", async () => {
      await chooseNewAccount();

      await vi.waitFor(() => {
        expect(vi.mocked(useMergeCardsPreview)).toHaveBeenCalledWith(
          expect.objectContaining({ targetAccountId: null, sourceCardIds: ["c1", "c2"] }),
        );
      });
      // Nothing has been created: the whole point is that validation comes first.
      expect(businessPost).not.toHaveBeenCalled();
    });

    it("will not submit — and so will not create an account — until the preview lands", async () => {
      vi.mocked(useMergeCardsPreview).mockReturnValue(previewResult(undefined, true));

      await chooseNewAccount();

      // Submit is what creates the account here, so it must stay shut until the server
      // has said the merge would be accepted.
      expect(screen.getByRole("button", { name: /^merge$/i })).toBeDisabled();
      expect(businessPost).not.toHaveBeenCalled();
    });

    it("creates the account and merges once the preview has accepted the selection", async () => {
      const user = await chooseNewAccount();

      businessPost
        .mockResolvedValueOnce({
          data: { id: "new-acc-1", name: "Fresh Account", isActive: true },
          error: undefined,
          response: { status: 200, ok: true },
        })
        .mockResolvedValueOnce({
          data: { accountsRemoved: 1, cardsMoved: 2, transactionsRepointed: 3 },
          error: undefined,
          response: { status: 200, ok: true },
        });

      await user.click(screen.getByRole("button", { name: /^merge$/i }));

      await vi.waitFor(() => {
        const merges = businessPost.mock.calls.filter(
          ([url]) => url === "/api/cards/merge",
        );
        expect(merges).toHaveLength(1);
      });
      // Creation happened, and it happened after validation rather than before it.
      const [firstUrl] = businessPost.mock.calls[0];
      expect(firstUrl).toBe("/api/accounts");
      // Nothing to clean up: the merge landed on the account that was created for it.
      expect(client.DELETE).not.toHaveBeenCalled();
    });
  });

  // Every path that stops the dialog being responsible for an account it created goes
  // through one release. These pin the timing cases: the dialog going away while the
  // create or the merge request is still in flight.
  describe("created-account cleanup when the dialog goes away mid-attempt", () => {
    const createdResponse = {
      data: { id: "new-acc-1", name: "Fresh Account", isActive: true },
      error: undefined,
      response: { status: 200, ok: true },
    };
    const mergeOk = {
      data: { accountsRemoved: 1, cardsMoved: 2, transactionsRepointed: 3 },
      error: undefined,
      response: { status: 200, ok: true },
    };
    function deferred<T>() {
      let resolve!: (value: T) => void;
      const promise = new Promise<T>((r) => { resolve = r; });
      return { promise, resolve };
    }

    function createdAccountDeletes() {
      return (client.DELETE as Mock).mock.calls.filter(
        ([url, opts]) => url === "/api/accounts/{id}" && opts?.params?.path?.id === "new-acc-1",
      );
    }

    function callsTo(url: string) {
      return businessPost.mock.calls.filter(([u]) => u === url);
    }

    const mergeConflict = {
      error: {
        message: "conflict",
        conflicts: [
          { accountId: "srcA", accountName: "Src A", ynabBudgetId: "b", ynabAccountId: "y1", ynabAccountName: "YA" },
          { accountId: "srcB", accountName: "Src B", ynabBudgetId: "b", ynabAccountId: "y2", ynabAccountName: "YB" },
        ],
      },
      response: { status: 409, ok: false },
    };

    async function fillAndSubmitNewAccount(user: ReturnType<typeof userEvent.setup>) {
      await user.click(screen.getByLabelText("New account"));
      await user.type(screen.getByLabelText(/new account name/i), "Fresh Account");
      await user.click(screen.getByRole("button", { name: /^merge$/i }));
    }

    async function submitNewAccount() {
      const user = userEvent.setup();
      const rendered = renderDialog();
      await fillAndSubmitNewAccount(user);
      return { user, ...rendered };
    }

    /**
     * A caller that drives `open` itself, as /cards does with `mergeOpen && canMerge`:
     * the dialog can be closed without its own onOpenChange ever being asked.
     */
    function renderCallerControlled(
      { onCommit, strict = false }: { onCommit?: ProfilerOnRenderCallback; strict?: boolean } = {},
    ) {
      const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } });
      const onOpenChange = vi.fn();
      const selectedCards = [
        { id: "c1", name: "Primary Visa", cardCode: "1234", accountId: "a-source" },
        { id: "c2", name: "Reissued Visa", cardCode: "5678", accountId: "a-source" },
      ];
      const tree = (open: boolean) => {
        let dialog = <MergeCardsDialog open={open} onOpenChange={onOpenChange} selectedCards={selectedCards} />;
        if (onCommit) dialog = <Profiler id="merge-dialog" onRender={onCommit}>{dialog}</Profiler>;
        const app = <QueryClientProvider client={queryClient}>{dialog}</QueryClientProvider>;
        return strict ? <StrictMode>{app}</StrictMode> : app;
      };
      const { rerender } = render(tree(true));
      return { onOpenChange, setOpen: (open: boolean) => rerender(tree(open)) };
    }

    /** What a freshly opened dialog shows: no conflict, no target, nothing to submit. */
    function expectFreshDialog() {
      expect(screen.queryByText(/ynab mapping conflict/i)).not.toBeInTheDocument();
      expect(screen.getByLabelText("New account")).not.toBeChecked();
      expect(screen.getByRole("button", { name: /^merge$/i })).toBeDisabled();
    }

    /** Creates the account, then holds the merge request open. */
    async function holdMergeIntoCreatedAccount() {
      const merge = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? Promise.resolve(createdResponse) : merge.promise);
      const rendered = await submitNewAccount();
      await vi.waitFor(() => expect(callsTo("/api/cards/merge")).toHaveLength(1));
      return { merge, ...rendered };
    }

    /** Holds the account-creation request open. */
    async function holdAccountCreation() {
      const create = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? create.promise : Promise.resolve(mergeOk));
      const rendered = await submitNewAccount();
      await vi.waitFor(() => expect(callsTo("/api/accounts")).toHaveLength(1));
      return { create, ...rendered };
    }

    it("deletes the created account when the dialog unmounts mid-merge and the merge then fails", async () => {
      const { merge, unmount } = await holdMergeIntoCreatedAccount();

      unmount();
      // The merge may still land on the account, so it must survive until it settles.
      expect(createdAccountDeletes()).toHaveLength(0);

      merge.resolve(mergeRejected);

      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
    });

    it("keeps the created account when the dialog unmounts mid-merge and the merge then succeeds", async () => {
      const { merge, unmount } = await holdMergeIntoCreatedAccount();

      unmount();
      merge.resolve(mergeOk);

      // The merge landed on the account, so it now holds the cards. Give the attempt's
      // tail (success release, finally-block release) time to run before asserting.
      await vi.waitFor(() => expect(toast.success).toHaveBeenCalled());
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(0);
    });

    it("keeps the created account after a successful merge into it, through the close that follows", async () => {
      const { merge, onOpenChange } = await holdMergeIntoCreatedAccount();

      merge.resolve(mergeOk);

      await vi.waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(0);
    });

    it("deletes a late-created account exactly once when the dialog unmounts during creation", async () => {
      const { create, unmount } = await holdAccountCreation();

      unmount();
      create.resolve(createdResponse);

      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(1);
      // The dialog is gone, so nothing may be merged into the account.
      expect(callsTo("/api/cards/merge")).toHaveLength(0);
    });

    it("deletes a late-created account exactly once when the dialog is cancelled during creation", async () => {
      const create = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? create.promise : Promise.resolve(mergeOk));
      // A real caller closes the dialog in response to onOpenChange(false). The shared
      // helper's mock does not, and a dialog whose `open` stays true still owns its target.
      const selectedCards = [
        { id: "c1", name: "Primary Visa", cardCode: "1234", accountId: "a-source" },
        { id: "c2", name: "Reissued Visa", cardCode: "5678", accountId: "a-source" },
      ];
      function ControlledDialog() {
        const [open, setOpen] = useState(true);
        return <MergeCardsDialog open={open} onOpenChange={setOpen} selectedCards={selectedCards} />;
      }
      const user = userEvent.setup();
      render(
        <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } })}>
          <ControlledDialog />
        </QueryClientProvider>,
      );
      await user.click(screen.getByLabelText("New account"));
      await user.type(screen.getByLabelText(/new account name/i), "Fresh Account");
      await user.click(screen.getByRole("button", { name: /^merge$/i }));
      await vi.waitFor(() => expect(callsTo("/api/accounts")).toHaveLength(1));

      await user.click(screen.getByRole("button", { name: /cancel/i }));
      await vi.waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
      create.resolve(createdResponse);

      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(1);
      expect(callsTo("/api/cards/merge")).toHaveLength(0);
    });

    it("releases the account and resets a shown conflict when the caller closes through `open`", async () => {
      businessPost.mockImplementation((url: string) =>
        Promise.resolve(url === "/api/accounts" ? createdResponse : mergeConflict));
      const user = userEvent.setup();
      const { setOpen, onOpenChange } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      expect(await screen.findByText(/ynab mapping conflict/i)).toBeInTheDocument();

      // e.g. admin rights lapse while the conflict is on screen.
      setOpen(false);
      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));

      // Reopening must not show a conflict pinned to the account just deleted.
      setOpen(true);
      expect(await screen.findByRole("dialog")).toBeInTheDocument();
      expectFreshDialog();
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(1);
      expect(onOpenChange).not.toHaveBeenCalled();
    });

    it("resets after a merge that conflicts once the caller has already closed through `open`", async () => {
      const merge = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? Promise.resolve(createdResponse) : merge.promise);
      const user = userEvent.setup();
      const { setOpen } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      await vi.waitFor(() => expect(callsTo("/api/cards/merge")).toHaveLength(1));

      setOpen(false);
      // The merge may still land on the account, so it survives until it settles.
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(0);

      merge.resolve(mergeConflict);
      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));

      setOpen(true);
      expect(await screen.findByRole("dialog")).toBeInTheDocument();
      expectFreshDialog();
    });

    it("deletes the account once when the caller closes during a rename that then succeeds", async () => {
      businessPost
        .mockResolvedValueOnce(createdResponse)
        .mockResolvedValueOnce(mergeRejected);
      const user = userEvent.setup();
      const { setOpen } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      // The rejected merge leaves the dialog open and still owning the account.
      await vi.waitFor(() => expect(callsTo("/api/cards/merge")).toHaveLength(1));

      const rename = deferred<unknown>();
      (client.PUT as Mock).mockReturnValueOnce(rename.promise);
      const nameInput = screen.getByLabelText(/new account name/i);
      await user.clear(nameInput);
      await user.type(nameInput, "Corrected Account");
      await user.click(screen.getByRole("button", { name: /^merge$/i }));
      await vi.waitFor(() => expect(client.PUT).toHaveBeenCalledTimes(1));

      // No merge is in flight, so the close releases the account straight away.
      setOpen(false);
      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));

      // A late rename must not bring the deleted account back to be released again.
      rename.resolve(okEmpty);
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(1);
      expect(callsTo("/api/cards/merge")).toHaveLength(1);
    });

    it("deletes the account once when the caller reopens mid-merge and the abandoned merge then conflicts", async () => {
      const merge = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? Promise.resolve(createdResponse) : merge.promise);
      const user = userEvent.setup();
      const { setOpen, onOpenChange } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      await vi.waitFor(() => expect(callsTo("/api/cards/merge")).toHaveLength(1));

      setOpen(false);
      setOpen(true);
      expect(await screen.findByRole("dialog")).toBeInTheDocument();
      // The merge may still land on the account, so it survives until it settles.
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(0);

      merge.resolve(mergeConflict);

      // The reopened session never chose that account, so the old attempt releases it.
      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(1);
      expectFreshDialog();
      expect(onOpenChange).not.toHaveBeenCalled();
    });

    it("deletes a late-created account once when the caller reopens during creation", async () => {
      const create = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? create.promise : Promise.resolve(mergeOk));
      const user = userEvent.setup();
      const { setOpen, onOpenChange } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      await vi.waitFor(() => expect(callsTo("/api/accounts")).toHaveLength(1));

      setOpen(false);
      setOpen(true);
      expect(await screen.findByRole("dialog")).toBeInTheDocument();

      create.resolve(createdResponse);

      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(1);
      // The session that asked for the merge is gone, so nothing may land on the account.
      expect(callsTo("/api/cards/merge")).toHaveLength(0);
      expectFreshDialog();
      expect(onOpenChange).not.toHaveBeenCalled();
    });

    it("shows fresh inputs on a reopen mid-merge, but holds submit until the old merge settles", async () => {
      const merge = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? Promise.resolve(createdResponse) : merge.promise);
      const user = userEvent.setup();
      const { setOpen } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      await vi.waitFor(() => expect(callsTo("/api/cards/merge")).toHaveLength(1));

      setOpen(false);
      setOpen(true);
      expect(await screen.findByRole("dialog")).toBeInTheDocument();
      // The old inputs are gone straight away, before the merge has settled.
      expect(screen.getByLabelText("New account")).not.toBeChecked();

      // Filled-in inputs would allow a submit, but a second attempt must not start
      // beside the one still in flight.
      await user.click(screen.getByLabelText("New account"));
      await user.type(screen.getByLabelText(/new account name/i), "Another Account");
      expect(screen.getByRole("button", { name: /^merging/i })).toBeDisabled();

      merge.resolve(mergeRejected);

      await vi.waitFor(() => expect(screen.getByRole("button", { name: /^merge$/i })).toBeEnabled());
      expect(createdAccountDeletes()).toHaveLength(1);
    });

    it("refuses a close mid-merge, then closes and keeps the account once the merge lands", async () => {
      const { merge, user, onOpenChange } = await holdMergeIntoCreatedAccount();

      await user.keyboard("{Escape}");
      expect(onOpenChange).not.toHaveBeenCalled();
      expect(screen.getByRole("dialog")).toBeInTheDocument();

      merge.resolve(mergeOk);

      await vi.waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(0);
    });

    it("a caller close with a created account commits once", async () => {
      businessPost.mockImplementation((url: string) =>
        Promise.resolve(url === "/api/accounts" ? createdResponse : mergeConflict));
      // Radix's own layout effects (Presence, focus scope, …) add nested commits to any
      // close, so counting every commit under the Profiler would mostly measure Radix.
      // Count instead the commits in which MergeCardsDialog itself rendered. The stubbed
      // preview hook runs exactly once per render pass of the dialog, so a commit that
      // follows a new call to it is one the dialog took part in.
      const dialogRenders = () => (useMergeCardsPreview as Mock).mock.calls.length;
      let seenRenders = 0;
      const dialogCommits: string[] = [];
      const user = userEvent.setup();
      const { setOpen } = renderCallerControlled({
        onCommit: (_id, phase) => {
          if (dialogRenders() > seenRenders) dialogCommits.push(phase);
          seenRenders = dialogRenders();
        },
      });
      await fillAndSubmitNewAccount(user);
      expect(await screen.findByText(/ynab mapping conflict/i)).toBeInTheDocument();
      // Drain the attempt's tail and any batched query notifications, so the only
      // commits counted below are the ones the close itself causes.
      await letAttemptSettle();
      dialogCommits.length = 0;

      // rerender runs inside a synchronous act(), so every commit the close causes —
      // including one forced by a setState in a layout effect — has happened by now.
      setOpen(false);
      const closeCommits = [...dialogCommits];

      // The reset happens during render, inside the close's own commit. Releasing the
      // account is a side effect, not state: it must not cost the dialog a second one.
      expect(closeCommits).toEqual(["update"]);
      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
    });

    it("success after a caller reopen closes the reopened dialog", async () => {
      const merge = deferred<unknown>();
      businessPost.mockImplementation((url: string) =>
        url === "/api/accounts" ? Promise.resolve(createdResponse) : merge.promise);
      const user = userEvent.setup();
      const { setOpen, onOpenChange } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      await vi.waitFor(() => expect(callsTo("/api/cards/merge")).toHaveLength(1));

      setOpen(false);
      setOpen(true);
      expect(await screen.findByRole("dialog")).toBeInTheDocument();

      merge.resolve(mergeOk);

      // Pins current behaviour: a merge that lands while the dialog is mounted asks the
      // caller to close it, even though the caller reopened it in between.
      await vi.waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
      await letAttemptSettle();
      // The merge landed on the created account, so it holds the cards and is kept.
      expect(createdAccountDeletes()).toHaveLength(0);
    });

    it("a user close followed by a caller close deletes the account once", async () => {
      businessPost.mockImplementation((url: string) =>
        Promise.resolve(url === "/api/accounts" ? createdResponse : mergeConflict));
      const user = userEvent.setup();
      const { setOpen, onOpenChange } = renderCallerControlled();
      await fillAndSubmitNewAccount(user);
      expect(await screen.findByText(/ynab mapping conflict/i)).toBeInTheDocument();

      // The user closes first; this caller's onOpenChange does not flip `open` itself.
      await user.keyboard("{Escape}");
      expect(onOpenChange).toHaveBeenCalledWith(false);
      // Then the caller closes through `open`, as it would on hearing onOpenChange.
      setOpen(false);

      await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
      await letAttemptSettle();
      expect(createdAccountDeletes()).toHaveLength(1);

      setOpen(true);
      expect(await screen.findByRole("dialog")).toBeInTheDocument();
      expectFreshDialog();
    });

    describe("under StrictMode", () => {
      it("a caller close deletes the created account once and a reopen is fresh", async () => {
        businessPost.mockImplementation((url: string) =>
          Promise.resolve(url === "/api/accounts" ? createdResponse : mergeConflict));
        const user = userEvent.setup();
        const { setOpen } = renderCallerControlled({ strict: true });
        await fillAndSubmitNewAccount(user);
        expect(await screen.findByText(/ynab mapping conflict/i)).toBeInTheDocument();

        setOpen(false);
        await vi.waitFor(() => expect(createdAccountDeletes()).toHaveLength(1));
        await letAttemptSettle();
        expect(createdAccountDeletes()).toHaveLength(1);

        setOpen(true);
        expect(await screen.findByRole("dialog")).toBeInTheDocument();
        expectFreshDialog();
        await letAttemptSettle();
        expect(createdAccountDeletes()).toHaveLength(1);
      });

      it("keeps the created account after a successful merge into it", async () => {
        businessPost.mockImplementation((url: string) =>
          Promise.resolve(url === "/api/accounts" ? createdResponse : mergeOk));
        const user = userEvent.setup();
        const { onOpenChange } = renderCallerControlled({ strict: true });
        await fillAndSubmitNewAccount(user);

        await vi.waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
        await letAttemptSettle();
        expect(callsTo("/api/cards/merge")).toHaveLength(1);
        expect(createdAccountDeletes()).toHaveLength(0);
      });
    });
  });
});
