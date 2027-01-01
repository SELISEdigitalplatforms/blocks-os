import { useT } from "@seliseblocks/genesis-os";
import { useState } from "react";
import { CopyToClipboardButton } from "@/components/copy-to-clipboard-button";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { User } from "@blocks-idp/iam/models/user";
import { useRevokeAccess } from "@blocks-idp/iam/hooks/use-user";
import { checkValidDate, cn, formatDate, parseDateString } from "@/lib/utils";
import { getUserDisplayName, getUserInitials } from "@blocks-idp/iam/utils/user-display-name";
import { UserMinus, Users as UsersIcon } from "lucide-react";
import { useOrganizationUsersSortQueryParams } from "./organization-users-filter-toolbar";
import { FilterControls } from "@/components/filter-toolbar";
import { useNavigate } from "react-router";
import { useScopedPath } from "@seliseblocks/genesis-os/hooks";
import { NotifyUserCheckbox } from "@blocks-idp/iam/components/notify-user-checkbox";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { canOpenUserDetails, openableRowProps } from "@/lib/feature-access/page-operations";

const KEY_REVOKE_ARIA = "ORGANIZATION_USERS_TABLE.REVOKE_ARIA";

type OrganizationUsersTableProps = {
  users: User[];
  isLoading: boolean;
  organizationId: string;
  projectKey: string;
};

const LoadingSkelton = () => (
  <div className="scrollbar-slim flex min-h-0 flex-1 flex-col gap-1.5 overflow-y-auto">
    {Array.from({ length: 8 }).map((_, index) => (
      <Skeleton key={index} className="h-11 w-full shrink-0 rounded-xl" />
    ))}
  </div>
);

