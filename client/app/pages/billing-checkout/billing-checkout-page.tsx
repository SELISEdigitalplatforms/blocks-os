import { useEffect, useMemo } from "react";
import { useParams } from "react-router";
import { CheckCircle2, Clock, CreditCard, Loader, XCircle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  formatBillingDate,
  formatMinor,
} from "@/pages/subscription-usage/subscription-usage.utils";
import {
  billingBaseUrl,
  CheckoutApiError,
  checkoutStatusOf,
  paymentStateOf,
  type ICheckoutView,
} from "./billing-checkout.service";
import { forgetCheckoutKey, navigateTo, resolveCheckoutKey } from "./checkout-key";
import { useCheckoutSession, useConfirmCheckout } from "./use-billing-checkout";

const I18N_MODULE = "os.billing-checkout";
const K = "BILLING_CHECKOUT";

const newIdempotencyKey = () =>
  globalThis.crypto?.randomUUID?.() ?? `${Date.now()}-${Math.random().toString(36).slice(2)}`;

function errorText(error: unknown, t: (key: string) => string): string {
  if (error instanceof CheckoutApiError) {
    if (error.status === 404) return t(`${K}.NOT_FOUND`);
    if (error.status === 0) return t(`${K}.UNREACHABLE`);
    if (error.code === "quote_changed") return t(`${K}.QUOTE_CHANGED`);
    if (error.message) return error.message;
  }
  return t(`${K}.FAILED`);
}

function Shell({ children }: { children: React.ReactNode }) {
  return (
    <main className="flex min-h-screen items-start justify-center bg-muted/30 px-4 py-12">
      <Card className="w-full max-w-lg">{children}</Card>
    </main>
  );
}

function LinkButton({
  href,
  children,
  variant,
}: {
  href: string;
  children: React.ReactNode;
  variant?: "default" | "outline";
}) {
  return (
    <Button asChild variant={variant}>
      <a href={href}>{children}</a>
    </Button>
  );
}

function Summary({ view }: { view: ICheckoutView }) {
  const { t } = useT(I18N_MODULE);
  const quote = view.quote;
  const planName = view.plan.name || view.plan.code;
  const option = view.plan.optionName || view.plan.option;
  return (
    <div className="flex flex-col gap-3 text-sm">
      <div className="flex items-center justify-between gap-3">
        <span className="text-muted-foreground">{t(`${K}.PROJECT`)}</span>
        <span className="font-medium">{view.subject.name}</span>
      </div>
      <div className="flex items-center justify-between gap-3">
        <span className="text-muted-foreground">{t(`${K}.PLAN`)}</span>
        <span className="font-medium" data-testid="checkout-plan">
          {option ? `${planName} (${option})` : planName}
        </span>
      </div>
      {quote && quote.lines.length > 0 && (
        <div className="rounded-sm border">
          {quote.lines.map((line, index) => (
            <div
              key={`${line.description}-${index}`}
              className="flex items-center justify-between gap-3 border-b px-3 py-2 text-xs last:border-0"
            >
              <span className="min-w-0">{line.description}</span>
              <span className="shrink-0 tabular-nums">
                {formatMinor(line.amount, quote.currency)}
              </span>
            </div>
          ))}
        </div>
      )}
      {quote && (
        <div className="flex items-center justify-between gap-3 text-base font-semibold">
          <span>{t(`${K}.DUE_NOW`)}</span>
          <span className="tabular-nums" data-testid="checkout-due-now">
            {formatMinor(quote.amountDueNow, quote.currency)}
          </span>
        </div>
      )}
      {quote?.nextCharge && (
        <p className="text-xs text-muted-foreground">
          {t(`${K}.NEXT_CHARGE`, {
            amount: formatMinor(quote.nextCharge.amount, quote.currency),
            date: formatBillingDate(quote.nextCharge.date),
          })}
        </p>
      )}
    </div>
  );
}

/**
 * The console's page for billing's hosted checkout (`/billing/checkout/:id#k=<key>`, billing's
 * `Billing:Payments:Pages:Checkout`). A plan change that must be paid first lands here: the page reads
 * the session from billing's public checkout API, confirms the quote on Pay and follows the payment
 * provider's redirect. The provider sends the customer back without the fragment, so the key is kept
 * for the tab (see `checkout-key.ts`); the session is then read again until the payment is settled.
 */
