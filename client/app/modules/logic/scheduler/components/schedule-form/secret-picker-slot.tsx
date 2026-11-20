"use client";

import { useState } from "react";
import { SecretPicker } from "@/modules/logic/components/secret-picker";
import { cn } from "@/lib/utils";

type SecretPickerSlotProps = {
  /** What the picker fills, for its accessible name, e.g. "Header 2 value" or "Payload". */
  target: string;
  /** Receives the picked `{{$VAR.name}}` token. */
  onPick: (token: string) => void;
  /** Top-right for a multi-line control (the payload editor); vertically centred for a one-line input. */
  multiline?: boolean;
};

/**
 * The key button over a control's right edge, as in the workflow node inspector: hidden until the
 * surrounding `group/var` wrapper is hovered or holds focus, and kept visible while its popover is open.
 * The wrapper must be `relative group/var`.
 */
export const SecretPickerSlot = ({ target, onPick, multiline = false }: SecretPickerSlotProps) => {
  const [open, setOpen] = useState(false);
  return (
    <div
      className={cn(
        "absolute right-1 z-20 opacity-0 transition-opacity group-hover/var:opacity-100 group-focus-within/var:opacity-100",
        multiline ? "top-1" : "top-1/2 -translate-y-1/2",
        open && "opacity-100",
      )}
    >
      <SecretPicker target={target} onPick={onPick} onOpenChange={setOpen} />
    </div>
  );
};