const RevokeConfirmDialog = ({
  open,
  onOpenChange,
  userName,
  onConfirm,
  isPending,
  notifyUser,
  onNotifyUserChange,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  userName: string;
  onConfirm: () => void;
  isPending: boolean;
  notifyUser: boolean;
  onNotifyUserChange: (notifyUser: boolean) => void;
}) => {
  const { t } = useT("os.idp.organizations");
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-[425px]">
        <DialogHeader>
          <DialogTitle>{t("ORGANIZATION_USERS_TABLE.REVOKE_TITLE")}</DialogTitle>
          <DialogDescription className="wrap-anywhere">
            {t("ORGANIZATION_USERS_TABLE.REVOKE_DESCRIPTION", { userName })}
          </DialogDescription>
        </DialogHeader>
        <NotifyUserCheckbox
          checked={notifyUser}
          onCheckedChange={onNotifyUserChange}
          disabled={isPending}
          description={t("ORGANIZATION_USERS_TABLE.NOTIFY_DESCRIPTION")}
        />
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)} disabled={isPending}>
            {t("common:CANCEL")}
          </Button>
          <Button variant="destructive" onClick={onConfirm} disabled={isPending}>
            {isPending
              ? t("ORGANIZATION_USERS_TABLE.REVOKING")
              : t("ORGANIZATION_USERS_TABLE.REVOKE")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

export const OrganizationUsersTable = ({
  users,
  isLoading,
  organizationId,
}: OrganizationUsersTableProps) => {
  const { t } = useT("os.idp.organizations");
  // Removing a member's access needs `users::revoke` (SPEC37 Appendix B).
  const can = useCan();
  const canRevoke = can("users", "revoke");
  // A row opens the user only for a member who may open user details (SPEC38 §6.5, C15).
  const opensUser = canOpenUserDetails(can);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { sortQueryParams, setSortQueryParams } = useOrganizationUsersSortQueryParams();

  const [confirmRevoke, setConfirmRevoke] = useState<User | null>(null);
  const [notifyUser, setNotifyUser] = useState(true);

  const closeConfirmRevoke = () => {
    setConfirmRevoke(null);
    setNotifyUser(true);
  };
  const { mutateAsync, isPending } = useRevokeAccess({
    id: confirmRevoke?.itemId ?? "",
  });

  const handleRowClick = (itemId: string) => {
    navigate(scoped(`iam/user-detail/${itemId}`));
  };

  const handleConfirmRevoke = async () => {
    if (!confirmRevoke) return;
    try {
      const res = await mutateAsync({ organizationId, notifyUser });
      if (!res.isSuccess) {
        showErrorToast({ errors: res.errors });
        return;
      }
      showSuccessToast({
        description: t("ORGANIZATION_USERS_TABLE.REVOKED_SUCCESS", { email: confirmRevoke.email }),
      });
      closeConfirmRevoke();
    } catch (error) {
      showErrorToast({
        errors:
          typeof error === "object" && error !== null && "errors" in error
            ? (error as { errors: unknown }).errors
            : t("ORGANIZATION_USERS_TABLE.SOMETHING_WENT_WRONG"),
      });
    }
  };

  if (isLoading) return <LoadingSkelton />;

  if (!users.length) {
    return (
      <div className="flex h-full min-h-[200px] flex-1 flex-col items-center justify-center gap-2 rounded-xl py-16 text-center text-sm text-muted-foreground">
        <UsersIcon className="h-6 w-6" />
        {t("ORGANIZATION_USERS_TABLE.EMPTY")}
      </div>
    );
  }

  const confirmUserName = confirmRevoke ? getUserDisplayName(confirmRevoke) : "";

  return (
    <>
      {/* Both the header row and the data rows share the same grid template so
          the column labels stay perfectly aligned with their cells. Below md,
          rows render as stacked cards instead, so the min-width (and the
          resulting horizontal scroll) only applies at md+.

          This element is the scroll container for both axes: the rows scroll
          vertically inside it rather than overflowing the card and running
          underneath the pagination footer, and because the sticky header below
          is one of its descendants, that header pins to the top of this box
          while they do. */}
      <div className="scrollbar-hidden-x scrollbar-slim min-h-0 flex-1 overflow-y-auto overflow-x-hidden md:overflow-x-auto">
        <div className="flex flex-col md:min-w-[860px]">
          {/* Column headers, sticky so they stay pinned while the rows below scroll.
              The bottom padding is what covers the rows passing underneath, so it
              has to be opaque all the way down to the first row. */}
          <div className="sticky top-0 z-10 hidden grid-cols-[220px_minmax(0,1fr)_90px_140px_40px] items-center gap-2 bg-card px-2 pb-2 text-xs md:grid">
            <div className="min-w-0">
              <FilterControls.SortHeader
                id="FirstName"
                label={t("common:NAME")}
                value={sortQueryParams}
                onChange={setSortQueryParams}
              />
            </div>
            <div className="min-w-0">
              <FilterControls.SortHeader
                id="Email"
                label={t("common:EMAIL")}
                value={sortQueryParams}
                onChange={setSortQueryParams}
              />
            </div>
            <div className="shrink-0">
              <FilterControls.SortHeader
                id="Active"
                label={t("common:STATUS")}
                value={sortQueryParams}
                onChange={setSortQueryParams}
              />
            </div>
            <div className="shrink-0">
              <FilterControls.SortHeader
                id="LastLoggedInTime"
                label={t("ORGANIZATION_USERS_TABLE.COLUMN_LAST_LOGIN")}
                value={sortQueryParams}
                onChange={setSortQueryParams}
              />
            </div>
            <div />
          </div>

          <div className="flex flex-col gap-1.5">
            {users.map((user) => {
              const fullName = getUserDisplayName(user);
              const hasLastLogin = checkValidDate(user.lastLoggedInTime);

              return (
                <div
                  key={user.itemId}
                  {...openableRowProps(opensUser, () => handleRowClick(user.itemId))}
                  className={cn(
                    "group flex flex-col gap-2.5 rounded-xl border bg-card p-3 transition-colors md:grid md:grid-cols-[220px_minmax(0,1fr)_90px_140px_40px] md:items-center md:gap-2 md:p-2",
                    opensUser ? "cursor-pointer hover:border-primary/30" : "cursor-default",
                  )}
                >
                  {/* Avatar + name (+ inline revoke action on mobile) */}
                  <div className="flex min-w-0 items-center gap-2">
                    <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-primary/10 text-[11px] font-semibold text-primary">
                      {getUserInitials(user)}
                    </div>
                    <div className="min-w-0 flex-1">
                      <p className="truncate text-xs font-semibold leading-tight text-high-emphasis">
                        {fullName}
                      </p>
                      {user.email && (
                        <div className="md:hidden">
                          <CopyToClipboardButton textToCopy={user.email} isHoverable>
                            <span className="truncate text-[11px] lowercase leading-tight text-muted-foreground">
                              {user.email}
                            </span>
                          </CopyToClipboardButton>
                        </div>
                      )}
                    </div>
                    {canRevoke && (
                      <div
                        className="shrink-0 md:hidden"
                        onClick={(e) => e.stopPropagation()}
                        onKeyDown={(e) => e.stopPropagation()}
                      >
                        <Button
                          size="icon"
                          variant="ghost"
                          aria-label={t(KEY_REVOKE_ARIA)}
                          title={t(KEY_REVOKE_ARIA)}
                          className="h-7 w-7 text-destructive hover:bg-destructive/10"
                          onClick={() => setConfirmRevoke(user)}
                        >
                          <UserMinus className="h-3.5 w-3.5" />
                        </Button>
                      </div>
                    )}
                  </div>

                  {/* Email, desktop only. The cell itself always renders:
                      dropping it would pull the status and last-login columns one
                      place left for a member with no email, breaking alignment
                      with the header row. */}
                  <div className="hidden min-w-0 md:block">
                    {user.email && (
                      <CopyToClipboardButton textToCopy={user.email} isHoverable>
                        <span className="truncate text-xs lowercase text-muted-foreground">
                          {user.email}
                        </span>
                      </CopyToClipboardButton>
                    )}
                  </div>

                  {/* Status + Last login: paired on one row on mobile; on md+ this
                      wrapper becomes `contents` so its children fall back into
                      their own grid columns (3 and 4), matching the header. */}
                  <div className="flex items-center justify-between gap-3 md:contents">
                    {/* Status */}
                    <div className="md:shrink-0">
                      <Badge variant={user.active ? "success" : "error"} className="w-fit">
                        {user.active
                          ? t("ORGANIZATION_USERS_TABLE.STATUS_ACTIVE")
                          : t("ORGANIZATION_USERS_TABLE.STATUS_INACTIVE")}
                      </Badge>
                    </div>

                    {/* Last login */}
                    <div className="text-right md:shrink-0 md:text-left md:text-xs md:text-muted-foreground">
                      <span className="block text-[11px] text-muted-foreground md:hidden">
                        {t("ORGANIZATION_USERS_TABLE.COLUMN_LAST_LOGIN")}
                      </span>
                      {hasLastLogin
                        ? formatDate(parseDateString(user.lastLoggedInTime))
                        : t("ORGANIZATION_USERS_TABLE.NEVER_LOGGED_IN")}
                    </div>
                  </div>

                  {/* Revoke, desktop only (mobile has its own copy inline with the name) */}
                  {canRevoke && (
                    <div
                      className="hidden md:block md:shrink-0"
                      onClick={(e) => e.stopPropagation()}
                      onKeyDown={(e) => e.stopPropagation()}
                    >
                      <Button
                        size="icon"
                        variant="ghost"
                        aria-label={t(KEY_REVOKE_ARIA)}
                        title={t(KEY_REVOKE_ARIA)}
                        className="h-6 w-6 text-destructive hover:bg-destructive/10"
                        onClick={() => setConfirmRevoke(user)}
                      >
                        <UserMinus className="h-3.5 w-3.5" />
                      </Button>
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        </div>
      </div>

      <RevokeConfirmDialog
        open={!!confirmRevoke}
        onOpenChange={(open) => !open && closeConfirmRevoke()}
        userName={confirmUserName}
        onConfirm={handleConfirmRevoke}
        isPending={isPending}
        notifyUser={notifyUser}
        onNotifyUserChange={setNotifyUser}
      />
    </>
  );
};
