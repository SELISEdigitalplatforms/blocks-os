import { CopyToClipboardButton } from "@/components/copy-to-clipboard-button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { User } from "@blocks-idp/iam/models/user";
import { useUserManageability } from "@blocks-idp/iam/hooks/use-user-manageability";
import { getCannotManageUserTooltip, getOwnRolesTooltip } from "@blocks-idp/iam/utils/grant-scope";
import { useNavigate } from "react-router";
import { useT } from "@seliseblocks/genesis-os";
import { useUsersSortQueryParams } from "./users-filter-toolbar";
import { FilterControls } from "@/components/filter-toolbar";
import { useScopedPath } from "@seliseblocks/genesis-os/hooks";
import { checkValidDate, formatDate, parseDateString } from "@/lib/utils";
import { getUserDisplayName, getUserInitials } from "@blocks-idp/iam/utils/user-display-name";
import { ChevronRight, Users as UsersIcon } from "lucide-react";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { cn } from "@/lib/utils";
import {
  USER_ACCOUNT_STATE_META,
  resolveUserAccountState,
} from "@blocks-idp/iam/utils/user-account-state";

type UserTableProps = {
  users: User[];
  isLoading: boolean;
  /** When off, every prop below is ignored and the table behaves exactly as before. */
  selectionMode?: boolean;
  selectedUserIds?: Set<string>;
  onToggleUser?: (itemId: string, checked: boolean) => void;
  onToggleAllOnPage?: (checked: boolean) => void;
};

// One template shared by the header and every row, so the columns line up without
// either knowing why the other shifted. The leading 48px column is the selection
// checkbox; it is always there (empty outside selection mode) so entering selection
// does not reflow the table. The trailing 52px column is the row's open-details
// chevron. Name and email share the identity column, as one stacked cell.
const GRID_COLUMNS =
  "md:grid-cols-[48px_minmax(220px,2.4fr)_minmax(110px,1fr)_minmax(110px,1fr)_minmax(130px,1fr)_52px]";
// Outside selection the checkbox column collapses, so the names line up under the search box
// as the notification table's first column does.
const GRID_COLUMNS_NO_SELECTION =
  "md:grid-cols-[0px_minmax(220px,2.4fr)_minmax(110px,1fr)_minmax(110px,1fr)_minmax(130px,1fr)_52px]";

// Radix renders the same tick for "mixed" as for "checked", which would read as
// "everything is selected" when only some rows are. The tick is hidden in that state
// and replaced with a dash drawn on the box itself, so no new primitive is needed.
const CHECKBOX_BOX =
  "h-[18px] w-[18px] rounded-[4px] border-[1.5px] data-[state=unchecked]:border-border-default data-[state=checked]:border-primary data-[state=checked]:bg-primary";
const INDETERMINATE_BOX =
  "relative data-[state=indeterminate]:border-primary data-[state=indeterminate]:bg-primary data-[state=indeterminate]:text-primary-foreground [&[data-state=indeterminate]_svg]:hidden after:absolute after:left-1/2 after:top-1/2 after:hidden after:h-[2px] after:w-2 after:-translate-x-1/2 after:-translate-y-1/2 after:rounded-full after:bg-current data-[state=indeterminate]:after:block";

/** Dot + ink label, the artboard's status treatment. The ink carries the meaning; the dot is decoration. */
const STATUS_INK: Record<
  (typeof USER_ACCOUNT_STATE_META)[keyof typeof USER_ACCOUNT_STATE_META]["variant"],
  string
> = {
  success: "text-success-ink",
  warning: "text-warn-ink",
  error: "text-danger-ink",
  secondary: "text-muted-foreground",
};

const StatusDot = ({ label, ink }: { label: string; ink: string }) => (
  <span
    className={cn(
      "inline-flex items-center gap-[7px] whitespace-nowrap text-xs font-semibold",
      ink,
    )}
  >
    <span aria-hidden className="h-[7px] w-[7px] shrink-0 rounded-full bg-current" />
    {label}
  </span>
);

const getSelectionBlockedReason = (isSelf: boolean, canManage: boolean): string | undefined => {
  if (isSelf) return getOwnRolesTooltip();
  return canManage ? undefined : getCannotManageUserTooltip();
};

