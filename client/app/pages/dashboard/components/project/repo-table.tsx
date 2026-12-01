import {
  useDashboardTranslations,
  type DashboardTranslate,
} from "@/pages/dashboard/use-dashboard-translations";
import { Button } from "@/layouts/project-overview/project-button";
import { cn } from "@/lib/utils";
import type { IEnvRepository } from "@seliseblocks/genesis-os/models";
import type { IDomain } from "@/models/project.model";
import { formatFullDate } from "@seliseblocks/genesis-os/utils";
import {
  createColumnHelper,
  flexRender,
  getCoreRowModel,
  getPaginationRowModel,
  useReactTable,
} from "@tanstack/react-table";
import { CalendarDays, ExternalLink, GitBranch, Pencil, Plus } from "lucide-react";
import { useLayoutEffect, useMemo, useState } from "react";
import {
  DashboardTablePagination,
  DashboardTableSearch,
  DashboardTableSection,
} from "../dashboard-table-section";
import { DASHBOARD_TABLE_PAGE_SIZE } from "../dashboard.constant";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { SetCustomDomainDialog } from "../custom-domain/dialog";

// ─── Column helper ────────────────────────────────────────────────────────────

const columnHelper = createColumnHelper<IEnvRepository>();

const RepositoryName = ({ repo }: { repo: IEnvRepository }) => {
  let href: string | undefined;
  try {
    const url = new URL(repo.repoUrl);
    if (["https:", "http:"].includes(url.protocol)) href = url.href;
  } catch {
    /* Repositories without a valid web URL remain readable. */
  }

  return href ? (
    <a
      href={href}
      target="_blank"
      rel="noopener noreferrer"
      title={repo.repoUrl}
      className="max-w-80 truncate rounded-sm text-[13px] font-semibold text-primary underline-offset-4 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
    >
      {repo.repoName}
    </a>
  ) : (
    <span
      className="max-w-80 truncate text-[13px] font-semibold text-high-emphasis"
      title={repo.repoName}
    >
      {repo.repoName}
    </span>
  );
};

const DeploymentDomain = ({ value }: { value: string }) => {
  const { t } = useDashboardTranslations();
  if (!value)
    return <span className="text-xs text-muted-foreground">{t("CONSOLE.NOT_CONFIGURED")}</span>;
  let href: string | undefined;
  try {
    const url = new URL(value.includes("://") ? value : `https://${value}`);
    if (["https:", "http:"].includes(url.protocol)) href = url.href;
  } catch {
    /* Invalid domains remain readable without a link. */
  }
  return href ? (
    <a
      href={href}
      target="_blank"
      rel="noopener noreferrer"
      className="group/link inline-flex max-w-64 items-center gap-1.5 rounded-sm text-[13px] text-muted-foreground transition-colors hover:text-primary focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
    >
      <span className="truncate" title={value}>
        {value}
      </span>
      <ExternalLink
        className="h-3 w-3 shrink-0 opacity-50 group-hover/link:opacity-100"
        aria-hidden="true"
      />
    </a>
  ) : (
    <span className="break-all text-[13px] text-muted-foreground">{value}</span>
  );
};

