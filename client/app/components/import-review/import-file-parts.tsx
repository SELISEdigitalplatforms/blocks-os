import { type DragEvent, type KeyboardEvent, useState } from "react";
import { AlertTriangle, Copy, FileJson, Loader2, X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { useT, tStatic } from "@seliseblocks/genesis-os";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";
import { formatUiNumber } from "@/lib/ui-locale";

/*
 * The file step of an import dialog: the drop zone, the file card and the secret checklist. Moved from the Proxy
 * import dialog (story #258 S1) so every import dialog uses the same parts; nothing here knows what is imported.
 */

type DropZoneProps = {
  disabled?: boolean;
  /** Opens the file picker (click, Enter, Space). */
  onBrowse: () => void;
  /** The dropped files; the dialog validates them exactly like a picked one. */
  onDropFiles: (files: File[]) => void;
  /** The zone's heading, already translated. Defaults to a generic "Drop an export file here". */
  title?: string;
  /** The zone's accessible name, already translated. Defaults to a generic "Choose an export file, or drop it here". */
  ariaLabel?: string;
};

/** Drag a file here, or click / press Enter or Space to browse. */
export const ImportDropZone = ({
  disabled,
  onBrowse,
  onDropFiles,
  title,
  ariaLabel,
}: DropZoneProps) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  const [dragging, setDragging] = useState(false);

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (disabled || (event.key !== "Enter" && event.key !== " ")) return;
    event.preventDefault();
    onBrowse();
  };

  const onDrop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setDragging(false);
    if (!disabled) onDropFiles([...event.dataTransfer.files]);
  };

  return (
    <div /* NOSONAR: drop target that holds block content (not allowed in <button>); Enter/Space handled in onKeyDown */
      role="button"
      tabIndex={disabled ? -1 : 0}
      aria-disabled={disabled || undefined}
      aria-label={ariaLabel ?? t("IMPORT_FILE_PARTS.CHOOSE_AN_EXPORT_FILE")}
      data-testid="import-drop-zone"
      data-dragging={dragging || undefined}
      className={cn(
        "flex flex-col items-center gap-2 rounded-lg border-2 border-dashed px-6 py-10 text-center transition-colors",
        "focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2",
        dragging ? "border-primary bg-primary/5" : "border-border hover:bg-muted/50",
        disabled ? "cursor-not-allowed opacity-60" : "cursor-pointer",
      )}
      onClick={() => !disabled && onBrowse()}
      onKeyDown={onKeyDown}
      onDragOver={(event) => {
        event.preventDefault();
        if (!disabled) setDragging(true);
      }}
      onDragLeave={() => setDragging(false)}
      onDrop={onDrop}
    >
      <div className="flex h-12 w-12 items-center justify-center rounded-md bg-primary/10 text-primary">
        <FileJson className="h-6 w-6" aria-hidden="true" />
      </div>
      <p className="text-sm font-semibold">
        {dragging
          ? t("IMPORT_FILE_PARTS.DROP_THE_FILE_TO")
          : (title ?? t("IMPORT_FILE_PARTS.DROP_AN_EXPORT_FILE_HERE"))}
      </p>
      <p className="text-xs text-medium-emphasis">{t("IMPORT_FILE_PARTS.OR_CLICK_TO_BROWSE")}</p>
    </div>
  );
};

const ONE_DECIMAL: Intl.NumberFormatOptions = {
  minimumFractionDigits: 1,
  maximumFractionDigits: 1,
  useGrouping: false,
};

/** A file size as B, KB (one decimal) or MB (one decimal). */
export const formatFileSize = (bytes: number) => {
  if (bytes < 1024) {
    return tStatic(IMPORT_REVIEW_MODULE, "IMPORT_FILE_PARTS.B", {
      value: formatUiNumber(bytes, { useGrouping: false }),
    });
  }
  if (bytes < 1024 * 1024) {
    return tStatic(IMPORT_REVIEW_MODULE, "IMPORT_FILE_PARTS.KB", {
      value: formatUiNumber(bytes / 1024, ONE_DECIMAL),
    });
  }
  return tStatic(IMPORT_REVIEW_MODULE, "IMPORT_FILE_PARTS.MB", {
    value: formatUiNumber(bytes / (1024 * 1024), ONE_DECIMAL),
  });
};

