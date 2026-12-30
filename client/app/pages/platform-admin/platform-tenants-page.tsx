import { useEffect, useMemo, useState } from "react";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { useT } from "@seliseblocks/genesis-os";
import type { TFunction } from "@seliseblocks/genesis-os/i18n";
import { useDebounce } from "@seliseblocks/genesis-os/hooks";
import { ArrowDown, ArrowUp, ArrowUpDown, Building2, RefreshCw, Search } from "lucide-react";
import { ColumnDef, flexRender, getCoreRowModel, useReactTable } from "@tanstack/react-table";
import { PageHeader } from "@/components/page-header/page-header";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { Input } from "@/components/ui-kits/input/input";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { formatDate } from "@/lib/utils";
import { useParams } from "react-router";
import {
  IPlatformTenant,
  PlatformTenantSortBy,
} from "@/pages/platform-admin/platform-admin.service";
import {
  usePlatformAdminAccess,
  usePlatformTenants,
  useRenewTenantCertificate,
} from "@/pages/platform-admin/use-platform-admin";

const I18N_MODULE = "os.platform-admin";
const PAGE_SIZE_OPTIONS = [20, 50, 100];
const STATUS_ALL = "all";
const STATUS_ACTIVE = "active";
const STATUS_DISABLED = "disabled";
type StatusFilter = typeof STATUS_ALL | typeof STATUS_ACTIVE | typeof STATUS_DISABLED;

const toIsDisabled = (status: StatusFilter): boolean | undefined =>
  status === STATUS_ALL ? undefined : status === STATUS_DISABLED;

const formatCreated = (value?: string | null) => {
  if (!value) return "—";
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? "—" : formatDate(parsed, true);
};

/** Days at or below which a certificate is flagged as expiring soon. */
const EXPIRING_SOON_DAYS = 30;

function ColumnTitle({ label }: Readonly<{ label: string }>) {
  return <span className="font-bold text-medium-emphasis">{label}</span>;
}

interface ISortState {
  sortBy: PlatformTenantSortBy;
  descending: boolean;
}

function SortableColumnTitle({
  label,
  sortLabel,
  column,
  sort,
  onSort,
}: Readonly<{
  label: string;
  sortLabel: string;
  column: PlatformTenantSortBy;
  sort: ISortState;
  onSort: (column: PlatformTenantSortBy) => void;
}>) {
  const active = sort.sortBy === column;
  let Icon = ArrowUpDown;
  if (active) Icon = sort.descending ? ArrowDown : ArrowUp;
  return (
    <button
      type="button"
      className="flex items-center gap-1 font-bold text-medium-emphasis hover:text-high-emphasis"
      onClick={() => onSort(column)}
      aria-label={sortLabel}
    >
      {label}
      <Icon className="h-3.5 w-3.5" aria-hidden />
    </button>
  );
}

function DaysLeft({ days, t }: Readonly<{ days?: number | null; t: TFunction }>) {
  if (days === null || days === undefined) return <span>—</span>;
  if (days < 0) {
    return <Badge variant="error">{t("PLATFORM_ADMIN.EXPIRED_DAYS_AGO", { count: -days })}</Badge>;
  }
  if (days <= EXPIRING_SOON_DAYS) {
    return <Badge variant="warning">{t("PLATFORM_ADMIN.DAYS_COUNT", { count: days })}</Badge>;
  }
  return <span>{t("PLATFORM_ADMIN.DAYS_COUNT", { count: days })}</span>;
}

interface ITenantColumnOptions {
  t: TFunction;
  sort: ISortState;
  onSort: (column: PlatformTenantSortBy) => void;
  canRenewCertificates: boolean;
  onRenew: (tenant: IPlatformTenant) => void;
}

