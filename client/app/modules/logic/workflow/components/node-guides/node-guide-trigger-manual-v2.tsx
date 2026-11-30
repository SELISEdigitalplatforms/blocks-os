import { GuideContent } from "@/modules/logic/workflow/components/node-guides/node-guide-content";
import { useT } from "@seliseblocks/genesis-os";

export const NodeGuideTriggerManualV2 = () => {
  const { t } = useT("logic.workflow.nodes.guides");
  return (
    <GuideContent
      title={t("NODE_GUIDE_TRIGGER_MANUAL_V2.MANUAL_TRIGGER")}
      description={t("NODE_GUIDE_TRIGGER_MANUAL_V2.USE_THIS_TRIGGER_TO")}
      steps={[
        t("NODE_GUIDE_TRIGGER_MANUAL_V2.ADD_THE_MANUAL_TRIGGER"),
        t("NODE_GUIDE_TRIGGER_MANUAL_V2.CLICK_EXECUTE_WORKFLOW"),
        t("NODE_GUIDE_TRIGGER_MANUAL_V2.CHECK_EACH_STEP_OUTPUT"),
      ]}
      notes={[
        t("NODE_GUIDE_TRIGGER_MANUAL_V2.THE_RUN_USES_THE"),
        t("NODE_GUIDE_TRIGGER_MANUAL_V2.PUBLISHING_DOES_NOTHING"),
        t("NODE_GUIDE_TRIGGER_MANUAL_V2.THE_OUTPUT_IS_ONE"),
        t("NODE_GUIDE_TRIGGER_MANUAL_V2.A_WORKFLOW_CAN_HAVE"),
      ]}
    />
  );
};
