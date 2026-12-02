import { useEffect, useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { useDebounce } from "@seliseblocks/genesis-os/hooks";
import { Building2, Search } from "lucide-react";
import { ColumnDef, flexRender, getCoreRowModel, useReactTable } from "@tanstack/react-table";
import { PageHeader } from "@/components/page-header/page-header";
import { Badge } from "@/components/ui-kits/badge/badge";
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
import { formatDate } from "@/lib/utils";
import { IPlatformTenant } from "@/pages/platform-admin/platform-admin.service";
import { usePlatformTenants } from "@/pages/platform-admin/use-platform-admin";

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

function ColumnTitle({ label }: Readonly<{ label: string }>) {
  return <span className="font-bold text-medium-emphasis">{label}</span>;
}

/** Every tenant of the platform, newest first, for the platform admin. */
export function PlatformTenantsPage() {
  const { t } = useT(I18N_MODULE);
  const [page, setPage] = useState(0);
  const [pageSize, setPageSize] = useState(PAGE_SIZE_OPTIONS[0]);
  const [searchText, setSearchText] = useState("");
  const [environmentText, setEnvironmentText] = useState("");
  const [status, setStatus] = useState<StatusFilter>(STATUS_ALL);
  const search = useDebounce(searchText, 400);
  const environment = useDebounce(environmentText, 400);

  // A new filter starts from the first page; the old page number may not exist for it.
  useEffect(() => {
    setPage(0);
  }, [search, environment, status, pageSize]);

  const { data, isLoading, isFetching, isError } = usePlatformTenants({
    page,
    pageSize,
    search,
    environment,
    isDisabled: toIsDisabled(status),
  });

  const tenants = useMemo(() => data?.tenants ?? [], [data?.tenants]);
  const totalCount = data?.totalCount ?? 0;

  const columns = useMemo<ColumnDef<IPlatformTenant>[]>(
    () => [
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
        header: () => <ColumnTitle label={t("PLATFORM_ADMIN.CREATED")} />,
        cell: ({ row }) => (
          <div className="truncate">{formatCreated(row.original.createdDate)}</div>
        ),
      },
    ],
    [t],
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
    </main>
  );
}
