import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { PhaseBadges } from "@/modules/logic/function-app/components/middleware/phase-badges";
import { ENVIRONMENTS } from "@/modules/logic/function-app/components/middleware/rule-editor";
import type { IFunctionEntry, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import { chainFor, hasRequestMatch, noMatchReason, type NoMatchReason } from "@/modules/logic/function-app/utils/middleware-match";
import { invokedBy, primaryRoute } from "@/modules/logic/function-app/utils/function-list";

const ANY_ENVIRONMENT = "any";

const REASON_KEYS: Record<NoMatchReason, string> = {
  skipped: "PREVIEW.SKIPPED",
  excluded: "PREVIEW.EXCLUDED",
  notIncluded: "PREVIEW.NOT_INCLUDED",
  tags: "PREVIEW.TAGS",
  triggers: "PREVIEW.TRIGGERS",
  access: "PREVIEW.ACCESS",
  environment: "PREVIEW.ENVIRONMENT",
  phases: "PREVIEW.PHASES",
};

const describe = (fn: IFunctionEntry) => {
  const route = primaryRoute(fn);
  const how = route ? `${route.method ?? ""} ${route.path}`.trim() : invokedBy(fn, []);
  return [how, fn.visibility === "public" ? "Public" : "Private", ...fn.tags].filter(Boolean).join(" · ");
};

interface IMatchPreviewProps {
  entry: IMiddlewareEntry;
  functions: IFunctionEntry[];
  /** Every middleware, with this one's draft in place. */
  all: IMiddlewareEntry[];
}

/** Which functions this middleware runs for — updated as the rules are edited — and the chain of one function. */
export const MatchPreview = ({ entry, functions, all }: IMatchPreviewProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [environment, setEnvironment] = useState<string>(ANY_ENVIRONMENT);
  const [chainOf, setChainOf] = useState<string>(functions[0]?.id ?? "");
  const env = environment === ANY_ENVIRONMENT ? undefined : environment;
  const results = functions.map((fn) => ({ fn, reason: noMatchReason(entry, fn, env) }));
  const count = results.filter((item) => item.reason === null).length;
  const chainFn = functions.find((fn) => fn.id === chainOf) ?? functions[0];
  const chain = chainFn ? chainFor(chainFn, all, { environment: env }) : null;
  const conditional = hasRequestMatch(entry);

  return (
    <Card>
      <CardContent className="flex flex-col gap-4 p-5">
        <div className="flex items-center justify-between gap-2">
          <span className="text-base font-semibold">{t("PREVIEW.TITLE")}</span>
          <Select value={environment} onValueChange={setEnvironment}>
            <SelectTrigger className="h-8 w-32" aria-label={t("RULES.ENVIRONMENTS")}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ANY_ENVIRONMENT}>{t("PREVIEW.ANY_ENVIRONMENT")}</SelectItem>
              {ENVIRONMENTS.map((item) => (
                <SelectItem key={item} value={item}>
                  {item}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Badge variant="info" className="rounded-md">
            {t("PREVIEW.APPLIES", { count, total: functions.length })}
          </Badge>
          <span className="text-xs text-medium-emphasis">{t("PREVIEW.LIVE")}</span>
        </div>
        {conditional && <p className="text-xs text-medium-emphasis">{t("PREVIEW.CONDITIONAL")}</p>}
        <ul className="flex flex-col divide-y rounded-md border" aria-label={t("PREVIEW.TITLE")}>
          {results.map(({ fn, reason }) => (
            <li key={fn.id} className={cn("flex flex-col gap-0.5 px-3 py-2 text-xs", reason && "opacity-60")}>
              <code className="font-mono text-sm">{fn.name}</code>
              <span className={reason ? "text-warning-800" : "text-medium-emphasis"}>{reason ? t(REASON_KEYS[reason]) : describe(fn)}</span>
            </li>
          ))}
        </ul>
        {chain && (
          <div className="flex flex-col gap-2">
            <div className="flex items-center gap-2 text-xs font-semibold">
              <span>{t("PREVIEW.CHAIN_FOR")}</span>
              <Select value={chainFn?.id ?? ""} onValueChange={setChainOf}>
                <SelectTrigger className="h-8 w-48" aria-label={t("PREVIEW.CHAIN_FOR")}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {functions.map((fn) => (
                    <SelectItem key={fn.id} value={fn.id}>
                      {fn.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
            <ol className="flex flex-col divide-y rounded-md border text-sm">
              <li className="flex items-center gap-3 px-3 py-2">
                <code className="w-5 font-mono text-xs text-low-emphasis">1</code>
                <span className="flex-1">{t("CONFIG.PLATFORM_AUTH")}</span>
                <PhaseBadges phases={["before"]} />
              </li>
              {chain.before.map((item, index) => (
                <li key={`b-${item.entry.name}`} className={cn("flex items-center gap-3 px-3 py-2", item.entry.name === entry.name && "bg-blocks-primary-25")}>
                  <code className="w-5 font-mono text-xs text-low-emphasis">{index + 2}</code>
                  <span className="flex-1">{item.entry.name}</span>
                  <PhaseBadges phases={["before"]} />
                </li>
              ))}
              <li className="flex items-center gap-3 bg-surface-app px-3 py-2">
                <code className="w-5 font-mono text-xs text-low-emphasis">{chain.before.length + 2}</code>
                <span className="flex-1">{chainFn?.name}</span>
                <span className="text-xs text-medium-emphasis">{t("PREVIEW.FUNCTION")}</span>
              </li>
              {chain.after.map((item, index) => (
                <li key={`a-${item.phase}-${item.entry.name}`} className={cn("flex items-center gap-3 px-3 py-2", item.entry.name === entry.name && "bg-blocks-primary-25")}>
                  <code className="w-5 font-mono text-xs text-low-emphasis">{chain.before.length + index + 3}</code>
                  <span className="flex-1">{item.entry.name}</span>
                  <PhaseBadges phases={[item.phase]} />
                </li>
              ))}
            </ol>
          </div>
        )}
      </CardContent>
    </Card>
  );
};
