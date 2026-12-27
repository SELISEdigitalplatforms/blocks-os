import { useUpdateProject } from "@/hooks/use-project";
import { useDomainSetupGuide } from "@/hooks/use-domain-setup";
import { cn } from "@/lib/utils";
import type { IDomain } from "@/models/project.model";
import type { IDomainSetupGuideItem } from "@/models/domain-setup.model";
import {
  createColumnHelper,
  flexRender,
  getCoreRowModel,
  getPaginationRowModel,
  useReactTable,
} from "@tanstack/react-table";
import { Plug, Settings, ShieldCheck, Trash2 } from "lucide-react";
import { useImperativeHandle, useLayoutEffect, useMemo, useRef, useState, type Ref } from "react";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { FilterControls } from "@/components/filter-toolbar";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { DASHBOARD_TABLE_PAGE_SIZE } from "../dashboard.constant";
import { DomainFormDialog } from "./domain-form-dialog";
import { DomainAction } from "./domain.constant";
import { showErrorToast, showSuccessToast } from "@seliseblocks/genesis-os/utils";
import { DomainSetupDialog } from "../domain-setup";
import {
  Button,
  CopyToClipboardButton,
  RenderConditionally,
} from "@seliseblocks/genesis-os/components";
import { DomainDeleteDialog } from "./domain-delete-dialog";
import { DomainInUseDialog } from "./domain-in-use-dialog";
import { scrollToDashboardSection } from "../custom-domain/custom-domains";
import { useT, tStatic } from "@seliseblocks/genesis-os";
import { CertificateLock, CertificateLockPending, type CertificatesView } from "./certificate-lock";
import type { RowLocation } from "./certificates-pill";
import { isCheckableDomain } from "./certificate-state";

const I18N_MODULE = "os.dashboard";

/** The guard's refusal of a delete while a repository of the project serves the domain (§6.3). */
const DOMAIN_USED_BY_REPOSITORY = "domain_used_by_repository";

const usedByRepositoryMessage = (errors: unknown): string | null => {
  if (!errors || typeof errors !== "object") return null;
  const message = (errors as Record<string, unknown>)[DOMAIN_USED_BY_REPOSITORY];
  return typeof message === "string" ? message : null;
};

// ─── Status badge ─────────────────────────────────────────────────────────────

const StatusBadge = ({ verified }: { verified: boolean }) => {
  const { t } = useT(I18N_MODULE);
  return verified ? (
    <span className="inline-flex items-center gap-1 rounded-full bg-green-100 px-2.5 py-0.5 text-xs font-semibold text-green-800">
      {t("DOMAIN_TABLE.VERIFIED")}
    </span>
  ) : (
    <span className="inline-flex items-center gap-1 rounded-full bg-amber-100 px-2.5 py-0.5 text-xs font-semibold text-amber-800">
      {t("DOMAIN_TABLE.UNVERIFIED")}
    </span>
  );
};

// ─── Column helper ────────────────────────────────────────────────────────────

const columnHelper = createColumnHelper<IDomain>();

const CopyableDomainValue = ({ value, muted = false }: { value: string; muted?: boolean }) => (
  <CopyToClipboardButton textToCopy={value} isHoverable className="min-w-0">
    <span
      className={cn("break-all text-sm", muted ? "text-muted-foreground" : "text-high-emphasis")}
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
  const { t } = useT(I18N_MODULE);
  if (!domain.isDomainVerified) {
    return (
      <span className="text-sm text-muted-foreground">
        {t("DOMAIN_TABLE.AVAILABLE_AFTER_VERIFICATION")}
      </span>
    );
  }
  if (!guide?.apiBaseUrl) {
    return <span className="text-sm text-muted-foreground">{isGuideLoading ? "…" : "—"}</span>;
  }
  return (
    <CopyToClipboardButton textToCopy={guide.apiBaseUrl} isHoverable className="min-w-0">
      <code className="break-all font-mono text-[13px] text-high-emphasis">{guide.apiBaseUrl}</code>
    </CopyToClipboardButton>
  );
};

interface CertificateCellState {
  view: CertificatesView;
  openDomain: string | null;
  onOpenChange: (domain: string, open: boolean) => void;
}

/**
 * The lock after the domain (spec #340 §4): a spinner while the first answer is pending, a lock on
 * each row the answer covers, grey locks on the rows the client expected when it failed, else nothing.
 */
const CertificateCell = ({ domain, state }: { domain: IDomain; state: CertificateCellState }) => {
  const { view, openDomain, onOpenChange } = state;
  if (view.status === "idle" || !isCheckableDomain(domain)) return null;
  if (view.status === "pending") return <CertificateLockPending />;

  const item = view.status === "ready" ? view.byDomain.get(domain.domain) : undefined;
  if (view.status === "ready" && !item) return null;

  return (
    <CertificateLock
      domain={domain.domain}
      item={item}
      open={openDomain === domain.domain}
      onOpenChange={(open) => onOpenChange(domain.domain, open)}
    />
  );
};

