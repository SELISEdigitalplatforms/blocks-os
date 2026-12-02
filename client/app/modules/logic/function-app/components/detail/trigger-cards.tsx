import { useState, type ReactNode } from "react";
import { Link } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Copy, Plus, X } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { Switch } from "@/components/ui-kits/switch/switch";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { ProxyMethodBadge } from "@/modules/logic/proxy/components/proxy-method-badge";
import { getProxyPublicHost } from "@/modules/logic/proxy/constants/proxy.constant";
import type { ProxyMethod } from "@/modules/logic/proxy/types";
import {
  FUNCTION_APP_MODULE,
  FUNCTION_CALL_PREFIX,
  OS_ACTIONS_PATH,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { ROUTE_METHODS, type FunctionAccess, type IFunctionSettings, type RouteMethod } from "@/modules/logic/function-app/types/settings.types";

export interface ITriggerCardProps {
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

/** One way to start the function: title, hint, the on/off switch, and its fields while on. */
export const TriggerCard = ({
  title,
  description,
  enabled,
  onToggle,
  children,
}: {
  title: string;
  description: string;
  enabled: boolean;
  onToggle: (enabled: boolean) => void;
  children?: ReactNode;
}) => (
  <Card>
    <CardContent className="flex flex-col gap-4 p-5">
      <div className="flex items-start justify-between gap-4">
        <div className="flex flex-col gap-1">
          <span className="text-base font-semibold">{title}</span>
          <span className="text-xs text-medium-emphasis">{description}</span>
        </div>
        <Switch checked={enabled} onCheckedChange={onToggle} aria-label={title} />
      </div>
      {enabled && children}
    </CardContent>
  </Card>
);

/** Segmented choice (the OS settings pill style). */
export const Segmented = <T extends string>({
  value,
  options,
  onChange,
  label,
}: {
  value: T;
  options: { value: T; label: string }[];
  onChange: (value: T) => void;
  label: string;
}) => (
  <fieldset className="m-0 inline-flex min-w-0 overflow-hidden rounded-md border p-0" aria-label={label}>
    {options.map((option) => (
      <button
        key={option.value}
        type="button"
        aria-pressed={value === option.value}
        className={cn(
          "px-3 py-1.5 text-xs font-semibold",
          value === option.value ? "bg-primary text-white" : "bg-background text-medium-emphasis hover:bg-muted",
        )}
        onClick={() => onChange(option.value)}
      >
        {option.label}
      </button>
    ))}
  </fieldset>
);

const copyText = async (text: string, done: string, failed: string) => {
  try {
    await navigator.clipboard.writeText(text);
    showSuccessToast({ description: done });
  } catch {
    showErrorToast({ errors: failed });
  }
};

/** The address callers use: the public API host, `/api/fn` and the route (or the function id). */
export const useCallAddress = (path: string) => {
  const project = useProjectStore().selectedProject;
  return `${getProxyPublicHost(project)}${FUNCTION_CALL_PREFIX}${path}`;
};

const routeMethods = (settings: IFunctionSettings) => [...new Set((settings.routes ?? []).map((route) => route.method))];

export const WebRequestCard = ({ settings, onChange, functionId }: ITriggerCardProps & { functionId: string }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const triggers = settings.triggers ?? ["http"];
  const enabled = triggers.includes("http");
  const path = settings.routes?.[0]?.path ?? "";
  const methods = routeMethods(settings);
  const address = useCallAddress(path || `/${functionId}`);
  const visibility: FunctionAccess = settings.visibility === "public" ? "public" : "private";
  const tenantKey = useProjectStore().selectedProject?.tenantId ?? "$BLOCKS_KEY";
  const shownMethod = methods[0] ?? "POST";
  const curl = [
    `curl -X ${shownMethod} "${address}"`,
    `  -H "x-blocks-key: ${tenantKey}"`,
    ...(visibility === "private" ? ['  -H "Authorization: Bearer $TOKEN"'] : []),
    '  -H "Content-Type: application/json"',
    "  -d '{}'",
  ].join(" \\\n");

  const setRoutes = (nextPath: string, nextMethods: RouteMethod[]) => {
    const clean = nextPath.trim();
    if (!clean) return onChange({ routes: [] });
    const normalized = clean.startsWith("/") ? clean : `/${clean}`;
    const list: RouteMethod[] = nextMethods.length ? nextMethods : ["POST"];
    return onChange({ routes: list.map((method) => ({ method, path: normalized })) });
  };

  const toggleMethod = (method: RouteMethod, checked: boolean) =>
    setRoutes(path, checked ? ROUTE_METHODS.filter((item) => item === method || methods.includes(item)) : methods.filter((item) => item !== method));

  return (
    <TriggerCard
      title={t("TRIGGER.WEB_TITLE")}
      description={t("TRIGGER.WEB_HINT")}
      enabled={enabled}
      onToggle={(on) => onChange({ triggers: on ? [...triggers, "http"] : triggers.filter((item) => item !== "http") })}
    >
      <div className="flex flex-col gap-2">
        <Label className="text-xs">{t("TRIGGER.ADDRESS")}</Label>
        <div className="flex flex-wrap items-center gap-2 rounded-md border bg-surface-app px-3 py-2">
          {methods.map((method) => (
            <ProxyMethodBadge key={method} method={method as ProxyMethod} />
          ))}
          <code className="min-w-0 flex-1 truncate font-mono text-xs">{address}</code>
          <button
            type="button"
            className="text-xs font-semibold text-primary hover:underline"
            onClick={() => copyText(address, t("TRIGGER.COPIED"), t("TRIGGER.COPY_FAILED"))}
          >
            {t("TRIGGER.COPY_ENDPOINT")}
          </button>
        </div>
      </div>
      <div className="grid gap-4 md:grid-cols-2">
        <div className="space-y-1.5">
          <Label htmlFor="fa-route-path" className="text-xs">
            {t("TRIGGER.ROUTE")}
          </Label>
          <Input
            id="fa-route-path"
            className="font-mono"
            placeholder={`/${functionId}`}
            value={path}
            onChange={(event) => setRoutes(event.target.value, methods as RouteMethod[])}
          />
          <p className="text-xs text-medium-emphasis">{path ? t("TRIGGER.ROUTE_HINT") : t("TRIGGER.NO_ROUTE_HINT")}</p>
        </div>
        <div className="space-y-1.5">
          <Label className="text-xs">{t("TRIGGER.WHO")}</Label>
          <Segmented
            label={t("TRIGGER.WHO")}
            value={visibility}
            onChange={(value) => onChange({ visibility: value })}
            options={[
              { value: "private", label: t("TRIGGER.SIGNED_IN") },
              { value: "public", label: t("TRIGGER.ANYONE") },
            ]}
          />
          <p className="text-xs text-medium-emphasis">{visibility === "private" ? t("TRIGGER.PRIVATE_HINT") : t("TRIGGER.PUBLIC_HINT")}</p>
        </div>
      </div>
      <div className="space-y-1.5">
        <Label className="text-xs">{t("TRIGGER.METHODS")}</Label>
        <div className="flex flex-wrap gap-4">
          {ROUTE_METHODS.map((method) => (
            <label key={method} className={cn("flex items-center gap-2 font-mono text-xs", !path && "opacity-50")}>
              <Checkbox checked={methods.includes(method)} disabled={!path} onCheckedChange={(checked) => toggleMethod(method, checked === true)} />
              <span>{method}</span>
            </label>
          ))}
        </div>
        <p className="text-xs text-medium-emphasis">{t("TRIGGER.LIMITS_ON_CONFIG")}</p>
      </div>
      <div className="flex flex-col gap-1.5">
        <div className="flex items-center justify-between">
          <Label className="text-xs">{t("TRIGGER.SEND_REQUEST")}</Label>
          <button
            type="button"
            className="flex items-center gap-1 text-xs font-semibold text-primary hover:underline"
            onClick={() => copyText(curl, t("TRIGGER.COPIED"), t("TRIGGER.COPY_FAILED"))}
          >
            <Copy className="h-3 w-3" />
            <span>{t("TRIGGER.COPY")}</span>
          </button>
        </div>
        <pre className="overflow-x-auto rounded-md bg-surface-app p-3 font-mono text-[11px] leading-relaxed">{curl}</pre>
        <p className="text-xs text-medium-emphasis">{t("TRIGGER.KEY_NEEDED")}</p>
      </div>
    </TriggerCard>
  );
};

const ACTION_NAME = /^[A-Za-z0-9_.:-]{1,128}$/;

const ACTION_SAMPLE = `{
  "id": "01JE…7KQ",
  "action": "iam.user.signed_up",
  "time": "2026-12-02T09:14:03Z",
  "organizationId": "org_41",
  "data": { "userId": "u_8812" }
}`;

export const ActionsCard = ({ settings, onChange }: ITriggerCardProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const [draft, setDraft] = useState("");
  const triggers = settings.triggers ?? ["http"];
  const actions = settings.actions ?? [];
  const add = () => {
    const name = draft.trim();
    if (!ACTION_NAME.test(name) || actions.includes(name)) return;
    onChange({ actions: [...actions, name] });
    setDraft("");
  };

  return (
    <TriggerCard
      title={t("TRIGGER.ACTIONS_TITLE")}
      description={t("TRIGGER.ACTIONS_HINT")}
      enabled={triggers.includes("action")}
      onToggle={(on) => onChange({ triggers: on ? [...triggers, "action"] : triggers.filter((item) => item !== "action") })}
    >
      <p className="text-xs text-medium-emphasis">{t("TRIGGER.ACTIONS_RUNS")}</p>
      <div className="flex flex-wrap items-center gap-2">
        {actions.map((name) => (
          <Badge key={name} variant="secondary" className="gap-1 rounded-md font-mono">
            {name}
            <button type="button" aria-label={t("TRIGGER.REMOVE", { name })} onClick={() => onChange({ actions: actions.filter((item) => item !== name) })}>
              <X className="h-3 w-3" />
            </button>
          </Badge>
        ))}
      </div>
      <div className="flex gap-2">
        <Input
          aria-label={t("TRIGGER.ACTION_NAME")}
          className="font-mono"
          placeholder={t("TRIGGER.ACTION_PLACEHOLDER")}
          value={draft}
          onChange={(event) => setDraft(event.target.value)}
          onKeyDown={(event) => event.key === "Enter" && add()}
        />
        <Button size="sm" variant="outline" className="gap-1.5" onClick={add} disabled={!ACTION_NAME.test(draft.trim())}>
          <Plus className="h-3.5 w-3.5" />
          {t("TRIGGER.ADD_ACTION")}
        </Button>
      </div>
      {actions.length === 0 && <p className="text-xs text-warning-800">{t("TRIGGER.NO_ACTIONS")}</p>}
      <p className="text-xs text-medium-emphasis">
        {t("TRIGGER.MORE_ACTIONS")}{" "}
        <Link to={scoped(OS_ACTIONS_PATH)} className="font-semibold text-primary hover:underline">
          {t("TRIGGER.ACTIONS_LINK")}
        </Link>
      </p>
      <div className="flex flex-col gap-1.5">
        <Label className="text-xs">{t("TRIGGER.FUNCTION_GETS")}</Label>
        <pre className="overflow-x-auto rounded-md bg-surface-app p-3 font-mono text-[11px] leading-relaxed">{ACTION_SAMPLE}</pre>
      </div>
    </TriggerCard>
  );
};
