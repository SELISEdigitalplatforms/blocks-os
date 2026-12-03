import { FilterControls } from "@/components/filter-toolbar";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { useGetAssignableRoles } from "@blocks-idp/iam/hooks/use-roles";
import { Lock } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useMemo, useState } from "react";
import { GrantHint } from "@blocks-idp/iam/components/grant-hint";

export type BulkRolesMode = "add" | "remove";

export type BulkRolesDialogProps = {
  open: boolean;
  mode: BulkRolesMode;
  projectKey: string;
  /**
   * The organization the delta will be written into. Also what the role list is
   * scoped to -- roles live under an organization key, so listing another one's
   * would offer slugs that do not exist where they are about to be written.
   */
  organizationId: string;
  /** Shown in the locked field; never editable here (see the field's own note). */
  organizationLabel: string;
  selectedCount: number;
  /**
   * Roles held in the target organization by at least one selected user, with how
   * many hold each. `null` means the held set is not computable -- which is exactly
   * the all-matching case, where the client holds one page of a much larger set.
   */
  heldRoleCounts: Record<string, number> | null;
  isBusy: boolean;
  onOpenChange: (open: boolean) => void;
  onContinue: (roleSlugs: string[]) => void;
};

const PAGE_SIZE = 10;

/**
 * Pick the roles for a bulk add or a bulk remove.
 *
 * One component with a `mode` rather than two files: the two differ only in where
 * the role list comes from, the per-row caption and the copy. Keeping them together
 * is what guarantees the locked organization field, the search, the pagination and
 * the footer stay identical -- the places where a drifting copy would quietly change
 * what the operator thinks they are about to do.
 *
 * There is deliberately **no role cap** anywhere in here. None exists server-side,
 * and the single-user Assign Role dialog's own 5-role guard is that component's
 * behaviour, not a rule about roles.
 */
