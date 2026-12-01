"use client";

import { FilterControls, SortValue } from "@seliseblocks/genesis-os/components";
import { Button } from "@/components/ui-kits/button/button";
import { Tabs, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import {
  MonitorPageHeader,
  segmentedItemClass,
  segmentedTrackClass,
} from "@/modules/monitor/components/common/page-header";
import { AlertsList } from "@/modules/monitor/components/alert/alerts-list";
import { useAlertFilterQueryParams } from "@/modules/monitor/components/alert/use-alert-filter-query-params";
import { AddSingleMonitorForm } from "@/modules/monitor/components/monitor/form/add-monitor-form";
import { MonitorModal } from "@/modules/monitor/components/monitor/modal/monitor-modal";
import { ExportReportDialog } from "@/modules/monitor/components/monitor/export/export-report-dialog";
import { type MonitorTabKey, MONITOR_TABS } from "@/modules/monitor/constants/monitor.constant";
import { useGetHealthMonitorList } from "@/modules/monitor/hooks/use-alerts";
import { getAreaSwaggerUrl } from "@/lib/area-swagger";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { BookOpen, Download, Plus } from "lucide-react";
import { useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";

const MonitorPage = () => {
  const { t } = useT("monitor.monitors");
  const tabLabels: Record<MonitorTabKey, string> = {
    all: t("MONITOR_PAGE.TAB_MY_MONITORS"),
    services: t("MONITOR_PAGE.TAB_BLOCKS_SERVICES"),
  };
  const projectKey = useProjectStore()?.selectedProject?.tenantId || "";
  const { queryParams, setQueryParams } = useAlertFilterQueryParams();
  const [open, setOpen] = useState(false);
  const [exportOpen, setExportOpen] = useState(false);

  const monitorSourceType = useMemo(
    () => MONITOR_TABS[queryParams.tab as MonitorTabKey].monitorSourceType,
    [queryParams.tab],
  );

  const { data, isLoading } = useGetHealthMonitorList({
    projectKey,
    monitorSourceType,
    pageNumber: queryParams.page,
    pageSize: queryParams.pageSize,
    sortProperty: queryParams.sortProperty,
    sortIsDescending: queryParams.isDescending,
  });

  const handleTabChange = (tab: string) => {
    setQueryParams((params) => ({
      ...params,
      page: 0,
      tab: tab as MonitorTabKey,
    }));
  };

  const handlePageChange = (page: number) => {
    setQueryParams((params) => ({ ...params, page }));
  };

  const handlePageSizeChange = (pageSize: number) => {
    setQueryParams((params) => ({ ...params, page: 0, pageSize }));
  };

  const handleSortChange = (params: SortValue) => {
    setQueryParams((prev) => ({
      ...prev,
      sortProperty: params.property,
      isDescending: params.isDescending,
    }));
  };

  return (
    <div className="flex flex-col gap-[22px]">
      <MonitorPageHeader
        title={t("MONITOR_PAGE.TITLE")}
        description={t("MONITOR_PAGE.DESCRIPTION")}
        actions={
          <>
            <Button variant="outline" size="sm" className="gap-2" asChild>
              <a href={getAreaSwaggerUrl("monitor")} target="_blank" rel="noopener noreferrer">
                <BookOpen aria-hidden="true" className="h-3.5 w-3.5" />
                {t("MONITOR_PAGE.API_DOCS")}
              </a>
            </Button>
            <Button
              type="button"
              variant="outline"
              size="sm"
              data-testid="export-report-button"
              aria-label={t("EXPORT_REPORT.BUTTON")}
              onClick={() => setExportOpen(true)}
              className="gap-1.5"
            >
              <Download aria-hidden="true" className="h-4 w-4" />
              <span className="hidden sm:inline">{t("EXPORT_REPORT.BUTTON")}</span>
            </Button>
            <Button
              type="button"
              size="sm"
              data-testid="add-monitor-button"
              onClick={() => setOpen(true)}
              className="gap-1.5"
            >
              <Plus aria-hidden="true" className="h-4 w-4" />
              {t("MONITOR_PAGE.ADD_MONITOR")}
            </Button>
          </>
        }
      />

      {/* Monitors of the selected tab: tab switch in the section's title row, table below. */}
      <section
        aria-label={tabLabels[queryParams.tab as MonitorTabKey]}
        className="frost-card min-w-0 overflow-hidden"
      >
        <div className="flex min-h-[54px] flex-wrap items-center gap-3 border-b border-border py-2 pl-[18px] pr-3">
          <Tabs value={queryParams.tab} onValueChange={handleTabChange}>
            <TabsList className={segmentedTrackClass}>
              {(Object.keys(MONITOR_TABS) as MonitorTabKey[]).map((key) => (
                <TabsTrigger key={key} value={key} className={segmentedItemClass}>
                  {tabLabels[key]}
                </TabsTrigger>
              ))}
            </TabsList>
          </Tabs>
        </div>

        <AlertsList
          data={data?.data || []}
          isLoading={isLoading}
          sortQueryParams={{
            property: queryParams.sortProperty,
            isDescending: queryParams.isDescending,
          }}
          onSortChange={handleSortChange}
        />

        {data?.totalCount !== undefined && (
          <div className="flex items-center border-t border-border px-4 py-3 md:justify-end">
            <FilterControls.TablePagination
              pageIndex={queryParams.page}
              pageSize={queryParams.pageSize}
              pageSizeOptions={[5, 10, 20]}
              onPageSizeChange={handlePageSizeChange}
              onPageChange={handlePageChange}
              pageCount={Math.ceil(data.totalCount / queryParams.pageSize)}
            />
          </div>
        )}
      </section>

      {/* Covers every monitor of the selected tab, not just the visible page. */}
      <ExportReportDialog
        open={exportOpen}
        onOpenChange={setExportOpen}
        scope={{
          kind: "project",
          projectKey,
          monitorSourceType,
          name: tabLabels[queryParams.tab as MonitorTabKey],
        }}
      />

      <MonitorModal open={open} onOpenChange={setOpen} itemId={null}>
        <AddSingleMonitorForm itemId={null} onSuccess={() => setOpen(false)} />
      </MonitorModal>
    </div>
  );
};

export default MonitorPage;
