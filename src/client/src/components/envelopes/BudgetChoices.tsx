import { useRef } from "react";
import { Tag, Wallet, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { cn } from "@/lib/utils";

interface Choice {
  id: string;
  name: string;
  isActive: boolean;
}

// Radix radio groups reserve the empty string, so "none" needs a token.
const AUTO = "auto";

/**
 * Archived choices cannot be picked again, but one already stored stays
 * listed so the control can show it.
 */
function selectable(choices: Choice[], current: string | null) {
  return choices.filter((choice) => choice.isActive || choice.id === current);
}

function nameOf(choices: Choice[], id: string | null) {
  return choices.find((choice) => choice.id === id)?.name;
}

/** An optional occasion tag: a chip that reads "+ Occasion" until one is chosen. */
export function OccasionChip({
  occasions,
  value,
  onChange,
  disabled,
}: {
  occasions: Choice[];
  value: string | null;
  onChange: (occasionId: string | null) => void;
  disabled?: boolean;
}) {
  const triggerRef = useRef<HTMLButtonElement>(null);
  const name = nameOf(occasions, value);
  const options = selectable(occasions, value);
  if (!value && options.length === 0) return null;
  return (
    <div className="inline-flex items-center">
      <DropdownMenu>
        <DropdownMenuTrigger asChild disabled={disabled}>
          <Button
            ref={triggerRef}
            type="button"
            variant="outline"
            size="sm"
            aria-label={name ? `Occasion: ${name}` : "Add occasion"}
            className={cn(
              "h-8 rounded-full text-xs",
              !value && "border-dashed text-muted-foreground",
              value && "rounded-r-none border-r-0",
            )}
          >
            <Tag className="h-3.5 w-3.5" />
            {name ?? "Occasion"}
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="start" className="max-h-72 overflow-y-auto">
          <DropdownMenuRadioGroup
            value={value ?? ""}
            onValueChange={(next) => onChange(next || null)}
          >
            {options.map((occasion) => (
              <DropdownMenuRadioItem
                key={occasion.id}
                value={occasion.id}
                disabled={!occasion.isActive}
              >
                {occasion.name}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuContent>
      </DropdownMenu>
      {value && (
        <Button
          type="button"
          variant="outline"
          size="sm"
          aria-label="Remove occasion"
          disabled={disabled}
          onClick={() => {
            onChange(null);
            // The remove button disappears; keep focus on the chip.
            triggerRef.current?.focus();
          }}
          className="h-8 rounded-l-none rounded-r-full px-2"
        >
          <X className="h-3 w-3" />
        </Button>
      )}
    </div>
  );
}

/**
 * An item's envelope, shown where the item type is and changed from the same
 * place. Automatic follows the item type's default; choosing an envelope
 * overrides it for this item only.
 */
export function ItemEnvelopeChip({
  envelopes,
  envelopeId,
  override,
  onChange,
  disabled,
  itemLabel,
}: {
  envelopes: Choice[];
  /** The envelope in effect. Null is none; undefined is not known yet. */
  envelopeId: string | null | undefined;
  /** This item's own choice, or null when it follows its item type. */
  override: string | null;
  onChange: (envelopeId: string | null) => void;
  disabled?: boolean;
  itemLabel: string;
}) {
  const name =
    envelopeId === undefined
      ? "Automatic"
      : envelopeId === null
        ? "No envelope"
        : (nameOf(envelopes, envelopeId) ?? "Unknown envelope");
  return (
    <div className="mt-1">
      <DropdownMenu>
        <DropdownMenuTrigger asChild disabled={disabled}>
          <Button
            type="button"
            variant="outline"
            size="sm"
            aria-label={`Envelope for ${itemLabel}: ${name}`}
            className={cn(
              "h-7 max-w-full rounded-full px-2.5 text-xs",
              envelopeId === undefined &&
                "border-dashed text-muted-foreground",
              envelopeId === null &&
                "border-dashed border-destructive text-destructive",
            )}
          >
            <Wallet className="h-3.5 w-3.5" />
            <span className="truncate">{name}</span>
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="start" className="max-h-80 overflow-y-auto">
          <DropdownMenuLabel>Envelope</DropdownMenuLabel>
          <DropdownMenuSeparator />
          <DropdownMenuRadioGroup
            value={override ?? AUTO}
            onValueChange={(next) => onChange(next === AUTO ? null : next)}
          >
            <DropdownMenuRadioItem value={AUTO}>
              Automatic (from item type)
            </DropdownMenuRadioItem>
            {selectable(envelopes, override).map((envelope) => (
              <DropdownMenuRadioItem
                key={envelope.id}
                value={envelope.id}
                disabled={!envelope.isActive}
              >
                {envelope.name}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuContent>
      </DropdownMenu>
    </div>
  );
}
