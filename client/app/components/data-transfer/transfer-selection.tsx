import { create } from "zustand";
import { useT } from "@seliseblocks/genesis-os";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { DATA_TRANSFER_MODULE } from "@/components/data-transfer/transfer-job-reason-text";

type Ids = ReadonlySet<string>;

type TransferSelectionState = {
  ids: Ids;
  setIds: (ids: Ids) => void;
};

/**
 * The ids a list ticked for Export, for a page whose Export sits in a header the list does not render (story #258).
 * The list and the header read the same store.
 */
export const createTransferSelection = () =>
  create<TransferSelectionState>((set) => ({
    ids: new Set<string>(),
    setIds: (ids) => set({ ids }),
  }));

/** The header checkbox: ticks or clears every row shown, keeping the rest of the selection. */
export const TransferSelectAll = ({
  shownIds,
  selectedIds,
  onChange,
}: Readonly<{ shownIds: string[]; selectedIds: Ids; onChange: (ids: Set<string>) => void }>) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const ticked = shownIds.filter((id) => selectedIds.has(id)).length;
  const allTicked = ticked > 0 && ticked === shownIds.length;
  return (
    <Checkbox
      aria-label={t("SELECT.ALL")}
      checked={allTicked || (ticked > 0 && "indeterminate")}
      disabled={shownIds.length === 0}
      onCheckedChange={(value) => {
        const next = new Set(selectedIds);
        for (const id of shownIds) {
          if (value === true) next.add(id);
          else next.delete(id);
        }
        onChange(next);
      }}
    />
  );
};

/** A row's checkbox; a click on it never reaches the row, so it does not open the item. */
export const TransferSelectRow = ({
  id,
  name,
  selectedIds,
  onChange,
}: Readonly<{
  id: string;
  name: string;
  selectedIds: Ids;
  onChange: (ids: Set<string>) => void;
}>) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <div className="flex items-center" onClick={(event) => event.stopPropagation()}>
      <Checkbox
        aria-label={t("SELECT.ROW", { name })}
        checked={selectedIds.has(id)}
        onCheckedChange={(value) => {
          const next = new Set(selectedIds);
          if (value === true) next.add(id);
          else next.delete(id);
          onChange(next);
        }}
      />
    </div>
  );
};
