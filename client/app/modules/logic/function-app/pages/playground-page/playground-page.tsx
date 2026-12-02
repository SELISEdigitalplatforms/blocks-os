import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Copy, Loader2, Send } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { ProxyMethodBadge } from "@/modules/logic/proxy/components/proxy-method-badge";
import type { ProxyMethod } from "@/modules/logic/proxy/types";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { EnvBadge } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { CallResult, statusVariant } from "@/modules/logic/function-app/components/call-result/call-result";
import { useCallAddress } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { prettyJson, useFunctionCall } from "@/modules/logic/function-app/hooks/use-function-call";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import type { IFunctionCallResult } from "@/modules/logic/function-app/services/function-app.service";
import { ROUTE_METHODS, type IFunctionEntry } from "@/modules/logic/function-app/types/settings.types";
import { primaryRoute } from "@/modules/logic/function-app/utils/function-list";

type RequestTab = "body" | "query" | "headers" | "auth";
const MAX_HISTORY = 10;

interface IHistoryItem {
  id: number;
  functionId: string;
  method: string;
  path: string;
  status: number;
  at: number;
}

/** `key: value` lines as headers; lines without a colon are ignored. */
export const parseHeaderLines = (text: string): Record<string, string> =>
  Object.fromEntries(
    text
      .split("\n")
      .map((line) => line.trim())
      .filter((line) => line.includes(":"))
      .map((line) => [line.slice(0, line.indexOf(":")).trim(), line.slice(line.indexOf(":") + 1).trim()] as const)
      .filter(([name]) => name.length > 0),
  );

const callsWithoutBody = new Set(["GET", "HEAD"]);

/** When a call is sent (the run's log tail is followed from then). */
const currentTime = () => Date.now();

const FunctionList = ({ functions, selected, onPick }: { functions: IFunctionEntry[]; selected: string | null; onPick: (fn: IFunctionEntry) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <ul className="flex flex-col gap-0.5">
      {functions.map((fn) => {
        const route = primaryRoute(fn);
        return (
          <li key={fn.id}>
            <button
              type="button"
              disabled={!route}
              className={cn(
                "flex w-full items-center gap-2 rounded-sm px-2 py-1.5 text-left hover:bg-muted disabled:cursor-not-allowed disabled:opacity-60",
                selected === fn.id && "bg-primary/10 text-primary",
              )}
              onClick={() => onPick(fn)}
            >
              {route?.method ? (
                <ProxyMethodBadge method={route.method as ProxyMethod} />
              ) : (
                <Badge variant="secondary" className="rounded-md px-1.5 py-0 text-[10px] uppercase">
                  {route ? t("PLAYGROUND.ANY") : fn.triggers[0]}
                </Badge>
              )}
              <code className="truncate font-mono text-xs">{fn.name}</code>
            </button>
          </li>
        );
      })}
    </ul>
  );
};

