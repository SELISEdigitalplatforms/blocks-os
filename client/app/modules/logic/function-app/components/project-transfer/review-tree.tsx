import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { fileTree } from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import {
  statusKey,
  TogglePill,
} from "@/modules/logic/function-app/components/project-transfer/review-file-card";
import type { IImportFile } from "@/modules/logic/function-app/components/project-transfer/transfer.types";

const MARKER: Record<string, string> = {
  new: "bg-emerald-500",
  changed: "bg-amber-500",
  onlyHere: "bg-gray-400",
  conflict: "bg-red-600",
};

const Detail = ({ file }: Readonly<{ file: IImportFile }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (file.conflict)
    return (
      <span className="ml-auto rounded-full bg-red-600 px-1.5 text-[10px] font-semibold text-white">
        {t("TRANSFER.STATUS_CONFLICT")}
      </span>
    );
  if (file.status === "new")
    return <span className="ml-auto text-[11px] text-success">{t("TRANSFER.STATUS_NEW")}</span>;
  if (file.status === "onlyHere")
    return (
      <span className="ml-auto text-[11px] text-medium-emphasis">
        {t("TRANSFER.ONLY_HERE_SHORT")}
      </span>
    );
  return (
    <span className="ml-auto text-[11px] text-medium-emphasis">{`+${file.additions} −${file.deletions}`}</span>
  );
};

interface IReviewTreeProps {
  files: IImportFile[];
  projectName: string;
  selected: string | null;
  removeOnlyHere: boolean;
  onSelect: (path: string) => void;
  onRemoveOnlyHere: (on: boolean) => void;
}

/** Left side of the review: filter, file tree with colour markers, and the "files only here" option. */
export const ReviewTree = ({
  files,
  projectName,
  selected,
  removeOnlyHere,
  onSelect,
  onRemoveOnlyHere,
}: Readonly<IReviewTreeProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [filter, setFilter] = useState("");
  const rows = fileTree(files, filter);
  const onlyHere = files.filter((file) => file.status === "onlyHere");

  return (
    <aside className="flex min-h-0 flex-col gap-2 border-r p-3">
      <Input
        value={filter}
        onChange={(event) => setFilter(event.target.value)}
        placeholder={t("TRANSFER.FILTER")}
        aria-label={t("TRANSFER.FILTER")}
        className="h-8 text-xs"
      />
      <nav
        aria-label={t("TRANSFER.TAB_FILES")}
        className="flex min-h-0 flex-1 flex-col overflow-auto"
      >
        {rows.map((row) =>
          row.file ? (
            <button
              key={row.key}
              type="button"
              onClick={() => onSelect(row.key)}
              style={{ paddingLeft: `${row.depth * 12 + 8}px` }}
              className={cn(
                "flex h-6 items-center gap-1.5 rounded-md pr-2 text-left text-xs",
                selected === row.key ? "bg-primary/10" : "hover:bg-muted/60",
              )}
            >
              <span
                aria-hidden="true"
                className={cn("h-2 w-2 shrink-0 rounded-sm", MARKER[statusKey(row.file)])}
              />
              <span className="truncate">{row.name}</span>
              <Detail file={row.file} />
            </button>
          ) : (
            <span
              key={row.key}
              style={{ paddingLeft: `${row.depth * 12 + 8}px` }}
              className="flex h-6 items-center text-xs font-semibold text-medium-emphasis"
            >
              {`▾ ${row.name}`}
            </span>
          ),
        )}
      </nav>
      {onlyHere.length > 0 && (
        <div className="flex flex-col gap-1.5 rounded-md border p-2.5 text-xs text-medium-emphasis">
          <span className="font-semibold text-high-emphasis">
            {t("TRANSFER.ONLY_IN", { project: projectName })}
          </span>
          <span>{t("TRANSFER.ONLY_IN_COUNT", { count: onlyHere.length })}</span>
          <TogglePill
            label={t("TRANSFER.REMOVE_NOT_IN_IMPORT")}
            on={removeOnlyHere}
            onChange={onRemoveOnlyHere}
          />
          <span>{removeOnlyHere ? t("TRANSFER.REMOVE_ON") : t("TRANSFER.REMOVE_OFF")}</span>
        </div>
      )}
    </aside>
  );
};
