import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import { CircleAlert, Lock, MinusCircle, PlusCircle, SquareCheck } from "lucide-react";

const I18N_MODULE = "os.idp.users";

/** The artboard's compact control: 32px tall, 8px radius, 13px semibold label. */
const CONTROL = "h-8 gap-1.5 rounded-lg px-3 text-[13px] font-semibold";
/** Its outlined, quiet variant (`.b2`): strong border, primary-tint hover. */
const CONTROL_OUTLINE = cn(
  CONTROL,
  "border-border-default bg-transparent text-high-emphasis hover:bg-primary/10 hover:text-high-emphasis",
);

/**
 * Whether the Select button exists at all, and if so whether it can be used.
 *
 * Hidden rather than disabled when no filter is applied: an unfiltered list has no
 * organization to write roles into, so there is nothing to explain yet. Once a
 * filter IS applied the button appears, because from that point the operator has a
 * specific, fixable reason it might not work -- and a disabled control with a reason
 * beside it is more discoverable than a control that never appears.
 */
export type SelectTriggerState = "hidden" | "disabled" | "enabled";

type UsersSelectTriggerProps = {
  state: SelectTriggerState;
  isSelecting: boolean;
  /** How many organizations the current result set spans; only read when disabled. */
  organizationSpan: number;
  onEnterSelection: () => void;
  onCancelSelection: () => void;
};

/**
 * The toolbar control. Owns all three gate states so the page never has to spell
 * out the same rule twice.
 */
export const UsersSelectTrigger = ({
  state,
  isSelecting,
  organizationSpan,
  onEnterSelection,
  onCancelSelection,
}: UsersSelectTriggerProps) => {
  const { t } = useT(I18N_MODULE);

  if (state === "hidden") {
    return (
      <p data-testid="users-select-hint" className="min-w-0 text-xs text-muted-foreground">
        {t("USERS_SELECTION_BAR.NO_FILTER_HINT")}
      </p>
    );
  }

  if (isSelecting) {
    return (
      <Button
        type="button"
        size="sm"
        variant="outline"
        className={CONTROL_OUTLINE}
        data-testid="users-cancel-selection"
        onClick={onCancelSelection}
      >
        {t("common:CANCEL")}
      </Button>
    );
  }

  const isDisabled = state === "disabled";

  return (
    <div className="flex shrink-0 items-center gap-2">
      {isDisabled && (
        <span
          data-testid="users-select-blocked-reason"
          className="inline-flex items-center gap-1.5 rounded-full bg-sunset-soft px-2.5 py-1 text-[11px] font-medium text-warn-ink"
        >
          <CircleAlert className="h-3.5 w-3.5" aria-hidden />
          {t("USERS_SELECTION_BAR.SELECTION_SPANS_ORGANIZATIONS", { count: organizationSpan })}
        </span>
      )}
      {/* Disabled, not removed: it stays focusable-by-label and keeps the reason
          anchored to the thing it explains. The click handler is dropped rather
          than guarded, so an activated disabled button cannot fire a request. */}
      <Button
        type="button"
        size="sm"
        variant="outline"
        className={CONTROL_OUTLINE}
        data-testid="users-select-trigger"
        disabled={isDisabled}
        aria-disabled={isDisabled}
        onClick={isDisabled ? undefined : onEnterSelection}
      >
        <SquareCheck className="h-3.5 w-3.5" aria-hidden />
        {t("USERS_SELECTION_BAR.SELECT")}
      </Button>
    </div>
  );
};

type UsersSelectionBannerProps = {
  pageSelectedCount: number;
  matchedTotal: number;
  isAllMatchingSelected: boolean;
  onSelectAllMatching: () => void;
  onSelectPageOnly: () => void;
  onClearSelection: () => void;
};

/**
 * The escalation from "this page" to "everything matching".
 *
 * Only worth rendering once every row on the page is ticked and more users match
 * than fit on it -- the page decides that; this component renders whichever of the
 * two states it is told.
 */