/** Real calls of the deployed functions, as their callers make them. Calls count as normal runs. */
export const PlaygroundPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const tenantKey = useProjectStore().selectedProject?.tenantId ?? "";
  const { functions, isLoading } = useAppModel();
  const { data: settings } = useFunctionAppSettings();
  const call = useFunctionCall();
  const [selected, setSelected] = useState<string | null>(null);
  const [method, setMethod] = useState("POST");
  const [path, setPath] = useState("/");
  const [tab, setTab] = useState<RequestTab>("body");
  const [body, setBody] = useState("{\n  \n}");
  const [query, setQuery] = useState("");
  const [headers, setHeaders] = useState("");
  const [authorization, setAuthorization] = useState("");
  const [result, setResult] = useState<{ value: IFunctionCallResult; sentAt: number } | null>(null);
  const [history, setHistory] = useState<IHistoryItem[]>([]);
  const fullPath = query.trim() ? `${path}?${query.trim().replace(/^\?/, "")}` : path;
  const address = useCallAddress(fullPath);
  const requestHeaders = { ...parseHeaderLines(headers), ...(authorization.trim() ? { Authorization: authorization.trim() } : {}) };
  const hasBody = !callsWithoutBody.has(method);

  const pick = (fn: IFunctionEntry) => {
    const route = primaryRoute(fn);
    setSelected(fn.id);
    setMethod(route?.method ?? "POST");
    setPath(route?.path ?? `/${fn.id}`);
    setResult(null);
  };

  const send = async () => {
    const sentAt = currentTime();
    try {
      const value = await call.mutateAsync({ method, path: fullPath.startsWith("/") ? fullPath : `/${fullPath}`, body: hasBody ? body : undefined, headers: requestHeaders });
      setResult({ value, sentAt });
      setHistory((items) => [{ id: sentAt, functionId: selected ?? "", method, path: fullPath, status: value.status, at: sentAt }, ...items].slice(0, MAX_HISTORY));
    } catch (error) {
      showErrorToast({ errors: error instanceof Error ? error.message : t("TEST.FAILED") });
    }
  };

  const curl = [
    `curl -X ${method} "${address}"`,
    `  -H "x-blocks-key: ${tenantKey}"`,
    ...Object.entries(requestHeaders).map(([name, value]) => `  -H "${name}: ${value}"`),
    ...(hasBody ? ['  -H "Content-Type: application/json"', `  -d '${body.replaceAll("\n", " ")}'`] : []),
  ].join(" \\\n");
  const fetchCode = `await fetch("${address}", ${JSON.stringify(
    { method, headers: { "x-blocks-key": tenantKey, ...requestHeaders, ...(hasBody ? { "Content-Type": "application/json" } : {}) }, ...(hasBody ? { body } : {}) },
    null,
    2,
  )});`;

  const copy = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      showSuccessToast({ description: t("TRIGGER.COPIED") });
    } catch {
      showErrorToast({ errors: t("TRIGGER.COPY_FAILED") });
    }
  };

  const tabs: { value: RequestTab; label: string }[] = [
    { value: "body", label: t("PLAYGROUND.BODY") },
    { value: "query", label: t("PLAYGROUND.QUERY") },
    { value: "headers", label: t("PLAYGROUND.HEADERS") },
    { value: "auth", label: t("PLAYGROUND.AUTH") },
  ];

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-5 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("PLAYGROUND.TITLE")}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("PLAYGROUND.SUBTITLE")}</p>
            <p className="mt-2 flex items-center gap-1.5 text-xs text-medium-emphasis">
              <span>{t("PLAYGROUND.CALLS_LIVE")}</span>
              {settings?.deployedCommitId ? <code className="font-mono font-semibold text-primary">{shortId(settings.deployedCommitId)}</code> : <span>{t("DETAIL.NOT_DEPLOYED")}</span>}
              <EnvBadge />
            </p>
          </div>
          <Button size="sm" variant="outline" asChild>
            <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("DETAIL.BACK")}</Link>
          </Button>
        </div>

        <div className="grid items-start gap-4 lg:grid-cols-[260px_minmax(0,1fr)]">
          <Card>
            <CardContent className="flex flex-col gap-4 p-3">
              <div className="flex flex-col gap-1.5">
                <span className="px-2 text-xs font-semibold text-medium-emphasis">{t("PLAYGROUND.FUNCTIONS")}</span>
                {isLoading ? <Skeleton className="h-24 w-full" /> : <FunctionList functions={functions} selected={selected} onPick={pick} />}
              </div>
              <div className="flex flex-col gap-1.5">
                <span className="px-2 text-xs font-semibold text-medium-emphasis">{t("PLAYGROUND.HISTORY")}</span>
                {history.length === 0 && <p className="px-2 text-xs text-low-emphasis">{t("PLAYGROUND.NO_HISTORY")}</p>}
                {history.map((item) => (
                  <button
                    key={item.id}
                    type="button"
                    className="flex items-center gap-2 rounded-sm px-2 py-1 text-left hover:bg-muted"
                    onClick={() => {
                      setMethod(item.method);
                      setPath(item.path.split("?")[0]);
                      setQuery(item.path.split("?")[1] ?? "");
                    }}
                  >
                    <Badge variant={statusVariant(item.status)} className="rounded-md px-1.5 py-0 text-[10px]">
                      {item.status}
                    </Badge>
                    <code className="truncate font-mono text-xs">{item.functionId || item.path}</code>
                  </button>
                ))}
              </div>
            </CardContent>
          </Card>

          <div className="flex min-w-0 flex-col gap-4">
            <Card>
              <CardContent className="flex flex-col gap-3 p-4">
                <div className="flex gap-2">
                  <Select value={method} onValueChange={setMethod}>
                    <SelectTrigger className="w-28" aria-label={t("TEST.METHOD")}>
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      {ROUTE_METHODS.map((item) => (
                        <SelectItem key={item} value={item}>
                          {item}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                  <div className="flex min-w-0 flex-1 items-center rounded-md border border-input bg-background pl-3 text-sm">
                    <span className="shrink-0 font-mono text-xs text-low-emphasis">{t("PLAYGROUND.PREFIX")}</span>
                    <Input aria-label={t("TEST.PATH")} className="border-0 px-1 font-mono shadow-none focus-visible:ring-0" value={path} onChange={(event) => setPath(event.target.value)} />
                  </div>
                  <Button className="gap-1.5" onClick={() => send()} disabled={call.isPending || !tenantKey}>
                    {call.isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : <Send className="h-4 w-4" />}
                    {t("TEST.SEND")}
                  </Button>
                </div>
                <div className="flex border-b">
                  {tabs.map((item) => (
                    <button
                      key={item.value}
                      type="button"
                      className={cn("border-b-2 px-3 py-2 font-mono text-xs", tab === item.value ? "border-primary font-semibold text-primary" : "border-transparent text-medium-emphasis")}
                      onClick={() => setTab(item.value)}
                    >
                      {item.label}
                    </button>
                  ))}
                </div>
                {tab === "body" &&
                  (hasBody ? (
                    <div className="flex flex-col gap-2">
                      <Textarea aria-label={t("TEST.BODY")} className="min-h-[160px] font-mono text-xs" value={body} onChange={(event) => setBody(event.target.value)} />
                      <div>
                        <Button size="sm" variant="outline" onClick={() => setBody(prettyJson(body))}>
                          {t("TEST.FORMAT")}
                        </Button>
                      </div>
                    </div>
                  ) : (
                    <p className="text-xs text-medium-emphasis">{t("PLAYGROUND.NO_BODY")}</p>
                  ))}
                {tab === "query" && (
                  <Input aria-label={t("PLAYGROUND.QUERY")} className="font-mono text-xs" placeholder={t("PLAYGROUND.QUERY_PLACEHOLDER")} value={query} onChange={(event) => setQuery(event.target.value)} />
                )}
                {tab === "headers" && (
                  <Textarea aria-label={t("PLAYGROUND.HEADERS")} className="min-h-[100px] font-mono text-xs" placeholder={t("PLAYGROUND.HEADERS_PLACEHOLDER")} value={headers} onChange={(event) => setHeaders(event.target.value)} />
                )}
                {tab === "auth" && (
                  <div className="flex flex-col gap-1.5">
                    <Input aria-label={t("TEST.AUTHORIZATION")} className="font-mono text-xs" placeholder={t("TEST.AUTHORIZATION_PLACEHOLDER")} value={authorization} onChange={(event) => setAuthorization(event.target.value)} autoComplete="off" />
                    <p className="text-xs text-medium-emphasis">{t("PLAYGROUND.AUTH_HINT")}</p>
                  </div>
                )}
                <div className="flex flex-wrap gap-2">
                  <Button size="sm" variant="outline" className="gap-1.5" onClick={() => copy(curl)}>
                    <Copy className="h-3.5 w-3.5" />
                    {t("PLAYGROUND.COPY_CURL")}
                  </Button>
                  <Button size="sm" variant="outline" className="gap-1.5" onClick={() => copy(fetchCode)}>
                    <Copy className="h-3.5 w-3.5" />
                    {t("PLAYGROUND.COPY_FETCH")}
                  </Button>
                </div>
              </CardContent>
            </Card>
            {result && (
              <Card>
                <CardContent className="p-4">
                  <CallResult
                    result={result.value}
                    sentAt={result.sentAt}
                    onOpenRun={
                      selected
                        ? (requestId) => navigate(`${scoped(FUNCTION_APP_ROUTES.DETAIL(selected))}?tab=runs&runId=${encodeURIComponent(requestId)}`)
                        : undefined
                    }
                  />
                </CardContent>
              </Card>
            )}
          </div>
        </div>
      </section>
    </div>
  );
};