/** The tenant table's columns. Built outside the page so its renderers are not components nested in it. */
function buildTenantColumns({
  t,
  sort,
  onSort,
  canRenewCertificates,
  onRenew,
}: ITenantColumnOptions): ColumnDef<IPlatformTenant>[] {
  return [
    {
      id: "name",
      header: () => <ColumnTitle label={t("PLATFORM_ADMIN.NAME")} />,
      cell: ({ row }) => (
        <div className="flex min-w-0 flex-col">
          <span className="truncate font-medium">{row.original.name || "—"}</span>
          <span className="truncate text-xs text-medium-emphasis">{row.original.tenantId}</span>
        </div>
      ),
    },
    {
      id: "environment",
      header: () => <ColumnTitle label={t("PLATFORM_ADMIN.ENVIRONMENT")} />,
      cell: ({ row }) => (
        <div className="flex items-center gap-2">
          <span className="truncate">{row.original.environment || "—"}</span>
          {row.original.isRootTenant && <Badge variant="info">{t("PLATFORM_ADMIN.ROOT")}</Badge>}
        </div>
      ),
    },
    {
      id: "domains",
      header: () => <ColumnTitle label={t("PLATFORM_ADMIN.DOMAINS")} />,
      cell: ({ row }) => (
        <div className="truncate" title={row.original.domains.join(", ")}>
          {row.original.domains.length ? row.original.domains.join(", ") : "—"}
        </div>
      ),
    },
    {
      id: "project",
      header: () => <ColumnTitle label={t("PLATFORM_ADMIN.PROJECT")} />,
      cell: ({ row }) => <div className="truncate">{row.original.tenantGroupId || "—"}</div>,
    },
    {
      id: "status",
      header: () => <ColumnTitle label={t("PLATFORM_ADMIN.STATUS")} />,
      cell: ({ row }) =>
        row.original.isDisabled ? (
          <Badge variant="error">{t("PLATFORM_ADMIN.DISABLED")}</Badge>
        ) : (
          <Badge variant="success">{t("PLATFORM_ADMIN.ACTIVE")}</Badge>
        ),
    },
    {
      id: "created",
      header: () => (
        <SortableColumnTitle
          label={t("PLATFORM_ADMIN.CREATED")}
          sortLabel={t("PLATFORM_ADMIN.SORT_BY", { column: t("PLATFORM_ADMIN.CREATED") })}
          column="CreatedDate"
          sort={sort}
          onSort={onSort}
        />
      ),
      cell: ({ row }) => <div className="truncate">{formatCreated(row.original.createdDate)}</div>,
    },
    {
      id: "certificateExpires",
      header: () => (
        <SortableColumnTitle
          label={t("PLATFORM_ADMIN.CERTIFICATE_EXPIRES")}
          sortLabel={t("PLATFORM_ADMIN.SORT_BY", {
            column: t("PLATFORM_ADMIN.CERTIFICATE_EXPIRES"),
          })}
          column="CertificateExpiry"
          sort={sort}
          onSort={onSort}
        />
      ),
      cell: ({ row }) => (
        <div className="truncate">{formatCreated(row.original.certificateExpiresAt)}</div>
      ),
    },
    {
      id: "daysLeft",
      // Days left orders exactly like the expiry date, so both headers drive the same sort.
      header: () => (
        <SortableColumnTitle
          label={t("PLATFORM_ADMIN.DAYS_LEFT")}
          sortLabel={t("PLATFORM_ADMIN.SORT_BY", { column: t("PLATFORM_ADMIN.DAYS_LEFT") })}
          column="CertificateExpiry"
          sort={sort}
          onSort={onSort}
        />
      ),
      cell: ({ row }) => <DaysLeft days={row.original.certificateDaysRemaining} t={t} />,
    },
    ...(canRenewCertificates
      ? [
          {
            id: "actions",
            header: () => <ColumnTitle label={t("PLATFORM_ADMIN.ACTIONS")} />,
            cell: ({ row }: { row: { original: IPlatformTenant } }) => (
              <Button
                variant="outline"
                size="sm"
                className="flex items-center gap-2"
                onClick={() => onRenew(row.original)}
                aria-label={`${t("PLATFORM_ADMIN.RENEW_CERTIFICATE")}: ${row.original.name || row.original.tenantId}`}
              >
                <RefreshCw className="h-4 w-4" aria-hidden />
                {t("PLATFORM_ADMIN.RENEW")}
              </Button>
            ),
          } satisfies ColumnDef<IPlatformTenant>,
        ]
      : []),
  ];
}

