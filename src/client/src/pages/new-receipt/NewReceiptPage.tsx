import {
  classificationChange,
  rebaseCategoryChoice,
} from "@/lib/category-paths";
import { useRefetchCurrentTaxonomy } from "@/hooks/useCategoryTaxonomy";
import { RequestFailure } from "@/components/RequestFailure";
import { ReceiptNormalizationError } from "@/components/ReceiptNormalizationError";
import {
  currentNormalizationChoice,
  receiptNormalizationSource,
} from "@/lib/receipt-normalization";
import { generateId } from "@/lib/id";
import { calculateSubtotal, sumAmounts } from "@/lib/receipt-arithmetic";
import {
  assertSessionCurrent,
  getSessionVersion,
  isAbortError,
} from "@/lib/auth";
import {
  useState,
  useCallback,
  useMemo,
  useEffect,
  useRef,
  useId,
} from "react";
import { useNavigate, useBlocker } from "react-router";
import { useForm } from "react-hook-form";
import { z } from "zod/v4";
import { zodResolver } from "@hookform/resolvers/zod";
import { usePageTitle } from "@/hooks/usePageTitle";
import { useEnvelopes, useOccasions } from "@/hooks/useEnvelopes";
import {
  OccasionChip,
  PaidFromSelect,
} from "@/components/envelopes/BudgetChoices";
import { useCreateCompleteReceipt } from "@/hooks/useReceipts";
import { useLocationHistory } from "@/hooks/useLocationHistory";
import {
  TransactionsSection,
  type ReceiptTransaction,
} from "./TransactionsSection";
import { LineItemsSection, type ReceiptLineItem } from "./LineItemsSection";
import {
  AdjustmentsSection,
  type ReceiptAdjustment,
} from "./AdjustmentsSection";
import { BalanceSidebar } from "./BalanceSidebar";
import { isLeaving, useNewReceiptLifecycle } from "./newReceiptLifecycle";
import { Combobox } from "@/components/ui/combobox";
import { DateInput } from "@/components/ui/date-input";
import { CurrencyInput } from "@/components/ui/currency-input";
import { isFutureDate } from "@/lib/format";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui/form";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { toast } from "sonner";
import { extractErrorMessage } from "@/lib/problem-details";

const headerSchema = z.object({
  location: z
    .string()
    .min(1, "Location is required")
    .max(200, "Location must be 200 characters or fewer"),
  date: z
    .string()
    .min(1, "Date is required")
    .refine((v) => !isFutureDate(v), "Date cannot be in the future"),
  taxAmount: z.number().min(0, "Tax amount must be non-negative"),
});

type HeaderFormValues = z.output<typeof headerSchema>;

