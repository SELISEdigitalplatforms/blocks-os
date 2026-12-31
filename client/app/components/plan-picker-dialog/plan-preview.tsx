import { Check } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { formatUiNumber } from "@/lib/ui-locale";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import type {
  IBillingPlan,
  IBillingPlanOption,
  IBillingUsagePrice,
} from "@/pages/subscription-usage/subscription-usage.service";
import {
  PLAN_TYPES,
  billingEnumName,
  cadenceName,
  formatMinor,
  formatUnitPrice,
  isCustomPlan,
  toNumber,
  type PlanPreview as PlanPreviewData,
} from "@/pages/subscription-usage/subscription-usage.utils";

const K = "CREATE_PROJECT_PLAN_DIALOG";
const NAMED_CADENCES = ["MONTHLY", "QUARTERLY", "SEMIANNUAL", "ANNUAL"];

type Translate = ReturnType<typeof useT>["t"];

/** The billing period a project gets: the one it has, when the plan offers it, else the plan's first. */
export const appliedOption = (
  preview: PlanPreviewData | undefined,
  currentOption?: string | null,
): IBillingPlanOption | undefined =>
  preview?.options.find((option) => option.alias === currentOption) ?? preview?.options[0];

/** The fixed fee of an option as a text (`CHF 29.00 per month`); null when it has none. */
export function optionPriceText(
  option: IBillingPlanOption | undefined,
  currency: string,
  t: Translate,
): string | null {
  if (!option?.price) return null;
  const cadence = cadenceName(option.price.cadence);
  const amount = formatMinor(toNumber(option.price.amount), currency);
  return NAMED_CADENCES.includes(cadence) ? `${amount} ${t(`${K}.PER_${cadence}`)}` : amount;
}

/** What a plan costs in one line: its fee, "Custom pricing", or null when it is not known. */
export function planPriceText(
  plan: IBillingPlan,
  preview: PlanPreviewData | undefined,
  currentOption: string | null | undefined,
  t: Translate,
): string | null {
  if (isCustomPlan(plan) || preview?.hidePrice) return t(`${K}.CUSTOM_PRICE`);
  if (isFreePlan(plan)) return preview ? formatMinor(0, preview.currency) : null;
  return preview
    ? optionPriceText(appliedOption(preview, currentOption), preview.currency, t)
    : null;
}

const isFreePlan = (plan: IBillingPlan) => billingEnumName(plan.type, PLAN_TYPES) === "Free";

function Heading({ children }: Readonly<{ children: React.ReactNode }>) {
  return (
    <p className="mb-2 text-xs font-semibold uppercase tracking-wider text-muted-foreground">
      {children}
    </p>
  );
}

function Row({ label, children }: Readonly<{ label: string; children: React.ReactNode }>) {
  return (
    <li className="flex items-start justify-between gap-4 py-1.5">
      <span className="min-w-0">{label}</span>
      <span className="shrink-0 text-right tabular-nums text-muted-foreground">{children}</span>
    </li>
  );
}

function UsagePrice({
  usage,
  currency,
}: Readonly<{ usage: IBillingUsagePrice; currency: string }>) {
  const { t } = useT("os.create-project");
  const tiers = usage.tiers ?? [];
  if (tiers.length > 0) {
    return (
      <>
        {tiers.map((tier, index) => {
          const price = formatUnitPrice(tier.unitPrice, currency);
          const hasEnd = tier.upTo !== null && tier.upTo !== undefined;
          const upTo = hasEnd ? formatUiNumber(toNumber(tier.upTo)) : "";
          let text = t(`${K}.TIER_REST`, { price });
          if (hasEnd && index === 0 && toNumber(tier.unitPrice) === 0)
            text = t(`${K}.TIER_FREE`, { upTo });
          else if (hasEnd) text = t(`${K}.TIER_UP_TO`, { upTo, price });
          else if (tiers.length === 1) text = t(`${K}.TIER_ALL`, { price });
          return (
            <span key={`${upTo}-${price}`} className="block">
              {text}
            </span>
          );
        })}
      </>
    );
  }
  // A rate per model or per package has no single price on billing's pricing page.
  if (usage.unitPrice === null || usage.unitPrice === undefined)
    return <>{t(`${K}.RATE_VARIES`)}</>;
  const price = formatUnitPrice(usage.unitPrice, currency);
  const size = toNumber(usage.unitSize ?? 1);
  return (
    <>
      {size > 1
        ? t(`${K}.UNIT_PRICE_SIZE`, { price, size: formatUiNumber(size), unit: usage.name })
        : t(`${K}.UNIT_PRICE`, { price, unit: usage.name })}
    </>
  );
}