const LoadingSkelton = () => (
  <div className="flex flex-col divide-y divide-border">
    {Array.from({ length: 8 }).map((_, index) => (
      <div key={index} className="flex min-h-[60px] items-center gap-3 px-4 py-3">
        <Skeleton className="h-8 w-8 shrink-0 rounded-full" />
        <Skeleton className="h-8 w-full rounded-lg" />
      </div>
    ))}
  </div>
);

export const UsersTable = ({
  users,
  isLoading,
  selectionMode = false,
  selectedUserIds,
  onToggleUser,
  onToggleAllOnPage,
}: UserTableProps) => {
  const { t } = useT("os.idp.users");
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { sortQueryParams, setSortQueryParams } = useUsersSortQueryParams();
  const { isSelf, canManage } = useUserManageability();

  const handleRowClick = (itemId: string) => {
    // Navigating mid-selection would throw away what the operator has ticked, so
    // while selecting the row is inert and only its checkbox responds.
    if (selectionMode) return;
    navigate(scoped(`iam/user-detail/${itemId}`));
  };

  const selectedCountOnPage = selectionMode
    ? users.filter((user) => selectedUserIds?.has(user.itemId)).length
    : 0;
  const headerChecked: boolean | "indeterminate" =
    selectedCountOnPage === 0
      ? false
      : selectedCountOnPage === users.length
        ? true
        : "indeterminate";

  if (isLoading) return <LoadingSkelton />;

  if (!users.length) {
    return (
      <div className="flex min-h-[420px] flex-col items-center justify-center gap-3 py-16 text-center text-sm text-muted-foreground">
        <UsersIcon className="h-6 w-6" aria-hidden />
        {t("USERS_TABLE.NO_USERS_FOUND")}
      </div>
    );
  }

  return (
    // Wide tables scroll inside the card; the page itself never scrolls sideways.
    // Below md the rows stack instead, so there is nothing to scroll.
    <div className="overflow-x-auto">
      <div className="flex flex-col text-[13px] md:min-w-[860px]">
        <div
          data-grid-header=""
          className={cn(
            "hidden min-h-10 items-center border-b border-border text-[11px] font-semibold uppercase tracking-[0.08em] text-primary md:grid",
            selectionMode ? GRID_COLUMNS : GRID_COLUMNS_NO_SELECTION,
          )}
        >
          <div className="grid place-items-center">
            {selectionMode && (
              <Checkbox
                aria-label={t("USERS_TABLE.SELECT_ALL_ON_PAGE")}
                data-testid="users-select-all-on-page"
                className={cn(CHECKBOX_BOX, INDETERMINATE_BOX)}
                checked={headerChecked}
                onCheckedChange={(value) => onToggleAllOnPage?.(value === true)}
              />
            )}
          </div>
          {/* Name and email share one cell, so both sorts live in its header. */}
          <div className={cn("flex min-w-0 items-center gap-5 px-3", !selectionMode && "pl-0")}>
            <FilterControls.SortHeader
              id="FirstName"
              label={t("USERS_TABLE.COLUMN_NAME")}
              value={sortQueryParams}
              onChange={setSortQueryParams}
            />
            <FilterControls.SortHeader
              id="Email"
              label={t("USERS_TABLE.COLUMN_EMAIL")}
              value={sortQueryParams}
              onChange={setSortQueryParams}
            />
          </div>
          <div className="min-w-0 px-3">
            <FilterControls.SortHeader
              id="CreatedDate"
              label={t("USERS_TABLE.COLUMN_CREATED_ON")}
              value={sortQueryParams}
              onChange={setSortQueryParams}
            />
          </div>
          <div className="min-w-0 px-3">
            <FilterControls.SortHeader
              id="LastLoggedInTime"
              label={t("USERS_TABLE.COLUMN_LAST_LOGIN")}
              value={sortQueryParams}
              onChange={setSortQueryParams}
            />
          </div>
          <div className="min-w-0 px-3">
            <FilterControls.SortHeader
              id="Active"
              label={t("USERS_TABLE.COLUMN_STATUS")}
              value={sortQueryParams}
              onChange={setSortQueryParams}
            />
          </div>
          <div aria-hidden />
        </div>

        {users.map((user) => {
          const fullName = getUserDisplayName(user);
          const hasLastLogin = checkValidDate(user.lastLoggedInTime);
          const hasCreated = checkValidDate(user.createdDate);
          const accountState = USER_ACCOUNT_STATE_META[resolveUserAccountState(user)];
          const isSelected = selectionMode && (selectedUserIds?.has(user.itemId) ?? false);
          const lastLogin = hasLastLogin
            ? formatDate(parseDateString(user.lastLoggedInTime))
            : t("USERS_TABLE.NEVER_LOGGED_IN");

          return (
            <div
              key={user.itemId}
              role="button"
              tabIndex={0}
              data-selected={isSelected || undefined}
              onClick={() => handleRowClick(user.itemId)}
              onKeyDown={(e) => {
                if (e.key === "Enter" || e.key === " ") handleRowClick(user.itemId);
              }}
              className={cn(
                "group flex items-center gap-3 border-b border-border px-4 py-3 outline-none transition-colors last:border-b-0 focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring md:grid md:min-h-[60px] md:gap-0 md:px-0 md:py-0",
                selectionMode ? "cursor-default" : "cursor-pointer hover:bg-primary/10",
                isSelected && "bg-primary/10",
                selectionMode ? GRID_COLUMNS : GRID_COLUMNS_NO_SELECTION,
              )}
            >
              <div
                className={cn(
                  "shrink-0 place-items-center md:grid",
                  selectionMode ? "grid" : "hidden",
                )}
                onClick={(event) => event.stopPropagation()}
                onKeyDown={(event) => event.stopPropagation()}
                role="presentation"
              >
                {selectionMode && (
                  <Checkbox
                    aria-label={t("USERS_TABLE.SELECT_USER", { name: fullName })}
                    data-testid={`users-select-${user.itemId}`}
                    className={CHECKBOX_BOX}
                    checked={selectedUserIds?.has(user.itemId) ?? false}
                    disabled={isSelf(user.itemId) || !canManage(user)}
                    title={getSelectionBlockedReason(isSelf(user.itemId), canManage(user))}
                    onCheckedChange={(value) => onToggleUser?.(user.itemId, value === true)}
                  />
                )}
              </div>

              {/* Identity: initials, name, and the email under it (copyable). */}
              <div
                className={cn(
                  "flex min-w-0 flex-1 items-center gap-[11px] md:px-3 md:py-2",
                  !selectionMode && "md:pl-0",
                )}
              >
                <div
                  aria-hidden
                  className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-primary/10 text-[11px] font-bold text-primary"
                >
                  {getUserInitials(user)}
                </div>
                <div className="flex min-w-0 flex-1 flex-col items-start leading-[1.35]">
                  <p
                    className={cn(
                      "max-w-full truncate font-semibold text-high-emphasis",
                      !selectionMode && "group-hover:text-primary",
                    )}
                  >
                    {fullName}
                  </p>
                  {/* The cell keeps its slot even without an email, so the grid
                      stays aligned with the header row. */}
                  <div className="min-h-[16px] max-w-full">
                    {user.email && (
                      <CopyToClipboardButton textToCopy={user.email} isHoverable>
                        <span className="truncate text-xs lowercase text-muted-foreground">
                          {user.email}
                        </span>
                      </CopyToClipboardButton>
                    )}
                  </div>
                  {/* Phone: last login sits under the identity, where the
                      desktop columns would be. */}
                  <span className="mt-0.5 text-xs text-muted-foreground md:hidden">
                    {t("USERS_TABLE.COLUMN_LAST_LOGIN")}: {lastLogin}
                  </span>
                </div>
              </div>

              <div className="hidden px-3 py-2 text-xs text-muted-foreground md:block">
                {hasCreated ? formatDate(parseDateString(user.createdDate)) : "-"}
              </div>

              <div className="hidden px-3 py-2 text-xs text-muted-foreground md:block">
                {lastLogin}
              </div>

              <div className="flex shrink-0 flex-col items-end gap-1 md:flex-row md:flex-wrap md:items-center md:gap-x-3 md:px-3 md:py-2">
                <StatusDot label={accountState.label} ink={STATUS_INK[accountState.variant]} />
                {user.isLockedOut === true && (
                  <StatusDot label={t("USERS_TABLE.LOCKED_OUT")} ink="text-danger-ink" />
                )}
              </div>

              {/* Decorative: the whole row is the control that opens the user. */}
              <div aria-hidden className="hidden place-items-center md:grid">
                {!selectionMode && (
                  <span className="grid h-8 w-8 place-items-center rounded-md text-muted-foreground transition-colors group-hover:bg-primary/10 group-hover:text-primary">
                    <ChevronRight className="h-4 w-4" />
                  </span>
                )}
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
};