export function NewReceiptPage() {
  usePageTitle("New Receipt");
  const navigate = useNavigate();
  const locationRef = useRef<HTMLButtonElement>(null);
  const {
    options: locationOptions,
    add: addLocation,
    isError: locationsError,
    isFetching: locationsFetching,
    refetch: retryLocations,
  } = useLocationHistory();

  const [transactions, setTransactions] = useState<ReceiptTransaction[]>([]);
  const [items, setItems] = useState<ReceiptLineItem[]>([]);
  const [adjustments, setAdjustments] = useState<ReceiptAdjustment[]>([]);
  const [paidFromEnvelopeId, setPaidFromEnvelopeId] = useState<string | null>(
    null,
  );
  const [occasionId, setOccasionId] = useState<string | null>(null);
  const { envelopes } = useEnvelopes();
  const { occasions } = useOccasions();
  const { phase, getPhase, send } = useNewReceiptLifecycle();
  const [submitErrorSummary, setSubmitErrorSummary] = useState<string | null>(
    null,
  );
  const [saveError, setSaveError] = useState<unknown>();
  const errorSummaryId = useId();
  const saveAttempt = useRef<{ fingerprint: string; id: string } | null>(null);
  // The session this page was opened in. A navigation made after it ends
  // (logout, credentials replaced in another tab) is an auth redirect, not the
  // user leaving their draft, so it is never blocked.
  const [openedInSession] = useState(getSessionVersion);

  const { mutateAsync: createCompleteReceiptAsync } =
    useCreateCompleteReceipt();
  const refetchTaxonomy = useRefetchCurrentTaxonomy();

  const form = useForm<HeaderFormValues>({
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    resolver: zodResolver(headerSchema) as any,
    defaultValues: {
      location: "",
      date: "",
      taxAmount: 0,
    },
  });

  const location = form.watch("location");
  const taxAmount = form.watch("taxAmount");
  const receiptDate = form.watch("date");
  const subtotal = useMemo(() => calculateSubtotal(items), [items]);

  const transactionTotal = useMemo(
    () => sumAmounts(transactions.map((transaction) => transaction.amount)),
    [transactions],
  );

  const adjustmentTotal = useMemo(
    () => sumAmounts(adjustments.map((adjustment) => adjustment.amount)),
    [adjustments],
  );

  const hasData =
    location !== "" ||
    receiptDate !== "" ||
    taxAmount !== 0 ||
    transactions.length > 0 ||
    items.length > 0 ||
    adjustments.length > 0;

  // Intercept in-app navigation (sidebar links, the g>r chord, browser
  // back/forward) whenever there's unsaved data, so a long manual entry isn't
  // silently destroyed. Inert when the form is empty or once the page has
  // decided to leave (saved or discarded), and never for an auth redirect.
  // RECEIPTS-785, RECEIPTS-1166.
  const blocker = useBlocker(
    useCallback(
      ({
        currentLocation,
        nextLocation,
      }: {
        currentLocation: { pathname: string };
        nextLocation: { pathname: string };
      }) =>
        hasData &&
        !isLeaving(getPhase()) &&
        getSessionVersion() === openedInSession &&
        currentLocation.pathname !== nextLocation.pathname,
      [hasData, getPhase, openedInSession],
    ),
  );

  // The latest blocker, for handleSubmit to read once its save settles (its
  // own closure holds the blocker from the click).
  const blockerRef = useRef(blocker);

  // useBlocker reports a blocked navigation only as router state, not as an
  // event we can handle, so reacting to it needs an Effect (docs/react/
  // effects.md: syncing with an external system). A blocked navigation asks
  // to discard. While a save is in flight the lifecycle refuses; the
  // navigation is held, and handleSubmit settles it when the save finishes.
  // `phase` is deliberately not a dependency: react-router commits reset() as
  // a transition, so a render can show "editing" while this blocker is still
  // "blocked", and re-running then would reopen a dismissed dialog.
  useEffect(() => {
    blockerRef.current = blocker;
    if (blocker.state !== "blocked") return;
    if (!send("discardRequested")) {
      toast.info("Saving the receipt first. You'll leave once it's saved.");
    }
  }, [blocker, send]);

  // Warn on hard exits the in-app blocker can't see: refresh, tab/window close,
  // and full-page browser navigation.
  useEffect(() => {
    if (!hasData) return;
    function onBeforeUnload(e: BeforeUnloadEvent) {
      e.preventDefault();
      e.returnValue = "";
    }
    window.addEventListener("beforeunload", onBeforeUnload);
    return () => window.removeEventListener("beforeunload", onBeforeUnload);
  }, [hasData]);

  const handleCancel = useCallback(() => {
    if (hasData) {
      send("discardRequested");
    } else if (send("discardConfirmed")) {
      navigate("/receipts");
    }
  }, [hasData, navigate, send]);

  const handleDiscard = useCallback(() => {
    if (!send("discardConfirmed")) return;
    if (blocker.state === "blocked") {
      // A real navigation is pending (sidebar link, back button) — let it go.
      blocker.proceed();
    } else {
      // Dialog was opened by the Cancel button.
      navigate("/receipts");
    }
  }, [blocker, navigate, send]);

  const handleDiscardDialogOpenChange = useCallback(
    (open: boolean) => {
      // Closing without choosing "Discard" (Continue editing, Escape) means the
      // user is staying — release any pending navigation block. After Discard
      // the phase is already "discarded", so this is refused and the pending
      // navigation is left to proceed.
      if (!open && send("discardDismissed") && blocker.state === "blocked") {
        blocker.reset();
      }
    },
    [blocker, send],
  );

  // Validates and saves the receipt. Resolves to the new receipt's id, or
  // null when validation or the save failed (already reported to the user).
  const saveReceipt = useCallback(async (): Promise<string | null> => {
    // Validate header form first
    const valid = await form.trigger(undefined, { shouldFocus: true });
    if (!valid) {
      // The custom location trigger uses its own ref; other fields are registered
      // directly with React Hook Form and receive focus through shouldFocus.
      if (form.getFieldState("location").invalid) {
        locationRef.current?.focus();
      }
      setSubmitErrorSummary(
        "Please fix the highlighted fields before submitting.",
      );
      return null;
    }
    // Clear any previous error summary on a valid attempt
    setSubmitErrorSummary(null);
    setSaveError(undefined);

    const headerValues = form.getValues();

    if (transactions.length === 0) {
      toast.error("Add at least one transaction.");
      return null;
    }

    if (items.length === 0) {
      toast.error("Add at least one line item.");
      return null;
    }

    try {
      // Item types are pinned to the tree they were picked from, and a category
      // created partway through entry publishes a new one. Re-pin each choice
      // to the current tree so the earlier items are not rejected as stale.
      const revision = items.some((item) => item.categoryChoice)
        ? await refetchTaxonomy()
        : undefined;
      const choices = new Map(
        items.map((item) => [
          item.id,
          item.categoryChoice && revision
            ? rebaseCategoryChoice(item.categoryChoice, revision)
            : item.categoryChoice,
        ]),
      );
      const changed = items.filter(
        (item) => item.categoryChoice && !choices.get(item.id),
      );
      if (changed.length > 0) {
        const message = `Categories changed while you were entering this receipt. Choose the item type again for: ${changed
          .map((item) => item.description)
          .join(", ")}.`;
        setSubmitErrorSummary(message);
        toast.error(message);
        return null;
      }

      addLocation(headerValues.location);

      const sessionVersion = getSessionVersion();
      const body = {
        receipt: {
          location: headerValues.location,
          date: headerValues.date,
          taxAmount: headerValues.taxAmount,
          paidFromEnvelopeId,
          occasionId,
        },
        transactions: transactions.map((txn) => ({
          cardId: txn.cardId,
          amount: txn.amount,
          date: txn.date,
        })),
        items: items.map((item) => ({
          receiptItemCode: item.receiptItemCode,
          description: item.description,
          quantity: item.quantity,
          unitPrice: item.unitPrice,
          envelopeId: item.envelopeId ?? null,
          classification: item.categoryOperationId
            ? classificationChange(
                choices.get(item.id),
                undefined,
                item.categoryOperationId,
              )
            : undefined,
          normalizationIntent: currentNormalizationChoice(
            item.normalizationChoice,
            receiptNormalizationSource(headerValues.location, item),
          )?.intent,
        })),
        adjustments: adjustments.map((adjustment) => ({
          type: adjustment.type,
          amount: adjustment.amount,
          description: adjustment.description || null,
        })),
      };
      const fingerprint = JSON.stringify(body);
      if (saveAttempt.current?.fingerprint !== fingerprint) {
        saveAttempt.current = { fingerprint, id: generateId() };
      }
      const result = await createCompleteReceiptAsync({
        ...body,
        clientRequestId: saveAttempt.current.id,
      });

      assertSessionCurrent(sessionVersion);
      return (result as { receipt: { id: string } }).receipt.id;
    } catch (error) {
      if (isAbortError(error)) return null;
      const message = extractErrorMessage(error) ?? "Failed to create receipt.";
      setSubmitErrorSummary(message);
      setSaveError(error);
      toast.error(message);
      return null;
    }
  }, [
    form,
    transactions,
    items,
    adjustments,
    paidFromEnvelopeId,
    occasionId,
    createCompleteReceiptAsync,
    addLocation,
    refetchTaxonomy,
  ]);

  const handleSubmit = useCallback(async () => {
    // Claim the submit before any await so a second click in the same frame
    // is refused rather than starting a second save.
    if (!send("submitStarted")) return;
    let receiptId: string | null = null;
    try {
      receiptId = await saveReceipt();
    } finally {
      // An unexpected throw (e.g. from validation) must not strand the page
      // in "submitting" with Cancel disabled and navigation held.
      if (receiptId === null) {
        send("submitFailed");
        // A navigation held during the save now gets the usual question:
        // Discard lets it go, Continue editing releases it.
        if (blockerRef.current.state === "blocked") send("discardRequested");
      }
    }
    if (receiptId === null) {
      return;
    }
    // Leave the submitting phase BEFORE navigating so the unsaved-work
    // blocker lets the success redirect through (RECEIPTS-785).
    send("submitSucceeded");
    toast.success("Receipt saved");
    const held = blockerRef.current;
    if (held.state === "blocked") {
      // The user asked to go somewhere during the save; take them there.
      held.proceed();
    } else {
      navigate(`/receipts/${receiptId}`);
    }
  }, [saveReceipt, send, navigate]);

  return (
    <div className="min-w-0 space-y-4">
      <h1 className="text-2xl font-semibold tracking-tight">New Receipt</h1>
      <ReceiptNormalizationError error={saveError} />
      {/* aria-live region: announced to screen readers when validation fails */}
      <div
        id={errorSummaryId}
        aria-live="polite"
        aria-atomic="true"
        className="sr-only"
      >
        {submitErrorSummary}
      </div>

      <Form {...form}>
        <div className="flex min-w-0 flex-wrap gap-4 rounded-xl border bg-card p-4">
          <FormField
            control={form.control}
            name="location"
            render={({ field }) => (
              <FormItem className="min-w-[220px] flex-[2_1_220px]">
                <FormLabel required>Location</FormLabel>
                <FormControl>
                  <Combobox
                    ref={locationRef}
                    options={locationOptions}
                    value={field.value}
                    onValueChange={(value) => {
                      field.onChange(value);
                      setItems((current) =>
                        current.map((item) => ({
                          ...item,
                          normalizationChoice: undefined,
                        })),
                      );
                    }}
                    placeholder="e.g. Walmart, Target, Costco"
                    searchPlaceholder="Search locations..."
                    emptyMessage={
                      locationsError
                        ? "Location suggestions unavailable."
                        : locationsFetching
                          ? "Loading location suggestions..."
                          : "No saved locations."
                    }
                    allowCustom
                    aria-required="true"
                  />
                </FormControl>
                <FormMessage />
                {locationsError && (
                  <RequestFailure
                    message="Location suggestions unavailable. You can enter a location manually."
                    retry={() => {
                      void retryLocations();
                    }}
                    isRetrying={locationsFetching}
                  />
                )}
              </FormItem>
            )}
          />

          <FormField
            control={form.control}
            name="date"
            render={({ field }) => (
              <FormItem className="min-w-[170px] flex-1">
                <FormLabel required>Date</FormLabel>
                <FormControl>
                  <DateInput
                    aria-required="true"
                    max={new Date().toISOString().split("T")[0]}
                    {...field}
                  />
                </FormControl>
                <FormMessage />
              </FormItem>
            )}
          />

          <FormField
            control={form.control}
            name="taxAmount"
            render={({ field }) => (
              <FormItem className="min-w-[150px] flex-1">
                <FormLabel>Tax Amount</FormLabel>
                <FormControl>
                  <CurrencyInput {...field} />
                </FormControl>
                <FormMessage />
              </FormItem>
            )}
          />

          <div className="flex w-full flex-wrap items-center gap-2">
            <PaidFromSelect
              envelopes={envelopes}
              value={paidFromEnvelopeId}
              onChange={setPaidFromEnvelopeId}
            />
            <OccasionChip
              occasions={occasions}
              value={occasionId}
              onChange={setOccasionId}
            />
          </div>
        </div>
      </Form>

      <div className="min-w-0">
        <TransactionsSection
          transactions={transactions}
          defaultDate={receiptDate}
          onChange={setTransactions}
        />
      </div>

      <LineItemsSection
        items={items}
        onChange={setItems}
        location={location}
        paidFromEnvelopeId={paidFromEnvelopeId}
      />

      <AdjustmentsSection adjustments={adjustments} onChange={setAdjustments} />

      <div className="sticky bottom-0 z-10 rounded-t-xl border bg-background/95 p-3 backdrop-blur [@media(max-width:900px)]:bottom-[60px] supports-[backdrop-filter]:bg-background/90">
        <BalanceSidebar
          subtotal={subtotal}
          taxAmount={taxAmount}
          adjustmentTotal={adjustmentTotal}
          transactionTotal={transactionTotal}
          isSubmitting={phase === "submitting"}
          onSubmit={handleSubmit}
          onCancel={handleCancel}
        />
      </div>

      <AlertDialog
        open={phase === "confirmingDiscard"}
        onOpenChange={handleDiscardDialogOpenChange}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Discard receipt?</AlertDialogTitle>
            <AlertDialogDescription>
              You have unsaved receipt data. Are you sure you want to discard
              it? This action cannot be undone.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Continue editing</AlertDialogCancel>
            <AlertDialogAction onClick={handleDiscard}>
              Discard
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}
