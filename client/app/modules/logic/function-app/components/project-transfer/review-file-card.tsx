import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ChevronDown, ChevronRight } from "lucide-react";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { SplitDiff } from "@/modules/logic/function-app/components/project-transfer/split-diff";
import { useImportFile } from "@/modules/logic/function-app/components/project-transfer/use-transfer";
import type {
  IImportFile,
  ImportResolution,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

export const STATUS_TAG: Record<string, string> = {
  new: "bg-success/10 text-success",
  changed: "bg-warning-50 text-warning-800",
  onlyHere: "bg-muted text-medium-emphasis",
  conflict: "bg-red-600 text-white",
};

export const statusKey = (file: IImportFile) => (file.conflict ? "conflict" : file.status);

/** A small on/off pill ("Include", "Viewed"). */
export const TogglePill = ({
  label,
  on,
  onChange,
  disabled,
}: Readonly<{
  label: string;
  on: boolean;
  onChange: (on: boolean) => void;
  disabled?: boolean;
}>) => (
  <button
    type="button"
    role="switch"
    aria-checked={on}
    disabled={disabled}
    onClick={() => onChange(!on)}
    className="inline-flex items-center gap-1.5 rounded-md border bg-background px-2 py-0.5 text-xs text-medium-emphasis disabled:opacity-50"
  >
    <span
      aria-hidden="true"
      className={cn(
        "h-3 w-3 rounded-sm border",
        on ? "border-primary bg-primary" : "border-low-emphasis",
      )}
    />
    <span>{label}</span>
  </button>
);

const RESOLUTIONS: readonly ImportResolution[] = ["mine", "incoming", "both"];

interface IReviewFileCardProps {
  previewId: string;
  file: IImportFile;
  projectName: string;
  included: boolean;
  viewed: boolean;
  resolution: ImportResolution | undefined;
  removeOnlyHere: boolean;
  defaultOpen: boolean;
  onInclude: (on: boolean) => void;
  onViewed: (on: boolean) => void;
  onResolve: (resolution: ImportResolution) => void;
}

const Body = ({ previewId, file }: Readonly<{ previewId: string; file: IImportFile }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const content = useImportFile(previewId, file.path, true);
  if (content.isPending)
    return <p className="px-3 py-2 text-xs text-medium-emphasis">{t("TRANSFER.LOADING")}</p>;
  if (content.isError)
    return <p className="px-3 py-2 text-xs text-error">{t("TRANSFER.FILE_FAILED")}</p>;
  // A file only here is not changed by the import: it shows as unchanged lines.
  const after = file.status === "onlyHere" ? content.data.mine : content.data.incoming;
  return <SplitDiff before={content.data.mine} after={after} />;
};

/** One file of the review: path, status, +/−, Include and Viewed, the conflict choice, and its split diff. */
export const ReviewFileCard = (props: Readonly<IReviewFileCardProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { file } = props;
  const [open, setOpen] = useState(props.defaultOpen);
  const key = statusKey(file);
  const onlyHereNote =
    props.removeOnlyHere && props.included
      ? t("TRANSFER.ONLY_HERE_REMOVED")
      : t("TRANSFER.ONLY_HERE_KEPT");

  return (
    <article
      id={`import-file-${file.path}`}
      className={cn(
        "flex max-h-full shrink-0 flex-col overflow-hidden rounded-md border bg-background",
        file.conflict && "border-error",
      )}
    >
      <header
        className={cn(
          "flex flex-wrap items-center gap-2.5 border-b bg-muted/40 px-3 py-2 text-xs",
          file.conflict && "bg-error/10",
        )}
      >
        <button
          type="button"
          aria-expanded={open}
          aria-label={t("TRANSFER.TOGGLE_FILE", { path: file.path })}
          onClick={() => setOpen(!open)}
        >
          {open ? <ChevronDown className="h-4 w-4" /> : <ChevronRight className="h-4 w-4" />}
        </button>
        <span className="font-mono font-semibold">{file.path}</span>
        <span className={cn("rounded-full px-2 py-px text-[11px] font-semibold", STATUS_TAG[key])}>
          {t(`TRANSFER.STATUS_${key.toUpperCase()}`, { project: props.projectName })}
        </span>
        {file.status !== "onlyHere" && (
          <span>
            <span className="font-semibold text-success">{`+${file.additions}`}</span>{" "}
            <span className="font-semibold text-error">{`−${file.deletions}`}</span>
          </span>
        )}
        {file.conflict && (
          <span className="text-medium-emphasis">{t("TRANSFER.CONFLICT_NOTE")}</span>
        )}
        {file.status === "onlyHere" && <span className="text-medium-emphasis">{onlyHereNote}</span>}
        <span className="ml-auto flex items-center gap-2">
          {!file.conflict && (file.status !== "onlyHere" || props.removeOnlyHere) && (
            <TogglePill
              label={t(file.status === "onlyHere" ? "TRANSFER.REMOVE" : "TRANSFER.INCLUDE")}
              on={props.included}
              onChange={props.onInclude}
            />
          )}
          <TogglePill label={t("TRANSFER.VIEWED")} on={props.viewed} onChange={props.onViewed} />
        </span>
      </header>
      {file.conflict && (
        <div className="flex flex-wrap items-center gap-2 border-b px-3 py-2 text-xs">
          <span className="font-semibold">{t("TRANSFER.RESOLVE")}</span>
          {RESOLUTIONS.map((resolution) => (
            <button
              key={resolution}
              type="button"
              aria-pressed={props.resolution === resolution}
              disabled={resolution === "both" && file.status === "new"}
              onClick={() => props.onResolve(resolution)}
              className={cn(
                "rounded-md border px-2 py-0.5 font-medium disabled:opacity-50",
                props.resolution === resolution
                  ? "border-primary bg-primary/10 text-primary"
                  : "bg-muted/40",
              )}
            >
              {t(`TRANSFER.RESOLVE_${resolution.toUpperCase()}`)}
            </button>
          ))}
          <span className="ml-auto text-medium-emphasis">{t("TRANSFER.SIDES")}</span>
        </div>
      )}
      {open && (
        <div className="min-h-0 overflow-auto">
          <Body previewId={props.previewId} file={file} />
        </div>
      )}
    </article>
  );
};
