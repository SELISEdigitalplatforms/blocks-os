import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Check, Copy } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui-kits/sheet/sheet";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { usePodDetail } from "@/modules/logic/function-app/hooks/use-monitor";
import type { IPodDetail } from "@/modules/logic/function-app/types/function-app.types";
import { formatAbsoluteTime } from "@/modules/logic/lib/format";
import { instanceLabel } from "@/modules/logic/function-app/utils/instance-label";

const CopyButton = ({ text }: Readonly<{ text: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    try {
      await globalThis.navigator.clipboard.writeText(text);
      setCopied(true);
      setTimeout(() => setCopied(false), 2000);
    } catch {
      setCopied(false);
    }
  };
  return (
    <Button variant="outline" size="sm" className="gap-1.5" onClick={copy}>
      {copied ? <Check className="h-3.5 w-3.5" /> : <Copy className="h-3.5 w-3.5" />}
      <span>{copied ? t("DASHBOARD.POD_COPIED") : t("DASHBOARD.POD_COPY")}</span>
    </Button>
  );
};

const CrashLog = ({ pod }: Readonly<{ pod: IPodDetail }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  let body = <p className="text-xs text-medium-emphasis">{t("DASHBOARD.POD_NO_CRASH_LOG")}</p>;
  if (pod.crashLogError === "FORBIDDEN") body = <p className="text-xs text-medium-emphasis">{t("DASHBOARD.POD_CRASH_FORBIDDEN")}</p>;
  else if (pod.crashLogError) body = <p className="text-xs text-medium-emphasis">{t("DASHBOARD.POD_CRASH_UNAVAILABLE")}</p>;
  else if (pod.crashLog?.length) {
    const text = pod.crashLog.join("\n");
    body = (
      <div className="flex flex-col gap-2">
        <div className="self-end">
          <CopyButton text={text} />
        </div>
        <pre data-testid="crash-log" className="max-h-72 overflow-auto whitespace-pre-wrap break-all rounded-md border bg-muted p-3 font-mono text-xs">
          {text}
        </pre>
      </div>
    );
  }
  return (
    <section className="flex flex-col gap-2">
      <h3 className="text-sm font-semibold">{t("DASHBOARD.POD_CRASH_LOG")}</h3>
      {body}
    </section>
  );
};

const Fact = ({ label, value }: Readonly<{ label: string; value: string }>) => (
  <div className="flex min-w-0 flex-col gap-0.5">
    <dt className="text-xs text-medium-emphasis">{label}</dt>
    <dd className="break-words text-sm">{value}</dd>
  </div>
);

const podEventTone = (event: { type: string; normal?: boolean }): string => {
  if (event.normal) return "text-low-emphasis";
  return event.type.toLowerCase() === "warning" ? "text-warning-800" : "";
};

const PodBody = ({ pod }: Readonly<{ pod: IPodDetail }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const exit = pod.lastTermination;
  return (
    <div className="flex flex-col gap-5">
      <dl className="grid grid-cols-2 gap-3">
        <Fact label={t("DASHBOARD.POD_STATUS")} value={`${pod.phase} · ${pod.ready ? t("DASHBOARD.POD_READY") : t("DASHBOARD.POD_NOT_READY")}`} />
        <Fact label={t("DASHBOARD.POD_NODE")} value={pod.nodeVersion ?? "—"} />
        <Fact label={t("DASHBOARD.POD_STARTED")} value={pod.startedAt ? formatAbsoluteTime(pod.startedAt) : "—"} />
        <Fact label={t("DASHBOARD.POD_RESTARTS")} value={String(pod.restarts)} />
        <div className="col-span-2">
          <Fact
            label={t("DASHBOARD.POD_LAST_EXIT")}
            value={exit ? t("DASHBOARD.POD_LAST_EXIT_VALUE", { code: exit.exitCode, reason: exit.reason, time: formatAbsoluteTime(exit.finishedAt) }) : t("DASHBOARD.POD_NO_EXIT")}
          />
        </div>
      </dl>
      <section className="flex flex-col gap-2">
        <h3 className="text-sm font-semibold">{t("DASHBOARD.POD_EVENTS")}</h3>
        {pod.events.length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.POD_NO_EVENTS")}</p>}
        <ul className="flex flex-col gap-1.5 text-sm">
          {pod.events.map((event) => (
            <li key={`${event.at}-${event.reason}-${event.message}`} className="flex flex-col gap-0.5 sm:flex-row sm:gap-3">
              <span className="shrink-0 font-mono text-xs text-low-emphasis">{formatAbsoluteTime(event.at)}</span>
              <span className={`min-w-0 break-words ${podEventTone(event)}`}>{[event.reason, event.message].filter(Boolean).join(": ")}</span>
            </li>
          ))}
        </ul>
      </section>
      <CrashLog pod={pod} />
    </div>
  );
};

interface IPodDetailSheetProps {
  name: string | null;
  onClose: () => void;
}

/** The side sheet of one instance: status, last exit, events and the crash log. */
export const PodDetailSheet = ({ name, onClose }: Readonly<IPodDetailSheetProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const query = usePodDetail(name);
  let body = <PodSkeleton />;
  if (query.isError || (query.isSuccess && !query.data)) {
    body = (
      <p className="text-sm text-medium-emphasis" role="alert">
        {t("DASHBOARD.POD_FAILED")}
      </p>
    );
  } else if (query.data) body = <PodBody pod={query.data} />;
  return (
    <Sheet open={!!name} onOpenChange={(open) => !open && onClose()}>
      <SheetContent className="w-full overflow-y-auto sm:max-w-xl">
        <SheetHeader className="pr-8">
          <SheetTitle>{t("DASHBOARD.POD_TITLE")}</SheetTitle>
          <SheetDescription className="text-xs">{instanceLabel(name)}</SheetDescription>
        </SheetHeader>
        <div className="mt-5">{body}</div>
      </SheetContent>
    </Sheet>
  );
};

const PodSkeleton = () => (
  <div className="flex flex-col gap-3">
    <Skeleton className="h-5 w-1/2" />
    <Skeleton className="h-24 w-full" />
    <Skeleton className="h-40 w-full" />
  </div>
);
