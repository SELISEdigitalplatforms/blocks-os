import { useRef, useState, type DragEvent } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { CheckCircle2, Loader2, Upload, XCircle } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { MAX_ZIP_BYTES } from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import type { IImportPreview } from "@/modules/logic/function-app/components/project-transfer/transfer.types";
import { usePreviewZip } from "@/modules/logic/function-app/components/project-transfer/use-transfer";

/** Upload: a drop zone and a file picker; a zip over 20 MB is refused before it is sent. */
const ZipPicker = ({
  file,
  onFile,
}: Readonly<{ file: File | null; onFile: (file: File | null, error: string | null) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const input = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false);

  const take = (picked: File | undefined) => {
    if (!picked) return;
    onFile(
      picked.size > MAX_ZIP_BYTES ? null : picked,
      picked.size > MAX_ZIP_BYTES ? t("TRANSFER.TOO_LARGE") : null,
    );
  };

  const drop = (event: DragEvent<HTMLLabelElement>) => {
    event.preventDefault();
    setDragging(false);
    take(event.dataTransfer.files[0]);
  };

  return (
    <label
      htmlFor="import-zip-input"
      onDragOver={(event) => {
        event.preventDefault();
        setDragging(true);
      }}
      onDragLeave={() => setDragging(false)}
      onDrop={drop}
      className={cn(
        "flex cursor-pointer flex-col items-center gap-2 rounded-lg border-2 border-dashed p-6 text-center",
        dragging ? "border-primary bg-primary/10" : "border-primary/40 bg-primary/5",
      )}
    >
      <Upload className="h-7 w-7 text-primary" aria-hidden="true" />
      <span className="text-sm">
        <strong>{t("TRANSFER.DROP_HERE")}</strong>{" "}
        <span className="text-primary underline">{t("TRANSFER.CHOOSE_FILE")}</span>
      </span>
      <span className="text-xs text-medium-emphasis">
        {file ? file.name : t("TRANSFER.ZIP_LIMIT")}
      </span>
      <input
        id="import-zip-input"
        ref={input}
        type="file"
        accept=".zip,application/zip"
        className="sr-only"
        onChange={(event) => {
          take(event.target.files?.[0]);
          if (input.current) input.current.value = "";
        }}
      />
    </label>
  );
};

/** Import step 1: upload an export zip; the server checks it and answers the review. */
export const ImportSourceStep = ({
  onReview,
  onCancel,
}: Readonly<{ onReview: (preview: IImportPreview) => void; onCancel: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [file, setFile] = useState<File | null>(null);
  const [localError, setLocalError] = useState<string | null>(null);
  const zip = usePreviewZip();

  const review = () => {
    if (file) zip.mutate(file, { onSuccess: onReview });
  };

  const refusal =
    localError ?? (zip.error ? scmErrorMessage(zip.error, t("TRANSFER.REVIEW_FAILED")) : null);

  return (
    <div className="flex min-h-0 flex-col gap-4">
      <div className="flex min-h-0 flex-col gap-4 overflow-y-auto">
        <ZipPicker
          file={file}
          onFile={(picked, error) => {
            setFile(picked);
            setLocalError(error);
            zip.reset();
          }}
        />
        {refusal && (
          <p
            role="alert"
            className="flex items-start gap-2 rounded-md border border-error/30 bg-error/10 px-3 py-2 text-sm text-error"
          >
            <XCircle className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
            <span>{refusal}</span>
          </p>
        )}
        {file && !refusal && (
          <p className="flex items-center gap-2 text-sm text-medium-emphasis">
            <CheckCircle2 className="h-4 w-4 text-success" aria-hidden="true" />
            <span className="font-mono">{file.name}</span>
          </p>
        )}
        <div className="flex flex-col gap-1 rounded-md bg-muted px-3.5 py-3 text-xs text-medium-emphasis">
          <span className="font-semibold text-high-emphasis">{t("TRANSFER.BEFORE_TITLE")}</span>
          <span>{t("TRANSFER.BEFORE_1")}</span>
          <span>{t("TRANSFER.BEFORE_2")}</span>
          <span>{t("TRANSFER.BEFORE_3")}</span>
        </div>
      </div>
      <div className="flex justify-end gap-2 border-t pt-4">
        <Button variant="outline" onClick={onCancel}>
          {t("TRANSFER.CANCEL")}
        </Button>
        <Button
          className="gap-2"
          disabled={!file || zip.isPending || !!localError}
          onClick={review}
        >
          {zip.isPending && <Loader2 className="h-4 w-4 animate-spin" />}
          <span>{t("TRANSFER.REVIEW_CHANGES")}</span>
        </Button>
      </div>
    </div>
  );
};
