"use client";

import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { LogsViewer } from "@/modules/data/service-logs";
import { useT } from "@seliseblocks/genesis-os/i18n";

export const DataServiceLogs = () => {
  const { t } = useT("data.gateway.analytics");
  // Keyed without the project id: the breadcrumb looks titles up by `/app/<area>/...`. Passed as props so render
  // stays pure (no write to the shared title registry).
  const breadcrumbTitles = {
    "/app/data-gateway": t("DATA_SERVICE_LOGS.DATA_GATEWAY"),
    "/app/data-gateway/logs": t("DATA_SERVICE_LOGS.LOGS"),
  };

  return (
    <div>
      <PageBreadcrumb breadcrumbIndex={3} customTitles={breadcrumbTitles} />
      <LogsViewer
        services={[
          {
            id: "blocks-data",
            label: t("DATA_SERVICE_LOGS.API"),
            serviceName: "blocks-data",
          },
          {
            id: "blocks-data-worker",
            label: t("DATA_SERVICE_LOGS.WORKER"),
            serviceName: "blocks-data-worker",
          },
        ]}
        predefinedQueries={[
          t("DATA_SERVICE_LOGS.HAS_ANYONE_FACED_ANY_DATA_GATEWAY"),
          t("DATA_SERVICE_LOGS.ANY_ERRORS_IN_THE_LAST_HOUR"),
          t("DATA_SERVICE_LOGS.HIGHLIGHT_UNUSUAL_DATA_GATEWAY"),
        ]}
      />
    </div>
  );
};
