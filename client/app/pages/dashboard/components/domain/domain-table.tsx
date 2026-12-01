import {
  useDashboardTranslations,
  type DashboardTranslate,
} from "@/pages/dashboard/use-dashboard-translations";
import { useUpdateProject } from "@/hooks/use-project";
import { cn } from "@/lib/utils";
import type { IDomain } from "@/models/project.model";
import {
  createColumnHelper,
  flexRender,
  getCoreRowModel,
  getPaginationRowModel,
  useReactTable,
} from "@tanstack/react-table";
import { Check, Globe2, Plus, Plug, Settings, ShieldCheck, Trash2 } from "lucide-react";
import { useLayoutEffect, useMemo, useState } from "react";
import {
  DashboardTablePagination,
  DashboardTableSearch,
  DashboardTableSection,
} from "../dashboard-table-section";
import { Button } from "@/layouts/project-overview/project-button";
import { DASHBOARD_TABLE_PAGE_SIZE } from "../dashboard.constant";
import { DomainFormDialog } from "./domain-form-dialog";
import { DomainAction } from "./domain.constant";
import { showErrorToast, showSuccessToast } from "@seliseblocks/genesis-os/utils";
import { DomainSetupDialog } from "../domain-setup";
import { useDomainSetupGuide } from "@/hooks/use-domain-setup";
import type { IDomainSetupGuideItem } from "@/models/domain-setup.model";
import { CopyToClipboardButton, RenderConditionally } from "@seliseblocks/genesis-os/components";
import { DomainDeleteDialog } from "./domain-delete-dialog";

// ─── Status badge ─────────────────────────────────────────────────────────────

const StatusBadge = ({ verified }: { verified: boolean }) => {
  const { t } = useDashboardTranslations();
  return verified ? (
    <span className="inline-flex items-center gap-1.5 rounded-full bg-forest-soft px-2.5 py-1 text-[11px] font-medium text-success-ink">
      <Check className="h-3 w-3" aria-hidden="true" />
      {t("DOMAIN_TABLE.VERIFIED")}{" "}
    </span>
  ) : (
    <span className="inline-flex items-center gap-1.5 rounded-full bg-sunset-soft px-2.5 py-1 text-[11px] font-medium text-warn-ink">
      <span className="h-1.5 w-1.5 rounded-full bg-current" aria-hidden="true" />
      {t("DOMAIN_TABLE.UNVERIFIED")}{" "}
    </span>
  );
};

// ─── Column helper ────────────────────────────────────────────────────────────

const columnHelper = createColumnHelper<IDomain>();

const CopyableDomainValue = ({ value, muted = false }: { value: string; muted?: boolean }) => (
  <CopyToClipboardButton
    textToCopy={value}
    isHoverable
    className={cn(
      "min-w-0",
      muted && "relative [&>div]:absolute [&>div]:left-full [&>div]:ml-2 [&>div]:min-w-0",
    )}
  >
    <span
      title={value}
      className={cn(
        "block max-w-[24rem] truncate text-[13px]",
        muted ? "font-mono text-muted-foreground" : "font-medium text-high-emphasis",
      )}
    >
      {value}
    </span>
  </CopyToClipboardButton>
);

const ApiBaseUrlCell = ({
  domain,
  guide,
  isGuideLoading,
}: {
  domain: IDomain;
  guide?: IDomainSetupGuideItem;
  isGuideLoading: boolean;
}) => {
  const { t } = useDashboardTranslations();
  if (!domain.isDomainVerified) {
    return (
      <span className="text-[13px] text-muted-foreground">
        {t("DOMAIN_TABLE.AVAILABLE_AFTER_VERIFICATION")}
      </span>
    );
  }
  if (!guide?.apiBaseUrl) {
    return <span className="text-[13px] text-muted-foreground">{isGuideLoading ? "…" : "—"}</span>;
  }
  return (
    <CopyToClipboardButton textToCopy={guide.apiBaseUrl} isHoverable className="min-w-0">
      <code className="break-all font-mono text-[13px] text-high-emphasis">{guide.apiBaseUrl}</code>
    </CopyToClipboardButton>
  );
};