type FileCardProps = {
  name: string;
  size: number;
  /** True while the file is being read and checked. */
  checking?: boolean;
  disabled?: boolean;
  onReplace: () => void;
  onRemove: () => void;
};

/** The chosen file: name, size, and a way to swap or drop it. */
export const ImportFileCard = ({
  name,
  size,
  checking,
  disabled,
  onReplace,
  onRemove,
}: FileCardProps) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  return (
    <div className="flex items-center gap-3 rounded-lg border p-3" data-testid="import-file-card">
      <FileJson className="h-5 w-5 shrink-0 text-primary" aria-hidden="true" />
      <div className="min-w-0 flex-1">
        <p className="truncate text-sm font-semibold">{name}</p>
        <p className="text-xs text-medium-emphasis">
          {formatFileSize(size)}
          {checking ? t("IMPORT_FILE_PARTS.CHECKING") : ""}
        </p>
      </div>
      {checking && (
        <Loader2 className="h-4 w-4 animate-spin text-medium-emphasis" aria-hidden="true" />
      )}
      <Button size="xs" variant="outline" disabled={disabled} onClick={onReplace}>
        {t("IMPORT_FILE_PARTS.REPLACE")}
      </Button>
      <Button
        size="xs"
        variant="ghost"
        className="px-2"
        aria-label={t("IMPORT_FILE_PARTS.REMOVE", { name })}
        disabled={disabled}
        onClick={onRemove}
      >
        <X className="h-4 w-4" />
      </Button>
    </div>
  );
};

type SecretChecklistProps = {
  missing: string[];
  duplicate: string[];
  /** Referenced by the file but with no secret behind them where it was exported. */
  unresolved?: string[];
  /** The secret lookup was not available, so the lists above may be incomplete. */
  unchecked?: boolean;
};

/** Secrets the import needs, one line each, with what to do about it. */
export const ImportSecretChecklist = ({
  missing,
  duplicate,
  unresolved = [],
  unchecked,
}: SecretChecklistProps) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  if (!missing.length && !duplicate.length && !unresolved.length && !unchecked) return null;
  const rows = [
    ...missing.map((name) => ({
      name,
      icon: AlertTriangle,
      text: t("IMPORT_FILE_PARTS.NOT_IN_THIS_ENVIRONMENT"),
    })),
    ...duplicate.map((name) => ({
      name,
      icon: Copy,
      text: t("IMPORT_FILE_PARTS.MORE_THAN_ONE_SECRET"),
    })),
    ...unresolved.map((name) => ({
      name,
      icon: AlertTriangle,
      text: t("IMPORT_FILE_PARTS.HAD_NO_SECRET_WHERE"),
    })),
  ];
  return (
    <div
      className="rounded-md border border-warning-100 bg-warning-50 p-3 text-xs text-warning-800"
      data-testid="import-secret-checklist"
    >
      <p className="font-semibold">{t("IMPORT_FILE_PARTS.SECRETS_TO_CHECK")}</p>
      {rows.length > 0 && (
        <ul className="mt-1.5 space-y-1">
          {rows.map(({ name, icon: Icon, text }) => (
            <li key={`${text}-${name}`} className="flex items-start gap-1.5">
              <Icon aria-hidden="true" className="mt-0.5 h-3.5 w-3.5 shrink-0" />
              <span>
                <span className="font-mono font-semibold">{name}</span> — {text}
              </span>
            </li>
          ))}
        </ul>
      )}
      {unchecked && <p className="mt-1.5">{t("IMPORT_FILE_PARTS.SECRETS_COULD_NOT_BE")}</p>}
    </div>
  );
};