export const BulkRolesDialog = ({
  open,
  mode,
  projectKey,
  organizationId,
  organizationLabel,
  selectedCount,
  heldRoleCounts,
  isBusy,
  onOpenChange,
  onContinue,
}: BulkRolesDialogProps) => {
  const { t } = useT("os.idp.users");
  const [selectedSlugs, setSelectedSlugs] = useState<string[]>([]);
  const [page, setPage] = useState(0);
  const [search, setSearch] = useState("");

  // No reset logic here on purpose: the page mounts this dialog only while it is
  // open, so every open starts from fresh state. A cancelled draft therefore cannot
  // leak into the next action -- including a switch straight from Add to Remove,
  // where a carried-over tick would mean the opposite of what it did a moment ago.

  const heldSlugs = useMemo(
    () => (heldRoleCounts ? Object.keys(heldRoleCounts) : null),
    [heldRoleCounts],
  );

  /**
   * In remove mode with a known held set we ask for exactly those slugs in one
   * page, so the list is the held set itself rather than a general page of roles
   * filtered down to whatever happened to land on it. Everywhere else the list is
   * the ordinary searchable, paginated role list.
   */
  const isHeldScoped = mode === "remove" && heldSlugs !== null;

  const { data, isLoading } = useGetAssignableRoles(
    isHeldScoped
      ? {
          page: 0,
          pageSize: Math.max(heldSlugs.length, 1),
          projectKey,
          organizationId,
          sort: { property: "Name", isDescending: false },
          filter: { slugs: heldSlugs },
        }
      : {
          page,
          pageSize: PAGE_SIZE,
          projectKey,
          organizationId,
          sort: { property: "Name", isDescending: false },
          filter: { search },
        },
    { enabled: open && !(isHeldScoped && heldSlugs.length === 0) },
  );

  const roles = useMemo(() => data?.data ?? [], [data?.data]);
  const totalCount = data?.totalCount ?? 0;

  const isRemove = mode === "remove";
  const title = isRemove ? t("BULK_ROLES_DIALOG.TITLE_REMOVE") : t("BULK_ROLES_DIALOG.TITLE_ADD");
  const subtitle = isRemove
    ? t("BULK_ROLES_DIALOG.SUBTITLE_REMOVE", { count: selectedCount })
    : t("BULK_ROLES_DIALOG.SUBTITLE_ADD", { count: selectedCount });

  const toggle = (slug: string, checked: boolean) =>
    setSelectedSlugs((current) =>
      checked ? [...current, slug] : current.filter((value) => value !== slug),
    );

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle className="text-left">{title}</DialogTitle>
          <DialogDescription className="text-left">{subtitle}</DialogDescription>
        </DialogHeader>
        {mode !== "remove" && <GrantHint kind="roles" />}

        {/* Read-only by design: the organization comes from the page filter, which is
            also what made the selection possible. Offering a choice here would let
            the operator write into an organization the matched users may not be in. */}
        <div
          data-testid="bulk-roles-organization"
          className="rounded-lg border bg-muted/40 px-3 py-2.5"
        >
          <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">
            {t("BULK_ROLES_DIALOG.ORGANIZATION")}
          </p>
          <p className="mt-1 flex min-w-0 flex-wrap items-center gap-1.5 text-sm font-semibold text-high-emphasis">
            <Lock className="h-3.5 w-3.5 shrink-0 text-muted-foreground" aria-hidden />
            <span className="min-w-0 wrap-break-word">{organizationLabel}</span>
            <span className="font-normal text-muted-foreground">
              {t("BULK_ROLES_DIALOG.FROM_PAGE_FILTER")}
            </span>
          </p>
          <p className="mt-1 text-xs text-muted-foreground">
            {t("BULK_ROLES_DIALOG.OTHER_ORGANIZATIONS_UNTOUCHED")}
          </p>
        </div>

        {!isHeldScoped && (
          <FilterControls.SearchInput
            value={search}
            onChange={(value) => {
              setSearch(value);
              setPage(0);
            }}
            className="h-fit w-full py-3"
            placeholder={t("BULK_ROLES_DIALOG.SEARCH_ROLES")}
          />
        )}

        <Card>
          <CardContent>
            <div className="grid grid-cols-1 sm:grid-cols-2">
              {isLoading &&
                Array.from({ length: PAGE_SIZE }).map((_, index) => (
                  <div key={index} className="flex animate-pulse items-center space-x-2 py-2">
                    <div className="h-4 w-4 rounded bg-gray-200" />
                    <div className="h-4 w-24 rounded bg-gray-200" />
                  </div>
                ))}
              {!isLoading &&
                (roles.length > 0 ? (
                  roles.map((role) => {
                    const heldCount = heldRoleCounts?.[role.slug];

                    return (
                      <div key={role.itemId} className="col-span-1 flex items-center py-2">
                        <Checkbox
                          id={`bulk-role-${role.slug}`}
                          checked={selectedSlugs.includes(role.slug)}
                          onCheckedChange={(value) => toggle(role.slug, !!value)}
                        />
                        <label
                          htmlFor={`bulk-role-${role.slug}`}
                          className="ml-2 flex cursor-pointer flex-col"
                        >
                          <span className="max-w-[180px] truncate" title={role.name}>
                            {role.name}
                          </span>
                          <span
                            className="max-w-[180px] truncate text-sm text-muted-foreground"
                            title={role.slug}
                          >
                            {isRemove && heldCount !== undefined
                              ? t("BULK_ROLES_DIALOG.HELD_BY_SELECTED", {
                                  // `count` drives the plural form of "selected user(s)".
                                  count: selectedCount,
                                  held: heldCount,
                                })
                              : role.slug}
                          </span>
                        </label>
                      </div>
                    );
                  })
                ) : (
                  <div className="col-span-full flex h-24 items-center justify-center text-sm text-muted-foreground">
                    {t("BULK_ROLES_DIALOG.NO_ROLES_FOUND")}
                  </div>
                ))}
            </div>
          </CardContent>
        </Card>

        {/* The honest version of a number we cannot compute: with every matching user
            selected, only this page's records are loaded, so "held by N" would be a
            count of the wrong population. The preview step reports the real one. */}
        {isRemove && heldRoleCounts === null && (
          <p data-testid="bulk-roles-counts-unavailable" className="text-xs text-muted-foreground">
            {t("BULK_ROLES_DIALOG.COUNTS_UNAVAILABLE")}
          </p>
        )}

        {!isLoading && !isHeldScoped && totalCount > PAGE_SIZE && (
          <div className="flex items-center md:justify-end">
            <Pagination
              page={page}
              onChange={setPage}
              totalCount={totalCount}
              pageSize={PAGE_SIZE}
            />
          </div>
        )}

        <DialogFooter>
          <Button
            type="button"
            variant="outline"
            size="default"
            disabled={isBusy}
            onClick={() => onOpenChange(false)}
          >
            {t("common:CANCEL")}
          </Button>
          <Button
            type="button"
            size="default"
            data-testid="bulk-roles-continue"
            disabled={isBusy || selectedSlugs.length === 0}
            onClick={() => onContinue(selectedSlugs)}
          >
            {isBusy ? t("BULK_ROLES_DIALOG.CHECKING") : t("common:CONTINUE")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