const buildColumns = (
  t: DashboardTranslate,
  onEdit: (domain: IDomain) => void,
  onDeleteRequest: (domain: IDomain) => void,
  onSetup: (domain: IDomain) => void,
  guideByDomain: Map<string, IDomainSetupGuideItem>,
  isGuideLoading: boolean,
) => [
  columnHelper.accessor("domain", {
    header: t("DOMAIN_TABLE.DOMAIN"),
    cell: (info) => (
      <div className="flex min-w-0 items-center gap-3">
        <span className="flex h-8 w-8 shrink-0 items-center justify-center rounded-sm bg-surface-warm text-muted-foreground">
          <Globe2 className="h-4 w-4" strokeWidth={1.7} aria-hidden="true" />
        </span>
        <CopyableDomainValue value={info.getValue()} />
      </div>
    ),
  }),
  columnHelper.accessor("isDomainVerified", {
    header: t("DOMAIN_TABLE.DNS_STATUS"),
    cell: (info) => <StatusBadge verified={info.getValue()} />,
  }),
  columnHelper.accessor("cookieDomain", {
    header: t("DOMAIN_TABLE.COOKIE_DOMAIN"),
    cell: (info) => (
      <div className="flex min-w-0 justify-center">
        <CopyableDomainValue value={info.getValue()} muted />
      </div>
    ),
  }),
  columnHelper.display({
    id: "apiBaseUrl",
    header: t("DOMAIN_TABLE.API_BASE_URL"),
    cell: ({ row }) => (
      <ApiBaseUrlCell
        domain={row.original}
        guide={guideByDomain.get(row.original.domain)}
        isGuideLoading={isGuideLoading}
      />
    ),
  }),
  columnHelper.display({
    id: "actions",
    header: () => <span className="sr-only">{t("common:ACTIONS")}</span>,
    cell: ({ row }) => {
      const domain = row.original;
      return (
        <div className="flex items-center justify-end gap-1">
          <Button
            variant="ghost"
            size="icon"
            title={t("DOMAIN_TABLE.DELETE_DOMAIN")}
            aria-label={t("DOMAIN_TABLE.DELETE_DOMAIN")}
            className="order-last h-8 w-8 rounded-sm text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
            onClick={() => onDeleteRequest(domain)}
          >
            <Trash2 className="h-4 w-4" />
          </Button>

          {/* Configure + CNAME lookup — only for unverified domains */}
          <RenderConditionally condition={!domain.isDomainVerified}>
            <Button
              variant="ghost"
              size="icon"
              title={t("DOMAIN_TABLE.CONFIGURE_DOMAIN")}
              aria-label={t("DOMAIN_TABLE.CONFIGURE_DOMAIN")}
              className="h-8 w-8 rounded-sm hover:bg-surface-warm"
              onClick={() => onEdit(domain)}
            >
              <Settings className="h-4 w-4 text-muted-foreground" />
            </Button>
            <Button
              variant="ghost"
              size="icon"
              title={t("DOMAIN_TABLE.SET_UP_DOMAIN")}
              aria-label={t("DOMAIN_TABLE.SET_UP_DOMAIN")}
              className="h-8 w-8 rounded-sm hover:bg-surface-warm"
              onClick={() => onSetup(domain)}
            >
              <ShieldCheck className="h-4 w-4 text-muted-foreground" />
            </Button>
          </RenderConditionally>
          <RenderConditionally condition={domain.isDomainVerified}>
            <Button
              variant="ghost"
              size="icon"
              className="h-8 w-8 rounded-sm hover:bg-surface-warm"
              title={t("DOMAIN_TABLE.CONNECT_APP")}
              aria-label={t("DOMAIN_TABLE.CONNECT_APP")}
              onClick={() => onSetup(domain)}
            >
              <Plug className="h-4 w-4 text-muted-foreground" />
            </Button>
          </RenderConditionally>
        </div>
      );
    },
  }),
];

// ─── Component ────────────────────────────────────────────────────────────────

interface DomainTableProps {
  data: IDomain[];
  onAddDomain?: () => void;
}

