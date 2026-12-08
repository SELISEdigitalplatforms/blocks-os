import { AlertTriangle, CloudUpload, Paperclip, TriangleAlert } from "lucide-react";
import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import {
  FileInput,
  FileUploader,
  FileUploaderContent,
  FileUploaderItem,
} from "@/modules/localization/components/shared/file-uploader/file-uploader";
import { renderRichText } from "../../utils/rich-text-slots";
import { toLimitMb } from "./import-keys-errors";

const MODULE = "localization.tools";

export type TemplateFormat = "xlsx" | "csv" | "json";

/**
 * One JSON, CSV or XLSX file; the server checks the content (SPEC21 §4). The dialog checks the size
 * itself against the project's limit and says why inline (#305 §4 Step 1), so the dropzone has none.
 */
export const IMPORT_KEYS_DROPZONE = {
  maxFiles: 1,
  multiple: false,
  accept: {
    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": [".xlsx"],
    "text/csv": [".csv"],
    "application/json": [".json"],
  },
};

const primaryBold = (children: ReactNode) => (
  <span className="font-semibold text-primary">{children}</span>
);

const FileSvgDraw = ({ maxBytes }: { maxBytes: number }) => {
  const { t } = useT(MODULE);
  return (
    <>
      <div className="mb-3 h-8 w-8 text-border-medium-emphasis">
        <CloudUpload />
      </div>
      <div className="mb-1 text-sm text-high-emphasis">
        {renderRichText(t("IMPORT_KEYS_DIALOG.CLICK_TO_UPLOAD"), { b: primaryBold })}
      </div>
      <div className="text-xs text-low-emphasis">
        {t("IMPORT_KEYS_DIALOG.FILE_LIMITS", { size: toLimitMb(maxBytes) })}
      </div>
    </>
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

type Props = {
  files: File[] | null;
  onFilesChange: (files: File[] | null) => void;
  format: TemplateFormat;
  error: { message: string; details: string[] } | null;
  disabled: boolean;
  /** The largest file the project takes (#305 H10). */
  maxBytes: number;
};

/** Step 1: what the file must look like (for the template format chosen), the dropzone, the file's error. */
export const ImportKeysFileStep = ({
  files,
  onFilesChange,
  format,
  error,
  disabled,
  maxBytes,
}: Props) => {
  const { t } = useT(MODULE);
  const formatKey = format.toUpperCase();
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

      <FileUploader
        value={files}
        onValueChange={onFilesChange}
        // No new file while the chosen one is being uploaded and reviewed.
        dropzoneOptions={{ ...IMPORT_KEYS_DROPZONE, disabled }}
        className="relative my-1"
      >
        <FileInput className="rounded-sm border border-dashed border-border/30 bg-muted/5 transition-colors hover:bg-muted/10">
          <div className="flex w-full flex-col items-center justify-center py-5">
            <FileSvgDraw maxBytes={maxBytes} />
          </div>
        </FileInput>
        <FileUploaderContent>
          {files?.map((file, i) => (
            <FileUploaderItem key={`${i}:${file.name}`} index={i} disabled={disabled}>
              <Paperclip className="h-4 w-4 stroke-current" />
              <span className="break-all">{file.name}</span>
            </FileUploaderItem>
          ))}
        </FileUploaderContent>
      </FileUploader>

      {error && <ImportKeysErrorBox error={error} testId="import-file-error" />}
    </>
  );
};
