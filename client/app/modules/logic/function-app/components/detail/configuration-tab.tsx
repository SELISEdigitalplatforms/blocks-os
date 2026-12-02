import { useState } from "react";
import { Link } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Plus, X } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { Switch } from "@/components/ui-kits/switch/switch";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import {
  FUNCTION_APP_MODULE,
  FUNCTION_APP_ROUTES,
  OS_SECRETS_PATH,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { EnvUseStatus, readAs } from "@/modules/logic/function-app/components/detail/env-panels";
import { PHASE_KEYS } from "@/modules/logic/function-app/components/new-file-dialog/new-file-dialog";
import type { IFunctionEntry, IFunctionSettings, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import type { IEnvUse } from "@/modules/logic/function-app/utils/code-scan";
import { chainFor, type IChainItem } from "@/modules/logic/function-app/utils/middleware-match";

const TAG = /^[A-Za-z0-9_.:-]{1,64}$/;
const MAX_TAGS = 20;

const numberOrUndefined = (text: string) => {
  const value = Number(text);
  return text.trim() === "" || !Number.isFinite(value) || value <= 0 ? undefined : Math.round(value);
};

const EnvTable = ({ uses }: { uses: IEnvUse[] }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="flex flex-col gap-1">
            <span className="text-base font-semibold">{t("ENV.USED_TITLE")}</span>
            <span className="text-xs text-medium-emphasis">{t("CONFIG.USED_HINT")}</span>
          </div>
          <Button size="sm" variant="outline" asChild>
            <Link to={scoped(OS_SECRETS_PATH)}>{t("CONFIG.MANAGE")}</Link>
          </Button>
        </div>
        {uses.length === 0 ? (
          <p className="text-xs text-medium-emphasis">{t("ENV.NONE_USED")}</p>
        ) : (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t("CONFIG.NAME")}</TableHead>
                <TableHead>{t("CONFIG.KIND")}</TableHead>
                <TableHead>{t("CONFIG.READ_AS")}</TableHead>
                <TableHead>{t("CONFIG.STATUS")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {uses.map((use) => (
                <TableRow key={`${use.kind}-${use.name}`}>
                  <TableCell>
                    <code className="font-mono text-xs">{use.name}</code>
                  </TableCell>
                  <TableCell>
                    <Badge variant={use.kind === "secret" ? "info" : "secondary"} className="w-fit rounded-md">
                      {use.kind === "config" ? t("ENV.CONFIG") : t("ENV.SECRET")}
                    </Badge>
                  </TableCell>
                  <TableCell>
                    <code className="font-mono text-xs text-medium-emphasis">{readAs(use)}</code>
                  </TableCell>
                  <TableCell>
                    <EnvUseStatus use={use} />
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </CardContent>
    </Card>
  );
};

const LimitsCard = ({ settings, onChange }: { settings: IFunctionSettings; onChange: (patch: Partial<IFunctionSettings>) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-4 p-5">
        <div className="flex flex-col gap-1">
          <span className="text-base font-semibold">{t("CONFIG.LIMITS")}</span>
          <span className="text-xs text-medium-emphasis">{t("CONFIG.LIMITS_HINT")}</span>
        </div>
        <div className="grid gap-4 md:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="fa-rate" className="text-xs">
              {t("CONFIG.RATE")}
            </Label>
            <Input
              id="fa-rate"
              type="number"
              min={1}
              value={settings.rateLimitPerMinute ?? ""}
              onChange={(event) => onChange({ rateLimitPerMinute: numberOrUndefined(event.target.value) })}
            />
            <p className="text-xs text-medium-emphasis">{t("CONFIG.RATE_HINT")}</p>
          </div>
          <div className="space-y-1.5">
            <Label htmlFor="fa-body" className="text-xs">
              {t("CONFIG.BODY")}
            </Label>
            <Input
              id="fa-body"
              type="number"
              min={1}
              value={settings.bodyLimitBytes ? Math.round(settings.bodyLimitBytes / 1024) : ""}
              onChange={(event) => {
                const kb = numberOrUndefined(event.target.value);
                onChange({ bodyLimitBytes: kb === undefined ? undefined : kb * 1024 });
              }}
            />
            <p className="text-xs text-medium-emphasis">{t("CONFIG.BODY_HINT")}</p>
          </div>
        </div>
      </CardContent>
    </Card>
  );
};

const ChainRow = ({ index, item, skipped, onSkip }: { index: number; item: IChainItem; skipped: boolean; onSkip: (skip: boolean) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="flex items-center gap-3 px-3 py-2 text-sm">
      <code className="w-5 font-mono text-xs text-low-emphasis">{index}</code>
      <span className={skipped ? "flex-1 text-low-emphasis line-through" : "flex-1"}>{item.entry.name}</span>
      <Badge variant="secondary" className="rounded-md">
        {t(PHASE_KEYS[item.phase])}
      </Badge>
      {item.conditional && <span className="text-xs text-medium-emphasis">{t("CONFIG.SOME_CALLS")}</span>}
      <label className="flex items-center gap-2 text-xs text-medium-emphasis">
        <span>{t("CONFIG.SKIP")}</span>
        <Switch checked={skipped} onCheckedChange={onSkip} aria-label={t("CONFIG.SKIP_NAME", { name: item.entry.name })} />
      </label>
    </li>
  );
};

interface IMiddlewareCardProps {
  entry: IFunctionEntry;
  settings: IFunctionSettings;
  middleware: IMiddlewareEntry[];
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

const MiddlewareCard = ({ entry, settings, middleware, onChange }: IMiddlewareCardProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const environment = useProjectStore().selectedProject?.environment?.toLowerCase();
  const [tagDraft, setTagDraft] = useState("");
  const tags = settings.tags ?? [];
  const skips = settings.skipMiddleware ?? [];
  const chain = chainFor(entry, middleware, { environment, ignoreSkips: true });
  const items = [...chain.before, ...chain.after];

  const addTag = () => {
    const tag = tagDraft.trim();
    if (!TAG.test(tag) || tags.includes(tag) || tags.length >= MAX_TAGS) return;
    onChange({ tags: [...tags, tag] });
    setTagDraft("");
  };
  const setSkip = (name: string, skip: boolean) =>
    onChange({ skipMiddleware: skip ? [...skips.filter((item) => item !== name), name] : skips.filter((item) => item !== name) });

  return (
    <Card>
      <CardContent className="flex flex-col gap-4 p-5">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="flex flex-col gap-1">
            <span className="text-base font-semibold">{t("CONFIG.MIDDLEWARE")}</span>
            <span className="text-xs text-medium-emphasis">{t("CONFIG.MIDDLEWARE_HINT")}</span>
          </div>
          <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST)} className="text-xs font-semibold text-primary hover:underline">
            {t("FILES.ALL_MIDDLEWARE")}
          </Link>
        </div>
        <div className="space-y-1.5">
          <Label className="text-xs">{t("CONFIG.TAGS")}</Label>
          <div className="flex flex-wrap items-center gap-2">
            {tags.map((tag) => (
              <Badge key={tag} variant="secondary" className="gap-1 rounded-md">
                {tag}
                <button type="button" aria-label={t("TRIGGER.REMOVE", { name: tag })} onClick={() => onChange({ tags: tags.filter((item) => item !== tag) })}>
                  <X className="h-3 w-3" />
                </button>
              </Badge>
            ))}
            <Input
              aria-label={t("CONFIG.TAG_NAME")}
              className="h-8 w-40"
              value={tagDraft}
              onChange={(event) => setTagDraft(event.target.value)}
              onKeyDown={(event) => event.key === "Enter" && addTag()}
            />
            <Button size="sm" variant="outline" className="h-8 gap-1.5" onClick={addTag} disabled={!TAG.test(tagDraft.trim())}>
              <Plus className="h-3.5 w-3.5" />
              {t("CONFIG.ADD_TAG")}
            </Button>
          </div>
          <p className="text-xs text-medium-emphasis">{t("CONFIG.TAGS_HINT")}</p>
        </div>
        <div className="flex flex-col gap-2">
          <span className="text-xs font-semibold">{t("CONFIG.CHAIN")}</span>
          <ol className="flex flex-col divide-y rounded-md border">
            <li className="flex items-center gap-3 px-3 py-2 text-sm">
              <code className="w-5 font-mono text-xs text-low-emphasis">1</code>
              <span className="flex-1">{t("CONFIG.PLATFORM_AUTH")}</span>
              <Badge variant="secondary" className="rounded-md">
                {t("PHASES.BEFORE")}
              </Badge>
              <span className="text-xs text-medium-emphasis">{t("CONFIG.ALWAYS")}</span>
            </li>
            {chain.before.map((item, index) => (
              <ChainRow key={`b-${item.entry.name}`} index={index + 2} item={item} skipped={skips.includes(item.entry.name)} onSkip={(skip) => setSkip(item.entry.name, skip)} />
            ))}
            <li className="flex items-center gap-3 bg-surface-app px-3 py-2 text-sm">
              <code className="w-5 font-mono text-xs text-low-emphasis">→</code>
              <span className="flex-1">{t("CONFIG.FUNCTION_RUNS", { name: entry.name })}</span>
            </li>
            {chain.after.map((item, index) => (
              <ChainRow
                key={`a-${item.phase}-${item.entry.name}`}
                index={chain.before.length + index + 2}
                item={item}
                skipped={skips.includes(item.entry.name)}
                onSkip={(skip) => setSkip(item.entry.name, skip)}
              />
            ))}
          </ol>
          {items.length === 0 && <p className="text-xs text-medium-emphasis">{t("CONFIG.NO_MIDDLEWARE")}</p>}
          <p className="text-xs text-medium-emphasis">{t("CONFIG.SKIPS_ON_DEPLOY")}</p>
        </div>
      </CardContent>
    </Card>
  );
};

interface IConfigurationTabProps extends IMiddlewareCardProps {
  uses: IEnvUse[];
  onDelete: () => void;
}

/** Configuration: config and secrets the code reads, limits, middleware (tags, chain, skips), and delete. */
export const ConfigurationTab = ({ uses, entry, settings, middleware, onChange, onDelete }: IConfigurationTabProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex flex-col gap-4">
      <EnvTable uses={uses} />
      <LimitsCard settings={settings} onChange={onChange} />
      <MiddlewareCard entry={entry} settings={settings} middleware={middleware} onChange={onChange} />
      <Card className="border-red-200">
        <CardContent className="flex flex-wrap items-center justify-between gap-3 p-5">
          <div className="flex flex-col gap-1">
            <span className="text-base font-semibold text-error">{t("CONFIG.DANGER")}</span>
            <span className="text-xs text-medium-emphasis">{t("CONFIG.DANGER_HINT")}</span>
          </div>
          <Button variant="outline" className="border-error text-error hover:bg-red-50" onClick={onDelete}>
            {t("DELETE.CONFIRM")}
          </Button>
        </CardContent>
      </Card>
    </div>
  );
};
