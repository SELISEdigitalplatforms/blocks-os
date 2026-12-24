import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useVersionInfo } from "@/modules/logic/function-app/components/deploy-dialog/use-deploy-review";
import { authorName } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useMyUserId } from "@/modules/logic/function-app/hooks/use-my-user-id";

/**
 * Who deployed, in words. The service records an id only (the token's `user_id`; deploys from before that hold the
 * `sub`), which is never shown: the signed-in person (either id) is "you", the author of the deployed version (its
 * `authorId` is the `user_id`) shows by their email name, anyone else is "someone".
 */
export const useDeployerName = (userId: string | null | undefined, commitId: string | null | undefined) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const mySub = useAuthStore((state) => state.user?.sub ?? null);
  const myUserId = useMyUserId();
  const { commit } = useVersionInfo(commitId);
  if (!userId) return null;
  if (userId === mySub || userId === myUserId) return t("WORKBENCH.HEADER_YOU");
  if (commit?.authorId === userId) return authorName(commit.authorEmail, t("DEPLOY.SOMEONE"));
  return t("DEPLOY.SOMEONE");
};
