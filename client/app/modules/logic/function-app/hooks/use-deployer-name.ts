import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useVersionInfo } from "@/modules/logic/function-app/components/deploy-dialog/use-deploy-review";
import { authorName } from "@/modules/logic/function-app/components/scm/scm-logic";

/**
 * Who deployed, in words. The service records the user id only (a raw `blocks|…` sub), which is never shown:
 * the signed-in person is "you", the author of the deployed version shows by their email name, anyone else is "someone".
 */
export const useDeployerName = (userId: string | null | undefined, commitId: string | null | undefined) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const me = useAuthStore((state) => state.user?.sub ?? null);
  const { commit } = useVersionInfo(commitId);
  if (!userId) return null;
  if (me && me === userId) return t("WORKBENCH.HEADER_YOU");
  if (commit?.authorId === userId) return authorName(commit.authorEmail, t("DEPLOY.SOMEONE"));
  return t("DEPLOY.SOMEONE");
};
