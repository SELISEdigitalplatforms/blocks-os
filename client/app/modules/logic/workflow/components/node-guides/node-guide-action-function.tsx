import { GuideContent } from "@/modules/logic/workflow/components/node-guides/node-guide-content";
import { useT } from "@seliseblocks/genesis-os";

export const NodeGuideActionFunction = () => {
  const { t } = useT("logic.workflow.nodes.guides");
  return (
    <GuideContent
      title={t("NODE_GUIDE_ACTION_FUNCTION.FUNCTION_ACTION")}
      description={t("NODE_GUIDE_ACTION_FUNCTION.INVOKES_A_DEPLOYED_FUNCTION")}
      steps={[
        t("NODE_GUIDE_ACTION_FUNCTION.PICK_A_FUNCTION"),
        t("NODE_GUIDE_ACTION_FUNCTION.PICK_THE_ROUTE"),
        t("NODE_GUIDE_ACTION_FUNCTION.CHOOSE_THE_BODY"),
        t("NODE_GUIDE_ACTION_FUNCTION.TEST_THE_STEP"),
      ]}
      notes={[
        t("NODE_GUIDE_ACTION_FUNCTION.ONE_CALL_PER_ITEM"),
        t("NODE_GUIDE_ACTION_FUNCTION.WHO_CALLS"),
        t("NODE_GUIDE_ACTION_FUNCTION.WAIT_TIME"),
        t("NODE_GUIDE_ACTION_FUNCTION.RETRIES_AND_KEY"),
        t("NODE_GUIDE_ACTION_FUNCTION.NO_INPUT_WHEN_ALONE"),
      ]}
    />
  );
};
