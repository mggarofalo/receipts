import { useCallback, useMemo, useState } from "react";

/**
 * One value for every dialog a component owns.
 *
 * Each dialog is a member of a discriminated union keyed by `kind`, carrying
 * its own target (`{ kind: "edit"; receipt }`). `null` means no dialog is
 * open. Because the component holds a single value, two sibling dialogs can
 * never be open together, and "is anything open?" is `dialog !== null` rather
 * than a hand-maintained OR of flags.
 */
export interface DialogState<T extends { kind: string }> {
  /** The open dialog, or `null` when none is. */
  dialog: T | null;
  /**
   * Open a dialog from the closed state. Ignored while another dialog is
   * open, so a shortcut or stray click cannot stack a second dialog.
   */
  open: (next: T) => void;
  /**
   * Swap the open dialog for another in one step (for a flow such as
   * "create" → "show the created secret").
   */
  replace: (next: T) => void;
  /**
   * Close the dialog. With a `kind`, only closes when that kind is the one
   * open — so a late mutation callback from a dialog the user already
   * dismissed cannot close a different dialog opened since.
   */
  close: (kind?: T["kind"]) => void;
}

export function useDialogState<T extends { kind: string }>(): DialogState<T> {
  const [dialog, setDialog] = useState<T | null>(null);

  const open = useCallback((next: T) => {
    setDialog((current) => current ?? next);
  }, []);

  const replace = useCallback((next: T) => {
    setDialog(next);
  }, []);

  const close = useCallback((kind?: T["kind"]) => {
    setDialog((current) =>
      current === null || kind === undefined || current.kind === kind
        ? null
        : current,
    );
  }, []);

  return useMemo(
    () => ({ dialog, open, replace, close }),
    [dialog, open, replace, close],
  );
}
