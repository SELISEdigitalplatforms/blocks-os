import { useT } from "@seliseblocks/genesis-os";
import { LimitsLink } from "@/modules/logic/function-app/components/limits/limits-link";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

/** Shown instead of the steps of a deploy whose report the service removed (older than the last 10 deploys). */
export const ReportRemoved = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <output className="block text-xs text-medium-emphasis" data-testid="report-removed">
      {t("DEPLOY.REPORT_REMOVED")} <LimitsLink />
    </output>
  );
};