/** Every tenant of the platform, newest first, for the platform admin. */
export function PlatformTenantsPage() {
  const { t } = useT(I18N_MODULE);
  const [page, setPage] = useState(0);
  const [pageSize, setPageSize] = useState(PAGE_SIZE_OPTIONS[0]);
  const [searchText, setSearchText] = useState("");
  const [environmentText, setEnvironmentText] = useState("");
  const [status, setStatus] = useState<StatusFilter>(STATUS_ALL);
  const [sort, setSort] = useState<ISortState>({ sortBy: "CreatedDate", descending: true });
  const [renewTarget, setRenewTarget] = useState<IPlatformTenant | null>(null);
  const { itemId } = useParams();
  const { canRenewCertificates: holdsRenewRole } = usePlatformAdminAccess(itemId);
  // Renewing also needs `tenants::renew` in the open environment (SPEC37 H13).
  const can = useCan();
  const canRenewCertificates = holdsRenewRole && can("tenants", "renew");
  const renewCertificate = useRenewTenantCertificate();
  const search = useDebounce(searchText, 400);
  const environment = useDebounce(environmentText, 400);

  // A new filter starts from the first page; the old page number may not exist for it.
  useEffect(() => {
    setPage(0);
  }, [search, environment, status, pageSize, sort]);

  // A new column starts with what needs attention first: newest tenants, soonest expiry. The same
  // column again flips the direction.
  const onSort = (column: PlatformTenantSortBy) =>
    setSort((current) =>
      current.sortBy === column
        ? { sortBy: column, descending: !current.descending }
        : { sortBy: column, descending: column === "CreatedDate" },
    );

  const onConfirmRenew = async () => {
    if (!renewTarget) return;
    const name = renewTarget.name || renewTarget.tenantId;
    try {
      const result = await renewCertificate.mutateAsync(renewTarget.tenantId);
      if (!result.isSuccess) {
        showErrorToast({
          title: t("PLATFORM_ADMIN.COULD_NOT_RENEW_CERTIFICATE"),
          errors: result.errors,
        });
        return;
      }
      showSuccessToast({
        title: t("PLATFORM_ADMIN.CERTIFICATE_RENEWED"),
        description: t("PLATFORM_ADMIN.CERTIFICATE_RENEWED_DESCRIPTION", {
          name,
          date: formatCreated(result.certificateExpiresAt),
        }),
      });
      setRenewTarget(null);
    } catch (error) {
      showErrorToast({ title: t("PLATFORM_ADMIN.COULD_NOT_RENEW_CERTIFICATE"), errors: error });
    }
  };

  const { data, isLoading, isFetching, isError } = usePlatformTenants({
    page,
    pageSize,
    search,
    environment,
    isDisabled: toIsDisabled(status),
    sortBy: sort.sortBy,
    descending: sort.descending,
  });

  const tenants = useMemo(() => data?.tenants ?? [], [data?.tenants]);
  const totalCount = data?.totalCount ?? 0;

  const columns = useMemo(
    () => buildTenantColumns({ t, sort, onSort, canRenewCertificates, onRenew: setRenewTarget }),
    [t, sort, canRenewCertificates],
  );

  const table = useReactTable({ data: tenants, columns, getCoreRowModel: getCoreRowModel() });

  const renderBody = () => {
    if (isLoading) {
      return (
        <div className="space-y-4" data-testid="platform-tenants-loading">
          {Array.from({ length: 5 }).map((_, i) => (
            <Skeleton key={i} className="h-12 w-full" />
          ))}
        </div>
      );
    }

    if (isError) {
      return (
        <EmptyState
          icon={Building2}
          title={t("PLATFORM_ADMIN.COULD_NOT_LOAD_TENANTS")}
          description={t("PLATFORM_ADMIN.TRY_AGAIN_LATER")}
          descriptionRole="alert"
        />
      );
    }

    if (tenants.length === 0) {
      return (
        <EmptyState
          icon={Building2}
          title={t("PLATFORM_ADMIN.NO_TENANTS_FOUND")}
          description={t("PLATFORM_ADMIN.NO_TENANT_MATCHES_THESE_FILTERS")}
        />
      );
    }

    return (
      <>
        <div className={isFetching ? "opacity-60 transition-opacity" : undefined}>
          <Table>
            <TableHeader>
              {table.getHeaderGroups().map((headerGroup) => (
                <TableRow key={headerGroup.id}>
                  {headerGroup.headers.map((header) => (
                    <TableHead key={header.id}>
                      {flexRender(header.column.columnDef.header, header.getContext())}
                    </TableHead>
                  ))}
                </TableRow>
              ))}
            </TableHeader>
            <TableBody>
              {table.getRowModel().rows.map((row) => (
                <TableRow key={row.original.tenantId}>
                  {row.getVisibleCells().map((cell) => (
                    <TableCell key={cell.id} className="max-w-[16rem]">
                      {flexRender(cell.column.columnDef.cell, cell.getContext())}
                    </TableCell>
                  ))}
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
        <div className="mt-4">
          <Pagination
            page={page}
            onChange={setPage}
            totalCount={totalCount}
            pageSize={pageSize}
            pageSizeOptions={PAGE_SIZE_OPTIONS}
            onPageSizeChange={setPageSize}
          />
        </div>
      </>
    );
  };

  return (
    <main className="p-4 md:p-6">
      <PageHeader
        title={t("PLATFORM_ADMIN.ALL_TENANTS")}
        description={t("PLATFORM_ADMIN.TENANT_COUNT", { count: totalCount })}
      />
      <Card className="mt-4">
        <CardHeader>
          <div className="flex flex-col gap-3 md:flex-row md:items-center">
            <div className="relative md:w-80">
              <Search className="absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-medium-emphasis" />
              <Input
                className="pl-9"
                value={searchText}
                onChange={(event) => setSearchText(event.target.value)}
                placeholder={t("PLATFORM_ADMIN.SEARCH_BY_NAME_OR_ID")}
                aria-label={t("PLATFORM_ADMIN.SEARCH_BY_NAME_OR_ID")}
                maxLength={100}
              />
            </div>
            <Input
              className="md:w-48"
              value={environmentText}
              onChange={(event) => setEnvironmentText(event.target.value)}
              placeholder={t("PLATFORM_ADMIN.ENVIRONMENT")}
              aria-label={t("PLATFORM_ADMIN.ENVIRONMENT")}
              maxLength={50}
            />
            <Select value={status} onValueChange={(value) => setStatus(value as StatusFilter)}>
              <SelectTrigger className="md:w-40" aria-label={t("PLATFORM_ADMIN.STATUS")}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={STATUS_ALL}>{t("PLATFORM_ADMIN.ALL_STATUSES")}</SelectItem>
                <SelectItem value={STATUS_ACTIVE}>{t("PLATFORM_ADMIN.ACTIVE")}</SelectItem>
                <SelectItem value={STATUS_DISABLED}>{t("PLATFORM_ADMIN.DISABLED")}</SelectItem>
              </SelectContent>
            </Select>
          </div>
        </CardHeader>
        <CardContent>{renderBody()}</CardContent>
      </Card>
      <Dialog
        open={renewTarget !== null}
        onOpenChange={(open) => {
          if (!open && !renewCertificate.isPending) setRenewTarget(null);
        }}
      >
        {renewTarget && (
          <ConfirmationModal
            onCancel={() => setRenewTarget(null)}
            onConfirm={() => void onConfirmRenew()}
            data={{
              dialogTitle: t("PLATFORM_ADMIN.RENEW_CERTIFICATE_OF", {
                name: renewTarget.name || renewTarget.tenantId,
              }),
              dialogSubtitle: t("PLATFORM_ADMIN.RENEW_CERTIFICATE_DESCRIPTION"),
              confirmButton: t("PLATFORM_ADMIN.RENEW_CERTIFICATE"),
            }}
            notice={
              <Banner variant="warning" compact={false}>
                <p>{t("PLATFORM_ADMIN.RENEW_CERTIFICATE_WARNING")}</p>
                {renewTarget.isRootTenant && (
                  <p className="mt-2 font-semibold">
                    {t("PLATFORM_ADMIN.RENEW_ROOT_CERTIFICATE_WARNING")}
                  </p>
                )}
              </Banner>
            }
            buttonState={{ confirm: { disable: renewCertificate.isPending } }}
          />
        )}
      </Dialog>
    </main>
  );
}
