"use client";
import { useState } from "react";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import {
  WorkflowList,
  WorkflowTransferActions,
} from "@/modules/logic/workflow/components/workflow-list";
import { AddWorkflow } from "@/modules/logic/workflow/components/add-workflow";
import { WorkflowFilterToolBar } from "@/modules/logic/workflow/components/workflow-filter-toolbar";
import {
  PAGE_SIZE_OPTIONS,
  Pagination,
} from "@/modules/logic/components/ui-kits/pagination/pagination";
import { useGetWorkflows } from "@/modules/logic/workflow/hooks/use-workflow-api";
import { useWorkflowFilterQueryParams } from "@/modules/logic/workflow/hooks";
import { useT } from "@seliseblocks/genesis-os";
import { useCan } from "@/lib/feature-access/feature-access-context";

export const Workflows = () => {
  const { t } = useT("logic.workflow");
  // Import, export and adding a workflow need `workflows::manage` (SPEC37 H13).
  const canManage = useCan()("workflows", "manage");
  const { queryParams, setQueryParams } = useWorkflowFilterQueryParams();
  const { data, isLoading, isFetching } = useGetWorkflows({
    pageSize: Number(queryParams.pageSize),
    pageNumber: Number(queryParams.page),
    search: queryParams.search || "",
    isPublished:
      queryParams.isPublished === "all"
        ? undefined
        : queryParams.isPublished === "1"
          ? true
          : false,
  });
  const workflows = data?.data || [];
  const isListLoading = isLoading || isFetching;
  const isFiltered = !!queryParams.search || queryParams.isPublished !== "all";
  const isEmpty = !isListLoading && workflows.length === 0 && !isFiltered;

  // Selection is per page: a new page, page size or filter starts empty, and a workflow no longer listed drops out.
  const { page, pageSize, search, isPublished } = queryParams;
  const selectionScope = `${page}|${pageSize}|${search}|${isPublished}`;
  const [selection, setSelection] = useState({ scope: selectionScope, ids: [] as string[] });
  const selectedIds =
    selection.scope === selectionScope
      ? selection.ids.filter((id) => workflows.some((workflow) => workflow.itemId === id))
      : [];

  return (
    <section className="flex flex-col gap-6 p-4">
      <div className="flex min-h-10 items-center justify-between">
        <div className="flex items-center gap-3">
          <h3 className="flex items-center gap-2 text-2xl font-bold tracking-tight">
            {t("WORKFLOWS.WORKFLOW")}
          </h3>
        </div>
      </div>
      <Card>
        {!isEmpty && (
          <CardHeader className="flex flex-row items-center justify-between mb-0">
            <WorkflowFilterToolBar />
            <div className="flex flex-wrap items-center justify-end gap-1">
              {canManage && <WorkflowTransferActions selectedIds={selectedIds} />}
              {canManage && <AddWorkflow />}
            </div>
          </CardHeader>
        )}
        <CardContent>
          <WorkflowList
            workflow={workflows}
            isLoading={isListLoading}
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
