import { useT } from "@seliseblocks/genesis-os";
import { CalendarClock, Info, Loader2, Play, Save, Send, Zap } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { CodeArea } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { ExpectedInput } from "@/modules/logic/function-app/pages/playground-page/request/body-tab";
import { samplePayload, type IDeployedFunction } from "@/modules/logic/function-app/utils/playground/collections";
import type { IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

interface IInboxBuilderProps {
  draft: IRequestDraft;
  fn: IDeployedFunction | undefined;
  sending: boolean;
  canSend: boolean;
  onChange: (patch: Partial<IRequestDraft>) => void;
  onSend: () => void;
  onSave: () => void;
}

const ActionBuilder = ({ draft, fn, sending, canSend, onChange, onSend, onSave }: Readonly<IInboxBuilderProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const actions = (fn?.entries ?? []).filter((entry) => entry.kind === "action").map((entry) => entry.actionName ?? "");
  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <span className="flex items-center gap-1.5 rounded-full bg-violet-100 px-3 py-1 text-xs font-semibold text-violet-800 dark:bg-violet-950 dark:text-violet-200">
          <Zap className="h-3.5 w-3.5" aria-hidden="true" />
          <span>{t("PG.SEND_AN_ACTION")}</span>
        </span>
        <Select value={draft.actionName ?? ""} onValueChange={(actionName) => onChange({ actionName })}>
          <SelectTrigger className="min-w-0 flex-1 font-mono text-xs" aria-label={t("PG.ACTION")}>
            <SelectValue placeholder={t("PG.PICK_ACTION")} />
          </SelectTrigger>
          <SelectContent>
            {actions.map((action) => (
              <SelectItem key={action} value={action}>
                {action}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Button className="gap-1.5" disabled={!canSend || sending || !draft.actionName} onClick={onSend}>
          {sending ? <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" /> : <Send className="h-4 w-4" aria-hidden="true" />}
          <span>{t("PG.SEND_ACTION")}</span>
        </Button>
        <Button variant="outline" className="gap-1.5" onClick={onSave}>
          <Save className="h-4 w-4" aria-hidden="true" />
          <span>{t("PG.SAVE")}</span>
        </Button>
      </div>
      <p className="flex items-start gap-2 rounded-md border border-blue-200 bg-blue-50 px-3 py-2 text-xs text-blue-900 dark:border-blue-900 dark:bg-blue-950 dark:text-blue-100">
        <Info className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
        <span>{t("PG.RUNS_ONLY_THIS", { name: draft.functionId ?? "" })}</span>
      </p>
      <div className="flex gap-3">
        <div className="flex min-w-0 flex-1 flex-col gap-1.5">
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold">{t("PG.PAYLOAD")}</span>
            {fn && (
              <Button size="sm" variant="outline" className="h-7 text-xs" onClick={() => onChange({ body: samplePayload(fn) })}>
                {t("PG.USE_EXAMPLE")}
              </Button>
            )}
          </div>
          <CodeArea label={t("PG.PAYLOAD")} value={draft.body} onChange={(body) => onChange({ body })} />
        </div>
        <ExpectedInput schema={fn?.schema} functionId={draft.functionId} />
      </div>
    </div>
  );
};

const ScheduleBuilder = ({ draft, fn, sending, canSend, onSend }: Readonly<IInboxBuilderProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const entry = fn?.entries.find((item) => item.kind === "schedule" && item.scheduleIndex === draft.scheduleIndex);
  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-3">
        <span className="flex items-center gap-1.5 rounded-full bg-amber-100 px-3 py-1 text-xs font-semibold text-amber-800 dark:bg-amber-950 dark:text-amber-200">
          <CalendarClock className="h-3.5 w-3.5" aria-hidden="true" />
          <span>{t("PG.SCHEDULE")}</span>
        </span>
        <code className="font-mono text-sm">{entry?.label ?? ""}</code>
        <span className="text-sm text-medium-emphasis">{draft.functionId}</span>
        <Button className="ml-auto gap-1.5" disabled={!canSend || sending || !entry} onClick={onSend}>
          {sending ? <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" /> : <Play className="h-4 w-4" aria-hidden="true" />}
          <span>{t("PG.RUN_NOW")}</span>
        </Button>
      </div>
      <p className="text-xs text-medium-emphasis">{entry ? t("PG.RUN_NOW_HINT") : t("PG.SCHEDULE_GONE")}</p>
    </div>
  );
};

/** Runs without HTTP: send an Action to this one function, or run one of its schedules now. */
export const InboxBuilder = (props: Readonly<IInboxBuilderProps>) =>
  props.draft.kind === "action" ? <ActionBuilder {...props} /> : <ScheduleBuilder {...props} />;
