import { useCallback, useEffect, useRef, useState } from "react";
import { useLocation, useNavigate, useParams } from "react-router";
import { AnimatePresence, motion } from "framer-motion";
import {
  AlertTriangle,
  CalendarRange,
  ChevronDown,
  Clock,
  CreditCard,
  Gauge,
  Loader,
  Receipt,
  Wallet,
} from "lucide-react";
import { cn } from "@/lib/utils";
import { formatUiNumber } from "@/lib/ui-locale";
import { Button } from "@/components/ui-kits/button/button";
import { Badge, BadgeProps } from "@/components/ui-kits/badge/badge";
import { Card } from "@/components/ui-kits/card/card";
import { Progress } from "@/components/ui-kits/progress/progress";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { EmptyState } from "@/components/ui-kits/empty-state/empty-state";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { showSuccessToast } from "@/hooks/use-toast";
import { useProjectPermissions } from "@/hooks/use-project-access";
import { useT } from "@seliseblocks/genesis-os";
import {
  planCheckoutUrl,
  type IBillingInvoice,
  type IBillingMeterUsage,
  type IBillingPlanEntry,
  type IBillingSubscription,
  type IBillingTermsChange,
} from "./subscription-usage.service";
import { PlanPickerDialog } from "@/components/plan-picker-dialog/plan-picker-dialog";
import { navigateTo } from "@/pages/billing-checkout/checkout-key";
import {
  CHANGE_KINDS,
  INVOICE_PAYMENT_STATUSES,
  INVOICE_STATUSES,
  SUBSCRIPTION_STATUSES,
  USAGE_RANGES,
  UsageRangeId,
  billingEnumName,
  billingErrorMessage,
  contactSalesHref,
  currentSubscription,
  formatBillingDate,
  formatMinor,
  httpStatusOf,
  isBillingNotConfigured,
  isCustomPlan,
  latestInvoice,
  pendingPlanChange,
  summarizePlanChange,
  toNumber,
  usageRange,
} from "./subscription-usage.utils";
import {
  useBillingPlans,
  useChangePlan,
  useProjectInvoices,
  useProjectSubscription,
  useProjectUsage,
  usePreviewPlanChange,
} from "./use-subscription-usage";

const I18N_MODULE = "os.subscription-usage";
const K = "SUBSCRIPTION_USAGE_PAGE";

// ─── Types ────────────────────────────────────────────────────────────────────

interface BreakdownItem {
  id: string;
  label: string;
  value: number;
}

interface UsageRowItem {
  id: string;
  label: string;
  total: number;
  unit: string;
  breakdown: BreakdownItem[];
}

// ─── Helpers ──────────────────────────────────────────────────────────────────

function fmt(n: number): string {
  if (n >= 1_000_000) return (n / 1_000_000).toFixed(1).replace(/\.0$/, "") + "M";
  return formatUiNumber(n);
}

/** A meter of ProjectUsage as a row: its total, unit, and (with byScope) its total per environment. */
function toUsageRow(meter: IBillingMeterUsage): UsageRowItem {
  return {
    id: meter.meter,
    label: meter.meter,
    total: toNumber(meter.total),
    unit: meter.unit ?? "",
    breakdown: (meter.groups ?? []).map((group, index) => ({
      id: group.scope || `unscoped-${index}`,
      label: group.label || group.scope || "",
      value: toNumber(group.quantity),
    })),
  };
}

/** The day before an exclusive `yyyy-MM-dd` end, for showing the range's last day. */
function lastDay(to: string): string {
  const date = new Date(`${to.slice(0, 10)}T00:00:00Z`);
  if (Number.isNaN(date.getTime())) return to;
  date.setUTCDate(date.getUTCDate() - 1);
  return date.toISOString().slice(0, 10);
}

const SUBSCRIPTION_BADGES: Record<string, BadgeProps["variant"]> = {
  Active: "success",
  Trialing: "info",
  Pending: "warning",
  PastDue: "error",
  Unpaid: "error",
  TrialExpired: "warning",
};

const INVOICE_BADGES: Record<string, BadgeProps["variant"]> = {
  Paid: "success",
  Unpaid: "warning",
  PartiallyPaid: "warning",
  Processing: "info",
  Failed: "error",
  Uncollectible: "error",
};

/** The i18n key part of an enum name: `PastDue` → `PAST_DUE`. */
const keyOf = (name: string) => name.replace(/([a-z])([A-Z])/g, "$1_$2").toUpperCase();

const isOneOf = (name: string, names: readonly string[]) => names.includes(name);

// ─── Sub-components ───────────────────────────────────────────────────────────