export const UsersSelectionBanner = ({
  pageSelectedCount,
  matchedTotal,
  isAllMatchingSelected,
  onSelectAllMatching,
  onSelectPageOnly,
  onClearSelection,
}: UsersSelectionBannerProps) => {
  const { t } = useT(I18N_MODULE);

  if (isAllMatchingSelected) {
    const offPageCount = Math.max(matchedTotal - pageSelectedCount, 0);

    return (
      <div
        data-testid="users-selection-banner-all"
        role="status"
        className="flex flex-wrap items-center justify-center gap-x-2 gap-y-1 border-t border-border bg-sunset-soft px-4 py-2.5 text-center text-[13px] text-warn-ink"
      >
        <span>
          {t("USERS_SELECTION_BAR.ALL_MATCHING_SELECTED", {
            total: matchedTotal,
            offPage: offPageCount,
          })}
        </span>
        <Button
          type="button"
          variant="link"
          size="xs"
          className="h-auto p-0"
          data-testid="users-clear-selection"
          onClick={onClearSelection}
        >
          {t("USERS_SELECTION_BAR.CLEAR_SELECTION")}
        </Button>
        <span aria-hidden>·</span>
        <Button
          type="button"
          variant="link"
          size="xs"
          className="h-auto p-0"
          data-testid="users-select-page-only"
          onClick={onSelectPageOnly}
        >
          {t("USERS_SELECTION_BAR.SELECT_ALL_ON_PAGE")}
        </Button>
      </div>
    );
  }

  return (
    <div
      data-testid="users-selection-banner-page"
      role="status"
      className="flex flex-wrap items-center justify-center gap-x-2 gap-y-1 border-t border-border bg-surface-warm px-4 py-2.5 text-center text-[13px] text-medium-emphasis"
    >
      <span>{t("USERS_SELECTION_BAR.PAGE_SELECTED", { count: pageSelectedCount })}</span>
      <Button
        type="button"
        variant="link"
        size="xs"
        className="h-auto p-0"
        data-testid="users-select-all-matching"
        onClick={onSelectAllMatching}
      >
        {t("USERS_SELECTION_BAR.SELECT_ALL_MATCHING", { total: matchedTotal })}
      </Button>
    </div>
  );
};

type UsersSelectionBarProps = {
  selectedCount: number;
  organizationLabel: string;
  /** True while a preview or submit is in flight, so a second action cannot be started. */
  isBusy: boolean;
  onAddRoles: () => void;
  onRemoveRoles: () => void;
  onCancel: () => void;
};

/**
 * The bulk action bar. It takes the toolbar's place at the top of the users card
 * while rows are ticked. Deliberately shaped around a verb list rather than a single
 * button, so adding a future bulk action is a new entry here and not a new layout.
 */
export const UsersSelectionBar = ({
  selectedCount,
  organizationLabel,
  isBusy,
  onAddRoles,
  onRemoveRoles,
  onCancel,
}: UsersSelectionBarProps) => {
  const { t } = useT(I18N_MODULE);

  return (
    <section
      data-testid="users-selection-bar"
      aria-label={t("USERS_SELECTION_BAR.BULK_ACTIONS")}
      className="flex min-h-[54px] flex-wrap items-center gap-2 bg-primary/10 py-2 pl-4 pr-3"
    >
      <span className="text-[13px] font-semibold text-high-emphasis">
        {t("USERS_SELECTION_BAR.SELECTED_COUNT", { count: selectedCount })}
      </span>

      {/* Non-interactive on purpose: the organization comes from the page filter and
        changing it here would silently change who is affected. The padlock is the
        whole message. */}
      <span
        data-testid="users-selection-organization"
        className="mr-auto inline-flex min-w-0 items-center gap-1.5 rounded-full bg-surface-warm px-2.5 py-1 text-xs text-medium-emphasis"
      >
        <Lock className="h-3.5 w-3.5 shrink-0" aria-hidden />
        <span className="truncate">{organizationLabel}</span>
      </span>

      <div className="flex flex-wrap items-center gap-2">
        <Button
          type="button"
          size="sm"
          variant="outline"
          className={CONTROL_OUTLINE}
          data-testid="users-bulk-add-roles"
          disabled={isBusy}
          onClick={onAddRoles}
        >
          <PlusCircle className="h-3.5 w-3.5" aria-hidden />
          {t("USERS_SELECTION_BAR.ADD_ROLES")}
        </Button>
        <Button
          type="button"
          size="sm"
          variant="outline"
          className={cn(CONTROL_OUTLINE, "text-danger-ink hover:text-danger-ink")}
          data-testid="users-bulk-remove-roles"
          disabled={isBusy}
          onClick={onRemoveRoles}
        >
          <MinusCircle className="h-3.5 w-3.5" aria-hidden />
          {t("USERS_SELECTION_BAR.REMOVE_ROLES")}
        </Button>
        <Button
          type="button"
          size="sm"
          variant="ghost"
          className={cn(CONTROL, "text-medium-emphasis hover:bg-primary/10")}
          data-testid="users-bulk-cancel"
          disabled={isBusy}
          onClick={onCancel}
        >
          {t("common:CANCEL")}
        </Button>
      </div>
    </section>
  );
};
