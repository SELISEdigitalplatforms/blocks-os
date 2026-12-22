import {
  AlertTriangle,
  CircleCheck,
  CloudUpload,
  FileJson,
  FileSpreadsheet,
  FileText,
  Loader2,
  TriangleAlert,
  X,
} from "lucide-react";
import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import {
  FileInput,
  FileUploader,
  useFileUpload,
} from "@/modules/localization/components/shared/file-uploader/file-uploader";
import { renderRichText } from "../../utils/rich-text-slots";
import { toLimitMb } from "./import-keys-errors";
import {
  ImportKeysXlfSettings,
  type XlfFieldErrors,
  type XlfSettingsValue,
} from "./import-keys-xlf-settings";

const MODULE = "localization.tools";

export type TemplateFormat = "xlsx" | "csv" | "json";

/**
 * One JSON, CSV, XLSX or XLF file; the server checks the content (SPEC21 §4, spec #416 §4). The dialog
 * checks the size itself against the project's limit and says why inline (#305 §4 Step 1), so the
 * dropzone has none.
 */
export const IMPORT_KEYS_DROPZONE = {
  maxFiles: 1,
  multiple: false,
  accept: {
    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": [".xlsx"],
    "text/csv": [".csv"],
    "application/json": [".json"],
    "application/x-xliff+xml": [".xlf"],
    "application/xml": [".xlf"],
  },
};

const primaryBold = (children: ReactNode) => (
  <span className="font-semibold text-primary">{children}</span>
);

const ACCEPTED_FORMATS = ["JSON", "CSV", "XLSX", "XLF"];

/**
 * The drop area, shown while no file is chosen: a clearly bordered target that turns primary while a
 * file is dragged over it (red for a file it refuses).
 */
const ImportKeysDropzone = ({ maxBytes }: { maxBytes: number }) => {
  const { t } = useT(MODULE);
  const { dropzoneState } = useFileUpload();
  const { isDragActive, isDragReject } = dropzoneState;
  return (
    <FileInput
      className={cn(
        "rounded-md border-2 border-dashed transition-colors",
        isDragReject && "border-error bg-error/5",
        isDragActive && !isDragReject && "border-primary bg-primary/10",
        !isDragActive && "border-border bg-surface-app hover:border-primary/50 hover:bg-primary/5",
      )}
    >
      <div
        className="flex w-full flex-col items-center justify-center gap-3 px-4 py-8 text-center"
        data-testid="import-dropzone"
      >
        <div
          className={cn(
            "flex h-11 w-11 items-center justify-center rounded-full",
            isDragReject ? "bg-error/10 text-error" : "bg-primary/10 text-primary",
          )}
          aria-hidden="true"
        >
          <CloudUpload className="h-5 w-5" />
        </div>
        <div className="flex flex-col gap-1">
          <p className="text-sm text-high-emphasis">
            {isDragActive && !isDragReject
              ? t("IMPORT_KEYS_DIALOG.DROP_FILE_HERE")
              : renderRichText(t("IMPORT_KEYS_DIALOG.CLICK_TO_UPLOAD"), { b: primaryBold })}
          </p>
          <p className="text-xs text-low-emphasis">
            {t("IMPORT_KEYS_DIALOG.FILE_LIMITS", { size: toLimitMb(maxBytes) })}
          </p>
        </div>
        <div className="flex items-center gap-1.5" aria-hidden="true">
          {ACCEPTED_FORMATS.map((format) => (
            <span
              key={format}
              className="rounded-sm border border-border bg-card px-1.5 py-0.5 text-[10px] font-semibold tracking-wide text-medium-emphasis"
            >
              {format}
            </span>
          ))}
        </div>
      </div>
    </FileInput>
  );
};

const extensionOf = (name: string) =>
  name.includes(".") ? (name.split(".").pop()?.toLowerCase() ?? "") : "";

const FILE_ICONS: Record<string, typeof FileText> = {
  json: FileJson,
  csv: FileText,
  xlsx: FileSpreadsheet,
};

/** 1 decimal under 10 (e.g. 2.4 KB), whole numbers above. */
export const formatFileSize = (bytes: number) => {
  const units = ["B", "KB", "MB"];
  let size = bytes;
  let unit = 0;
  while (size >= 1024 && unit < units.length - 1) {
    size /= 1024;
    unit++;
  }
  const rounded = unit === 0 || size >= 10 ? Math.round(size) : Math.round(size * 10) / 10;
  return `${rounded} ${units[unit]}`;
};

/**
 * The chosen file as a card: its type, name and size, whether it is ready, and a way to remove it.
 * A reopened failed review's file is a 0-byte placeholder of its name (#305 A14), so no size is shown.
 */
