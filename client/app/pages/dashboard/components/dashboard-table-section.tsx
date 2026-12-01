import type { ReactNode } from "react";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { SearchInput } from "@/layouts/project-overview/project-search";
import { Pagination } from "@/layouts/project-overview/project-pagination";
import { DASHBOARD_TABLE_PAGE_SIZE } from "./dashboard.constant";
import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import { OverviewSection } from "./overview/overview-section";

export function DashboardTableSection({
  title,
  description,
  tools,
  children,
}: {
  title: string;
  description: string;
  tools?: ReactNode;
  children: ReactNode;
}) {
  // The console's section pattern: heading, description and tools above a solid card.
  return (
    <OverviewSection title={title} description={description} tools={tools}>
      {children}
    </OverviewSection>
  );
}

/** Placeholder rows for a section's table body: an icon, a name, and a trailing value. */
export function DashboardTableSkeleton({ label, rows = 5 }: { label: string; rows?: number }) {
  return (
    <div aria-label={label}>
      {Array.from({ length: rows }).map((_item, index) => (
        <div
          key={index}
          className="flex items-center gap-4 border-b border-border/50 px-5 py-4 last:border-0"
        >
          <Skeleton className="h-8 w-8 shrink-0 rounded-sm" />
          <Skeleton className="h-4 w-1/4" />
          <Skeleton className="ml-auto h-4 w-1/3" />
        </div>
      ))}
    </div>
  );
}

export function DashboardTableSearch({
  value,
  onChange,
  placeholder,
}: {
  value: string;
  onChange: (value: string) => void;
  placeholder: string;
}) {
  return (
    <SearchInput
      value={value}
      onChange={onChange}
      placeholder={placeholder}
      type="search"
      debounceMs={0}
      containerClassName="sm:w-64"
      className="w-full [&::-webkit-search-cancel-button]:appearance-none"
    />
  );
}

export function DashboardTablePagination({
  label,
  page,
  totalCount,
  onPageChange,
}: {
  label: string;
  page: number;
  totalCount: number;
  onPageChange: (page: number) => void;
}) {
  const { t } = useDashboardTranslations();
  if (totalCount === 0) return null;
  return (
    <nav
      aria-label={t("CONSOLE.PAGINATION", { label })}
      className="flex flex-wrap items-center justify-between gap-3 border-t border-border/60 px-5 py-3"
    >
      <p className="text-xs tabular-nums text-muted-foreground">
        {t("CONSOLE.SHOWING", {
          start: page * DASHBOARD_TABLE_PAGE_SIZE + 1,
          end: Math.min((page + 1) * DASHBOARD_TABLE_PAGE_SIZE, totalCount),
          total: totalCount,
        })}
      </p>
      <Pagination
        compact
        page={page}
        pageSize={DASHBOARD_TABLE_PAGE_SIZE}
        totalCount={totalCount}
        onChange={onPageChange}
      />
    </nav>
  );
}
