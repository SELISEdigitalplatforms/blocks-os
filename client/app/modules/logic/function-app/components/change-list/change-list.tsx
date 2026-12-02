import { useT } from "@seliseblocks/genesis-os";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import type { IWorkspaceDiffEntry, IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";
import { lineDelta, markOf } from "@/modules/logic/function-app/utils/workspace";

/** "+6 −3" of one change, or what happens to the file when it is put back. */
export const ChangeDelta = ({ entry, discard }: { entry?: IWorkspaceDiffEntry; discard?: boolean }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (!entry) return null;
  if (discard && entry.status === "added") return <span className="text-xs text-medium-emphasis">{t("CHANGES.FILE_REMOVED")}</span>;
  if (discard && entry.status === "deleted") return <span className="text-xs text-medium-emphasis">{t("CHANGES.FILE_COMES_BACK")}</span>;
  const { added, removed } = lineDelta(entry.oldContent, entry.newContent);
  return (
    <span className="whitespace-nowrap font-mono text-xs">
      {added > 0 && <span className="text-green-700">+{added}</span>}
      {added > 0 && removed > 0 && " "}
      {removed > 0 && <span className="text-red-700">−{removed}</span>}
    </span>
  );
};

interface IChangeListProps {
  files: IWorkspaceFile[];
  conflicts: readonly string[];
  diff?: IWorkspaceDiffEntry[];
  /** Discard wording ("file is removed") instead of line counts for added and deleted files. */
  discard?: boolean;
  selected?: ReadonlySet<string>;
  onToggle?: (path: string, checked: boolean) => void;
  active?: string | null;
  onOpen?: (path: string) => void;
}

/** The changed files with their mark and size of change; optionally selectable and openable. */
export const ChangeList = ({ files, conflicts, diff, discard, selected, onToggle, active, onOpen }: IChangeListProps) => (
  <ul className="flex flex-col divide-y rounded-md border">
    {files.map((file) => {
      const mark = markOf(file, conflicts);
      const entry = diff?.find((item) => item.path === file.path);
      return (
        <li
          key={file.path}
          className={cn("flex items-center gap-2.5 px-3 py-2", active === file.path && "bg-blocks-primary-25")}
        >
          {onToggle && (
            <Checkbox
              aria-label={file.path}
              checked={selected?.has(file.path) ?? false}
              onCheckedChange={(checked) => onToggle(file.path, checked === true)}
            />
          )}
          {mark && <ChangeMark mark={mark} />}
          {onOpen ? (
            <button type="button" className="min-w-0 flex-1 truncate text-left font-mono text-xs hover:text-primary" onClick={() => onOpen(file.path)}>
              {file.path}
            </button>
          ) : (
            <code className="min-w-0 flex-1 truncate font-mono text-xs">{file.path}</code>
          )}
          <ChangeDelta entry={entry} discard={discard} />
        </li>
      );
    })}
  </ul>
);