const buildColumns = (
  onEdit: (domain: IDomain) => void,
  onDeleteRequest: (domain: IDomain) => void,
  onSetup: (domain: IDomain) => void,
  guideByDomain: Map<string, IDomainSetupGuideItem>,
  isGuideLoading: boolean,
  certificateState: CertificateCellState,
  canManageDomains: boolean,
) => [
  columnHelper.accessor("domain", {
    header: tStatic(I18N_MODULE, "DOMAIN_TABLE.DOMAIN"),
    cell: (info) => (
      <div className="flex flex-wrap items-center gap-1.5">
        <CopyableDomainValue value={info.getValue()} />
        <CertificateCell domain={info.row.original} state={certificateState} />
      </div>
    ),
  }),
  columnHelper.accessor("isDomainVerified", {
    header: tStatic(I18N_MODULE, "DOMAIN_TABLE.DNS_STATUS"),
    cell: (info) => <StatusBadge verified={info.getValue()} />,
  }),
  columnHelper.accessor("cookieDomain", {
    header: tStatic(I18N_MODULE, "DOMAIN_TABLE.COOKIE_DOMAIN"),
    cell: (info) => <CopyableDomainValue value={info.getValue()} muted />,
  }),
  columnHelper.display({
    id: "apiBaseUrl",
    header: tStatic(I18N_MODULE, "DOMAIN_TABLE.API_BASE_URL"),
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
    header: tStatic(I18N_MODULE, "common:ACTIONS"),
    cell: ({ row }) => {
      const domain = row.original;
      return (
        <div className="flex items-center gap-1">
          <RenderConditionally condition={canManageDomains}>
            <Button
              variant="ghost"
              size="icon"
              title={tStatic(I18N_MODULE, "DOMAIN_TABLE.DELETE_DOMAIN")}
              className="text-destructive hover:bg-destructive/10 hover:text-destructive"
              onClick={() => onDeleteRequest(domain)}
            >
              <Trash2 className="h-4 w-4" />
            </Button>
          </RenderConditionally>

          {/* Editing and setup — only while a domain is unverified, and with "Set up domains" */}
          <RenderConditionally condition={!domain.isDomainVerified && canManageDomains}>
            <Button
              variant="ghost"
              size="icon"
              title={tStatic(I18N_MODULE, "DOMAIN_TABLE.CONFIGURE_DOMAIN")}
              aria-label={tStatic(I18N_MODULE, "DOMAIN_TABLE.CONFIGURE_DOMAIN")}
              onClick={() => onEdit(domain)}
            >
              <Settings className="h-4 w-4 text-muted-foreground" />
            </Button>
            <Button
              variant="ghost"
              size="icon"
              title={tStatic(I18N_MODULE, "DOMAIN_TABLE.SET_UP_DOMAIN")}
              aria-label={tStatic(I18N_MODULE, "DOMAIN_TABLE.SET_UP_DOMAIN")}
              onClick={() => onSetup(domain)}
            >
              <ShieldCheck className="h-4 w-4 text-muted-foreground" />
            </Button>
          </RenderConditionally>

          {/* How to call Blocks from an app on this domain — once it is verified */}
          <RenderConditionally condition={domain.isDomainVerified}>
            <Button
              variant="ghost"
              size="icon"
              title={tStatic(I18N_MODULE, "DOMAIN_TABLE.CONNECT_APP")}
              aria-label={tStatic(I18N_MODULE, "DOMAIN_TABLE.CONNECT_APP")}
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

/** What the header pill needs from the table: where a row is now, and bringing it into view. */
export interface DomainTableHandle {
  locate: (domain: string) => RowLocation | null;
  /** Clears a search that hides the row, moves to its page and opens its certificate popover. */
  show: (domain: string) => void;
}

interface DomainTableProps {
  data: IDomain[];
  certificates?: CertificatesView;
  ref?: Ref<DomainTableHandle>;
}

const NO_CERTIFICATES: CertificatesView = { status: "idle" };

export const DomainTable = ({ data, certificates = NO_CERTIFICATES, ref }: DomainTableProps) => {
  const canManageDomains = useCan()("overview", "domains");
  const { t } = useT(I18N_MODULE);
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
      const inUseMessage = res.isSuccess ? null : usedByRepositoryMessage(res.errors);
      if (res.isSuccess) {
        showSuccessToast({ description: t("DOMAIN_TABLE.DOMAIN_DELETED_SUCCESSFULLY") });
      } else if (inUseMessage) {
        setInUseMessage(inUseMessage);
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

  // ── "Can't delete this domain" dialog ──────────────────────────────────────
  const [inUseMessage, setInUseMessage] = useState<string | null>(null);
  const goToRepositories = useRef(false);
  const tableRef = useRef<HTMLDivElement>(null);

  // The delete button that led here closed with the delete dialog, so focus returns to the table,
  // or, after "Go to Repositories", the page scrolls there instead.
  const handleInUseCloseAutoFocus = (event: Event) => {
    event.preventDefault();
    if (goToRepositories.current) {
      goToRepositories.current = false;
      scrollToDashboardSection("repositories");
    } else {
      tableRef.current?.focus();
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
  // ── Certificate popovers — one open at a time, also opened by the header pill's "Show"
  const [openCertificateDomain, setOpenCertificateDomain] = useState<string | null>(null);
  const handleCertificateOpenChange = (domain: string, open: boolean) => {
    if (open) {
      setOpenCertificateDomain(domain);
      return;
    }
    // A popover closing only clears itself, never one that has just opened in its place.
    setOpenCertificateDomain((current) => (current === domain ? null : current));
  };

  const columns = buildColumns(
    handleEdit,
    handleDeleteRequest,
    handleSetup,
    guideByDomain,
    isGuideLoading,
    {
      view: certificates,
      openDomain: openCertificateDomain,
      onOpenChange: handleCertificateOpenChange,
    },
    canManageDomains,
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

  useImperativeHandle(ref, () => {
    const pageOf = (index: number) => Math.floor(index / DASHBOARD_TABLE_PAGE_SIZE);
    return {
      locate: (domain) => {
        const visibleIndex = filteredData.findIndex((row) => row.domain === domain);
        if (visibleIndex >= 0) {
          return {
            page: pageOf(visibleIndex) + 1,
            isOnCurrentPage: pageOf(visibleIndex) === pageIndex,
          };
        }
        const index = data.findIndex((row) => row.domain === domain);
        return index < 0 ? null : { page: pageOf(index) + 1, isOnCurrentPage: false };
      },
      show: (domain) => {
        const hiddenBySearch = !filteredData.some((row) => row.domain === domain);
        const index = (hiddenBySearch ? data : filteredData).findIndex(
          (row) => row.domain === domain,
        );
        if (index < 0) return;
        if (hiddenBySearch) setSearch("");
        table.setPageIndex(pageOf(index));
        setOpenCertificateDomain(domain);
      },
    };
  });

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

      <DomainInUseDialog
        message={inUseMessage}
        onClose={() => setInUseMessage(null)}
        onGoToRepositories={() => {
          goToRepositories.current = true;
          setInUseMessage(null);
        }}
        onCloseAutoFocus={handleInUseCloseAutoFocus}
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

      {data.length > 0 && (
        <div className="mb-4 flex justify-start">
          <FilterControls.SearchInput
            value={search}
            onChange={handleSearchChange}
            placeholder={t("DOMAIN_TABLE.SEARCH_DOMAINS")}
            className="w-64"
          />
        </div>
      )}

      {/* Table — min width keeps columns readable and scrolls horizontally
          on narrow screens, matching the repo table's behavior */}
      <div ref={tableRef} tabIndex={-1} className="relative w-full overflow-x-auto outline-none">
        <table className="w-full min-w-[800px] text-sm">
          <thead>
            {table.getHeaderGroups().map((headerGroup) => (
              <tr key={headerGroup.id} className="border-b border-border">
                {headerGroup.headers.map((header) => (
                  <th
                    key={header.id}
                    className={cn(
                      "h-12 px-4 text-left text-xs font-semibold uppercase tracking-wide text-medium-emphasis",
                      header.id === "actions" && "w-32",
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
                  className="py-10 text-center text-sm text-muted-foreground"
                >
                  {data.length === 0
                    ? t("DOMAIN_TABLE.NO_DOMAINS_CONFIGURED_YET")
                    : t("DOMAIN_TABLE.NO_DOMAINS_MATCH_YOUR_SEARCH")}
                </td>
              </tr>
            ) : (
              table.getRowModel().rows.map((row) => (
                <tr key={row.id} className="border-b border-border last:border-0">
                  {row.getVisibleCells().map((cell) => (
                    <td key={cell.id} className="p-2 md:px-4 md:py-3">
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
      {filteredData.length > 0 && (
        <nav
          aria-label={t("DOMAIN_TABLE.DOMAINS_PAGINATION")}
          className="mt-4 flex items-center md:justify-end"
        >
          <Pagination
            page={pageIndex}
            pageSize={DASHBOARD_TABLE_PAGE_SIZE}
            totalCount={filteredData.length}
            onChange={(nextPageIndex) => table.setPageIndex(nextPageIndex)}
          />
        </nav>
      )}
    </>
  );
};
