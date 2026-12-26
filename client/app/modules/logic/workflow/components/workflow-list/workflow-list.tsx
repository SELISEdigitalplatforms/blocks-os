"use client";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { useCallback, useMemo, useRef, useState } from "react";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import {
  ColumnDef,
  flexRender,
  getCoreRowModel,
  getFacetedRowModel,
  getFacetedUniqueValues,
  getFilteredRowModel,
  getSortedRowModel,
  type RowSelectionState,
  type Updater,
  useReactTable,
} from "@tanstack/react-table";
import { WorkflowSummary } from "@/modules/logic/workflow/models/workflow.model";
import { cn, formatDate, parseDateString } from "@/lib/utils";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Switch } from "@/components/ui-kits/switch/switch";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Button } from "@/components/ui-kits/button/button";
import {
  ArrowRightFromLine,
  Ban,
  Check,
  Copy,
  Download,
  EllipsisVertical,
  Search,
  Trash,
  Workflow,
} from "lucide-react";
import { DeleteWorkflow } from "@/modules/logic/workflow/components/delete-workflow";
import { DuplicateWorkflow } from "@/modules/logic/workflow/components/duplicate-workflow";
import { Link, useNavigate } from "react-router";
import { useWorkflowActions } from "@/modules/logic/workflow/hooks/use-workflow-actions";
import {
  PublishConfirmationModal,
  UnpublishConfirmationModal,
} from "@/modules/logic/workflow/components/workflow-confirmation-modals";
import { PublishWorkflowModal } from "@/modules/logic/workflow/components/publish-workflow-modal/publish-workflow-modal";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { RenameWorkflow } from "@/modules/logic/workflow/components/rename-workflow/rename-workflow";
import { Pen } from "lucide-react";
import { AddWorkflow } from "@/modules/logic/workflow/components/add-workflow";
import { ImportWorkflow } from "@/modules/logic/workflow/components/import-workflow";
import { useWorkflowExport } from "@/modules/logic/workflow/hooks/use-workflow-transfer";
import { useCan } from "@/lib/feature-access/feature-access-context";

const LOGIC_WORKFLOW_MODULE = "logic.workflow";

const WorkflowListSkeleton = ({ length }: { length: number }) => {
  return (
    <>
      {Array.from({ length: 10 }).map((_, index) => (
        <TableRow key={index} className="border-0">
          <TableCell colSpan={length} className="rounded-lg border border-border bg-background p-4">
            <Skeleton className="h-12 w-full" />
          </TableCell>
        </TableRow>
      ))}
    </>
  );
};

const WorkflowEmptyState = () => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const canManage = useCan()("workflows", "manage");
  return (
    <div className="flex min-h-[320px] flex-col items-center justify-center px-6 py-12 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-md bg-primary/10 text-primary">
        <Workflow className="h-7 w-7" />
      </div>
      <h4 className="mt-5 text-lg font-semibold text-high-emphasis">
        {t("WORKFLOW_LIST.CREATE_YOUR_FIRST_WORKFLOW")}
      </h4>
      <p className="mt-2 max-w-md text-sm text-muted-foreground">
        {t("WORKFLOW_LIST.START_BUILDING_AN_AUTOMATION")}
      </p>
      {canManage && (
        <div className="mt-6 flex items-center gap-3">
          <AddWorkflow
            variant="default"
            label={t("WORKFLOW_LIST.CREATE_WORKFLOW")}
            hideLabelOnMobile={false}
            showIcon={false}
          />
          <ImportWorkflow
            variant="outline"
            label={t("WORKFLOW_LIST.IMPORT")}
            hideLabelOnMobile={false}
            showIcon={false}
          />
        </div>
      )}
    </div>
  );
};

