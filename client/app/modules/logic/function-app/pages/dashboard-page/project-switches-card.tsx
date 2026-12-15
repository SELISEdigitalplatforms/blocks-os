import { useT } from "@seliseblocks/genesis-os";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Switch } from "@/components/ui-kits/switch/switch";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFunctionAppSettings, useUpdateFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import type { IUpdateSettingsPayload } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

type SwitchName = keyof Pick<IUpdateSettingsPayload, "webSocketsEnabled" | "workflowStepEnabled">;

interface ISwitchRowProps {
  label: string;
  hint: string;
  checked: boolean;
  disabled: boolean;
  onChange: (value: boolean) => void;
}

const SwitchRow = ({ label, hint, checked, disabled, onChange }: Readonly<ISwitchRowProps>) => (
  <div className="flex items-start justify-between gap-4">
    <span className="flex flex-col">
      <span className="text-sm font-medium">{label}</span>
      <span className="text-xs text-medium-emphasis">{hint}</span>
    </span>
    <Switch aria-label={label} checked={checked} disabled={disabled} onCheckedChange={onChange} />
  </div>
);

/**
 * Project switches: WebSockets and workflow function steps. Each change sends only its own field (the other stays as
 * it is), so two admins changing different switches do not undo each other. Hidden until the settings are read.
 */
export const ProjectSwitchesCard = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings } = useFunctionAppSettings();
  const update = useUpdateFunctionAppSettings();
  if (!settings) return null;

  const change = async (name: SwitchName, value: boolean) => {
    try {
      await update.mutateAsync({ [name]: value });
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DASHBOARD.SWITCH_FAILED") });
    }
  };

  return (
    <Card>
      <CardContent className="flex flex-col gap-4 p-5">
        <span className="text-base font-semibold">{t("DASHBOARD.SWITCHES")}</span>
        <SwitchRow
          label={t("DASHBOARD.SWITCH_WEBSOCKETS")}
          hint={t("DASHBOARD.SWITCH_WEBSOCKETS_HINT")}
          checked={settings.webSocketsEnabled !== false}
          disabled={update.isPending}
          onChange={(value) => {
            change("webSocketsEnabled", value).catch(() => undefined);
          }}
        />
        <SwitchRow
          label={t("DASHBOARD.SWITCH_WORKFLOW")}
          hint={t("DASHBOARD.SWITCH_WORKFLOW_HINT")}
          checked={settings.workflowStepEnabled !== false}
          disabled={update.isPending}
          onChange={(value) => {
            change("workflowStepEnabled", value).catch(() => undefined);
          }}
        />
      </CardContent>
    </Card>
  );
};
