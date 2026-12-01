import { useT } from "@seliseblocks/genesis-os";
import { useEffect, useRef, useState } from "react";
import { relativeTimeFromNow } from "@/lib/ui-locale";
import { IOrganization } from "@blocks-idp/iam/models/organization";
import { Button } from "@/components/ui-kits/button/button";
import { Input } from "@/components/ui-kits/input/input";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { Building2, ListFilter, Search, X } from "lucide-react";
import { cn } from "@/lib/utils";

const AVATAR_PALETTES = [
  { bg: "bg-blue-500/10", text: "text-blue-600 dark:text-blue-400" },
  { bg: "bg-purple-500/10", text: "text-purple-600 dark:text-purple-400" },
  { bg: "bg-amber-500/10", text: "text-amber-600 dark:text-amber-400" },
  { bg: "bg-rose-500/10", text: "text-rose-600 dark:text-rose-400" },
  { bg: "bg-emerald-500/10", text: "text-emerald-600 dark:text-emerald-400" },
  { bg: "bg-cyan-500/10", text: "text-cyan-600 dark:text-cyan-400" },
];

const getAvatarPalette = (id: string) => {
  let hash = 0;
  for (let i = 0; i < id.length; i++) hash = (hash * 31 + id.charCodeAt(i)) >>> 0;
  return AVATAR_PALETTES[hash % AVATAR_PALETTES.length];
};

const formatUpdatedAgo = (value: string | undefined, language: string) => {
  if (!value) return undefined;
  try {
    return relativeTimeFromNow(new Date(value), language);
  } catch {
    return undefined;
  }
};

type StatusFilter = "active" | "disabled";

const ALL_STATUSES: StatusFilter[] = ["active", "disabled"];

// The list endpoint is only queried once the term is long enough (see
// normalizeSearchQueryText); below that the box looks like it is doing nothing,
// so say why.
const SEARCH_MIN_LENGTH = 3;
const SEARCH_HINT_ID = "organizations-search-hint";

// The scroll container fills whatever height the parent grid cell hands it
// (the grid is sized to `calc(100vh - --org-page-offset)` at lg+, so it tracks
// the real viewport instead of a fixed px value). `flex-1` plus the card's
// `h-full` is what makes the existing IntersectionObserver `onLoadMore` keep
// working with the page-size accumulating in the parent.
const SIDEBAR_LIST_HEIGHT = "flex-1";

type OrganizationsSidebarListProps = {
  organizations: IOrganization[];
  totalCount: number;
  selectedOrgId: string | null;
  onSelect: (org: IOrganization) => void;
  search: string;
  onSearchChange: (value: string) => void;
  isLoading: boolean;
  isLoadingMore: boolean;
  hasMore: boolean;
  onLoadMore: () => void;
};

