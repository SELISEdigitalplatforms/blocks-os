import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { LIMITS_QUERY_VALUE } from "@/modules/logic/function-app/utils/limits";

/**
 * "See Limits & plan": goes to the Functions page, which opens Settings › Limits & plan. Works from every screen (the
 * dashboard, the deploy dialog, runs and logs); a deploy dialog that is open is closed first.
 */
export const LimitsLink = ({ className }: Readonly<{ className?: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <Link
      className={cn("underline", className)}
      to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?settings=${LIMITS_QUERY_VALUE}`}
      onClick={() => useDeployDialog.getState().close()}
    >
      {t("LIMITS.SEE_PAGE")}
    </Link>
  );
};
