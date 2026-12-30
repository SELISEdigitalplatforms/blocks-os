import { useState } from "react";
import { useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import {
  PAGE_SIZE_OPTIONS,
  Pagination,
} from "@/modules/logic/components/ui-kits/pagination/pagination";
import { Button } from "@/components/ui-kits/button/button";
import { Plus } from "lucide-react";
import { ScheduleList } from "@/modules/logic/scheduler/components/schedule-list";
import { ScheduleFilterToolBar } from "@/modules/logic/scheduler/components/schedule-filter-toolbar";
import { ScheduleTransferActions } from "@/modules/logic/scheduler/components/schedule-transfer-actions";
import { useGetSchedules, useScheduleFilterQueryParams } from "@/modules/logic/scheduler/hooks";
import { useCan } from "@/lib/feature-access/feature-access-context";

export const Schedules = () => {
  const { t } = useT("logic.scheduler");
  // Adding, importing and exporting schedules need `schedules::manage` (SPEC37 H13).
  const canManage = useCan()("schedules", "manage");
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { queryParams, setQueryParams } = useScheduleFilterQueryParams();
  const { data, isLoading, isFetching } = useGetSchedules({
    searchKey: queryParams.search || "",
    pageNumber: Number(queryParams.page),
    pageSize: Number(queryParams.pageSize),
  });
  const schedules = data?.data || [];
  const isListLoading = isLoading || isFetching;
  const isFiltered = !!queryParams.search;
  const isEmpty = !isListLoading && schedules.length === 0 && !isFiltered;

  // Selection is per page: a new page, page size or search starts empty, and a schedule no longer listed drops out.
  const selectionScope = `${queryParams.page}|${queryParams.pageSize}|${queryParams.search}`;
  const [selection, setSelection] = useState({ scope: selectionScope, ids: [] as string[] });
  const selectedIds =
    selection.scope === selectionScope
      ? selection.ids.filter((id) => schedules.some((schedule) => schedule.itemId === id))
      : [];

  const handleCreateSchedule = () => {
    navigate(scoped("schedule/new"));
  };

  return (
    <section className="flex flex-col gap-6 p-4">
      <div className="flex min-h-10 flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-3">
          <h3 className="flex items-center gap-2 text-2xl font-bold tracking-tight">
            {t("SCHEDULES.SCHEDULES")}
          </h3>
        </div>
        {canManage && (
          <ScheduleTransferActions
            selectedIds={selectedIds}
            canExport={!isListLoading && schedules.length > 0}
            onExported={() => setSelection({ scope: selectionScope, ids: [] })}
          />
        )}
      </div>
      <Card>
        {!isEmpty && (
          <CardHeader className="flex flex-row items-center justify-between mb-0">
            <ScheduleFilterToolBar />
            {canManage && (
              <Button
                size="sm"
                variant="ghost"
                className="text-primary hover:text-primary"
                onClick={handleCreateSchedule}
              >
                <Plus className="h-4 w-4" />
                <span className="sr-only sm:not-sr-only sm:ml-2.5">
                  {t("SCHEDULES.ADD_SCHEDULE")}
                </span>
              </Button>
            )}
          </CardHeader>
        )}
        <CardContent>
          <ScheduleList
            schedules={schedules}
            isLoading={isListLoading}
            onCreateSchedule={handleCreateSchedule}
            isFiltered={isFiltered}
            selectedIds={selectedIds}
            onSelectedIdsChange={(ids) => setSelection({ scope: selectionScope, ids })}
          />

          {!!data?.totalCount && (
            <div className="mt-5 flex justify-end">
              <Pagination
                totalCount={data?.totalCount || 0}
                page={queryParams.page}
                pageSize={queryParams.pageSize}
                pageSizeOptions={PAGE_SIZE_OPTIONS}
                onChange={(page) => setQueryParams((params) => ({ ...params, page }))}
                onPageSizeChange={(pageSize) =>
                  setQueryParams((params) => ({
                    ...params,
                    pageSize,
                    page: 0,
                  }))
                }
              />
            </div>
          )}
        </CardContent>
      </Card>
    </section>
  );
};
