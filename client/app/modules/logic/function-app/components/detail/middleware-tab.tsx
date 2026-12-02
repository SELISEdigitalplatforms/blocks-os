import { useState } from "react";
import { Link } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { ArrowDown, ChevronDown, ChevronRight } from "lucide-react";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Label } from "@/components/ui-kits/label/label";
import { Switch } from "@/components/ui-kits/switch/switch";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChipsInput } from "@/modules/logic/function-app/components/chips-input/chips-input";
import { PhaseBadges } from "@/modules/logic/function-app/components/middleware/phase-badges";
import { ruleSummary } from "@/modules/logic/function-app/components/middleware/rule-summary";
import type { IFunctionEntry, IFunctionSettings, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import { chainFor, noMatchReason, sortMiddleware, type IChainItem, type NoMatchReason } from "@/modules/logic/function-app/utils/middleware-match";

const TAG = /^[A-Za-z0-9_.:-]{1,64}$/;
const MAX_TAGS = 20;

export const REASON_KEYS: Record<NoMatchReason, string> = {
  skipped: "PREVIEW.SKIPPED",
  excluded: "PREVIEW.EXCLUDED",
  notIncluded: "PREVIEW.NOT_INCLUDED",
  tags: "PREVIEW.TAGS",
  triggers: "PREVIEW.TRIGGERS",
  access: "PREVIEW.ACCESS",
  environment: "PREVIEW.ENVIRONMENT",
  phases: "PREVIEW.PHASES",
};

const Arrow = () => (
  <li aria-hidden="true" className="flex justify-center text-low-emphasis">
    <ArrowDown className="h-4 w-4" />
  </li>
);

const Step = ({ title, detail, children, highlight }: { title: string; detail?: string; children?: React.ReactNode; highlight?: boolean }) => (
  <li className={cn("flex flex-wrap items-center gap-3 rounded-md border px-4 py-3", highlight && "border-primary bg-blocks-primary-25")}>
    <div className="flex min-w-0 flex-1 flex-col gap-0.5">
      <span className="text-sm font-semibold">{title}</span>
      {detail && <span className="text-xs text-medium-emphasis">{detail}</span>}
    </div>
    {children}
  </li>
);

interface IMiddlewareTabProps {
  entry: IFunctionEntry;
  settings: IFunctionSettings;
  middleware: IMiddlewareEntry[];
  onChange: (patch: Partial<IFunctionSettings>) => void;
  tagsInUse: string[];
}

/**
 * Middleware of one function: its tags, then the chain as a flow — Platform auth, the before-middleware that match
 * (with why, and a Skip switch), the function, the after/error middleware — and what does not apply, with the reason.
 */
export const MiddlewareTab = ({ entry, settings, middleware, onChange, tagsInUse }: IMiddlewareTabProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const environment = useProjectStore().selectedProject?.environment?.toLowerCase();
  const [showNotApplied, setShowNotApplied] = useState(false);
  const skips = settings.skipMiddleware ?? [];
  const chain = chainFor(entry, middleware, { environment, ignoreSkips: true });
  const notApplied = sortMiddleware(middleware)
    .map((item) => ({ item, reason: noMatchReason(item, { ...entry, skipMiddleware: [] }, environment) }))
    .filter((row): row is { item: IMiddlewareEntry; reason: NoMatchReason } => row.reason !== null);

  const setSkip = (name: string, skip: boolean) =>
    onChange({ skipMiddleware: skip ? [...skips.filter((item) => item !== name), name] : skips.filter((item) => item !== name) });

  const chainStep = (item: IChainItem) => {
    const skipped = skips.includes(item.entry.name);
    const why = ruleSummary(item.entry.match, t);
    return (
      <Step key={`${item.phase}-${item.entry.name}`} title={item.entry.name} detail={[`${t("FN_MIDDLEWARE.MATCHES")} ${why}`, item.conditional ? t("CONFIG.SOME_CALLS") : ""].filter(Boolean).join(" · ")}>
        <PhaseBadges phases={[item.phase]} />
        <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE(item.entry.name))} className="text-xs font-semibold text-primary hover:underline">
          {t("FN_MIDDLEWARE.OPEN")}
        </Link>
        <label className="flex items-center gap-2 text-xs text-medium-emphasis">
          <span className={skipped ? "font-semibold text-warning-800" : ""}>{t("CONFIG.SKIP")}</span>
          <Switch checked={skipped} onCheckedChange={(skip) => setSkip(item.entry.name, skip)} aria-label={t("CONFIG.SKIP_NAME", { name: item.entry.name })} />
        </label>
      </Step>
    );
  };

  return (
    <div className="flex flex-col gap-4">
      <Card>
        <CardContent className="flex flex-col gap-2 p-5">
          <div className="flex flex-wrap items-start justify-between gap-2">
            <div className="flex flex-col gap-1">
              <Label className="text-base font-semibold">{t("CONFIG.TAGS")}</Label>
              <span className="text-xs text-medium-emphasis">{t("CONFIG.TAGS_HINT")}</span>
            </div>
            <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST)} className="text-xs font-semibold text-primary hover:underline">
              {t("FILES.ALL_MIDDLEWARE")}
            </Link>
          </div>
          <ChipsInput
            label={t("CONFIG.TAGS")}
            values={settings.tags ?? []}
            onChange={(tags) => onChange({ tags })}
            suggestions={tagsInUse}
            pattern={TAG}
            max={MAX_TAGS}
            placeholder={t("CONFIG.TAG_NAME")}
            removeLabel={(name) => t("TRIGGER.REMOVE", { name })}
          />
        </CardContent>
      </Card>

      <Card>
        <CardContent className="flex flex-col gap-3 p-5">
          <div className="flex flex-col gap-1">
            <span className="text-base font-semibold">{t("CONFIG.CHAIN")}</span>
            <span className="text-xs text-medium-emphasis">{t("CONFIG.MIDDLEWARE_HINT")}</span>
          </div>
          <ol className="flex flex-col gap-1.5" aria-label={t("CONFIG.CHAIN")}>
            <Step title={t("CONFIG.PLATFORM_AUTH")} detail={t("CONFIG.ALWAYS")}>
              <PhaseBadges phases={["before"]} />
            </Step>
            {chain.before.map((item) => [<Arrow key={`a-${item.entry.name}`} />, chainStep(item)])}
            <Arrow />
            <Step title={entry.name} detail={t("FN_MIDDLEWARE.THE_FUNCTION")} highlight />
            {chain.after.map((item) => [<Arrow key={`a-${item.phase}-${item.entry.name}`} />, chainStep(item)])}
          </ol>
          <p className="text-xs text-medium-emphasis">{t("CONFIG.SKIPS_ON_DEPLOY")}</p>
        </CardContent>
      </Card>

      <Card>
        <CardContent className="flex flex-col gap-2 p-5">
          <button type="button" className="flex items-center gap-2 text-left text-sm font-semibold" aria-expanded={showNotApplied} onClick={() => setShowNotApplied((open) => !open)}>
            {showNotApplied ? <ChevronDown className="h-4 w-4" /> : <ChevronRight className="h-4 w-4" />}
            {t("FN_MIDDLEWARE.NOT_APPLIED", { count: notApplied.length })}
          </button>
          {showNotApplied && (
            <ul className="flex flex-col divide-y rounded-md border">
              {notApplied.length === 0 && <li className="px-3 py-2 text-xs text-medium-emphasis">{t("FN_MIDDLEWARE.ALL_APPLY")}</li>}
              {notApplied.map(({ item, reason }) => (
                <li key={item.name} className="flex flex-wrap items-center justify-between gap-2 px-3 py-2 text-sm">
                  <span className="flex items-center gap-2">
                    <code className="font-mono">{item.name}</code>
                    <PhaseBadges phases={item.phases} />
                  </span>
                  <span className="text-xs text-medium-emphasis">{t(REASON_KEYS[reason])}</span>
                </li>
              ))}
            </ul>
          )}
        </CardContent>
      </Card>
    </div>
  );
};
