import { type ReactNode, useState } from "react";
import { ChevronDown } from "lucide-react";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import {
  type ImportChoice,
  ImportChoiceToggle,
} from "@/components/import-review/import-choice-toggle";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";

type ChangeRowProps = {
  label: string;
  /** The Mine / Incoming choice. Without `value` and `onChange` the row has no switch. */
  value?: ImportChoice;
  onChange?: (value: ImportChoice) => void;
  /** The expanded body: the two values, or an editor diff. */
  children: ReactNode;
  /** Whether the row starts open (default closed). */
  defaultOpen?: boolean;
  /** Shown on the right when the row offers no choice, e.g. a kind badge. */
  aside?: ReactNode;
  /** Wraps a long label instead of truncating it. */
  wrapLabel?: boolean;
};

/** One difference: its name, the Mine / Incoming switch when a choice is offered, and an expandable detail. */
export const ImportChangeRow = ({
  label,
  value,
  onChange,
  children,
  defaultOpen = false,
  aside,
  wrapLabel = false,
}: ChangeRowProps) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  const [open, setOpen] = useState(defaultOpen);
  return (
    <div className="rounded-lg border" data-testid="import-change-row">
      <div className="flex flex-wrap items-center justify-between gap-2 p-3">
        <button
          type="button"
          aria-expanded={open}
          aria-label={t(
            open ? "IMPORT_CHANGE_ROW.HIDE_DIFF_FOR" : "IMPORT_CHANGE_ROW.SHOW_DIFF_FOR",
            {
              label,
            },
          )}
          className="flex min-w-0 items-center gap-1.5 text-left text-sm font-medium focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
          onClick={() => setOpen((current) => !current)}
        >
          <ChevronDown
            aria-hidden="true"
            className={cn("h-4 w-4 shrink-0 transition-transform", !open && "-rotate-90")}
          />
          <span className={wrapLabel ? "min-w-0 break-words" : "truncate"}>{label}</span>
        </button>
        {value !== undefined && onChange ? (
          <ImportChoiceToggle label={label} value={value} onChange={onChange} />
        ) : (
          aside
        )}
      </div>
      {open && <div className="border-t p-3">{children}</div>}
    </div>
  );
};