function FeatureValue({ value }: Readonly<{ value?: string | null }>) {
  const { t } = useT("os.create-project");
  if (!value || value === "true") {
    return <Check className="h-4 w-4 text-primary" aria-label={t(`${K}.INCLUDED`)} />;
  }
  if (value === "unlimited") return <>{t(`${K}.UNLIMITED`)}</>;
  return <>{/^\d+(\.\d+)?$/.test(value) ? formatUiNumber(Number(value)) : value}</>;
}

/**
 * Everything a plan costs and includes, as billing's pricing page has it. Its trial is left out: both a new
 * project and an upgrade reach the plan by a plan change, and billing starts a trial only on a new subscription.
 */
export function PlanPreview({
  plan,
  preview,
  currentOption,
  isLoading,
  isUnavailable,
}: Readonly<{
  plan: IBillingPlan;
  preview?: PlanPreviewData;
  currentOption?: string | null;
  isLoading?: boolean;
  /** The previews could not be loaded: only what the plan list says is shown. */
  isUnavailable?: boolean;
}>) {
  const { t } = useT("os.create-project");
  const tagline = preview?.tagline || plan.pricingPage?.tagline;
  const description = preview?.description || plan.description;
  const highlights = preview?.highlights ?? plan.pricingPage?.highlights ?? [];
  const option = appliedOption(preview, currentOption);
  const showPrices = Boolean(preview) && !isCustomPlan(plan) && !preview?.hidePrice;
  const others = showPrices
    ? (preview?.options ?? [])
        .filter((other) => other.alias !== option?.alias)
        .map((other) => optionPriceText(other, preview?.currency ?? "", t))
        .filter((text): text is string => Boolean(text))
    : [];
  const price = planPriceText(plan, preview, currentOption, t);
  const unitPrices = showPrices ? (option?.unitPrices ?? []) : [];
  const usagePrices = showPrices ? (option?.usagePrices ?? []) : [];

  return (
    <section
      aria-label={plan.name || plan.code}
      data-testid="plan-preview"
      className="flex flex-col gap-5 rounded-lg border p-5 text-sm"
    >
      <div>
        <h3 className="text-lg font-semibold">{plan.name || plan.code}</h3>
        {tagline && <p className="mt-1">{tagline}</p>}
        {description && description !== tagline && (
          <p className="mt-1 text-muted-foreground">{description}</p>
        )}
        {price && <p className="mt-3 text-2xl font-bold tabular-nums tracking-tight">{price}</p>}
        {others.map((text) => (
          <p key={text} className="mt-0.5 text-muted-foreground">
            {text}
          </p>
        ))}
      </div>

      {isLoading && (
        <div className="flex flex-col gap-3" data-testid="plan-preview-loading">
          {[0, 1, 2, 3].map((i) => (
            <Skeleton key={i} className="h-5 w-full" />
          ))}
        </div>
      )}
      {!isLoading && !preview && (
        <p role="status" className="text-muted-foreground">
          {t(isUnavailable ? `${K}.PREVIEW_UNAVAILABLE` : `${K}.NO_PREVIEW`)}
        </p>
      )}

      {highlights.length > 0 && (
        <ul className="flex flex-col gap-1.5">
          {highlights.map((highlight) => (
            <li key={highlight} className="flex items-start gap-2">
              <Check className="mt-0.5 h-4 w-4 shrink-0 text-primary" aria-hidden />
              {highlight}
            </li>
          ))}
        </ul>
      )}

      {preview && preview.features.length > 0 && (
        <div>
          <Heading>{t(`${K}.FEATURES`)}</Heading>
          <ul className="divide-y">
            {preview.features.map((feature) => (
              <Row key={feature.code} label={feature.name}>
                <FeatureValue value={feature.value} />
              </Row>
            ))}
          </ul>
        </div>
      )}

      {preview && unitPrices.length + usagePrices.length > 0 && (
        <div>
          <Heading>{t(`${K}.USAGE_PRICES`)}</Heading>
          <ul className="divide-y">
            {unitPrices.map((unit) => (
              <Row key={`${unit.name}-${unit.unit}`} label={unit.name}>
                {t(`${K}.UNIT_PRICE`, {
                  price: formatUnitPrice(unit.unitPrice, preview.currency),
                  unit: unit.unit,
                })}
              </Row>
            ))}
            {usagePrices.map((usage) => (
              <Row key={usage.meter} label={usage.name}>
                <UsagePrice usage={usage} currency={preview.currency} />
              </Row>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}
