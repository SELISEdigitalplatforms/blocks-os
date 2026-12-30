import { tStatic } from "@seliseblocks/genesis-os";
import { transferReasonText } from "@/components/import-review";
import dataTransferTexts from "@/i18n/os.data-transfer.en.json";

/** The app-wide i18n module of the shared transfer jobs (registered in `app/i18n/index.ts`). */
export const DATA_TRANSFER_MODULE = "os.data-transfer";

const texts: Record<string, string> = dataTransferTexts;

/**
 * The text of a job reason or endpoint code (spec 6.9): the `os.data-transfer` key `REASON.<code>` when there is one
 * (the S2 codes and the area codes S3–S5 add there), else the shared S1 wording. A reason that names an item
 * (values `{ kind, name }`) uses `REASON.<code>_NAMED` when there is one.
 */
export const transferJobReasonText = (
  code: string | null | undefined,
  values?: Record<string, unknown> | null,
): string => {
  const key = `REASON.${code ?? ""}`;
  const named = `${key}_NAMED`;
  if (code && values?.name != null && Object.hasOwn(texts, named)) {
    return tStatic(DATA_TRANSFER_MODULE, named, {
      kind: String(values.kind ?? ""),
      name: String(values.name),
    });
  }
  if (code && Object.hasOwn(texts, key)) return tStatic(DATA_TRANSFER_MODULE, key);
  return transferReasonText(code ?? "", values);
};
