"use client";

import { Button } from "@/components/ui-kits/button/button";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import {
  refreshSchemaLists,
  useCreateSchema,
  useSecurityAndPerformanceSchemaList,
} from "@/modules/data/data-gateway/hooks/use-configuration";
import {
  ICreateSchemaDefaultValues,
  ICreateSchemaPayload,
} from "@/modules/data/data-gateway/models/data-service";
import { NotificationData } from "@/modules/data/data-gateway/models/deployment-notification";
import { Schema } from "@/modules/data/data-gateway/models/security-and-performance";
import { useNotificationListener } from "@/modules/data/hooks/use-notification-listener";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { useQueryClient } from "@tanstack/react-query";
import { ArrowRight, Plus, ShieldAlert, ShieldCheck } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { AddEditSchemaModal } from "@/modules/data/data-gateway/components/add-edit-schema";
import LoadingSkeleton from "@/modules/data/data-gateway/components/security-and-performance/loading-skeleton";
import SecurityAndPerformancePagination from "@/modules/data/data-gateway/components/security-and-performance/pagination";
import SecurityAndPerformanceTable from "@/modules/data/data-gateway/components/security-and-performance/security-and-performance-table";
import { SecurityExposureSummary } from "@/modules/data/data-gateway/components/security-and-performance/security-exposure-summary";
import { SecurityToolbar } from "@/modules/data/data-gateway/components/security-and-performance/security-toolbar";
import {
  exposureBreakdown,
  filterCounts,
  matchesFilter,
  RISK_FETCH_LIMIT,
  securityAlerts,
  sortByRisk as sortSchemasByRisk,
  type SecurityFilter,
} from "@/modules/data/data-gateway/utils/security-summary";
import {
  parseSchemaImportNotification,
  showSchemaImportFailure,
} from "@/modules/data/data-gateway/utils/schema-import-notification";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useCan } from "@/lib/feature-access/feature-access-context";

/**
 * The server's message from a create that failed with a non-2xx response. The HTTP client throws an
 * HttpError whose `errors` holds the parsed response body (see schema-index.utils.ts).
 */
const serverErrorMessage = (error: unknown): string | undefined => {
  const message = (error as { errors?: { message?: unknown } } | null | undefined)?.errors?.message;
  return typeof message === "string" && message.trim() ? message : undefined;
};

interface SecurityAndPerformanceProps {
  onSchemaRowClick: (schema: Schema) => void;
  onNavigateToSchemas: () => void;
  onSchemaCreated: (schemaId: string) => void;
}