function EnvBreakdown({ items }: { items: BreakdownItem[] }) {
  const { t } = useT(I18N_MODULE);
  const max = Math.max(...items.map((item) => item.value), 1);
  return (
    <div className="mt-3 grid grid-cols-2 gap-2 sm:grid-cols-4 xl:grid-cols-7">
      {items.map((item) => (
        <div key={item.id} className="rounded-sm border bg-muted/30 p-2.5">
          <p className="truncate text-[10px] font-semibold uppercase tracking-wider text-muted-foreground">
            {item.label || t(`${K}.UNSCOPED`)}
          </p>
          <p className="mt-1 text-sm font-bold tabular-nums">{fmt(item.value)}</p>
          <Progress value={Math.round((item.value / max) * 100)} className="mt-1.5 h-1" />
        </div>
      ))}
    </div>
  );
}

function UsageRow({
  row,
  expanded,
  onToggle,
}: {
  row: UsageRowItem;
  expanded: boolean;
  onToggle: () => void;
}) {
  const { t } = useT(I18N_MODULE);
  const hasBreakdown = row.breakdown.length > 0;

  return (
    <div className="border-b py-3.5 last:border-0">
      <div className="flex items-center gap-3">
        <div className="flex min-w-0 flex-1 items-center justify-between gap-3">
          <span className="truncate text-sm font-medium">{row.label}</span>
          <span className="shrink-0 text-sm tabular-nums">
            {fmt(row.total)}
            {row.unit && <span className="ml-1 text-xs text-muted-foreground">{row.unit}</span>}
          </span>
        </div>
        {hasBreakdown && (
          <Button
            variant="ghost"
            size="icon"
            className="h-7 w-7 shrink-0 text-muted-foreground hover:text-foreground"
            onClick={onToggle}
            aria-label={expanded ? t(`${K}.COLLAPSE_BREAKDOWN`) : t(`${K}.EXPAND_BREAKDOWN`)}
          >
            <ChevronDown
              className={cn("h-4 w-4 transition-transform duration-200", expanded && "rotate-180")}
            />
          </Button>
        )}
      </div>
      <AnimatePresence>
        {expanded && hasBreakdown && (
          <motion.div
            key="breakdown"
            initial={{ opacity: 0, height: 0 }}
            animate={{ opacity: 1, height: "auto" }}
            exit={{ opacity: 0, height: 0 }}
            transition={{ duration: 0.2, ease: [0.4, 0, 0.2, 1] }}
            className="overflow-hidden"
          >
            <div className="mt-2 border-t pt-3">
              <p className="text-[10px] font-semibold uppercase tracking-widest text-muted-foreground">
                {t(`${K}.ENVIRONMENT_BREAKDOWN`)}
              </p>
              <EnvBreakdown items={row.breakdown} />
            </div>
          </motion.div>
        )}
      </AnimatePresence>
    </div>
  );
}

function StatCard({ label, value, icon }: { label: string; value: string; icon: React.ReactNode }) {
  return (
    <Card>
      <div className="flex items-start justify-between">
        <span className="text-xs font-medium uppercase tracking-wider text-muted-foreground">
          {label}
        </span>
        <div className="text-muted-foreground">{icon}</div>
      </div>
      <p className="mt-3 truncate text-2xl font-bold tabular-nums tracking-tight">{value}</p>
    </Card>
  );
}

function SectionTitle({ children }: { children: React.ReactNode }) {
  return (
    <div className="mb-4 flex items-center gap-3">
      <h5 className="text-xs font-semibold uppercase tracking-wider text-muted-foreground">
        {children}
      </h5>
      <div className="h-px flex-1 bg-border" />
    </div>
  );
}

function SectionError({ error, onRetry }: { error: unknown; onRetry: () => void }) {
  const { t } = useT(I18N_MODULE);
  const message =
    httpStatusOf(error) === 403
      ? t(`${K}.NO_PERMISSION`)
      : (billingErrorMessage(error) ?? t(`${K}.LOAD_FAILED`));
  return (
    <div className="flex items-center justify-between gap-3 py-2">
      <div role="alert" className="flex items-center gap-2 text-sm text-destructive">
        <AlertTriangle className="h-4 w-4 shrink-0" />
        <span>{message}</span>
      </div>
      <Button variant="outline" size="sm" onClick={onRetry}>
        {t("common:RETRY")}
      </Button>
    </div>
  );
}

function RowsSkeleton({ rows = 3 }: { rows?: number }) {
  return (
    <div className="flex flex-col gap-3 py-2" data-testid="billing-loading">
      {Array.from({ length: rows }, (_, i) => (
        <Skeleton key={i} className="h-5 w-full" />
      ))}
    </div>
  );
}

function SubscriptionBadge({ status }: { status: IBillingSubscription["status"] }) {
  const { t } = useT(I18N_MODULE);
  const name = billingEnumName(status, SUBSCRIPTION_STATUSES);
  return (
    <Badge variant={SUBSCRIPTION_BADGES[name] ?? "secondary"} className="text-[10px]">
      {isOneOf(name, SUBSCRIPTION_STATUSES) ? t(`${K}.SUBSCRIPTION_STATUS_${keyOf(name)}`) : name}
    </Badge>
  );
}

