import type { ReactNode } from "react";
import { Button } from "@/components/ui-kits/button/button";

type Props = {
  /** The button's full name, read aloud and shown on hover, e.g. "Export selected (3)". */
  label: string;
  /** The short text shown on the button, e.g. "Export". */
  text: string;
  icon: ReactNode;
  /** A count shown after the text, such as the number of selected rows; hidden when 0. */
  count?: number;
  disabled?: boolean;
  onClick: () => void;
};

/** An Import or Export button for a list header: an outline button with an icon and a short label. */
export const TransferIconButton = ({ label, text, icon, count, disabled, onClick }: Props) => (
  <Button
    type="button"
    variant="outline"
    size="sm"
    aria-label={label}
    title={label}
    disabled={disabled}
    onClick={onClick}
    className="h-8 gap-1.5 border-border/60 px-3 text-sm font-medium"
  >
    {icon}
    <span>{text}</span>
    {count ? (
      <span
        aria-hidden="true"
        className="ms-0.5 flex h-[18px] min-w-[18px] items-center justify-center rounded-full bg-primary px-1.5 text-[11px] font-semibold leading-none text-white"
      >
        {count}
      </span>
    ) : null}
  </Button>
);