export const OrganizationsSidebarList = ({
  organizations,
  totalCount,
  selectedOrgId,
  onSelect,
  search,
  onSearchChange,
  isLoading,
  isLoadingMore,
  hasMore,
  onLoadMore,
}: OrganizationsSidebarListProps) => {
  const { t, language } = useT("os.idp.organizations");
  const [localSearch, setLocalSearch] = useState(search);
  const [statusFilter, setStatusFilter] = useState<StatusFilter[]>(ALL_STATUSES);
  const debounceRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const sentinelRef = useRef<HTMLDivElement | null>(null);

  const handleSearchChange = (value: string) => {
    setLocalSearch(value);
    if (debounceRef.current) clearTimeout(debounceRef.current);
    debounceRef.current = setTimeout(() => onSearchChange(value), 300);
  };

  const handleClearSearch = () => {
    // Drop the keystroke still waiting on the debounce, otherwise it fires a
    // moment later and re-applies the term the user just cleared.
    if (debounceRef.current) clearTimeout(debounceRef.current);
    setLocalSearch("");
    onSearchChange("");
  };

  useEffect(() => {
    return () => {
      if (debounceRef.current) clearTimeout(debounceRef.current);
    };
  }, []);

  const toggleStatus = (status: StatusFilter) => {
    setStatusFilter((prev) =>
      prev.includes(status) ? prev.filter((item) => item !== status) : [...prev, status],
    );
  };

  useEffect(() => {
    const sentinel = sentinelRef.current;
    if (!sentinel) return;
    const observer = new IntersectionObserver(
      (entries) => {
        if (entries[0]?.isIntersecting && hasMore && !isLoadingMore) {
          onLoadMore();
        }
      },
      { rootMargin: "200px" },
    );
    observer.observe(sentinel);
    return () => observer.disconnect();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [hasMore, isLoadingMore]);

  const visibleOrgs = organizations.filter((org) =>
    statusFilter.includes(org.isDisabled ? "disabled" : "active"),
  );
  const isFiltered = statusFilter.length !== ALL_STATUSES.length;
  // Driven by the immediate value rather than the debounced prop, so the hint
  // tracks the keystroke instead of trailing it by 300ms.
  const trimmedSearchLength = localSearch.trim().length;
  const showSearchHint = trimmedSearchLength > 0 && trimmedSearchLength < SEARCH_MIN_LENGTH;

  return (
    <div className="flex h-full min-h-0 flex-col rounded-sm border bg-card">
      <div className="border-b p-3">
        <div className="flex items-center gap-2">
          <div className="relative flex-1">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              value={localSearch}
              onChange={(e) => handleSearchChange(e.target.value)}
              placeholder={t("ORGANIZATIONS_SIDEBAR_LIST.SEARCH_PLACEHOLDER")}
              className="pl-9 pr-8"
              aria-describedby={showSearchHint ? SEARCH_HINT_ID : undefined}
            />
            {localSearch && (
              <button
                onClick={handleClearSearch}
                aria-label={t("ORGANIZATIONS_SIDEBAR_LIST.CLEAR_SEARCH")}
                className="absolute right-2.5 top-1/2 -translate-y-1/2 rounded p-0.5 text-muted-foreground transition-colors hover:text-foreground"
              >
                <X className="h-3.5 w-3.5" />
              </button>
            )}
          </div>
          <Popover>
            <PopoverTrigger asChild>
              <Button
                variant="outline"
                size="icon"
                className={cn("shrink-0", isFiltered && "border-primary text-primary")}
                aria-label={t("ORGANIZATIONS_SIDEBAR_LIST.FILTER_ARIA")}
              >
                <ListFilter className="h-4 w-4" />
              </Button>
            </PopoverTrigger>
            <PopoverContent align="end" className="w-48 p-2">
              <p className="mb-1 px-1 text-xs font-semibold uppercase tracking-wide text-muted-foreground">
                {t("common:STATUS")}
              </p>
              {ALL_STATUSES.map((status) => (
                <label
                  key={status}
                  className="flex cursor-pointer items-center gap-2 rounded px-1 py-1.5 text-sm hover:bg-muted/50"
                >
                  <Checkbox
                    checked={statusFilter.includes(status)}
                    onCheckedChange={() => toggleStatus(status)}
                  />
                  <span className="capitalize">
                    {status === "active"
                      ? t("ORGANIZATIONS_SIDEBAR_LIST.STATUS_ACTIVE")
                      : t("common:DISABLED")}
                  </span>
                </label>
              ))}
            </PopoverContent>
          </Popover>
        </div>
        {/* role=status so the hint is announced when it appears, not only when
            the input happens to be re-read. */}
        {showSearchHint && (
          <p id={SEARCH_HINT_ID} role="status" className="mt-1.5 text-xs text-muted-foreground">
            {t("ORGANIZATIONS_SIDEBAR_LIST.SEARCH_HINT", { min: SEARCH_MIN_LENGTH })}
          </p>
        )}
      </div>

      <div className={cn("overflow-y-auto p-2", SIDEBAR_LIST_HEIGHT)}>
        {isLoading && (
          <div className="space-y-2 p-1">
            {Array.from({ length: 5 }).map((_, index) => (
              <Skeleton key={index} className="h-[62px] w-full rounded-md" />
            ))}
          </div>
        )}
        {!isLoading &&
          (visibleOrgs.length === 0 ? (
            <div className="flex h-40 flex-col items-center justify-center gap-2 text-center text-sm text-muted-foreground">
              <Building2 className="h-6 w-6" />
              {t("ORGANIZATIONS_SIDEBAR_LIST.EMPTY")}
            </div>
          ) : (
            <div className="space-y-1">
              {visibleOrgs.map((org) => {
                const palette = getAvatarPalette(org.itemId);
                const isSelected = org.itemId === selectedOrgId;
                const updatedLabel = formatUpdatedAgo(org.lastUpdatedDate, language);

                return (
                  <button
                    key={org.itemId}
                    type="button"
                    onClick={() => onSelect(org)}
                    aria-current={isSelected ? "true" : undefined}
                    // Selected like the sidebar's current page: a primary-tint fill, the name in
                    // primary. No left-border accent.
                    className={cn(
                      "group flex w-full items-center gap-3 rounded-sm px-2.5 py-2.5 text-left outline-none transition-colors focus-visible:ring-2 focus-visible:ring-ring",
                      isSelected ? "bg-primary/10 hover:bg-primary/15" : "hover:bg-surface-warm/60",
                    )}
                  >
                    <div
                      className={cn(
                        "flex h-9 w-9 shrink-0 items-center justify-center overflow-hidden rounded-sm",
                        palette.bg,
                        palette.text,
                      )}
                    >
                      {org.logoUrl ? (
                        <img
                          src={org.logoUrl}
                          alt={org.name}
                          className="h-full w-full object-cover"
                        />
                      ) : (
                        <Building2 className="h-4.5 w-4.5" />
                      )}
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className="flex min-w-0 items-center gap-1.5">
                        <span
                          className={cn(
                            "truncate text-[13px] font-semibold",
                            isSelected ? "text-primary" : "text-high-emphasis",
                          )}
                        >
                          {org.name}
                        </span>
                        {org.isDisabled && (
                          <Badge variant="error" className="shrink-0 px-1.5 py-0 text-[10px]">
                            {t("common:DISABLED")}
                          </Badge>
                        )}
                      </div>
                      <p className="mt-0.5 truncate text-xs text-muted-foreground">
                        {updatedLabel &&
                          t("ORGANIZATIONS_SIDEBAR_LIST.UPDATED_AGO", { time: updatedLabel })}
                      </p>
                    </div>
                  </button>
                );
              })}

              <div ref={sentinelRef} />
              {isLoadingMore && (
                <div className="space-y-2 p-1">
                  <Skeleton className="h-[62px] w-full rounded-md" />
                </div>
              )}
            </div>
          ))}
      </div>

      {!isLoading && (
        <div className="border-t px-3 py-2 text-xs text-muted-foreground">
          {t("ORGANIZATIONS_SIDEBAR_LIST.SHOWING", {
            shown: organizations.length,
            count: totalCount,
          })}
        </div>
      )}
    </div>
  );
};