function InvoiceBadge({ invoice }: { invoice: IBillingInvoice }) {
  const { t } = useT(I18N_MODULE);
  const status = billingEnumName(invoice.status, INVOICE_STATUSES);
  // A finalized invoice is described by its payment; the others by their own status.
  if (status === "Finalized") {
    const payment = billingEnumName(invoice.paymentStatus, INVOICE_PAYMENT_STATUSES);
    return (
      <Badge variant={INVOICE_BADGES[payment] ?? "secondary"}>
        {isOneOf(payment, INVOICE_PAYMENT_STATUSES)
          ? t(`${K}.PAYMENT_STATUS_${keyOf(payment)}`)
          : payment}
      </Badge>
    );
  }
  return (
    <Badge variant={INVOICE_BADGES[status] ?? "secondary"}>
      {isOneOf(status, INVOICE_STATUSES) ? t(`${K}.INVOICE_STATUS_${keyOf(status)}`) : status}
    </Badge>
  );
}

function PlanCard({
  subscription,
  planName,
  planDescription,
  pending,
  canChangePlan,
  onUpgrade,
}: {
  subscription: IBillingSubscription | null;
  planName?: string;
  planDescription?: string | null;
  pending?: { plan: string; at: string } | null;
  canChangePlan: boolean;
  onUpgrade: () => void;
}) {
  const { t } = useT(I18N_MODULE);
  const icon = (
    <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-md bg-primary/10 text-primary">
      <CreditCard className="h-[18px] w-[18px]" />
    </div>
  );

  if (!subscription) {
    return (
      <Card>
        <div className="flex items-start gap-3">
          {icon}
          <div>
            <p className="text-sm font-semibold">{t(`${K}.NO_ACTIVE_SUBSCRIPTION`)}</p>
            <p className="mt-0.5 text-xs text-muted-foreground">
              {t(`${K}.NO_ACTIVE_SUBSCRIPTION_DESCRIPTION`)}
            </p>
          </div>
        </div>
      </Card>
    );
  }

  const status = billingEnumName(subscription.status, SUBSCRIPTION_STATUSES);
  const details: string[] = [t(`${K}.SINCE`, { date: formatBillingDate(subscription.startAt) })];
  if (subscription.option) details.push(t(`${K}.BILLED`, { option: subscription.option }));
  if (subscription.trialEndAt && status === "Trialing") {
    details.push(t(`${K}.TRIAL_ENDS`, { date: formatBillingDate(subscription.trialEndAt) }));
  }
  if (subscription.scheduledCancelAt) {
    details.push(t(`${K}.CANCELS_ON`, { date: formatBillingDate(subscription.scheduledCancelAt) }));
  }

  return (
    <Card>
      <div className="flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between">
        <div className="flex items-start gap-3">
          {icon}
          <div>
            <div className="flex items-center gap-2">
              <p className="text-sm font-semibold">{planName || subscription.plan}</p>
              <SubscriptionBadge status={subscription.status} />
            </div>
            {planDescription && (
              <p className="mt-0.5 text-xs text-muted-foreground">{planDescription}</p>
            )}
            <p className="mt-1.5 text-xs text-muted-foreground">{details.join(" · ")}</p>
            {pending && (
              <p className="mt-1 text-xs text-muted-foreground">
                {t(`${K}.PLAN_CHANGE_SCHEDULED`, {
                  plan: pending.plan,
                  date: formatBillingDate(pending.at),
                })}
              </p>
            )}
          </div>
        </div>
        {canChangePlan && (
          <Button size="sm" className="shrink-0" onClick={onUpgrade}>
            {t(`${K}.UPGRADE_PLAN`)}
          </Button>
        )}
      </div>
    </Card>
  );
}

