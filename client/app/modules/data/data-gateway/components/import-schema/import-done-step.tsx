import { CheckCircle2, Loader2, XCircle } from "lucide-react";
import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import type { ISchemaImportNotificationPayload } from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { schemaImportResultLists } from "@/modules/data/data-gateway/utils/schema-import-notification";
import { mapIndexRelatedErrorMessage } from "@/modules/data/data-gateway/utils/schema-index.utils";
import { skippedReasonText } from "@/modules/data/data-gateway/components/import-schema/blocked-reason";

const ResultGroup = ({
  title,
  testId,
  children,
}: {
  title: string;
  testId: string;
  children: ReactNode;
}) => (
  <section className="flex min-w-0 flex-col gap-1" data-testid={testId}>
    <h4 className="text-xs font-semibold text-medium-emphasis">{title}</h4>
    <ul className="flex flex-col gap-0.5 text-sm">{children}</ul>
  </section>
);

/** Step 3: "Import started" until this import's notification arrives, then what the import did. */
export const ImportDoneStep = ({ result }: { result: ISchemaImportNotificationPayload | null }) => {
  const { t } = useT("data.gateway.schema");

  if (!result) {
    return (
      <div className="flex items-center gap-2 text-sm" role="status" data-testid="import-started">
        <Loader2 className="h-4 w-4 animate-spin text-medium-emphasis" aria-hidden="true" />
        {t("IMPORT_SCHEMA_MODAL.IMPORT_STARTED")}
      </div>
    );
  }

  if (!result.IsSuccess) {
    const errors = (result.Errors ?? []).filter(
      (error) => typeof error === "string" && error.length > 0,
    );
    return (
      <div className="flex flex-col gap-1.5 text-sm" role="status" data-testid="import-failed">
        <div className="flex items-center gap-2">
          <XCircle className="h-4 w-4 shrink-0 text-error" aria-hidden="true" />
          <span className="font-semibold">{t("IMPORT_SCHEMA_MODAL.IMPORT_FAILED")}</span>
        </div>
        {errors.length > 0 && (
          <ul className="list-disc space-y-0.5 pl-5 text-xs">
            {errors.map((error) => (
              <li key={error} className="break-words">
                {error}
              </li>
            ))}
          </ul>
        )}
      </div>
    );
  }

  const lists = schemaImportResultLists(result);
  const names = (items: string[]) =>
    items.map((name) => (
      <li key={name} className="break-words">
        {name}
      </li>
    ));
  return (
    <div className="flex flex-col gap-3" role="status" data-testid="import-result">
      <div className="flex items-center gap-2 text-sm">
        <CheckCircle2 className="h-4 w-4 shrink-0 text-success" aria-hidden="true" />
        <span className="font-semibold">{t("IMPORT_SCHEMA_MODAL.IMPORT_FINISHED")}</span>
      </div>
      {lists.created.length > 0 && (
        <ResultGroup title={t("IMPORT_SCHEMA_MODAL.RESULT_CREATED")} testId="import-result-created">
          {names(lists.created)}
        </ResultGroup>
      )}
      {lists.updated.length > 0 && (
        <ResultGroup title={t("IMPORT_SCHEMA_MODAL.RESULT_UPDATED")} testId="import-result-updated">
          {names(lists.updated)}
        </ResultGroup>
      )}
      {lists.unchanged.length > 0 && (
        <ResultGroup
          title={t("IMPORT_SCHEMA_MODAL.RESULT_UNCHANGED")}
          testId="import-result-unchanged"
        >
          {names(lists.unchanged)}
        </ResultGroup>
      )}
      {lists.skipped.length > 0 && (
        <ResultGroup title={t("IMPORT_SCHEMA_MODAL.RESULT_SKIPPED")} testId="import-result-skipped">
          {lists.skipped.map((item) => (
            <li key={item.SchemaName} className="break-words">
              {t("IMPORT_SCHEMA_MODAL.RESULT_WITH_REASON", {
                name: item.SchemaName,
                reason: skippedReasonText(item.Reason ?? ""),
              })}
            </li>
          ))}
        </ResultGroup>
      )}
      {lists.failedIndexes.length > 0 && (
        <ResultGroup
          title={t("IMPORT_SCHEMA_MODAL.RESULT_FAILED_INDEXES")}
          testId="import-result-failed-indexes"
        >
          {lists.failedIndexes.map((item) => (
            <li key={`${item.SchemaName}-${item.IndexName}`} className="break-words">
              {t("IMPORT_SCHEMA_MODAL.RESULT_FAILED_INDEX", {
                schema: item.SchemaName,
                index: item.IndexName,
                reason: mapIndexRelatedErrorMessage({ message: item.Reason }) ?? item.Reason,
              })}
            </li>
          ))}
        </ResultGroup>
      )}
    </div>
  );
};