export const DomainTable = ({ data, onAddDomain }: DomainTableProps) => {
  const { t } = useDashboardTranslations();
  const { mutateAsync, isPending } = useUpdateProject();
  const { data: setupGuide, isLoading: isGuideLoading } = useDomainSetupGuide();
  const guideByDomain = useMemo(
    () => new Map((setupGuide?.applications ?? []).map((item) => [item.domain, item])),
    [setupGuide],
  );
  const [search, setSearch] = useState("");

  // ── Edit dialog ────────────────────────────────────────────────────────────
  const [editTarget, setEditTarget] = useState<IDomain | null>(null);
  const [editDialogOpen, setEditDialogOpen] = useState(false);

  const handleEdit = (domain: IDomain) => {
    setEditTarget(domain);
    setEditDialogOpen(true);
  };

  // ── Delete dialog ──────────────────────────────────────────────────────────
  const [deleteTarget, setDeleteTarget] = useState<IDomain | null>(null);
  const [deleteDialogOpen, setDeleteDialogOpen] = useState(false);

  const handleDeleteRequest = (domain: IDomain) => {
    setDeleteTarget(domain);
    setDeleteDialogOpen(true);
  };

  const handleDeleteConfirm = async (deleteSharedApiHost: boolean) => {
    if (!deleteTarget) return;
    try {
      const res = await mutateAsync({
        action: DomainAction.Delete,
        application: deleteTarget,
        applicationDomain: deleteTarget.domain,
        deleteSharedApiHost,
      });
      if (res.isSuccess) {
        showSuccessToast({ description: t("DOMAIN_TABLE.DOMAIN_DELETED_SUCCESSFULLY") });
      } else {
        showErrorToast({ errors: res.errors });
      }
    } catch {
      showErrorToast({ errors: t("DOMAIN_TABLE.FAILED_TO_DELETE_DOMAIN") });
    } finally {
      setDeleteDialogOpen(false);
      setDeleteTarget(null);
    }
  };

  // ── Setup dialog ───────────────────────────────────────────────────────────
  const [setupTarget, setSetupTarget] = useState<IDomain | null>(null);
  const [setupDialogOpen, setSetupDialogOpen] = useState(false);

  const handleSetup = (domain: IDomain) => {
    setSetupTarget(domain);
    setSetupDialogOpen(true);
  };

  // ── Table ──────────────────────────────────────────────────────────────────
  const columns = buildColumns(
    t,
    handleEdit,
    handleDeleteRequest,
    handleSetup,
    guideByDomain,
    isGuideLoading,
  );
  const filteredData = useMemo(() => {
    const normalizedSearch = search.toLowerCase();
    return data.filter((domain) => domain.domain.toLowerCase().includes(normalizedSearch));
  }, [data, search]);
  const table = useReactTable({
    data: filteredData,
    columns,
    getCoreRowModel: getCoreRowModel(),
    getPaginationRowModel: getPaginationRowModel(),
    initialState: { pagination: { pageSize: DASHBOARD_TABLE_PAGE_SIZE } },
    // A data change otherwise queues a reset of the page index back to the first page.
    // That reset would race the clamp below and win, throwing a reader back to page 1 on
    // every background refetch, so the index is kept and corrected explicitly instead.
    autoResetPageIndex: false,
  });

  const { pageIndex } = table.getState().pagination;
  const lastPageIndex = Math.max(0, table.getPageCount() - 1);

  // Deleting the last row of the last page leaves the index past the end of the data,
  // which renders an empty table body. Clamp in a layout effect so that blank frame is
  // never painted.
  useLayoutEffect(() => {
    if (pageIndex > lastPageIndex) table.setPageIndex(lastPageIndex);
  }, [pageIndex, lastPageIndex, table]);

  const handleSearchChange = (value: string) => {
    table.setPageIndex(0);
    setSearch(value);
  };

  return (
    <>
      {/* Edit dialog — one instance, target swaps per row */}
      <DomainFormDialog
        open={editDialogOpen}
        application={editTarget}
        onOpenChange={(open) => {
          setEditDialogOpen(open);
          if (!open) setEditTarget(null);
        }}
      />

      {/* Delete confirmation — one instance, target swaps per row */}
      <DomainDeleteDialog
        open={deleteDialogOpen}
        onOpenChange={setDeleteDialogOpen}
        domain={deleteTarget}
        isPending={isPending}
        onConfirm={handleDeleteConfirm}
      />

      {/* Setup / connect dialog — one instance, target swaps per row.
          Re-resolve the target from `data` so the open dialog reflects the
          refetched verification status instead of a stale click-time snapshot */}
      <DomainSetupDialog
        open={setupDialogOpen}
        domain={(setupTarget && data.find((d) => d.domain === setupTarget.domain)) || setupTarget}
        guide={setupTarget ? guideByDomain.get(setupTarget.domain) : undefined}
        isGuideLoading={isGuideLoading}
        onOpenChange={(open) => {
          setSetupDialogOpen(open);
          if (!open) setSetupTarget(null);
        }}
      />

      <DashboardTableSection
        title={t("DOMAIN_SECTION.DOMAINS")}
        description={t("CONSOLE.DOMAINS_DESCRIPTION")}
        tools={
          <>
            {data.length > 0 && (
              <DashboardTableSearch
                value={search}
                onChange={handleSearchChange}
                placeholder={t("DOMAIN_TABLE.SEARCH_DOMAINS")}
              />
            )}
            {onAddDomain && (
              <Button size="sm" className="gap-1.5 rounded-sm shadow-sm" onClick={onAddDomain}>
                <Plus className="h-4 w-4" aria-hidden="true" />
                {t("DOMAIN_SECTION.ADD_DOMAIN")}{" "}
              </Button>
            )}
          </>
        }
      >
        {/* Table — min width keeps columns readable and scrolls horizontally
          on narrow screens, matching the repo table's behavior */}
        <div className="relative w-full overflow-x-auto">
          <table
            data-dashboard-table=""
            aria-label={t("DOMAIN_SECTION.DOMAINS")}
            className="w-full min-w-[960px] table-fixed border-collapse text-sm"
          >
            <colgroup>
              <col className="w-[28%]" />
              <col className="w-40" />
              <col />
              <col className="w-[28%]" />
              <col className="w-32" />
            </colgroup>
            <thead className="border-b border-border-default">
              {table.getHeaderGroups().map((headerGroup) => (
                <tr key={headerGroup.id}>
                  {headerGroup.headers.map((header) => (
                    <th
                      key={header.id}
                      scope="col"
                      className={cn(
                        "h-10 px-5 text-left text-[11px] font-semibold uppercase tracking-[0.08em] text-primary",
                        header.id === "cookieDomain" && "text-center",
                        header.id === "actions" && "w-32 text-right",
                      )}
                    >
                      {flexRender(header.column.columnDef.header, header.getContext())}
                    </th>
                  ))}
                </tr>
              ))}
            </thead>
            <tbody>
              {table.getRowModel().rows.length === 0 ? (
                <tr>
                  <td
                    colSpan={columns.length}
                    className="px-5 py-12 text-center text-sm text-muted-foreground"
                  >
                    <Globe2
                      className="mx-auto mb-3 h-6 w-6 text-muted-foreground/50"
                      strokeWidth={1.5}
                      aria-hidden="true"
                    />
                    {data.length === 0
                      ? t("DOMAIN_TABLE.NO_DOMAINS_CONFIGURED_YET")
                      : t("DOMAIN_TABLE.NO_DOMAINS_MATCH_YOUR_SEARCH")}
                  </td>
                </tr>
              ) : (
                table.getRowModel().rows.map((row) => (
                  <tr
                    key={row.id}
                    className="border-t border-border/50 transition-colors hover:bg-surface-warm/40 focus-within:bg-surface-warm/40"
                  >
                    {row.getVisibleCells().map((cell) => (
                      <td
                        key={cell.id}
                        className={cn(
                          "px-5 py-4 align-middle",
                          cell.column.id === "domain" && "min-w-0",
                        )}
                      >
                        {flexRender(cell.column.columnDef.cell, cell.getContext())}
                      </td>
                    ))}
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>

        {/* Pagination — omitted entirely when there is nothing to page through, so the
          empty state is not captioned "Page 1 of 1". No page-size selector: the size is
          fixed at five. */}
        <DashboardTablePagination
          label={t("DOMAIN_SECTION.DOMAINS")}
          page={pageIndex}
          totalCount={filteredData.length}
          onPageChange={(nextPageIndex) => table.setPageIndex(nextPageIndex)}
        />
      </DashboardTableSection>
    </>
  );
};
