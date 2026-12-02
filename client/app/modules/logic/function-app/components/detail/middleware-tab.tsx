import { useState } from "react";
import { Link } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { ChevronDown, ChevronRight } from "lucide-react";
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

const LIST_CLASS = "flex flex-col divide-y rounded-md border";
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

const Row = ({ index, name, phase, detail, children, highlight }: { index: string; name: string; phase?: React.ReactNode; detail?: string; children?: React.ReactNode; highlight?: boolean }) => (
  <li className={cn("flex flex-wrap items-center gap-3 px-3 py-2.5", highlight && "bg-blocks-primary-25")}>
    <code className="w-6 font-mono text-xs text-low-emphasis">{index}</code>
    <code className="font-mono text-sm font-semibold">{name}</code>
    {phase}
    <span className="min-w-0 flex-1 text-xs text-medium-emphasis">{detail}</span>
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
  const tagsLabel = t("CONFIG.TAGS");
  const chain = chainFor(entry, middleware, { environment, ignoreSkips: true });
  const notApplied = sortMiddleware(middleware)
    .map((item) => ({ item, reason: noMatchReason(item, { ...entry, skipMiddleware: [] }, environment) }))
    .filter((row): row is { item: IMiddlewareEntry; reason: NoMatchReason } => row.reason !== null);

  const setSkip = (name: string, skip: boolean) =>
    onChange({ skipMiddleware: skip ? [...skips.filter((item) => item !== name), name] : skips.filter((item) => item !== name) });

  const chainStep = (item: IChainItem, index: number) => {
    const skipped = skips.includes(item.entry.name);
    const why = ruleSummary(item.entry.match, t).toLowerCase();
    const detail = [why, item.conditional ? t("CONFIG.SOME_CALLS") : "", skipped ? t("FN_MIDDLEWARE.SKIPPED_HERE") : ""].filter(Boolean).join(" · ");
    return (
      <Row key={`${item.phase}-${item.entry.name}`} index={String(index)} name={item.entry.name} phase={<PhaseBadges phases={[item.phase]} />} detail={detail}>
        <label className="flex items-center gap-2 text-xs text-medium-emphasis">
          <span className={skipped ? "font-semibold text-warning-800" : ""}>{t("CONFIG.SKIP")}</span>
          <Switch checked={skipped} onCheckedChange={(skip) => setSkip(item.entry.name, skip)} aria-label={t("CONFIG.SKIP_NAME", { name: item.entry.name })} />
        </label>
      </Row>
    );
  };
  const afterItems = chain.after.filter((item) => item.phase === "after");
  const errorItems = chain.after.filter((item) => item.phase === "error");
  const route = entry.routes[0];

  return (
    <div className="flex flex-col gap-4">
      <Card>
        <CardContent className="flex flex-col gap-3 p-5">
          <div className="flex flex-wrap items-start justify-between gap-2">
            <div className="flex flex-col gap-1">
              <span className="text-base font-semibold">{t("FN_MIDDLEWARE.CHAIN_TITLE")}</span>
              <span className="text-xs text-medium-emphasis">{t("FN_MIDDLEWARE.CHAIN_HINT")}</span>
            </div>
            <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST)} className="text-xs font-semibold text-primary hover:underline">
              {t("FILES.ALL_MIDDLEWARE")}
            </Link>
          </div>
          <ol className={LIST_CLASS} aria-label={t("FN_MIDDLEWARE.CHAIN_TITLE")}>
            <Row index="1" name={t("CONFIG.PLATFORM_AUTH")} phase={<PhaseBadges phases={["before"]} />} detail={t("FN_MIDDLEWARE.PLATFORM_DETAIL")} />
            {chain.before.map((item, index) => chainStep(item, index + 2))}
            <Row index="→" name={entry.name} detail={[t("FN_MIDDLEWARE.THE_FUNCTION"), route ? `${route.method} ${route.path}` : ""].filter(Boolean).join(" · ")} highlight />
          </ol>
          {afterItems.length > 0 && (
            <>
              <span className="text-xs font-semibold text-medium-emphasis">{t("FN_MIDDLEWARE.AFTER")}</span>
              <ol className={LIST_CLASS}>{afterItems.map((item, index) => chainStep(item, chain.before.length + index + 2))}</ol>
            </>
          )}
          {errorItems.length > 0 && (
            <>
              <span className="text-xs font-semibold text-medium-emphasis">{t("FN_MIDDLEWARE.ON_ERROR")}</span>
              <ol className={LIST_CLASS}>
                {errorItems.map((item, index) => chainStep(item, chain.before.length + afterItems.length + index + 2))}
              </ol>
            </>
          )}
          <button type="button" className="flex items-center gap-2 text-left text-sm font-semibold" aria-expanded={showNotApplied} onClick={() => setShowNotApplied((open) => !open)}>
            {showNotApplied ? <ChevronDown className="h-4 w-4" /> : <ChevronRight className="h-4 w-4" />}
            {t("FN_MIDDLEWARE.NOT_APPLIED", { count: notApplied.length })}
          </button>
          {showNotApplied && (
            <ul className={LIST_CLASS}>
              {notApplied.length === 0 && <li className="px-3 py-2 text-xs text-medium-emphasis">{t("FN_MIDDLEWARE.ALL_APPLY")}</li>}
              {notApplied.map(({ item, reason }) => (
                <li key={item.name} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
                  <code className="font-mono">{item.name}</code>
                  <PhaseBadges phases={item.phases} />
                  <span className="text-xs text-medium-emphasis">{t(REASON_KEYS[reason])}</span>
                </li>
              ))}
            </ul>
          )}
          <p className="text-xs text-medium-emphasis">{t("CONFIG.SKIPS_ON_DEPLOY")}</p>
        </CardContent>
      </Card>

      <div className="grid items-start gap-4 lg:grid-cols-2">
        <Card>
          <CardContent className="flex flex-col gap-2 p-5">
            <Label className="text-base font-semibold">{tagsLabel}</Label>
            <ChipsInput
              label={tagsLabel}
              values={settings.tags ?? []}
              onChange={(tags) => onChange({ tags })}
              suggestions={tagsInUse}
              pattern={TAG}
              max={MAX_TAGS}
              placeholder={t("CONFIG.TAG_NAME")}
              removeLabel={(name) => t("TRIGGER.REMOVE", { name })}
            />
            <span className="text-xs text-medium-emphasis">{t("FN_MIDDLEWARE.TAGS_HINT")}</span>
          </CardContent>
        </Card>
        <Card>
          <CardContent className="flex flex-col gap-2 p-5">
            <span className="text-base font-semibold">{t("FN_MIDDLEWARE.MATCHED_BY")}</span>
            <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1.5 text-sm">
              <dt className="text-medium-emphasis">{t("RULES.TRIGGERS")}</dt>
              <dd>{entry.triggers.join(", ") || "—"}</dd>
              <dt className="text-medium-emphasis">{t("TRIGGER.ROUTE")}</dt>
              <dd>{route ? <code className="font-mono text-xs">{`${route.method} ${route.path}`}</code> : "—"}</dd>
              <dt className="text-medium-emphasis">{t("RULES.ACCESS")}</dt>
              <dd>{entry.visibility === "public" ? t("RULES.PUBLIC") : t("RULES.PRIVATE")}</dd>
              <dt className="text-medium-emphasis">{tagsLabel}</dt>
              <dd>{entry.tags.length ? <code className="font-mono text-xs">{entry.tags.join(", ")}</code> : "—"}</dd>
            </dl>
          </CardContent>
        </Card>
      </div>
    </div>
  );
};