function InvoicesTable({ invoices }: { invoices: IBillingInvoice[] }) {
  const { t } = useT(I18N_MODULE);
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>{t(`${K}.INVOICE_NUMBER`)}</TableHead>
          <TableHead>{t(`${K}.INVOICE_DATE`)}</TableHead>
          <TableHead>{t(`${K}.INVOICE_PERIOD`)}</TableHead>
          <TableHead className="text-right">{t(`${K}.INVOICE_TOTAL`)}</TableHead>
          <TableHead>{t("common:STATUS")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {invoices.map((invoice) => (
          <TableRow key={invoice.id}>
            <TableCell className="font-medium">
              {invoice.number || t(`${K}.INVOICE_STATUS_DRAFT`)}
            </TableCell>
            <TableCell>{formatBillingDate(invoice.issueDate ?? invoice.createdAt)}</TableCell>
            <TableCell className="text-muted-foreground">
              {invoice.periodStart && invoice.periodEnd
                ? `${formatBillingDate(invoice.periodStart)} – ${formatBillingDate(lastDay(invoice.periodEnd))}`
                : "—"}
            </TableCell>
            <TableCell className="text-right tabular-nums">
              {formatMinor(toNumber(invoice.total), invoice.currency)}
            </TableCell>
            <TableCell>
              <InvoiceBadge invoice={invoice} />
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}

function PlansGrid({
  plans,
  currentPlan,
  canChangePlan,
  onChoose,
}: {
  plans: IBillingPlanEntry[];
  currentPlan?: string;
  canChangePlan: boolean;
  onChoose: (entry: IBillingPlanEntry) => void;
}) {
  const { t } = useT(I18N_MODULE);
  return (
    <div className="grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
      {plans.map((entry) => {
        const { plan } = entry;
        const name = plan.name || plan.code;
        const isCurrent = plan.code === currentPlan;
        const summary = plan.pricingPage?.tagline || plan.description;
        const highlights = plan.pricingPage?.highlights ?? [];
        return (
          <Card key={plan.code} className={cn("flex flex-col", isCurrent && "border-primary")}>
            <div className="flex items-center justify-between gap-2">
              <p className="text-sm font-semibold">{name}</p>
              {isCurrent ? (
                <Badge variant="secondary">{t(`${K}.CURRENT_PLAN`)}</Badge>
              ) : (
                plan.pricingPage?.popular && <Badge variant="info">{t(`${K}.POPULAR`)}</Badge>
              )}
            </div>
            {summary && <p className="mt-1 text-xs text-muted-foreground">{summary}</p>}
            {highlights.length > 0 && (
              <ul className="mt-3 list-disc space-y-1 pl-4 text-xs text-muted-foreground">
                {highlights.map((highlight) => (
                  <li key={highlight}>{highlight}</li>
                ))}
              </ul>
            )}
            {canChangePlan && !isCurrent && isCustomPlan(plan) && (
              <div className="mt-auto pt-4">
                {contactSalesHref(plan.pricingPage?.contactSalesUrl) ? (
                  <Button size="sm" variant="outline" className="w-full" asChild>
                    <a href={contactSalesHref(plan.pricingPage?.contactSalesUrl)} target="_blank" rel="noopener noreferrer">
                      {t(`${K}.CONTACT_SALES`)}
                    </a>
                  </Button>
                ) : (
                  <p className="text-center text-xs text-muted-foreground">{t(`${K}.CONTACT_SALES_TO_SWITCH`)}</p>
                )}
              </div>
            )}
            {canChangePlan && !isCurrent && !isCustomPlan(plan) && (
              <div className="mt-auto pt-4">
                <Button
                  size="sm"
                  variant="outline"
                  className="w-full"
                  onClick={() => onChoose(entry)}
                  aria-label={t(`${K}.SWITCH_TO_PLAN`, { plan: name })}
                >
                  {t(`${K}.SWITCH_PLAN`)}
                </Button>
              </div>
            )}
          </Card>
        );
      })}
    </div>
  );
}

/**
 * The change-plan flow: opening it prices the change (a preview changes nothing), and only
 * Confirm makes it.
 */
function ChangePlanDialog({
  tenantGroupId,
  subscription,
  target,
  onClose,
}: {
  tenantGroupId: string;
  subscription: IBillingSubscription;
  target: IBillingPlanEntry;
  onClose: () => void;
}) {
  const { t } = useT(I18N_MODULE);
  const { mutate: previewChange, ...preview } = usePreviewPlanChange();
  const change = useChangePlan();
  const planCode = target.plan.code;
  const planName = target.plan.name || planCode;
  const payload = { tenantGroupId, plan: planCode, subscriptionId: subscription.id };

  useEffect(() => {
    previewChange({ tenantGroupId, plan: planCode, subscriptionId: subscription.id });
  }, [previewChange, tenantGroupId, planCode, subscription.id]);

  const [checkoutUrl, setCheckoutUrl] = useState<string | null>(null);
  const previewed = preview.data?.data;
  const summary =
    previewed && !planCheckoutUrl(previewed)
      ? summarizePlanChange(previewed as IBillingTermsChange, subscription.currency)
      : null;

  // A change that must be paid first answers billing's checkout: the plan changes only once the payment succeeds.
  const confirm = () =>
    change.mutate(payload, {
      onSuccess: (response) => {
        const url = planCheckoutUrl(response.data);
        if (url) {
          setCheckoutUrl(url);
          navigateTo(url);
          return;
        }
        showSuccessToast({ description: t(`${K}.PLAN_CHANGED`, { plan: planName }) });
        onClose();
      },
    });
  const busy = change.isPending || Boolean(checkoutUrl);

  const totalText =
    summary && summary.dueNow > 0
      ? t(`${K}.CHARGED`, { amount: formatMinor(summary.dueNow, summary.currency) })
      : t(`${K}.NO_CHARGE_FOR_CHANGE`);

  return (
    <Dialog open onOpenChange={(open) => !open && !busy && onClose()}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{t(`${K}.CHANGE_PLAN_TITLE`, { plan: planName })}</DialogTitle>
          <DialogDescription>{t(`${K}.CHANGE_PLAN_DESCRIPTION`)}</DialogDescription>
        </DialogHeader>

        {(preview.isPending || preview.isIdle) && <RowsSkeleton rows={3} />}
        {preview.isError && (
          <p role="alert" className="text-sm text-destructive">
            {billingErrorMessage(preview.error) ?? t(`${K}.PREVIEW_FAILED`)}
          </p>
        )}
        {summary && (
          <div className="flex flex-col gap-3 text-sm">
            <div className="flex flex-wrap items-center gap-2">
              {isOneOf(summary.kind, CHANGE_KINDS) && (
                <Badge variant="secondary">{t(`${K}.CHANGE_KIND_${keyOf(summary.kind)}`)}</Badge>
              )}
              <span className="text-muted-foreground">
                {summary.effectiveAt
                  ? t(`${K}.TAKES_EFFECT_ON`, { date: formatBillingDate(summary.effectiveAt) })
                  : t(`${K}.TAKES_EFFECT_NOW`)}
              </span>
            </div>
            {summary.lines.length > 0 && (
              <div className="rounded-sm border">
                {summary.lines.map((line, index) => (
                  <div
                    key={`${line.charge}-${index}`}
                    className="flex items-center justify-between gap-3 border-b px-3 py-2 text-xs last:border-0"
                  >
                    <span className="min-w-0">
                      <span className="font-medium">{line.charge}</span>
                      <span className="ml-2 text-muted-foreground">
                        {formatBillingDate(line.start)} – {formatBillingDate(lastDay(line.end))}
                      </span>
                    </span>
                    <span className="shrink-0 tabular-nums">
                      {formatMinor(line.amount, summary.currency)}
                    </span>
                  </div>
                ))}
              </div>
            )}
            <p className="font-medium" data-testid="plan-change-total">
              {totalText}
            </p>
            {summary.credit > 0 && (
              <div className="text-xs text-muted-foreground" data-testid="plan-change-credit">
                <p>
                  {t(`${K}.CREDITED`, { amount: formatMinor(summary.credit, summary.currency) })}
                </p>
                <p>{t(`${K}.CREDIT_NOTE`)}</p>
              </div>
            )}
          </div>
        )}
        {change.isError && (
          <p role="alert" className="text-sm text-destructive">
            {billingErrorMessage(change.error) ?? t(`${K}.CHANGE_FAILED`)}
          </p>
        )}
        {checkoutUrl && (
          <p role="status" className="text-sm text-muted-foreground">
            {t(`${K}.REDIRECTING_TO_CHECKOUT`)}
          </p>
        )}

        <DialogFooter>
          <Button variant="outline" onClick={onClose} disabled={busy}>
            {t("common:CANCEL")}
          </Button>
          <Button onClick={confirm} disabled={!summary || busy}>
            {busy && <Loader className="mr-2 h-4 w-4 animate-spin" />}
            {t(`${K}.CONFIRM_CHANGE`)}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

/** How long a new project's billing may take to be set up before the owner is told to come back. */
const SETUP_TIMEOUT_MS = 60_000;

/**
 * The end of creating a project on a paid plan: waits until billing has set the project up, then opens the checkout for
 * the plan. The project is on its default plan until the payment succeeds, so leaving or failing here loses nothing.
 */
function StartPlanDialog({
  tenantGroupId,
  planCode,
  planName,
  subscription,
  onClose,
}: {
  tenantGroupId: string;
  planCode: string;
  planName: string;
  subscription: IBillingSubscription | null;
  onClose: () => void;
}) {
  const { t } = useT(I18N_MODULE);
  const { mutate: changePlan, ...change } = useChangePlan();
  const [slow, setSlow] = useState(false);
  const started = useRef(false);
  const ready = Boolean(subscription);

  useEffect(() => {
    if (ready) return;
    const timer = setTimeout(() => setSlow(true), SETUP_TIMEOUT_MS);
    return () => clearTimeout(timer);
  }, [ready]);

  useEffect(() => {
    if (!subscription || started.current) return;
    started.current = true;
    if (subscription.plan === planCode) {
      onClose();
      return;
    }
    changePlan(
      { tenantGroupId, plan: planCode, subscriptionId: subscription.id },
      {
        onSuccess: (response) => {
          const url = planCheckoutUrl(response.data);
          if (url) {
            navigateTo(url);
            return;
          }
          showSuccessToast({ description: t(`${K}.PLAN_CHANGED`, { plan: planName }) });
          onClose();
        },
      },
    );
  }, [subscription, changePlan, tenantGroupId, planCode, planName, onClose, t]);

  const stopped = change.isError || (slow && !ready);
  return (
    <Dialog open onOpenChange={(open) => !open && stopped && onClose()}>
      <DialogContent hideCloseButton={!stopped}>
        <DialogHeader>
          <DialogTitle>{t(`${K}.START_PLAN_TITLE`, { plan: planName })}</DialogTitle>
          <DialogDescription>{t(`${K}.START_PLAN_DESCRIPTION`)}</DialogDescription>
        </DialogHeader>
        {stopped ? (
          <p role="alert" className="text-sm text-destructive">
            {change.isError
              ? (billingErrorMessage(change.error) ?? t(`${K}.START_PLAN_FAILED`))
              : t(`${K}.START_PLAN_SLOW`)}
          </p>
        ) : (
          <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground">
            <Loader className="h-4 w-4 animate-spin" />
            {t(`${K}.START_PLAN_WAITING`)}
          </p>
        )}
        {stopped && (
          <DialogFooter>
            <Button variant="outline" onClick={onClose}>
              {t("common:CLOSE")}
            </Button>
          </DialogFooter>
        )}
      </DialogContent>
    </Dialog>
  );
}

// ─── Main Page ────────────────────────────────────────────────────────────────

export function SubscriptionUsagePage() {
  const { t } = useT(I18N_MODULE);
  const { tenantGroupId = "" } = useParams<{ tenantGroupId: string }>();
  const projectId = tenantGroupId || undefined;
  const { isOwner } = useProjectPermissions(projectId);
  const [expandedRows, setExpandedRows] = useState<Set<string>>(new Set());
  const [rangeId, setRangeId] = useState<UsageRangeId>("THIS_MONTH");
  const [target, setTarget] = useState<IBillingPlanEntry | null>(null);
  const [pickingPlan, setPickingPlan] = useState(false);
  const { from, to } = usageRange(rangeId);

  // Set by project creation when the chosen plan must be paid first. Dropped from the history entry at once, so that
  // reloading or coming back to the page does not open the checkout again.
  const location = useLocation();
  const navigate = useNavigate();
  const requestedPlan = (location.state as { startPlan?: string } | null)?.startPlan;
  const [startPlan, setStartPlan] = useState(requestedPlan ?? null);
  const closeStartPlan = useCallback(() => setStartPlan(null), []);
  useEffect(() => {
    if (requestedPlan) navigate(location.pathname, { replace: true, state: null });
  }, [requestedPlan, navigate, location.pathname]);

  const subscriptionQuery = useProjectSubscription(projectId, Boolean(startPlan));
  const usageQuery = useProjectUsage(projectId, from, to);
  const invoicesQuery = useProjectInvoices(projectId);
  const plansQuery = useBillingPlans(Boolean(projectId));

  function toggleRow(id: string) {
    setExpandedRows((prev) => {
      const next = new Set(prev);
      if (next.has(id)) {
        next.delete(id);
      } else {
        next.add(id);
      }
      return next;
    });
  }

  const header = (
    <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
      <div>
        <h4 className="text-lg font-semibold md:text-xl">{t(`${K}.SUBSCRIPTION_USAGE`)}</h4>
        <p className="mt-0.5 text-sm text-muted-foreground">
          {t(`${K}.TRACK_PLATFORM_CONSUMPTION_ACROSS`)}
        </p>
      </div>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="outline" size="sm" className="w-fit gap-2">
            <Clock className="h-4 w-4" />
            {t(`${K}.${rangeId}`)}
            <ChevronDown className="h-4 w-4 text-muted-foreground" />
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end">
          {USAGE_RANGES.map((range) => (
            <DropdownMenuItem
              key={range}
              onClick={() => setRangeId(range)}
              className={cn(range === rangeId && "font-medium")}
            >
              {t(`${K}.${range}`)}
            </DropdownMenuItem>
          ))}
        </DropdownMenuContent>
      </DropdownMenu>
    </div>
  );

  // Billing is not set up on this host: every endpoint answers 503 billing_not_configured.
  if (
    [subscriptionQuery, usageQuery, invoicesQuery, plansQuery].some((query) =>
      isBillingNotConfigured(query.error),
    )
  ) {
    return (
      <main className="flex flex-col gap-6 p-6">
        {header}
        <EmptyState
          icon={Wallet}
          title={t(`${K}.BILLING_NOT_CONFIGURED`)}
          description={t(`${K}.BILLING_NOT_CONFIGURED_DESCRIPTION`)}
          descriptionRole="alert"
        />
      </main>
    );
  }

  const startPlanDialog = startPlan && (
    <StartPlanDialog
      tenantGroupId={tenantGroupId}
      planCode={startPlan}
      planName={
        plansQuery.data?.find(({ plan }) => plan.code === startPlan)?.plan.name || startPlan
      }
      subscription={currentSubscription(subscriptionQuery.data?.subscriptions)}
      onClose={closeStartPlan}
    />
  );

  // The project has no billing subject yet (the Worker sets it up with the project).
  if (httpStatusOf(subscriptionQuery.error) === 404) {
    return (
      <main className="flex flex-col gap-6 p-6">
        {header}
        <EmptyState
          icon={Wallet}
          title={t(`${K}.NO_BILLING_ACCOUNT`)}
          description={t(`${K}.NO_BILLING_ACCOUNT_DESCRIPTION`)}
        />
        {startPlanDialog}
      </main>
    );
  }

  const subscription = currentSubscription(subscriptionQuery.data?.subscriptions);
  const plans = plansQuery.data ?? [];
  const planOf = (code?: string | null) => plans.find((entry) => entry.plan.code === code)?.plan;
  const currentPlan = planOf(subscription?.plan);
  const pendingEvent = pendingPlanChange(subscription);
  const pendingCode = pendingEvent?.change?.plan ?? "";
  const pending = pendingEvent
    ? { plan: planOf(pendingCode)?.name || pendingCode, at: pendingEvent.effectiveAt }
    : null;
  // The server lets only the owner change the plan, and only a live subscription can change.
  // An offline (invoiced) project's plan is changed by our team; the server refuses it here too.
  const offline = Boolean(subscriptionQuery.data?.offline);
  const canChangePlan = isOwner && Boolean(subscription) && !offline;

  const meters = (usageQuery.data?.meters ?? []).map(toUsageRow);
  const invoices = invoicesQuery.data ?? [];
  const latest = latestInvoice(invoices);
  const remaining = (invoice: IBillingInvoice) =>
    toNumber(invoice.amountRemaining ?? invoice.amountDue);
  const outstanding = invoices.filter(
    (invoice) =>
      billingEnumName(invoice.status, INVOICE_STATUSES) === "Finalized" && remaining(invoice) > 0,
  );
  const outstandingCurrency = outstanding[0]?.currency ?? subscription?.currency ?? "";
  const outstandingTotal = outstanding
    .filter((invoice) => invoice.currency === outstandingCurrency)
    .reduce((sum, invoice) => sum + remaining(invoice), 0);

  const period = `${formatBillingDate(usageQuery.data?.from ?? from)} – ${formatBillingDate(
    lastDay(usageQuery.data?.to ?? to),
  )}`;

  let outstandingText = "—";
  if (invoicesQuery.isLoading) outstandingText = "…";
  else if (outstandingCurrency)
    outstandingText = formatMinor(outstandingTotal, outstandingCurrency);

  let latestText = "—";
  if (invoicesQuery.isLoading) latestText = "…";
  else if (latest) latestText = formatMinor(toNumber(latest.total), latest.currency);

  let planSection: React.ReactNode;
  if (subscriptionQuery.isLoading) {
    planSection = (
      <Card>
        <RowsSkeleton rows={2} />
      </Card>
    );
  } else if (subscriptionQuery.isError) {
    planSection = (
      <Card>
        <SectionError error={subscriptionQuery.error} onRetry={() => subscriptionQuery.refetch()} />
      </Card>
    );
  } else {
    planSection = (
      <PlanCard
        subscription={subscription}
        planName={currentPlan?.name}
        planDescription={currentPlan?.pricingPage?.tagline || currentPlan?.description}
        pending={pending}
        canChangePlan={canChangePlan}
        onUpgrade={() => setPickingPlan(true)}
      />
    );
  }

  let usageBody: React.ReactNode;
  if (usageQuery.isLoading) usageBody = <RowsSkeleton />;
  else if (usageQuery.isError)
    usageBody = <SectionError error={usageQuery.error} onRetry={() => usageQuery.refetch()} />;
  else if (meters.length === 0)
    usageBody = (
      <p className="py-6 text-center text-sm text-muted-foreground">{t(`${K}.NO_USAGE`)}</p>
    );
  else
    usageBody = meters.map((row) => (
      <UsageRow
        key={row.id}
        row={row}
        expanded={expandedRows.has(row.id)}
        onToggle={() => toggleRow(row.id)}
      />
    ));

  let invoicesBody: React.ReactNode;
  if (invoicesQuery.isLoading) invoicesBody = <RowsSkeleton />;
  else if (invoicesQuery.isError)
    invoicesBody = (
      <SectionError error={invoicesQuery.error} onRetry={() => invoicesQuery.refetch()} />
    );
  else if (invoices.length === 0)
    invoicesBody = (
      <p className="py-6 text-center text-sm text-muted-foreground">{t(`${K}.NO_INVOICES`)}</p>
    );
  else
    invoicesBody = (
      <>
        <InvoicesTable invoices={invoices} />
        {invoicesQuery.hasNextPage && (
          <div className="flex justify-center pt-3">
            <Button
              variant="outline"
              size="sm"
              onClick={() => invoicesQuery.fetchNextPage()}
              disabled={invoicesQuery.isFetchingNextPage}
            >
              {invoicesQuery.isFetchingNextPage && <Loader className="mr-2 h-4 w-4 animate-spin" />}
              {t(`${K}.LOAD_MORE`)}
            </Button>
          </div>
        )}
      </>
    );

  let plansBody: React.ReactNode;
  if (plansQuery.isLoading)
    plansBody = (
      <Card>
        <RowsSkeleton />
      </Card>
    );
  else if (plansQuery.isError)
    plansBody = (
      <Card>
        <SectionError error={plansQuery.error} onRetry={() => plansQuery.refetch()} />
      </Card>
    );
  else if (plans.length === 0)
    plansBody = (
      <Card>
        <p className="py-6 text-center text-sm text-muted-foreground">{t(`${K}.NO_PLANS`)}</p>
      </Card>
    );
  else
    plansBody = (
      <>
        {offline ? (
          <p className="mb-3 text-xs text-muted-foreground">{t(`${K}.OFFLINE_PLAN_CHANGE`)}</p>
        ) : (
          !isOwner && <p className="mb-3 text-xs text-muted-foreground">{t(`${K}.OWNER_ONLY`)}</p>
        )}
        <PlansGrid
          plans={plans}
          currentPlan={subscription?.plan}
          canChangePlan={canChangePlan}
          onChoose={setTarget}
        />
      </>
    );

  return (
    <main className="flex flex-col gap-6 p-6">
      {/* ── Page header ── */}
      {header}

      {/* ── Plan Card ── */}
      {planSection}

      {/* ── Stats Grid ── */}
      <div className="grid grid-cols-2 gap-4 xl:grid-cols-4">
        <StatCard
          label={t(`${K}.USAGE_PERIOD`)}
          value={period}
          icon={<CalendarRange className="h-5 w-5" strokeWidth={1.8} />}
        />
        <StatCard
          label={t(`${K}.METERS_IN_USE`)}
          value={usageQuery.isLoading ? "…" : String(meters.filter((m) => m.total > 0).length)}
          icon={<Gauge className="h-5 w-5" strokeWidth={1.8} />}
        />
        <StatCard
          label={t(`${K}.OUTSTANDING`)}
          value={outstandingText}
          icon={<Wallet className="h-5 w-5" strokeWidth={1.8} />}
        />
        <StatCard
          label={t(`${K}.LATEST_INVOICE`)}
          value={latestText}
          icon={<Receipt className="h-5 w-5" strokeWidth={1.8} />}
        />
      </div>

      {/* ── Usage ── */}
      <div>
        <SectionTitle>{t(`${K}.USAGE`)}</SectionTitle>
        <Card>
          <div className="mb-2 flex items-center gap-3 border-b pb-4">
            <div className="text-muted-foreground">
              <Gauge className="h-[22px] w-[22px]" strokeWidth={1.7} />
            </div>
            <div className="min-w-0 flex-1">
              <p className="text-sm font-semibold">{t(`${K}.USAGE_BY_METER`)}</p>
              <p className="text-xs text-muted-foreground">{period}</p>
            </div>
            <Badge variant="secondary">{t(`${K}.UTC`)}</Badge>
          </div>
          {usageBody}
        </Card>
      </div>

      {/* ── Invoices ── */}
      <div>
        <SectionTitle>{t(`${K}.INVOICES`)}</SectionTitle>
        <Card>{invoicesBody}</Card>
      </div>

      {/* ── Plans ── */}
      <div id="billing-plans">
        <SectionTitle>{t(`${K}.AVAILABLE_PLANS`)}</SectionTitle>
        {plansBody}
      </div>

      {startPlanDialog}

      {pickingPlan && subscription && (
        <PlanPickerDialog
          open
          mode="upgrade"
          plans={plans}
          isLoading={plansQuery.isLoading}
          isUnavailable={plansQuery.isError || (plansQuery.isSuccess && plans.length === 0)}
          currency={subscription.currency}
          currentPlan={subscription.plan}
          currentOption={subscription.option}
          onConfirm={(planCode) => {
            setPickingPlan(false);
            setTarget(plans.find((entry) => entry.plan.code === planCode) ?? null);
          }}
          onCancel={() => setPickingPlan(false)}
        />
      )}

      {target && subscription && (
        <ChangePlanDialog
          tenantGroupId={tenantGroupId}
          subscription={subscription}
          target={target}
          onClose={() => setTarget(null)}
        />
      )}

      {/* ── Footer ── */}
      <p className="text-xs text-muted-foreground">{t(`${K}.USAGE_FOOTNOTE`)}</p>
    </main>
  );
}
