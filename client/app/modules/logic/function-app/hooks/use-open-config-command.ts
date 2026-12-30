import { useEffect } from "react";
import { SETTINGS_TAB_TARGET } from "@/modules/logic/function-app/constants/function-app.constant";
import { OPEN_CONFIG_COMMAND } from "@/modules/logic/function-app/components/deploy-dialog/deploy-review";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { HOME_PAGE, useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { openSettingsTab, registerCommand } from "@/modules/logic/function-app/components/workbench/extensions";

/**
 * Registers `functions.openConfig` (the deploy review's "Fix"): closes the deploy dialog and opens Settings on
 * Project · Config & secrets, where every value that is not set can be added.
 */
export const useOpenConfigCommand = () => {
  useEffect(
    () =>
      registerCommand(OPEN_CONFIG_COMMAND, () => {
        useDeployDialog.getState().close();
        useSettingsNav.getState().go(HOME_PAGE);
        openSettingsTab(SETTINGS_TAB_TARGET);
      }),
    [],
  );
};