const WorkflowNoResultsState = () => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  return (
    <div className="flex min-h-[320px] flex-col items-center justify-center px-6 py-12 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-md bg-primary/10 text-primary">
        <Search className="h-7 w-7" />
      </div>
      <h4 className="mt-5 text-lg font-semibold text-high-emphasis">
        {t("WORKFLOW_LIST.NO_WORKFLOWS_FOUND")}
      </h4>
      <p className="mt-2 max-w-md text-sm text-muted-foreground">
        {t("WORKFLOW_LIST.NO_WORKFLOWS_MATCH_YOUR")}
      </p>
    </div>
  );
};

type WorkflowListProps = {
  workflow: WorkflowSummary[];
  isLoading: boolean;
  /** True when a search term or status filter is narrowing the list, so a zero-row result is
   * "no matches" rather than "nothing has ever been created" — the two need different copy. */
  isFiltered?: boolean;
  /** The selected workflow ids, of this page only. */
  selectedIds?: string[];
  /** Given: the list shows a row-selection checkbox column. */
  onSelectedIdsChange?: (ids: string[]) => void;
};

/** Workflow name cell; shows the full name in a tooltip only when it is truncated. */
const TruncatedName = ({ name }: { name: string }) => {
  const [open, setOpen] = useState(false);
  const textRef = useRef<HTMLDivElement>(null);

  const handleOpenChange = (next: boolean) => {
    const el = textRef.current;
    setOpen(next && !!el && el.scrollWidth > el.clientWidth);
  };

  return (
    <Tooltip open={open} onOpenChange={handleOpenChange}>
      <TooltipTrigger asChild>
        <div ref={textRef} className="w-fit max-w-[180px] truncate font-semibold md:max-w-[240px]">
          {name}
        </div>
      </TooltipTrigger>
      <TooltipContent className="max-w-sm wrap-break-word">{name}</TooltipContent>
    </Tooltip>
  );
};

/** A column title in the list's header style. */
const columnHeader = (label: string) =>
  function ColumnHeader() {
    return <div className="font-bold text-medium-emphasis">{label}</div>;
  };

