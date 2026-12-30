import { useState } from "react";
import { Check, Loader } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import type { IBillingPlanEntry } from "@/pages/subscription-usage/subscription-usage.service";
import {
  contactSalesHref,
  isCustomPlan,
  mustBePaidFirst,
} from "@/pages/subscription-usage/subscription-usage.utils";
import { usePlanPreviews } from "@/pages/subscription-usage/use-subscription-usage";
import { PlanPreview, appliedOption, planPriceText } from "./plan-preview";

const K = "CREATE_PROJECT_PLAN_DIALOG";

/** The plan a new project starts on unless the creator picks another: the default (Free), else the first one that can be picked. */
export function defaultPlanCode(plans: IBillingPlanEntry[]): string | null {
  const selectable = plans.filter((entry) => !isCustomPlan(entry.plan));
  return (
    selectable.find((entry) => entry.isDefault)?.plan.code ??
    selectable.find((entry) => entry.plan.code === "free")?.plan.code ??
    selectable[0]?.plan.code ??
    null
  );
}

/** The plan an upgrade opens on: the next one up the ladder that can be picked, else the current one. */
export function upgradePlanCode(plans: IBillingPlanEntry[], currentPlan?: string): string | null {
  const rank = plans.find((entry) => entry.plan.code === currentPlan)?.plan.ladderRank ?? 0;
  const higher = plans
    .filter((entry) => !isCustomPlan(entry.plan) && (entry.plan.ladderRank ?? 0) > rank)
    .sort((a, b) => (a.plan.ladderRank ?? 0) - (b.plan.ladderRank ?? 0));
  return higher[0]?.plan.code ?? currentPlan ?? null;
}

export interface PlanPickerDialogProps {
  open: boolean;
  /** `create`: the plan of a new project. `upgrade`: another plan for a project that has one. */
  mode?: "create" | "upgrade";
  /** The catalog's plans in its order; empty while they load. */
  plans: IBillingPlanEntry[];
  isLoading?: boolean;
  /** The plans could not be loaded: a new project is created on the default plan. */
  isUnavailable?: boolean;
  isCreating?: boolean;
  /** New projects are invoiced: they start on the default plan and our team moves them to a paid one. */
  payByInvoice?: boolean;
  /** The currency to show prices in; the default plan's when missing. */
  currency?: string;
  /** The plan and billing period the project has now (upgrade). */
  currentPlan?: string;
  currentOption?: string;
  /** Goes on with `planCode` (null: the default plan); `payFirst` when a new project pays before it gets the plan. */
  onConfirm: (planCode: string | null, payFirst: boolean) => void;
  onCancel: () => void;
}

/**
 * The plan screen, for creating a project and for changing its plan later: the plans on one side and
 * everything the selected one costs and includes on the other. Custom plans (contact sales) can be
 * looked at but not chosen.
 */
