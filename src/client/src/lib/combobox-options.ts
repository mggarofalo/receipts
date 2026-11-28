import type { ComboboxOption } from "@/components/ui/combobox";
import type { components } from "@/generated/api";

type Schemas = components["schemas"];

type CardLike = Pick<Schemas["CardResponse"], "id" | "name" | "cardCode">;
type AccountLike = Pick<Schemas["AccountResponse"], "id" | "name">;
type ReceiptLike = Pick<Schemas["ReceiptResponse"], "id" | "location" | "date">;

export function cardToOption(card: CardLike): ComboboxOption {
  return {
    value: card.id,
    label: card.name,
    sublabel: card.cardCode,
  };
}

export function accountToOption(account: AccountLike): ComboboxOption {
  return {
    value: account.id,
    label: account.name,
  };
}

export function receiptToOption(receipt: ReceiptLike): ComboboxOption {
  return {
    value: receipt.id,
    label: receipt.location,
    sublabel: `${receipt.location} — ${receipt.date}`,
  };
}