const ChosenFileCard = ({
  file,
  checking,
  hasError,
  onRemove,
}: {
  file: File;
  checking: boolean;
  hasError: boolean;
  onRemove: () => void;
}) => {
  const { t } = useT(MODULE);
  const extension = extensionOf(file.name);
  const Icon = FILE_ICONS[extension] ?? FileText;
  const meta = [extension.toUpperCase(), file.size > 0 ? formatFileSize(file.size) : ""]
    .filter(Boolean)
    .join(" · ");
  const ready = !checking && !hasError && file.size > 0;
  return (
    <div
      className={cn(
        "flex items-center gap-3 rounded-md border bg-card p-3",
        hasError ? "border-error/40" : "border-primary/40",
      )}
      data-testid="import-chosen-file"
    >
      <div
        className={cn(
          "flex h-10 w-10 shrink-0 items-center justify-center rounded-md",
          hasError ? "bg-error/10 text-error" : "bg-primary/10 text-primary",
        )}
        aria-hidden="true"
      >
        <Icon className="h-5 w-5" />
      </div>
      <div className="flex min-w-0 flex-1 flex-col gap-0.5">
        <p className="break-all text-sm font-medium text-high-emphasis">{file.name}</p>
        <div className="flex flex-wrap items-center gap-x-2 gap-y-0.5 text-xs text-medium-emphasis">
          {meta && <span data-testid="import-chosen-file-meta">{meta}</span>}
          {checking && (
            <span className="flex items-center gap-1" data-testid="import-chosen-file-status">
              <Loader2 className="h-3 w-3 animate-spin" aria-hidden="true" />
              {t("IMPORT_KEYS_DIALOG.CHECKING_FILE")}
            </span>
          )}
          {ready && (
            <span
              className="flex items-center gap-1 text-success"
              data-testid="import-chosen-file-status"
            >
              <CircleCheck className="h-3 w-3" aria-hidden="true" />
              {t("IMPORT_KEYS_DIALOG.FILE_READY")}
            </span>
          )}
        </div>
      </div>
      <Button
        type="button"
        variant="ghost"
        size="icon"
        className="h-8 w-8 shrink-0 text-medium-emphasis hover:text-error"
        onClick={onRemove}
        // No new file while the chosen one is being uploaded and reviewed.
        disabled={checking}
        aria-label={t("IMPORT_KEYS_DIALOG.REMOVE_FILE", { name: file.name })}
      >
        <X className="h-4 w-4" />
      </Button>
    </div>
  );
};

/** An error shown inline: the reason, then its problem lines. */
export const ImportKeysErrorBox = ({
  error,
  testId,
}: {
  error: { message: string; details: string[] };
  testId: string;
}) => (
  <div
    role="alert"
    className="flex flex-col gap-1 rounded-sm border border-error/40 bg-error/5 px-3 py-2 text-xs text-error"
    data-testid={testId}
  >
    <div className="flex items-start gap-2">
      <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
      <p className="break-words">{error.message}</p>
    </div>
    {error.details.length > 0 && (
      <ul className="list-disc space-y-0.5 pl-9">
        {error.details.map((detail, index) => (
          <li key={`${index}:${detail}`} className="break-words">
            {detail}
          </li>
        ))}
      </ul>
    )}
  </div>
);

/** The XLF settings of a chosen `.xlf` (spec #416 §4); null for other files, which have none. */
export interface ImportKeysXlfProps {
  value: XlfSettingsValue;
  onChange: (value: XlfSettingsValue) => void;
  languages: Parameters<typeof ImportKeysXlfSettings>[0]["languages"];
  modules: Parameters<typeof ImportKeysXlfSettings>[0]["modules"];
  errors: XlfFieldErrors;
}

type Props = {
  files: File[] | null;
  onFilesChange: (files: File[] | null) => void;
  format: TemplateFormat;
  error: { message: string; details: string[] } | null;
  disabled: boolean;
  /** The largest file the project takes (#305 H10). */
  maxBytes: number;
  xlf?: ImportKeysXlfProps | null;
};

/**
 * Step 1: what the file must look like (for the template format chosen), then the drop area or, once a
 * file is chosen, its card; then the file's error.
 */
export const ImportKeysFileStep = ({
  files,
  onFilesChange,
  format,
  error,
  disabled,
  maxBytes,
  xlf,
}: Props) => {
  const { t } = useT(MODULE);
  const formatKey = format.toUpperCase();
  const file = files?.[0] ?? null;
  return (
    <>
      <div
        className="flex flex-col gap-1.5 rounded-sm border border-warning-500/50 bg-warning-100 px-3 py-2.5"
        data-testid="import-format-note"
      >
        <div className="flex items-center gap-2">
          <TriangleAlert className="h-3.5 w-3.5 shrink-0 text-warning-800" />
          <p className="text-xs font-semibold text-warning-800">
            {t(`IMPORT_KEYS_DIALOG.NOTE_TITLE_${formatKey}`)}
          </p>
        </div>
        <p className="text-xs text-warning-800">{t(`IMPORT_KEYS_DIALOG.NOTE_${formatKey}`)}</p>
        <p className="text-xs text-warning-800">{t("IMPORT_KEYS_DIALOG.NOTE_RULES")}</p>
      </div>

      {file ? (
        <ChosenFileCard
          file={file}
          checking={disabled}
          hasError={!!error}
          onRemove={() => onFilesChange(null)}
        />
      ) : (
        <FileUploader
          value={files}
          onValueChange={onFilesChange}
          // No new file while the chosen one is being uploaded and reviewed.
          dropzoneOptions={{ ...IMPORT_KEYS_DROPZONE, disabled }}
          className="relative my-1"
        >
          <ImportKeysDropzone maxBytes={maxBytes} />
        </FileUploader>
      )}

      {error && <ImportKeysErrorBox error={error} testId="import-file-error" />}

      {file && xlf && (
        <ImportKeysXlfSettings
          value={xlf.value}
          onChange={xlf.onChange}
          languages={xlf.languages}
          modules={xlf.modules}
          errors={xlf.errors}
          disabled={disabled}
        />
      )}
    </>
  );
};