export function BillingCheckoutPage() {
  const { t } = useT(I18N_MODULE);
  const { id = "" } = useParams<{ id: string }>();
  const key = useMemo(() => (id ? resolveCheckoutKey(id) : null), [id]);
  const configured = Boolean(billingBaseUrl());
  const session = useCheckoutSession(configured ? id : undefined, key);
  const confirm = useConfirmCheckout(id, key);
  const view = session.data;
  const status = checkoutStatusOf(view);

  useEffect(() => {
    if (status === "COMPLETED" || status === "EXPIRED" || status === "CANCELLED")
      forgetCheckoutKey(id);
  }, [id, status]);

  const pay = () => {
    if (!view?.quote) return;
    confirm.mutate(
      { quoteId: view.quote.quoteId, idempotencyKey: newIdempotencyKey() },
      {
        onSuccess: (confirmed) => {
          if (paymentStateOf(confirmed) === "REDIRECT" && confirmed.payment.redirectUrl) {
            navigateTo(confirmed.payment.redirectUrl);
          }
        },
      },
    );
  };

  const header = (
    <CardHeader>
      <CardTitle className="flex items-center gap-2">
        <CreditCard className="h-5 w-5" />
        {t(`${K}.TITLE`)}
      </CardTitle>
      <CardDescription>{t(`${K}.DESCRIPTION`)}</CardDescription>
    </CardHeader>
  );

  if (!configured || !key) {
    return (
      <Shell>
        {header}
        <CardContent>
          <Banner variant="destructive" title={t(`${K}.UNAVAILABLE`)}>
            {configured ? t(`${K}.MISSING_KEY`) : t(`${K}.NOT_CONFIGURED`)}
          </Banner>
        </CardContent>
      </Shell>
    );
  }

  if (session.isPending) {
    return (
      <Shell>
        {header}
        <CardContent className="flex flex-col gap-3" data-testid="checkout-loading">
          <Skeleton className="h-5 w-2/3" />
          <Skeleton className="h-5 w-1/2" />
          <Skeleton className="h-8 w-full" />
        </CardContent>
      </Shell>
    );
  }

  if (session.isError || !view) {
    return (
      <Shell>
        {header}
        <CardContent className="flex flex-col gap-4">
          <p role="alert" className="text-sm text-destructive">
            {errorText(session.error, t)}
          </p>
          <div>
            <Button variant="outline" onClick={() => void session.refetch()}>
              {t("common:RETRY")}
            </Button>
          </div>
        </CardContent>
      </Shell>
    );
  }

  if (status === "COMPLETED") {
    return (
      <Shell>
        {header}
        <CardContent className="flex flex-col gap-4">
          <Banner
            variant="success"
            icon={<CheckCircle2 className="h-4 w-4" />}
            title={t(`${K}.COMPLETED_TITLE`)}
          >
            {t(`${K}.COMPLETED`, { plan: view.plan.name || view.plan.code })}
          </Banner>
          <div>
            <LinkButton href={view.successUrl}>{t(`${K}.BACK_TO_SUBSCRIPTION`)}</LinkButton>
          </div>
        </CardContent>
      </Shell>
    );
  }

  if (status === "EXPIRED" || status === "CANCELLED") {
    return (
      <Shell>
        {header}
        <CardContent className="flex flex-col gap-4">
          <Banner
            variant="warning"
            icon={<XCircle className="h-4 w-4" />}
            title={t(`${K}.CLOSED_TITLE`)}
          >
            {status === "EXPIRED" ? t(`${K}.EXPIRED`) : t(`${K}.CANCELLED`)}
          </Banner>
          <div>
            <LinkButton href={view.cancelUrl}>{t(`${K}.BACK_TO_SUBSCRIPTION`)}</LinkButton>
          </div>
        </CardContent>
      </Shell>
    );
  }

  const awaiting = status === "AWAITING_PAYMENT";
  const redirectUrl = paymentStateOf(view) === "REDIRECT" ? view.payment.redirectUrl : null;
  const failure = view.lastPaymentFailure ?? view.payment.failure;
  const embedded = paymentStateOf(confirm.data) === "EMBEDDED";

  return (
    <Shell>
      {header}
      <CardContent className="flex flex-col gap-4">
        <Summary view={view} />
        {awaiting && (
          <Banner
            variant="info"
            icon={<Clock className="h-4 w-4" />}
            title={t(`${K}.PROCESSING_TITLE`)}
          >
            {t(`${K}.PROCESSING`)}
          </Banner>
        )}
        {failure && !awaiting && (
          <Banner variant="destructive" title={t(`${K}.PAYMENT_FAILED`)}>
            {failure.message}
          </Banner>
        )}
        {embedded && (
          <p role="alert" className="text-sm text-destructive">
            {t(`${K}.EMBEDDED_NOT_SUPPORTED`)}
          </p>
        )}
        {confirm.isError && (
          <p role="alert" className="text-sm text-destructive">
            {errorText(confirm.error, t)}
          </p>
        )}
        <div className="flex flex-wrap items-center justify-end gap-2">
          <LinkButton href={view.cancelUrl} variant="outline">
            {t(`${K}.CANCEL`)}
          </LinkButton>
          {awaiting && redirectUrl ? (
            <Button onClick={() => navigateTo(redirectUrl)}>{t(`${K}.CONTINUE_PAYMENT`)}</Button>
          ) : (
            !awaiting && (
              <Button onClick={pay} disabled={!view.quote || confirm.isPending}>
                {confirm.isPending && <Loader className="mr-2 h-4 w-4 animate-spin" />}
                {view.quote
                  ? t(`${K}.PAY`, {
                      amount: formatMinor(view.quote.amountDueNow, view.quote.currency),
                    })
                  : t(`${K}.PAY_UNPRICED`)}
              </Button>
            )
          )}
        </div>
      </CardContent>
    </Shell>
  );
}

export default BillingCheckoutPage;
