import { useT } from "@seliseblocks/genesis-os";
import { Loader2, Save } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { FunctionStatusChip } from "@/modules/logic/functions/components/function-status-chip";
import type { FunctionStatus } from "@/modules/logic/functions/types/function.types";
import { ProxyMethodBadge } from "@/modules/logic/proxy/components/proxy-method-badge";
import type { ProxyMethod } from "@/modules/logic/proxy/types";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { CommitDeployButtons } from "@/modules/logic/function-app/components/app-header-actions/app-header-actions";
import { EnvBadge } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { useCallAddress } from "@/modules/logic/function-app/components/detail/trigger-cards";
import type { ChangeMark as Mark } from "@/modules/logic/function-app/utils/workspace";

interface IDetailHeaderProps {
  functionId: string;
  name: string;
  status: FunctionStatus;
  mark: Mark | null;
  methods: string[];
  path: string;
  liveCommit: string | null;
  isDirty: boolean;
  isSaving: boolean;
  onSave: () => void;
  onTestRun: () => void;
  commitOpen: boolean;
  onCommitOpenChange: (open: boolean) => void;
  onBeforeCommit: () => Promise<boolean>;
}

/** Name, status, address, where it is live, and the Test run / Save / Commit / Deploy buttons. */
export const DetailHeader = (props: IDetailHeaderProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const address = useCallAddress(props.path);
  return (
    <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
      <div className="flex min-w-0 flex-col gap-1.5">
        <div className="flex items-center gap-2.5">
          <h1 className="truncate text-2xl font-bold tracking-tight">{props.name}</h1>
          <FunctionStatusChip status={props.status} />
          {props.mark && <ChangeMark mark={props.mark} />}
        </div>
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-medium-emphasis">
          <span className="flex min-w-0 items-center gap-1.5">
            {props.methods.map((method) => (
              <ProxyMethodBadge key={method} method={method as ProxyMethod} />
            ))}
            <code className="truncate font-mono">{address}</code>
          </span>
          <code className="font-mono">{`functions/${props.functionId}.ts`}</code>
          {props.liveCommit ? (
            <span className="flex items-center gap-1.5">
              <span>{t("DETAIL.LIVE_IN")}</span>
              <code className="font-mono font-semibold text-primary">{shortId(props.liveCommit)}</code>
              <span>{t("STATUS.ON")}</span>
              <EnvBadge />
            </span>
          ) : (
            <span>{t("DETAIL.NOT_DEPLOYED")}</span>
          )}
          {props.isDirty && (
            <span className="flex items-center gap-1.5 font-medium text-warning-800">
              <span className="h-1.5 w-1.5 rounded-full bg-warning-800" />
              {t("FILES.UNSAVED")}
            </span>
          )}
        </div>
      </div>
      <div className="flex shrink-0 flex-wrap items-center gap-2">
        <Button variant="outline" size="sm" onClick={props.onTestRun}>
          {t("DETAIL.TEST_RUN")}
        </Button>
        <Button variant="outline" size="sm" className="gap-1.5" onClick={props.onSave} disabled={!props.isDirty || props.isSaving}>
          {props.isSaving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Save className="h-3.5 w-3.5" />}
          {t("common:SAVE")}
        </Button>
        <CommitDeployButtons commitOpen={props.commitOpen} onCommitOpenChange={props.onCommitOpenChange} onBeforeCommit={props.onBeforeCommit} />
      </div>
    </div>
  );
};