const SecurityAndPerformance = ({
  onSchemaRowClick,
  onNavigateToSchemas,
  onSchemaCreated,
}: SecurityAndPerformanceProps) => {
  const { t } = useT("data.gateway.schema");
  // Adding a schema needs `data-gateway::edit` (SPEC37 H13).
  const canEdit = useCan()("data-gateway", "edit");
  const [isAddSchemaModalOpen, setIsAddSchemaModalOpen] = useState(false);
  const [addSchemaInstance, setAddSchemaInstance] = useState(0);
  const [pageNo, setPageNo] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [filter, setFilter] = useState<SecurityFilter>("all");
  const [isRiskSorted, setIsRiskSorted] = useState(true);
  const queryClient = useQueryClient();
  const { mutateAsync: createSchema } = useCreateSchema();

  const projectKey = useProjectStore().selectedProject?.tenantId ?? "";
  const { data: schemaListQuery, isLoading } = useSecurityAndPerformanceSchemaList({
    keyword: "",
    projectKey,
    pageNo: 1,
    pageSize: RISK_FETCH_LIMIT,
    schemaType: "entity",
  });

  const handleImportSchemaNotification = useCallback(
    (notificationData: NotificationData) => {
      try {
        const message = parseSchemaImportNotification(notificationData);
        if (!message) return;
        if (message.IsSuccess) {
          queryClient.invalidateQueries({ queryKey: ["unadapted-change-logs"] });
          // The Worker has now written the imported schemas, so the lists can show them.
          refreshSchemaLists(queryClient, projectKey);
        } else if (message.IsSuccess === false) {
          showSchemaImportFailure(message);
        }
      } catch (error) {
        console.error(error);
        showErrorToast({ errors: t("SECURITY_AND_PERFORMANCE.ERROR_PROCESSING_IMPORT_SCHEMA") });
      }
    },
    [queryClient, t, projectKey],
  );

  useNotificationListener("schema-import", handleImportSchemaNotification);

  const onSchemaCreate = async (values: ICreateSchemaDefaultValues): Promise<boolean> => {
    const payload: ICreateSchemaPayload = {
      schemaName: values.schemaName,
      collectionName: values.schemaType == "Entity" ? values.entityName : "",
      schemaType: values.schemaType == "Entity" ? 1 : 2,
      ...(values.description?.trim() ? { description: values.description.trim() } : {}),
      projectKey,
    };
    try {
      const res = await createSchema(payload);
      if (res.isSuccess) {
        onSchemaCreated(res.data.itemId);
        showSuccessToast({ description: t("SECURITY_AND_PERFORMANCE.SCHEMA_ADDED_SUCCESSFULLY") });
        setIsAddSchemaModalOpen(false);
        return true;
      }
      showErrorToast({ errors: res.errors });
      return false;
    } catch (error) {
      // The HTTP client throws on any non-2xx response; a 400 carries the server's reason, e.g. a
      // collection name already used by another schema. Returning false keeps the modal open.
      showErrorToast({
        errors: [
          serverErrorMessage(error) ?? t("ADD_EDIT_SCHEMA.AN_UNEXPECTED_ERROR_OCCURRED_PLEASE"),
        ],
      });
      return false;
    }
  };

  const schemas = useMemo(() => schemaListQuery?.data.schemas.items ?? [], [schemaListQuery]);
  const permissionCounts = schemaListQuery?.data.aggregation;
  const totalItems = schemaListQuery?.data.schemas.totalCount ?? 0;
  const isEmpty = !isLoading && schemaListQuery !== undefined && schemas.length === 0;

  // The aggregation covers every entity schema in the project; the alerts and
  // chips can only see what was fetched. Worth saying when those differ.
  const isComplete = schemas.length >= totalItems;

  const breakdown = exposureBreakdown(permissionCounts, totalItems);
  const alerts = useMemo(() => securityAlerts(schemas, t), [schemas, t]);
  const counts = useMemo(() => filterCounts(schemas), [schemas]);

  const visibleSchemas = useMemo(() => {
    const filtered = schemas.filter((schema) => matchesFilter(schema, filter));
    return isRiskSorted ? sortSchemasByRisk(filtered) : filtered;
  }, [schemas, filter, isRiskSorted]);

  const totalPages = Math.ceil(visibleSchemas.length / pageSize);
  const pageOfSchemas = visibleSchemas.slice((pageNo - 1) * pageSize, pageNo * pageSize);

  const applyFilter = (next: SecurityFilter) => {
    setFilter(next);
    setPageNo(1);
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden rounded-sm border border-border/40 bg-card">
      {isLoading && (
        <div className="p-5">
          {/* Keep heading visible so deep-links/E2E are not blank during aggregation fetch */}
          <div className="mb-4 flex items-center gap-3">
            <div className="flex h-9 w-9 items-center justify-center rounded-lg bg-indigo-500/10 ring-1 ring-indigo-500/20">
              <svg
                viewBox="0 0 24 24"
                className="h-4 w-4 text-indigo-400"
                fill="none"
                stroke="currentColor"
                strokeWidth="2"
              >
                <path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z" />
              </svg>
            </div>
            <div>
              <h2 className="text-sm font-semibold text-foreground">
                {t("SECURITY_AND_PERFORMANCE.SECURITY_ASSESSMENT")}
              </h2>
              <p className="mt-0.5 text-xs text-muted-foreground/70">
                {t("SECURITY_AND_PERFORMANCE.ACCESS_CONTROL_OVERVIEW_FOR_ALL_ENTITY")}
              </p>
            </div>
          </div>
          <LoadingSkeleton />
        </div>
      )}
      {!isLoading && isEmpty && (
        <div className="flex flex-1 flex-col items-center justify-center gap-5 p-8 text-muted-foreground">
          <div className="flex h-16 w-16 items-center justify-center rounded-2xl bg-muted/30 ring-1 ring-border/40">
            <ShieldAlert className="h-8 w-8 opacity-30" />
          </div>
          <div className="text-center">
            <p className="text-base font-semibold text-foreground">
              {t("SECURITY_AND_PERFORMANCE.NO_SCHEMAS_YET")}
            </p>
            <p className="mt-1 max-w-xs text-sm text-muted-foreground">
              {t("SECURITY_AND_PERFORMANCE.ADD_YOUR_FIRST_SCHEMA_AND_CONFIGURE")}
            </p>
          </div>
          <div className="flex items-center gap-2">
            {canEdit && (
              <Button
                size="sm"
                onClick={() => {
                  setAddSchemaInstance((n) => n + 1);
                  setIsAddSchemaModalOpen(true);
                }}
              >
                <Plus className="h-4 w-4" /> {t("SECURITY_AND_PERFORMANCE.ADD_SCHEMA")}
              </Button>
            )}
            <Button size="sm" variant="outline" onClick={onNavigateToSchemas}>
              {t("SECURITY_AND_PERFORMANCE.GO_TO_SCHEMAS")} <ArrowRight className="ml-2 h-4 w-4" />
            </Button>
          </div>
        </div>
      )}
      {!isLoading && !isEmpty && (
        <>
          {/* Header */}
          <div className="flex shrink-0 flex-wrap items-center justify-between gap-4 border-b border-border/40 px-3 py-4 sm:px-5">
            <div className="flex items-center gap-3">
              <div className="flex h-9 w-9 items-center justify-center rounded-lg bg-primary/10 ring-1 ring-primary/20">
                <ShieldCheck className="h-4 w-4 text-primary" aria-hidden />
              </div>
              <div>
                <h2 className="text-sm font-semibold text-foreground">
                  {t("SECURITY_AND_PERFORMANCE.SECURITY_ASSESSMENT")}
                </h2>
                <p className="mt-0.5 text-xs text-muted-foreground/70">
                  {t("SECURITY_AND_PERFORMANCE.ACCESS_CONTROL_OVERVIEW_FOR_ALL_ENTITY")}
                </p>
              </div>
            </div>
            {canEdit && (
              <Button
                size="sm"
                className="shrink-0"
                onClick={() => {
                  setAddSchemaInstance((n) => n + 1);
                  setIsAddSchemaModalOpen(true);
                }}
              >
                <Plus className="h-3.5 w-3.5" /> {t("SECURITY_AND_PERFORMANCE.ADD_SCHEMA")}
              </Button>
            )}
          </div>

          <SecurityExposureSummary
            breakdown={breakdown}
            alerts={alerts}
            onAlertClick={(alert) =>
              applyFilter(alert.id === "public-write" ? "public" : "attention")
            }
          />

          <SecurityToolbar
            filter={filter}
            counts={counts}
            sortByRisk={isRiskSorted}
            onFilterChange={applyFilter}
            onSortToggle={() => setIsRiskSorted((previous) => !previous)}
          />

          {!isComplete && (
            <p className="shrink-0 border-b border-border/40 bg-muted/20 px-5 py-1.5 text-[11px] text-muted-foreground">
              {t("SECURITY_AND_PERFORMANCE.SHOWING_THE_FIRST_LENGTH_OF_TOTALITEMS", {
                length: schemas.length,
                totalItems,
              })}
            </p>
          )}

          {/* Table */}
          <div className="min-h-0 flex-1 overflow-auto">
            <SecurityAndPerformanceTable schemas={pageOfSchemas} onRowClick={onSchemaRowClick} />
          </div>

          {/* Pagination */}
          <div className="border-t border-border/40">
            <SecurityAndPerformancePagination
              pageNo={pageNo}
              totalPages={totalPages}
              totalCount={visibleSchemas.length}
              pageSize={pageSize}
              isLoading={isLoading}
              onPageChange={setPageNo}
              onPageSizeChange={(value) => {
                setPageSize(Number(value));
                setPageNo(1);
              }}
            />
          </div>
        </>
      )}

      <Dialog open={isAddSchemaModalOpen} onOpenChange={setIsAddSchemaModalOpen}>
        {isAddSchemaModalOpen && (
          <AddEditSchemaModal
            key={addSchemaInstance}
            mode="add"
            onSubmit={onSchemaCreate}
            onCancel={() => setIsAddSchemaModalOpen(false)}
          />
        )}
      </Dialog>
    </div>
  );
};

export default SecurityAndPerformance;
