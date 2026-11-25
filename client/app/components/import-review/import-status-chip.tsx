import { Badge } from "@/components/ui-kits/badge/badge";
import { tStatic } from "@seliseblocks/genesis-os";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";

const STATUS_CHIPS = {
  new: {
    get label() {
      return tStatic(IMPORT_REVIEW_MODULE, "IMPORT_STATUS_CHIP.NEW");
    },
    variant: "info",
  },
  same: {
    get label() {
      return tStatic(IMPORT_REVIEW_MODULE, "IMPORT_STATUS_CHIP.SAME");
    },
    variant: "secondary",
  },
  changed: {
    get label() {
      return tStatic(IMPORT_REVIEW_MODULE, "IMPORT_STATUS_CHIP.CHANGED");
    },
    variant: "warning",
  },
  blocked: {
    get label() {
      return tStatic(IMPORT_REVIEW_MODULE, "IMPORT_STATUS_CHIP.BLOCKED");
    },
    variant: "error",
  },
} as const;

export type ImportStatus = keyof typeof STATUS_CHIPS;

/**
 * The status of one imported item, as text on a colored chip. `label` replaces the default text
 * for a screen that names a status differently (Data calls "same" Unchanged); the color stays.
 */
export const ImportStatusChip = ({ status, label }: { status: ImportStatus; label?: string }) => (
  <Badge
    variant={STATUS_CHIPS[status].variant}
    className="w-fit rounded-md px-2.5 py-0.5"
    data-testid="import-status-chip"
  >
    {label ?? STATUS_CHIPS[status].label}
  </Badge>
);
