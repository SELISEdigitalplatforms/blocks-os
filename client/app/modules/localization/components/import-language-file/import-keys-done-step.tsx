import { CheckCircle2, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import type { ILanguageImportResult } from "@/modules/localization/models/language";
import { importResultErrorText } from "./import-keys-errors";
import { ImportKeysErrorBox } from "./import-keys-file-step";

const MODULE = "localization.tools";

export interface ImportKeysOutcome {
  isSuccess: boolean;
  result: ILanguageImportResult | null;
}

const ResultGroup = ({
  title,
  value,
  testId,
}: {
  title: string;
  value: string;
  testId: string;
}) => (
  <section className="flex min-w-0 flex-col gap-1" data-testid={testId}>
    <h4 className="text-xs font-semibold text-medium-emphasis">{title}</h4>
    <p className="break-words text-sm">{value}</p>
  </section>
);

/** Step 3: "Import started" until this import's notification arrives, then what it did or why it failed. */
export const ImportKeysDoneStep = ({ outcome }: { outcome: ImportKeysOutcome | null }) => {
  const { t } = useT(MODULE);

  if (!outcome) {
    return (
      <div className="flex items-center gap-2 text-sm" role="status" data-testid="import-started">
        <Loader2
          className="h-4 w-4 shrink-0 animate-spin text-medium-emphasis"
          aria-hidden="true"
        />
        {t("IMPORT_KEYS_DIALOG.IMPORT_STARTED")}
      </div>
    );
  }

  if (!outcome.isSuccess) {
    return (
      <div className="flex flex-col gap-2" data-testid="import-failed">
        <ImportKeysErrorBox
          testId="import-failed-reason"
          error={{
            message: t("IMPORT_KEYS_DIALOG.IMPORT_FAILED"),
            details: [importResultErrorText(outcome.result?.errorCode)],
          }}
        />
      </div>
    );
  }

  const result = outcome.result;
  return (
    <div className="flex flex-col gap-3" role="status" data-testid="import-result">
      <div className="flex items-center gap-2 text-sm">
        <CheckCircle2 className="h-4 w-4 shrink-0 text-success" aria-hidden="true" />
        <span className="font-semibold">{t("IMPORT_KEYS_DIALOG.IMPORT_FINISHED")}</span>
      </div>
      {result && (
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-3">
          <ResultGroup
            title={t("IMPORT_KEYS_DIALOG.RESULT_CREATED")}
            value={String(result.created)}
            testId="import-result-created"
          />
          <ResultGroup
            title={t("IMPORT_KEYS_DIALOG.RESULT_UPDATED")}
            value={String(result.updated)}
            testId="import-result-updated"
          />
          <ResultGroup
            title={t("IMPORT_KEYS_DIALOG.RESULT_UNCHANGED")}
            value={String(result.unchanged)}
            testId="import-result-unchanged"
          />
          <ResultGroup
            title={t("IMPORT_KEYS_DIALOG.RESULT_SKIPPED")}
            value={String(result.skipped)}
            testId="import-result-skipped"
          />
          <ResultGroup
            title={t("IMPORT_KEYS_DIALOG.RESULT_NEW_MODULES")}
            value={String(result.newModules)}
            testId="import-result-new-modules"
          />
          {result.skippedLanguages.length > 0 && (
            <ResultGroup
              title={t("IMPORT_KEYS_DIALOG.RESULT_SKIPPED_LANGUAGES")}
              value={result.skippedLanguages.join(", ")}
              testId="import-result-skipped-languages"
            />
          )}
        </div>
      )}
    </div>
  );
};
