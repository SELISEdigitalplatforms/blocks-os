import type { ReactNode } from "react";
import { Button } from "@/components/ui-kits/button/button";

type Props = {
  /** The button's name, read aloud and shown on hover. */
  label: string;
  icon: ReactNode;
  /** A small badge on the icon, such as the number of selected rows; hidden when 0. */
  count?: number;
  disabled?: boolean;
  onClick: () => void;
};

/** An icon-only Import or Export button, as the Data Gateway's utilities bar shows them. */
export const TransferIconButton = ({ label, icon, count, disabled, onClick }: Props) => (
  <Button
    type="button"
    variant="outline"
    size="icon"
    aria-label={label}
    title={label}
    disabled={disabled}
    onClick={onClick}
    className="relative h-8 w-8 border-border/50 text-muted-foreground hover:text-foreground"
  >
    {icon}
    {count ? (
      <span
        aria-hidden="true"
        className="absolute -right-1.5 -top-1.5 flex h-4 min-w-4 items-center justify-center rounded-full bg-primary px-1 text-[10px] font-semibold leading-none text-white"
      >
        {count}
      </span>
    ) : null}
  </Button>
);