export function PlanPickerDialog({
  open,
  mode = "create",
  plans,
  isLoading = false,
  isUnavailable = false,
  isCreating = false,
  payByInvoice = false,
  currency,
  currentPlan,
  currentOption,
  onConfirm,
  onCancel,
}: Readonly<PlanPickerDialogProps>) {
  const { t } = useT("os.create-project");
  // Nothing picked yet means the suggested plan, so it is preselected as soon as the plans are in.
  // The dialog is mounted only while it is open, so a reopened dialog starts over.
  const [picked, setPicked] = useState<string | null>(null);
  const previews = usePlanPreviews(currency, open && !isUnavailable);
  const upgrade = mode === "upgrade";
  const selected =
    picked ?? (upgrade ? upgradePlanCode(plans, currentPlan) : defaultPlanCode(plans));

  const showPlans = !isUnavailable && !isLoading && plans.length > 0;
  const entry = showPlans ? plans.find(({ plan }) => plan.code === selected) : undefined;
  const custom = Boolean(entry && isCustomPlan(entry.plan));
  const isCurrent = upgrade && Boolean(entry) && selected === currentPlan;
  const salesHref = contactSalesHref(entry?.plan.pricingPage?.contactSalesUrl);
  // Only a plan with a fee has a billing period worth naming.
  const startOption = entry && appliedOption(previews.data?.[entry.plan.code]);
  const startPeriod = startOption?.price ? startOption.name : undefined;

  const paid = !upgrade && Boolean(entry && mustBePaidFirst(entry, startOption?.price?.amount));
  const payFirst = paid && !payByInvoice;
  const defaultPlan = plans.find(({ isDefault }) => isDefault)?.plan;

  let note: string | null = null;
  if (custom) note = t(`${K}.CUSTOM_PLAN_NOTE`);
  else if (isCurrent) note = t(`${K}.THIS_IS_CURRENT_PLAN`);
  else if (!upgrade && showPlans)
    note = [
      startPeriod &&
        !payByInvoice &&
        t(`${K}.STARTS_ON_PERIOD`, { period: startPeriod.toLowerCase() }),
      payFirst &&
        t(`${K}.PAY_FIRST`, {
          current: defaultPlan?.name || defaultPlan?.code || t(`${K}.DEFAULT_PLAN`),
          plan: entry?.plan.name || entry?.plan.code || "",
        }),
      paid &&
        payByInvoice &&
        t(`${K}.PAY_BY_INVOICE`, {
          current: defaultPlan?.name || defaultPlan?.code || t(`${K}.DEFAULT_PLAN`),
          plan: entry?.plan.name || entry?.plan.code || "",
        }),
      !payByInvoice && t(`${K}.CHANGE_LATER`),
      payByInvoice && !paid && t(`${K}.CHANGE_LATER_CONTACT`),
    ]
      .filter(Boolean)
      .join(" ");

  const canConfirm = upgrade
    ? Boolean(entry) && !custom && !isCurrent
    : !isCreating && (isUnavailable || (!isLoading && (!showPlans || (Boolean(entry) && !custom))));

  return (
    <Dialog open={open} onOpenChange={(next) => !next && !isCreating && onCancel()}>
      <DialogContent
        // One height for every plan, so the list does not move under the pointer when the preview changes.
        className={cn("flex max-h-[90vh] flex-col sm:max-w-5xl", showPlans && "md:h-[44rem]")}
        onOpenAutoFocus={(event) => {
          // Start on the selected plan, not on the first one.
          const radio = (event.currentTarget as HTMLElement | null)?.querySelector<HTMLElement>(
            '[role="radio"][aria-checked="true"]',
          );
          if (!radio) return;
          event.preventDefault();
          radio.focus();
        }}
      >
        <DialogHeader>
          <DialogTitle>{t(upgrade ? `${K}.UPGRADE_PLAN` : `${K}.CHOOSE_A_PLAN`)}</DialogTitle>
          <DialogDescription>
            {t(upgrade ? `${K}.UPGRADE_PLAN_DESCRIPTION` : `${K}.CHOOSE_A_PLAN_DESCRIPTION`)}
          </DialogDescription>
        </DialogHeader>

        {isLoading && !isUnavailable && (
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="plan-picker-loading">
            {[0, 1, 2, 3].map((i) => (
              <Skeleton key={i} className="h-28 w-full" />
            ))}
          </div>
        )}

        {isUnavailable && (
          <p role="status" className="text-sm text-muted-foreground">
            {t(`${K}.PLANS_UNAVAILABLE`)}
          </p>
        )}

        {showPlans && (
          <div className="-m-1 grid min-h-0 flex-1 grid-cols-1 content-start items-start gap-4 overflow-y-auto p-1 md:grid-cols-[minmax(0,2fr)_minmax(0,3fr)]">
            <div
              role="radiogroup"
              aria-label={t(`${K}.CHOOSE_A_PLAN`)}
              className="flex flex-col gap-2"
            >
              {plans.map(({ plan }) => {
                const checked = selected === plan.code;
                const price = planPriceText(plan, previews.data?.[plan.code], currentOption, t);
                return (
                  <button
                    key={plan.code}
                    type="button"
                    role="radio"
                    aria-checked={checked}
                    disabled={isCreating}
                    data-testid={`plan-option-${plan.code}`}
                    onClick={() => setPicked(plan.code)}
                    className={cn(
                      "flex items-center justify-between gap-3 rounded-lg border p-4 text-left transition-colors",
                      "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
                      checked ? "border-primary bg-primary/5" : "hover:border-primary/50",
                    )}
                  >
                    <span className="min-w-0">
                      <span className="flex flex-wrap items-center gap-2 text-sm font-semibold">
                        {plan.name || plan.code}
                        {upgrade && plan.code === currentPlan && (
                          <Badge variant="secondary">{t(`${K}.CURRENT_PLAN`)}</Badge>
                        )}
                        {plan.pricingPage?.popular && (
                          <Badge variant="info">{t(`${K}.POPULAR`)}</Badge>
                        )}
                      </span>
                      {price && (
                        <span className="mt-1 block text-xs tabular-nums text-muted-foreground">
                          {price}
                        </span>
                      )}
                    </span>
                    <span
                      aria-hidden
                      className={cn(
                        "flex h-5 w-5 shrink-0 items-center justify-center rounded-full border",
                        checked && "border-primary bg-primary text-primary-foreground",
                      )}
                    >
                      {checked && <Check className="h-3 w-3" />}
                    </span>
                  </button>
                );
              })}
            </div>

            {entry && (
              <PlanPreview
                plan={entry.plan}
                preview={previews.data?.[entry.plan.code]}
                currentOption={currentOption}
                isLoading={previews.isLoading}
                isUnavailable={previews.isError}
              />
            )}
          </div>
        )}

        {note && <p className="text-xs text-muted-foreground">{note}</p>}

        <DialogFooter>
          <Button variant="outline" onClick={onCancel} disabled={isCreating}>
            {t(upgrade ? "common:CANCEL" : "common:BACK")}
          </Button>
          {custom && salesHref ? (
            <Button asChild>
              <a href={salesHref} target="_blank" rel="noopener noreferrer">
                {t(`${K}.CONTACT_SALES`)}
              </a>
            </Button>
          ) : (
            <Button
              onClick={() => onConfirm(showPlans ? selected : null, payFirst)}
              disabled={!canConfirm}
            >
              {isCreating && <Loader className="mr-2 h-4 w-4 animate-spin" />}
              {upgrade && t(`${K}.CONTINUE`)}
              {!upgrade && t(payFirst ? `${K}.CREATE_AND_PAY` : `${K}.CREATE_PROJECT`)}
            </Button>
          )}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