export const WorkflowList = ({
  workflow,
  isLoading,
  isFiltered,
  selectedIds,
  onSelectedIdsChange,
}: WorkflowListProps) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  // Publishing, renaming, duplicating, exporting and deleting need `workflows::manage`; Open stays (SPEC37 H13).
  const canManage = useCan()("workflows", "manage");
  const navigate = useNavigate();
  const [modal, setModal] = useState<{
    type: "delete" | "publish" | "publish_new" | "unpublish" | "duplicate" | "rename" | null;
    data: Record<string, unknown>;
  }>({
    type: null,
    data: {},
  });
  const scoped = useScopedPath();
  const { startExport, pendingSelection } = useWorkflowExport();
  const isExporting = !!pendingSelection;
  const selectable = !!onSelectedIdsChange;
  const rowSelection = useMemo<RowSelectionState>(
    () => Object.fromEntries((selectedIds ?? []).map((id) => [id, true])),
    [selectedIds],
  );
  const handleRowSelectionChange = (updater: Updater<RowSelectionState>) => {
    const next = typeof updater === "function" ? updater(rowSelection) : updater;
    onSelectedIdsChange?.(Object.keys(next).filter((id) => next[id]));
  };

  const [publishVersionName, setPublishVersionName] = useState("");
  const [publishDescription, setPublishDescription] = useState("");

  const {
    handlePublishNew: publishNew,
    handlePublishUnversioned: publishUnversioned,
    handleUnpublish: unpublish,
    isPublishingNew,
    isPublishingUnversioned,
    isUnpublishing,
  } = useWorkflowActions();

  const handlePublishNew = () => {
    const workflowId = modal.data.id as string;
    if (!workflowId) return;
    publishNew(workflowId, publishVersionName, publishDescription, () => {
      setModal({ type: null, data: {} });
    });
  };

  const handlePublishUnversioned = () => {
    const workflowId = modal.data.id as string;
    if (!workflowId) return;
    publishUnversioned(workflowId, undefined, () => {
      setModal({ type: null, data: {} });
    });
  };

  const handleUnpublish = () => {
    const workflowId = modal.data.id as string;
    if (!workflowId) return;
    unpublish(workflowId, () => {
      setModal({ type: null, data: {} });
    });
  };
  const columns = useMemo<ColumnDef<WorkflowSummary>[]>(
    () => [
      ...(selectable
        ? [
            {
              id: "select",
              header: ({ table }) => (
                <Checkbox
                  checked={
                    table.getIsAllRowsSelected() ||
                    (table.getIsSomeRowsSelected() && "indeterminate")
                  }
                  onCheckedChange={(value) => table.toggleAllRowsSelected(!!value)}
                  aria-label={t("WORKFLOW_TRANSFER.SELECT_ALL")}
                />
              ),
              cell: ({ row }) => (
                <div onClick={(e) => e.stopPropagation()}>
                  <Checkbox
                    checked={row.getIsSelected()}
                    onCheckedChange={(value) => row.toggleSelected(!!value)}
                    aria-label={t("WORKFLOW_TRANSFER.SELECT_ROW")}
                  />
                </div>
              ),
            } satisfies ColumnDef<WorkflowSummary>,
          ]
        : []),
      {
        id: "name",
        header: columnHeader(t("common:NAME")),
        cell: (info) => <TruncatedName name={`${info.row.original.name || ""}`.trim() || "-"} />,
      },
      {
        id: "createdDate",
        header: columnHeader(t("WORKFLOW_LIST.CREATED_ON")),
        cell: (info) => (
          <div className="whitespace-nowrap text-muted-foreground">
            {formatDate(parseDateString(info.row.original.createdDate))}
          </div>
        ),
      },
      {
        id: "lastUpdatedDate",
        header: columnHeader(t("WORKFLOW_LIST.LAST_UPDATED")),
        cell: (info) => (
          <div className="whitespace-nowrap text-muted-foreground">
            {formatDate(parseDateString(info.row.original.lastUpdatedDate))}
          </div>
        ),
      },
      {
        id: "isPublished",
        header: columnHeader(t("common:STATUS")),
        cell: (info) => (
          <div>
            <Badge
              variant={info.row.original.isPublished ? "success" : "error"}
              className="w-fit rounded-md px-3 py-1 text-sm"
            >
              {info.row.original.isPublished
                ? t("WORKFLOW_LIST.PUBLISHED")
                : t("WORKFLOW_LIST.UNPUBLISHED")}
            </Badge>
          </div>
        ),
      },
      {
        id: "action",
        header: () => <div className="font-bold text-medium-emphasis"></div>,
        cell: (info) => (
          <div className="flex items-center gap-4" onClick={(e) => e.stopPropagation()}>
            <Tooltip>
              <TooltipTrigger asChild>
                <div>
                  <Switch
                    size="md"
                    checked={info.row.original.isPublished}
                    disabled={!canManage}
                    onClick={(e) => e.stopPropagation()}
                    onCheckedChange={(_value) => {
                      if (!info.row.original.isPublished) {
                        if (!info.row.original.isDirty) {
                          setModal({
                            type: "publish",
                            data: { id: info.row.original.itemId },
                          });
                        } else {
                          const id = Math.random().toString(16).substring(2, 10);
                          setPublishVersionName(`Version ${id}`);
                          setPublishDescription("");
                          setModal({
                            type: "publish_new",
                            data: { id: info.row.original.itemId },
                          });
                        }
                      } else {
                        setModal({
                          type: "unpublish",
                          data: {
                            id: info.row.original.itemId,
                          },
                        });
                      }
                    }}
                  />
                </div>
              </TooltipTrigger>
              <TooltipContent>
                <p>
                  {info.row.original.isPublished
                    ? t("WORKFLOW_LIST.UNPUBLISH_WORKFLOW")
                    : t("WORKFLOW_LIST.PUBLISH_WORKFLOW")}
                </p>
              </TooltipContent>
            </Tooltip>
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button
                  variant="ghost"
                  className="h-5 w-5 p-0"
                  onClick={(e) => e.stopPropagation()}
                >
                  <EllipsisVertical width={20} height={20} />
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end">
                <DropdownMenuItem
                  className="cursor-pointer"
                  onClick={(e) => {
                    e.stopPropagation();
                  }}
                >
                  <Link
                    to={scoped(`workflow/${info.row.original.itemId}`)}
                    className="flex w-full items-center"
                  >
                    <ArrowRightFromLine className="mr-2 h-4 w-4" />
                    <span>{t("WORKFLOW_LIST.OPEN")}</span>
                  </Link>
                </DropdownMenuItem>
                {canManage && (
                  <>
                    <DropdownMenuItem
                      className="cursor-pointer"
                      onClick={(e) => {
                        e.stopPropagation();
                        setModal({
                          type: "rename",
                          data: { id: info.row.original.itemId, name: info.row.original.name },
                        });
                      }}
                    >
                      <Pen className="mr-2 h-4 w-4" />
                      <span>{t("WORKFLOW_LIST.RENAME")}</span>
                    </DropdownMenuItem>
                    <DropdownMenuItem
                      className="cursor-pointer"
                      onClick={(e) => {
                        e.stopPropagation();
                        setModal({
                          type: "duplicate",
                          data: { id: info.row.original.itemId, name: info.row.original.name },
                        });
                      }}
                    >
                      <Copy className="mr-2 h-4 w-4" />
                      <span>{t("WORKFLOW_LIST.DUPLICATE")}</span>
                    </DropdownMenuItem>
                    <DropdownMenuItem
                      className="cursor-pointer"
                      disabled={isExporting}
                      onClick={(e) => {
                        e.stopPropagation();
                        void startExport({ workflowIds: [info.row.original.itemId] });
                      }}
                    >
                      <Download className="mr-2 h-4 w-4" />
                      <span>{t("WORKFLOW_LIST.EXPORT")}</span>
                    </DropdownMenuItem>
                    {!info.row.original.isPublished && (
                      <DropdownMenuItem
                        className="cursor-pointer"
                        disabled={info.row.original.isPublished || !info.row.original.isDirty}
                        onClick={(e) => {
                          e.stopPropagation();
                          if (!info.row.original.isPublished && !info.row.original.isDirty) {
                            setModal({
                              type: "publish",
                              data: { id: info.row.original.itemId },
                            });
                          } else {
                            const id = Math.random().toString(16).substring(2, 10);
                            setPublishVersionName(`Version ${id}`);
                            setPublishDescription("");
                            setModal({
                              type: "publish_new",
                              data: { id: info.row.original.itemId },
                            });
                          }
                        }}
                      >
                        <Check className="mr-2 h-4 w-4" />
                        <span>{t("WORKFLOW_LIST.PUBLISH")}</span>
                      </DropdownMenuItem>
                    )}

                    {info.row.original.isPublished && (
                      <DropdownMenuItem
                        className="cursor-pointer"
                        disabled={!info.row.original.isPublished}
                        onClick={(e) => {
                          e.stopPropagation();
                          setModal({
                            type: "unpublish",
                            data: { id: info.row.original.itemId },
                          });
                        }}
                      >
                        <Ban className="mr-2 h-4 w-4" />
                        <span>{t("WORKFLOW_LIST.UNPUBLISH")}</span>
                      </DropdownMenuItem>
                    )}

                    <DropdownMenuItem
                      className="cursor-pointer text-error"
                      onClick={(e) => {
                        e.stopPropagation();
                        setModal({ type: "delete", data: { id: info.row.original.itemId } });
                      }}
                    >
                      <Trash className="mr-2 h-4 w-4" />
                      <span>{t("common:DELETE")}</span>
                    </DropdownMenuItem>
                  </>
                )}
              </DropdownMenuContent>
            </DropdownMenu>
          </div>
        ),
      },
    ],
    [isExporting, scoped, selectable, startExport, t, canManage],
  );

  const handleRowClick = useCallback(
    (itemId: number | string) => {
      navigate(scoped(`workflow/${itemId}`));
    },
    [navigate, scoped],
  );

  // TanStack Table returns non-memoizable functions; the React compiler skips this component
  // either way and there is no compatible alternative API.

  const table = useReactTable({
    data: workflow || [],
    columns,
    getRowId: (row) => row.itemId,
    state: { rowSelection },
    onRowSelectionChange: handleRowSelectionChange,
    enableRowSelection: selectable,
    getCoreRowModel: getCoreRowModel(),
    getFilteredRowModel: getFilteredRowModel(),
    getSortedRowModel: getSortedRowModel(),
    getFacetedRowModel: getFacetedRowModel(),
    getFacetedUniqueValues: getFacetedUniqueValues(),
  });

  return (
    <>
      {!isLoading && !workflow.length ? (
        isFiltered ? (
          <WorkflowNoResultsState />
        ) : (
          <WorkflowEmptyState />
        )
      ) : (
        <Table className="border-separate border-spacing-y-4">
          <TableHeader className="[&_tr]:border-0">
            <TableRow className="border-0">
              {table.getHeaderGroups().map((headerGroup) =>
                headerGroup.headers.map((header) => (
                  <TableHead key={header.id} className="px-6 pb-0 pt-2 text-base">
                    {header.isPlaceholder
                      ? null
                      : flexRender(header.column.columnDef.header, header.getContext())}
                  </TableHead>
                )),
              )}
            </TableRow>
          </TableHeader>
          <TableBody className="[&_tr:last-child]:border-0">
            {isLoading && <WorkflowListSkeleton length={columns.length} />}
            {!isLoading &&
              table.getRowModel().rows.map((row) => (
                <TableRow
                  key={row.id}
                  isHoverable
                  className="group border-0"
                  onClick={() => handleRowClick(row.original.itemId)}
                >
                  {row.getVisibleCells().map((cell, index, cells) => (
                    <TableCell
                      key={cell.id}
                      className={cn(
                        "border-y border-border bg-background px-6 py-5 text-base transition-colors group-hover:bg-muted/50",
                        index === 0 && "rounded-l-lg border-l",
                        index === cells.length - 1 && "rounded-r-lg border-r",
                      )}
                    >
                      {flexRender(cell.column.columnDef.cell, cell.getContext())}
                    </TableCell>
                  ))}
                </TableRow>
              ))}
          </TableBody>
        </Table>
      )}
      <DeleteWorkflow
        open={modal.type === "delete"}
        onOpenChange={(value) => {
          if (!value) setModal({ type: null, data: {} });
        }}
        workflowId={modal.data.id as string}
      />
      <PublishWorkflowModal
        open={modal.type === "publish_new"}
        onOpenChange={(open) => {
          if (!open) setModal({ type: null, data: {} });
        }}
        publishVersionName={publishVersionName}
        setPublishVersionName={setPublishVersionName}
        publishDescription={publishDescription}
        setPublishDescription={setPublishDescription}
        onPublish={handlePublishNew}
        isPublishing={isPublishingNew}
      />
      <PublishConfirmationModal
        open={modal.type === "publish"}
        onOpenChange={(open) => {
          if (!open) setModal({ type: null, data: {} });
        }}
        onConfirm={handlePublishUnversioned}
        isPending={isPublishingUnversioned}
      />
      <UnpublishConfirmationModal
        open={modal.type === "unpublish"}
        onOpenChange={(open) => {
          if (!open) setModal({ type: null, data: {} });
        }}
        onConfirm={handleUnpublish}
        isPending={isUnpublishing}
      />
      <DuplicateWorkflow
        open={modal.type === "duplicate"}
        onOpenChange={(value) => {
          if (!value) setModal({ type: null, data: {} });
        }}
        workflowId={modal.data.id as string}
        name={modal.data.name as string}
      />
      <RenameWorkflow
        key={modal.type === "rename" ? (modal.data.id as string) : "closed"}
        open={modal.type === "rename"}
        onOpenChange={(value) => {
          if (!value) setModal({ type: null, data: {} });
        }}
        workflowId={modal.data.id as string}
        initialName={modal.data.name as string}
      />
    </>
  );
};