const buildColumns = (
  t: DashboardTranslate,
  language: string,
  onSet: (repo: IEnvRepository) => void,
) => [
  columnHelper.accessor("repoName", {
    header: t("CONSOLE.REPOSITORY"),
    cell: (info) => (
      <div className="flex min-w-0 items-center gap-3">
        <span className="flex h-8 w-8 shrink-0 items-center justify-center rounded-sm bg-primary/[0.08] text-primary">
          <GitBranch className="h-4 w-4" strokeWidth={1.7} aria-hidden="true" />
        </span>
        <RepositoryName repo={info.row.original} />
      </div>
    ),
  }),
  columnHelper.accessor("defaultDeploymentUrl", {
    header: t("REPO_TABLE.DEPLOYMENT_DOMAIN"),
    cell: (info) => <DeploymentDomain value={info.getValue()} />,
  }),
  columnHelper.accessor("customDeploymentUrl", {
    header: t("REPO_TABLE.CUSTOM_DOMAIN"),
    cell: ({ row }) => {
      const repo = row.original;
      return repo.customDeploymentUrl ? (
        <DeploymentDomain value={repo.customDeploymentUrl} />
      ) : (
        <Button
          variant="ghost"
          size="xxs"
          className="gap-1 rounded-sm border border-dashed border-border px-2.5 text-xs text-muted-foreground hover:bg-surface-warm hover:text-primary"
          onClick={() => onSet(repo)}
        >
          <Plus className="h-3 w-3" aria-hidden="true" />
          {t("REPO_TABLE.SET")}{" "}
        </Button>
      );
    },
  }),
  columnHelper.display({
    id: "lastDeploymentDate",
    header: t("CONSOLE.LAST_DEPLOYED"),
    cell: ({ row }) => {
      const repo = row.original;
      const isDefaultDate = repo.lastDeploymentDate === "0001-01-01T00:00:00";
      return (
        <div className="flex items-center gap-2 whitespace-nowrap text-xs text-muted-foreground">
          <CalendarDays className="h-3.5 w-3.5 shrink-0 opacity-60" aria-hidden="true" />
          {!repo.lastDeploymentDate || isDefaultDate
            ? t("REPO_TABLE.NOT_DEPLOYED")
            : language === "en"
              ? formatFullDate(new Date(repo.lastDeploymentDate))
              : new Date(repo.lastDeploymentDate).toLocaleString(language)}
        </div>
      );
    },
  }),
  columnHelper.display({
    id: "actions",
    header: () => <span className="sr-only">{t("common:ACTIONS")}</span>,
    cell: ({ row }) => {
      const repo = row.original;
      const hasCustomDomain = !!repo.customDeploymentUrl;
      const tooltipText = hasCustomDomain
        ? t("REPO_TABLE.EDIT_CUSTOM_DOMAIN")
        : t("REPO_TABLE.SET_A_CUSTOM_DOMAIN_FIRST");
      return (
        <div className="flex items-center justify-end gap-1">
          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                variant="ghost"
                size="icon"
                aria-label={t("REPO_TABLE.EDIT_CUSTOM_DOMAIN")}
                disabled={!hasCustomDomain}
                onClick={() => onSet(repo)}
                className="h-8 w-8 rounded-sm hover:bg-surface-warm disabled:cursor-not-allowed disabled:opacity-30"
              >
                <Pencil className="h-4 w-4 text-muted-foreground" />
              </Button>
            </TooltipTrigger>
            <TooltipContent>{tooltipText}</TooltipContent>
          </Tooltip>
        </div>
      );
    },
  }),
];

// ─── Component ────────────────────────────────────────────────────────────────

interface ProjectRepoTableProps {
  data: IEnvRepository[];
  domains: IDomain[];
  projectKey: string;
  projectEnv: string;
  /** Page index is owned by the parent: this table is unmounted and remounted on every
   *  background refetch (see repo-list.tsx), which would destroy state held here. */
  page: number;
  onPageChange: (pageIndex: number) => void;
  search: string;
  onSearchChange: (value: string) => void;
}

