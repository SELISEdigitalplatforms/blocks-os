import { useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  diffParts,
  splitRows,
  type IDiffRow,
} from "@/modules/logic/function-app/components/project-transfer/diff-lines";

const LEFT_CLASS: Record<IDiffRow["kind"], string> = {
  same: "",
  del: "bg-error/10",
  add: "bg-muted/60",
  mod: "bg-error/10",
};
const RIGHT_CLASS: Record<IDiffRow["kind"], string> = {
  same: "",
  del: "bg-muted/60",
  add: "bg-success/10",
  mod: "bg-success/10",
};

const Row = ({ row }: Readonly<{ row: IDiffRow }>) => (
  <>
    <span className={cn("select-none pr-2 text-right text-low-emphasis", LEFT_CLASS[row.kind])}>
      {row.left ?? ""}
    </span>
    <span className={cn("overflow-hidden text-ellipsis whitespace-pre px-2", LEFT_CLASS[row.kind])}>
      {row.left === null ? "" : row.leftText}
    </span>
    <span
      className={cn(
        "select-none border-l pr-2 text-right text-low-emphasis",
        RIGHT_CLASS[row.kind],
      )}
    >
      {row.right ?? ""}
    </span>
    <span
      className={cn("overflow-hidden text-ellipsis whitespace-pre px-2", RIGHT_CLASS[row.kind])}
    >
      {row.right === null ? "" : row.rightText}
    </span>
  </>
);

/** Side-by-side diff with line numbers, hunk headers and "Expand" for unchanged lines that are hidden. */
export const SplitDiff = ({
  before,
  after,
}: Readonly<{ before: string | null; after: string | null }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rows = useMemo(() => splitRows(before, after), [before, after]);
  const [expanded, setExpanded] = useState<ReadonlySet<number>>(new Set());
  const parts = useMemo(() => diffParts(rows, expanded), [rows, expanded]);

  if (rows.length === 0)
    return <p className="px-3 py-2 text-xs text-medium-emphasis">{t("TRANSFER.EMPTY_FILE")}</p>;

  return (
    <div className="grid grid-cols-[3rem_minmax(0,1fr)_3rem_minmax(0,1fr)] font-mono text-xs leading-5">
      {parts.map((part) =>
        part.kind === "gap" ? (
          <button
            key={`gap-${part.start}`}
            type="button"
            className="col-span-4 bg-primary/5 px-3 text-center text-primary hover:underline"
            onClick={() => setExpanded((current) => new Set([...current, part.start]))}
          >
            {t("TRANSFER.EXPAND", { count: part.count })}
          </button>
        ) : (
          <div
            key={`hunk-${part.header}-${part.rows[0]?.left ?? 0}-${part.rows[0]?.right ?? 0}`}
            className="col-span-4 grid grid-cols-subgrid"
          >
            <span className="col-span-4 bg-primary/5 px-3 text-medium-emphasis">{part.header}</span>
            {part.rows.map((row) => (
              <Row key={`${row.left ?? "-"}:${row.right ?? "-"}`} row={row} />
            ))}
          </div>
        ),
      )}
    </div>
  );
};