export const ProjectRepoTable = ({
  data,
  domains,
  projectKey,
  projectEnv,
  page,
  onPageChange,
  search,
  onSearchChange,
}: ProjectRepoTableProps) => {
  const { t, language } = useDashboardTranslations();
  // ── Set custom domain dialog ────────────────────────────────────────────────
  const [setTarget, setSetTarget] = useState<IEnvRepository | null>(null);
  const [setDialogOpen, setSetDialogOpen] = useState(false);

  const handleSet = (repo: IEnvRepository) => {
    setSetTarget(repo);
    setSetDialogOpen(true);
  };

  // ── Table ──────────────────────────────────────────────────────────────────
  const columns = buildColumns(t, language, handleSet);
  const filteredData = useMemo(() => {
    const normalizedSearch = search.toLowerCase();
    return data.filter((repo) => repo.repoName.toLowerCase().includes(normalizedSearch));
  }, [data, search]);
  const table = useReactTable({
    data: filteredData,
    columns,
    getCoreRowModel: getCoreRowModel(),
    getPaginationRowModel: getPaginationRowModel(),
    // See `autoResetPageIndex` in domain-table.tsx: the queued reset would override the
    // clamp below.
    autoResetPageIndex: false,
    state: { pagination: { pageIndex: page, pageSize: DASHBOARD_TABLE_PAGE_SIZE } },
    onPaginationChange: (updater) => {
      const next =
        typeof updater === "function"
          ? updater({ pageIndex: page, pageSize: DASHBOARD_TABLE_PAGE_SIZE })
          : updater;
      onPageChange(next.pageIndex);
    },
  });

  const lastPageIndex = Math.max(0, table.getPageCount() - 1);

  // Clamp a now-out-of-range page back to the last one that exists, before paint.
  // Routed through the table (not straight to onPageChange) so every page change
  // takes the same path out through onPaginationChange.
  useLayoutEffect(() => {
    if (page > lastPageIndex) table.setPageIndex(lastPageIndex);
  }, [page, lastPageIndex, table]);

  return (
    <>
      {/* Set custom domain dialog — one instance, target swaps per row */}
      <SetCustomDomainDialog
        open={setDialogOpen}
        onOpenChange={(open) => {
          setSetDialogOpen(open);
          if (!open) setSetTarget(null);
        }}
        repo={setTarget}
        domains={domains}
        projectKey={projectKey}
        projectEnv={projectEnv}
      />

      <DashboardTableSection
        title={t("REPO_LIST.REPOSITORIES")}
        description={t("REPO_LIST.REPOSITORIES_DEPLOYED_FOR_THIS")}
        tools={
          data.length > 0 && (
            <DashboardTableSearch
              value={search}
              onChange={onSearchChange}
              placeholder={t("REPO_TABLE.SEARCH_REPOSITORIES")}
            />
          )
        }
      >
        {/* Table */}
        <div className="relative w-full overflow-x-auto">
          <table
            data-dashboard-table=""
            aria-label={t("REPO_LIST.REPOSITORIES")}
            className="w-full min-w-[800px] border-collapse text-sm"
          >
            <thead className="border-b border-border-default">
              {table.getHeaderGroups().map((headerGroup) => (
                <tr key={headerGroup.id}>
                  {headerGroup.headers.map((header) => (
                    <th
                      key={header.id}
                      scope="col"
                      className={cn(
                        "h-10 px-5 text-left text-[11px] font-semibold uppercase tracking-[0.08em] text-primary",
                        header.id === "customDeploymentUrl" && "text-center",
                        header.id === "actions" && "w-20 text-right",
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
                    <GitBranch
                      className="mx-auto mb-3 h-6 w-6 text-muted-foreground/50"
                      strokeWidth={1.5}
                      aria-hidden="true"
                    />
                    {data.length === 0
                      ? t("REPO_TABLE.NO_REPOSITORIES_FOUND_FOR_THIS")
                      : t("REPO_TABLE.NO_REPOSITORIES_MATCH_YOUR_SEARCH")}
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
                          cell.column.id === "customDeploymentUrl" && "text-center",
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

        {/* Pagination — same component and same rules as the Domains section. */}
        <DashboardTablePagination
          label={t("REPO_LIST.REPOSITORIES")}
          page={page}
          totalCount={filteredData.length}
          onPageChange={(nextPageIndex) => table.setPageIndex(nextPageIndex)}
        />
      </DashboardTableSection>
    </>
  );
};
